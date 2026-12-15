using Silk.NET.Vulkan;
using System.Numerics;
using System.Runtime.InteropServices;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Shaders;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    // Right visibility isn't known when the left body is submitted. Retain its
    // expected right inputs, not a reference to the mutable UBO or program shadow.
    internal sealed class EntityView
    {
        internal byte[] Record = [], Push = [];
        internal PoseSnapshot Pose, PreviousPose;
        internal EntityRegions Regions;
    }

    // One immutable copy per uploaded version within a pair, even for multi-texture
    // shapes. The right callback may re-upload identical bytes at a new version.
    internal readonly record struct PoseSnapshot(int Handle, uint Version, byte[] Bytes)
    {
        internal bool Matches(int handle, ClientUniformBuffer current) =>
            (Handle == handle && Version == current.Version) || current.Shadow.AsSpan().SequenceEqual(Bytes);
    }

    private readonly Dictionary<(int Handle, uint Version), byte[]> entityPoses = new();
    private readonly List<byte[]> poseStorage = new();

    private PoseSnapshot CapturePose(int handle, ClientUniformBuffer buffer)
    {
        var key = (handle, buffer.Version);
        if (!entityPoses.TryGetValue(key, out var bytes))
        {
            int index = entityPoses.Count;
            if (index == poseStorage.Count) poseStorage.Add([]);
            bytes = poseStorage[index];
            if (bytes.Length != buffer.Shadow.Length) poseStorage[index] = bytes = new byte[buffer.Shadow.Length];
            buffer.Shadow.CopyTo(bytes, 0);
            entityPoses.Add(key, bytes);
        }
        return new(handle, buffer.Version, bytes);
    }

    private bool MatchesPose(string name, PoseSnapshot pose) =>
        _clientUniformBuffers.BoundBlocks.TryGetValue(name, out int handle) &&
        _clientUniformBuffers.Buffers.TryGetValue(handle, out var buffer) && pose.Matches(handle, buffer);

    internal bool MatchesEntityView(EntityView view, int program, int target, bool motion)
    {
        var source = _programs[program];
        return entityTarget.Formats!.Equals(NativeTargetFormats(target, uint.MaxValue)) &&
            source.UniformShadow.AsSpan().SequenceEqual(view.Record) &&
            source.PushShadow.AsSpan().SequenceEqual(view.Push) &&
            MatchesPose("Animation", view.Pose) &&
            (!motion || MatchesPose("AnimationPrev", view.PreviousPose));
    }

    private readonly TerrainLayer entityTarget = new();
    private bool entityAllocationFailed;
    private readonly NativePipelineDescription entityRequest = new() { DepthTest = true, DepthWrite = true };
    private readonly List<EntityRegions> entityRegions = new();
    private readonly NativePassDescription entityResolve = new()
    {
        Name = "Entities/Multiview", ColorSlots = uint.MaxValue, Flags = PassFlags.AllowSplit
    };

    internal void BeginEntityPair()
    {
        entityRegions.Clear();
        entityPoses.Clear();
        entityAllocationFailed = false;
    }

    internal bool TryCompositeEntity(EntityView view, int target, int eye, AttachmentBlend[] blend)
    {
        entityResolve.FramebufferId = target;
        entityResolve.Scissor = eye == 0 ? view.Regions.Left : view.Regions.Right;
        return TryCompositeLayer(entityTarget, entityResolve, eye, blend);
    }

    internal string? PrepareEntityView(EntityView view, NativePipeline stock, int target, int mesh,
        bool motion, WorldEyeInputs right, out NativePipeline? pipeline, out int framebuffer)
    {
        pipeline = null;
        framebuffer = 0;
        const string allocationFailure = "shared stereo entity target allocation failed";
        if (entityAllocationFailed) return allocationFailure;
        var source = stock.Program;
        string variant = NativeVariantOf(stock.ProgramId);
        int animation = _clientUniformBuffers.BoundBlocks.GetValueOrDefault("Animation");
        int previous = motion ? _clientUniformBuffers.BoundBlocks.GetValueOrDefault("AnimationPrev") : 0;
        if (!source.IsNative || variant.Contains("ALLOWDEPTHOFFSET=1") || variant.Contains("USEOIT=1") ||
            source.PushShadow == null || !_clientUniformBuffers.Buffers.TryGetValue(animation, out var pose) ||
            (motion && !_clientUniformBuffers.Buffers.ContainsKey(previous)))
            return "custom, depth-offset, OIT or missing pose";
        // The layer stores the closest surviving cutout, not a stack of
        // translucent surfaces. Keep fades and flicker on the scene blend path.
        Span<byte> color = stackalloc byte[16], model = stackalloc byte[64], value = stackalloc byte[4];
        if (!CopyWorldUniform(source, "renderColor", "vec4", color) || BitConverter.ToSingle(color[12..]) != 1 ||
            !CopyWorldUniform(source, "glitchFlicker", "int", value) ||
            (BitConverter.ToInt32(value) > 0 && (!CopyWorldUniform(source, "glitchEffectStrength", "float", value) ||
                BitConverter.ToSingle(value) > 0)) ||
            !CopyWorldUniform(source, "modelMatrix", "mat4", model) ||
            !CopyWorldUniform(source, "viewDistance", "float", value))
            return "translucent, flickering or unknown material";
        float x = BitConverter.ToSingle(model[48..]), z = BitConverter.ToSingle(model[56..]);
        if (MathF.Sqrt(x * x + z * z) + 4 >= .75f * BitConverter.ToSingle(value))
            return "distance fade";
        if (!PrepareOpaqueViews(stock.ProgramId, target, uint.MaxValue, out int stereo))
            return "incompatible native shader or target";
        var scene = _targets.Get(target)!;
        var formats = NativeTargetFormats(target, uint.MaxValue)!;
        if (entityRegions.Count != 0 && (!formats.Equals(entityTarget.Formats) ||
            _targets.Get(entityTarget.Target) is not { } shared ||
            shared.Width != scene.Width || shared.Height != scene.Height))
            return "incompatible shared entity target";

        // Each layer has independent depth. Cross-eye overlap is harmless; same-eye
        // overlap could hide a body behind one absent from the right traversal.
        const string overlap = "overlapping stereo entity regions";
        if (entityRegions.Count > 0 && entityRegions[0].Covers(scene.Width, scene.Height)) return overlap;
        view.Regions = ProjectEntity(mesh, source, MemoryMarshal.Read<Matrix4x4>(model), right, scene, pose.Shadow);
        foreach (var prior in entityRegions)
            if (Overlaps(prior.Left, view.Regions.Left) || Overlaps(prior.Right, view.Regions.Right))
                return overlap;

        static void Save(ref byte[] destination, ReadOnlySpan<byte> data)
        {
            if (destination.Length != data.Length) destination = new byte[data.Length];
            data.CopyTo(destination);
        }
        Save(ref view.Record, source.UniformShadow);
        Save(ref view.Push, source.PushShadow);

        bool Expect(string name, float[] values)
        {
            if (!source.Interface.MembersByName.TryGetValue(name, out var member) || member.Size != 64) return false;
            MemoryMarshal.AsBytes(values.AsSpan(0, 16)).CopyTo(view.Record.AsSpan(member.Offset, 64));
            return true;
        }
        if (!Expect("viewMatrix", right.View) || !Expect("projectionMatrix", right.Projection) ||
            (motion && (!Expect("prevViewMatrix", right.PreviousView) || !Expect("prevProjectionMatrix", right.PreviousProjection))))
            return "nonstandard matrix layout";

        if (entityRegions.Count == 0)
        {
            try { AcquireStereoTarget(entityTarget, target, uint.MaxValue); }
            catch (InvalidOperationException error) when (StereoAllocationFailed(error))
            {
                entityAllocationFailed = true;
                return allocationFailure;
            }
            entityRequest.Blend = OpaqueLayerWrites;
        }
        framebuffer = entityTarget.Target;
        entityRequest.ProgramId = stereo;
        entityRequest.VertexLayoutId = stock.Description.VertexLayoutId;
        entityRequest.Targets = NativeTargetFormats(framebuffer, uint.MaxValue)!;
        pipeline = RequestNativePipeline(entityRequest, out string pipelineError, reuseDescription: true);
        if (pipeline == null) return pipelineError;
        view.Pose = CapturePose(animation, pose);
        if (motion) view.PreviousPose = CapturePose(previous, _clientUniformBuffers.Buffers[previous]);
        entityRegions.Add(view.Regions);
        pipeline.Program.SetUniform(0, source.UniformShadow);
        source.PushShadow.CopyTo(pipeline.Program.PushShadow!, 0);
        BindRightWorld(pipeline, right);
        return null;
    }

    private static bool Overlaps(Rect2D a, Rect2D b) =>
        a.Offset.X < b.Offset.X + b.Extent.Width && b.Offset.X < a.Offset.X + a.Extent.Width &&
        a.Offset.Y < b.Offset.Y + b.Extent.Height && b.Offset.Y < a.Offset.Y + a.Extent.Height;

    internal readonly record struct EntityRegions(Rect2D Left, Rect2D Right)
    {
        internal bool Covers(uint width, uint height) =>
            Left.Extent.Width == width && Left.Extent.Height == height &&
            Right.Extent.Width == width && Right.Extent.Height == height;

        // Vulkan applies one dynamic scissor to both views of the mesh draw.
        internal Rect2D RasterScissor
        {
            get
            {
                if (Left.Extent.Width == 0 || Left.Extent.Height == 0) return Right;
                if (Right.Extent.Width == 0 || Right.Extent.Height == 0) return Left;
                int x = Math.Min(Left.Offset.X, Right.Offset.X), y = Math.Min(Left.Offset.Y, Right.Offset.Y);
                long endX = Math.Max(Left.Offset.X + Left.Extent.Width, Right.Offset.X + Right.Extent.Width);
                long endY = Math.Max(Left.Offset.Y + Left.Extent.Height, Right.Offset.Y + Right.Extent.Height);
                return new(new Offset2D(x, y), new Extent2D((uint)(endX - x), (uint)(endY - y)));
            }
        }
    }

    // A mesh with no certified joint bounds can still use the target exclusively.
    private EntityRegions ProjectEntity(int mesh, ShaderProgramResources program, Matrix4x4 model,
        WorldEyeInputs right, VulkanFramebuffer scene, ReadOnlySpan<byte> animation)
    {
        var screen = new Rect2D(default, new Extent2D(scene.Width, scene.Height));
        var full = new EntityRegions(screen, screen);
        if (_meshes.Get(mesh)?.JointBounds is not { } bounds) return full;
        Span<byte> matrix = stackalloc byte[64];
        if (!CopyWorldUniform(program, "addRenderFlags", "int", matrix[..4]) ||
            (BitConverter.ToInt32(matrix) & WindModeMask) != 0 ||
            !FrameGlobals.TryGetMember("globalWarpIntensity", out var warp) ||
            !FrameGlobals.TryGetMember("glitchWaviness", out var glitch) ||
            !FrameGlobals.TryGetMember("perceptionEffectId", out var perception) ||
            BitConverter.ToSingle(_frameGlobals, warp.Offset) > 0 ||
            BitConverter.ToSingle(_frameGlobals, glitch.Offset) > .1f ||
            (BitConverter.ToInt32(_frameGlobals, perception.Offset) == 2 &&
             (!FrameGlobals.TryGetMember("perceptionEffectIntensity", out var intensity) ||
              BitConverter.ToSingle(_frameGlobals, intensity.Offset) > 0))) return full;
        if (!CopyWorldUniform(program, "viewMatrix", "mat4", matrix)) return full;
        var leftView = MemoryMarshal.Read<Matrix4x4>(matrix);
        if (!CopyWorldUniform(program, "projectionMatrix", "mat4", matrix)) return full;
        var leftClip = model * leftView * MemoryMarshal.Read<Matrix4x4>(matrix);
        var rightClip = model * MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(right.View.AsSpan())) *
            MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(right.Projection.AsSpan()));
        var pose = MemoryMarshal.Cast<byte, Matrix4x4>(animation);
        Vector2 leftMin = new(float.PositiveInfinity), leftMax = new(float.NegativeInfinity);
        Vector2 rightMin = leftMin, rightMax = leftMax;
        foreach (var box in bounds)
        {
            if ((uint)box.Joint >= pose.Length) return full;
            if (!Project(box, pose[box.Joint] * leftClip, ref leftMin, ref leftMax) ||
                !Project(box, pose[box.Joint] * rightClip, ref rightMin, ref rightMax)) return full;
        }
        Vector2 half = new(scene.Width * .5f, scene.Height * .5f);
        return new(Pixels(leftMin, leftMax), Pixels(rightMin, rightMax));

        Rect2D Pixels(Vector2 min, Vector2 max)
        {
            min = Vector2.Clamp((min + Vector2.One) * half - new Vector2(2), Vector2.Zero, half * 2);
            max = Vector2.Clamp((max + Vector2.One) * half + new Vector2(2), Vector2.Zero, half * 2);
            int x = (int)min.X, y = (int)min.Y;
            int w = (int)MathF.Ceiling(max.X) - x, h = (int)MathF.Ceiling(max.Y) - y;
            return new Rect2D(new Offset2D(x, y), new Extent2D((uint)w, (uint)h));
        }

        static bool Project(JointBox box, Matrix4x4 clip, ref Vector2 min, ref Vector2 max)
        {
            for (int i = 0; i < 8; i++)
            {
                var p = Vector4.Transform(new Vector4((i & 1) == 0 ? box.Min.X : box.Max.X,
                    (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z, 1), clip);
                if (p.W <= .01f || !float.IsFinite(p.W) || !float.IsFinite(p.X) || !float.IsFinite(p.Y)) return false;
                var xy = new Vector2(p.X, p.Y) / p.W;
                min = Vector2.Min(min, xy);
                max = Vector2.Max(max, xy);
            }
            return true;
        }
    }

    internal readonly record struct JointBox(int Joint, Vector3 Min, Vector3 Max);
    private const int WindModeMask = 0xF << 25;

    private static JointBox[]? CaptureJointBounds(VulkanMesh mesh, MeshUploadData data)
    {
        int count = data.VerticesCount;
        if (count <= 0 || data.xyz is not { } positions || positions.Length / 3 < count ||
            data.Flags is not { } flags || flags.Length < count || data.FlagsInstanced ||
            data.XyzOffset != 0 || data.FlagsOffset != 0 || mesh.Layout.Attributes.Length <= 5 ||
            mesh.BindingOrder[(int)mesh.Layout.Attributes[3].Binding] != MeshManager.BufferFlags) return null;
        var joint = mesh.Layout.Attributes[5];
        var binding = mesh.Layout.Bindings[joint.Binding];
        if (joint.Location != 5 || binding.PerInstance || binding.Stride == 0) return null;
        ReadOnlySpan<byte> ids = mesh.BindingOrder[(int)joint.Binding] switch
        {
            MeshManager.BufferCustomInt when data.CustomInts is { BaseOffset: 0, Values: { } ints } i =>
                MemoryMarshal.AsBytes(ints.AsSpan(0, i.Count)),
            MeshManager.BufferCustomShort when data.CustomShorts is { BaseOffset: 0, Values: { } shorts } s =>
                MemoryMarshal.AsBytes(shorts.AsSpan(0, s.Count)),
            MeshManager.BufferCustomByte when data.CustomBytes is { BaseOffset: 0, Values: { } bytes } b =>
                bytes.AsSpan(0, b.Count),
            _ => default
        };
        int size = joint.Format switch { Format.R32Sint => 4, Format.R16Sint => 2, Format.R8Uint => 1, _ => 0 };
        if (size == 0 || (long)(count - 1) * binding.Stride + joint.Offset + size > ids.Length) return null;
        var boxes = new Dictionary<int, JointBox>();
        for (int v = 0; v < count; v++)
        {
            if ((flags[v] & WindModeMask) != 0) return null;
            var id = ids[(int)(joint.Offset + v * binding.Stride)..];
            int index = size == 4 ? BitConverter.ToInt32(id) : size == 2 ? BitConverter.ToInt16(id) : id[0];
            if ((uint)index >= 75) return null;
            var p = new Vector3(positions.AsSpan(3 * v, 3));
            boxes[index] = boxes.TryGetValue(index, out var box)
                ? new(index, Vector3.Min(box.Min, p), Vector3.Max(box.Max, p)) : new(index, p, p);
        }
        return boxes.Values.ToArray();
    }
}
