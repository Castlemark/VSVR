using Silk.NET.Vulkan;
using System.Runtime.InteropServices;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    internal sealed class EntityView
    {
        internal byte[] Record = [], Push = [];
        internal PoseSnapshot Pose, PreviousPose;
        internal ulong Serial;
        internal DrawIndexedIndirectCommand* Command;
        internal int Target;
        internal byte[] Globals = [];
        internal NativeTexture[] Textures = [];
    }

    internal readonly record struct PoseSnapshot(ClientUniformBuffer Buffer, uint Version, byte[] Bytes)
    {
        internal bool Matches(ClientUniformBuffer current) =>
            (ReferenceEquals(Buffer, current) && Version == current.Version) || current.Shadow.AsSpan().SequenceEqual(Bytes);
    }

    private readonly Dictionary<(ClientUniformBuffer Buffer, uint Version), byte[]> entityPoses = new();
    private readonly List<byte[]> poseStorage = new();
    private readonly NativePipelineDescription entityRequest = new() { DepthTest = true, DepthWrite = true };

    internal void BeginEntityPair()
    {
        entityPoses.Clear();
        prefixCount = consumedPrefix = 0;
        ReserveEntityPrefix = false;
    }

    internal bool ReserveEntityPrefix { get; set; }
    private int prefixCount, consumedPrefix;
    private readonly List<PrefixDraw> prefix = new();

    private sealed class PrefixDraw
    {
        internal NativePipeline Pipeline = null!;
        internal VulkanMesh Mesh = null!;
        internal ulong Revision, Serial;
        internal NativeTexture[] Textures = [];
        internal byte[] Push = [];
        internal byte[] Globals = [];
        internal PoseSnapshot Animation, Previous;
        internal nint Record;
        internal DrawIndexedIndirectCommand* Command;
        internal (uint Slots, bool Linear, int Width, int Height) State;
    }

    // Stock hands and held items precede the bodies. Reserve their right draws in
    // that order, disabled until the real callback supplies its eye-local record.
    internal bool TryRightPrefix(NativePassDescription pass, NativePipeline pipeline, int meshId,
        ReadOnlySpan<NativeTexture> textures, ReadOnlySpan<int> reads)
    {
        if (!ReserveEntityPrefix || pass.FramebufferId != primarySource || pass.Scissor != null ||
            pass.ViewportX != 0 || pass.ViewportY != 0 || pass.ClearSlots != 0 || pass.TransientSlots != 0 ||
            !pipeline.Program.IsNative || _programNames.GetValueOrDefault(pipeline.ProgramId) is not ("standard" or "entityanimated") ||
            !NativeMeshIsDrawable(pipeline, meshId, out var mesh) || !_frameActive) return false;
        var program = pipeline.Program;
        var state = (pass.ColorSlots, pass.LinearColorAttachments, pass.ViewportWidth, pass.ViewportHeight);
        if (TerrainEyeIndex == 1)
        {
            if (consumedPrefix >= prefixCount || PrimaryPasses != prefixSerial) return false;
            var draw = prefix[consumedPrefix];
            if (draw.Serial != _frames.Current.RecordingSerial || draw.State != state ||
                draw.Pipeline != pipeline || draw.Mesh != mesh || draw.Revision != mesh!.GeometryRevision ||
                !textures.SequenceEqual(draw.Textures) || !program.PushShadow.AsSpan().SequenceEqual(draw.Push) ||
                !_frameGlobals.AsSpan().SequenceEqual(draw.Globals) ||
                (draw.Animation.Buffer != null && !MatchesPose("Animation", draw.Animation)) ||
                (draw.Previous.Buffer != null && !MatchesPose("AnimationPrev", draw.Previous))) return false;
            program.UniformShadow.CopyTo(new Span<byte>((void*)draw.Record, program.UniformShadow.Length));
            draw.Command->InstanceCount = 1;
            consumedPrefix++;
            return true;
        }
        if (TerrainEyeIndex != 0 || !CanPairPrimary(primarySource) || !program.Interface.HasUniformBlock) return false;
        if (prefix.Count == prefixCount) prefix.Add(new());
        var slot = prefix[prefixCount];
        slot.Animation = slot.Previous = default;
        foreach (var block in program.Interface.UniformBlocks)
        {
            if (!_clientUniformBuffers.BoundBlocks.TryGetValue(block.BlockName, out int id) ||
                !_clientUniformBuffers.Buffers.TryGetValue(id, out var buffer)) return false;
            if (block.BlockName == "Animation") slot.Animation = CapturePose(buffer);
            else if (block.BlockName == "AnimationPrev") slot.Previous = CapturePose(buffer);
            else return false;
        }
        int eye = _xrRateEye;
        try
        {
            SetXrFoveationEye(1);
            pass.FramebufferId = primaryRight;
            if (!BeginNativePass(pass, reads) ||
                !_frames.Current.TryAllocateUniforms(program.UniformShadow.Length, out var allocation)) return false;
            // Never let an ordinary draw reuse this private, late-written record.
            program.NoteSnapshot(_frameCounter, allocation.Offset);
            if (!BeginNativeDraw(pipeline, textures, meshId, out var commands, out _, requirePipeline: true) ||
                _boundRecordOffset != allocation.Offset) return false;
            slot.Record = allocation.Pointer;
            slot.Pipeline = pipeline;
            slot.State = state;
            slot.Mesh = mesh!;
            slot.Revision = mesh!.GeometryRevision;
            Save(ref slot.Push, program.PushShadow);
            Save(ref slot.Globals, _frameGlobals);
            SaveTextures(ref slot.Textures, textures);
            slot.Command = RecordEntityCommand(commands, mesh, 0, 0);
            slot.Serial = _frames.Current.RecordingSerial;
            prefixCount++;
        }
        finally
        {
            program.NoteSnapshot(unchecked(_frameCounter - 1), 0);
            EndNativePass();
            pass.FramebufferId = primarySource;
            SetXrFoveationEye(eye);
        }
        return false;
    }

    private long prefixSerial;
    internal void StartRightPrefix()
    {
        prefixSerial = PrimaryPasses;
        ReserveEntityPrefix = true;
    }

    private static void SaveTextures(ref NativeTexture[] destination, ReadOnlySpan<NativeTexture> textures)
    {
        if (destination.Length != textures.Length) destination = new NativeTexture[textures.Length];
        textures.CopyTo(destination);
    }

    private static void Save(ref byte[] destination, ReadOnlySpan<byte> data)
    {
        if (destination.Length != data.Length) destination = new byte[data.Length];
        data.CopyTo(destination);
    }

    private PoseSnapshot CapturePose(ClientUniformBuffer buffer)
    {
        var key = (buffer, buffer.Version);
        if (!entityPoses.TryGetValue(key, out var bytes))
        {
            int index = entityPoses.Count;
            if (index == poseStorage.Count) poseStorage.Add([]);
            bytes = poseStorage[index];
            if (bytes.Length != buffer.Shadow.Length) poseStorage[index] = bytes = new byte[buffer.Shadow.Length];
            buffer.Shadow.CopyTo(bytes, 0);
            entityPoses.Add(key, bytes);
        }
        return new(buffer, buffer.Version, bytes);
    }

    private bool MatchesPose(string name, PoseSnapshot pose) =>
        _clientUniformBuffers.BoundBlocks.TryGetValue(name, out int handle) &&
        _clientUniformBuffers.Buffers.TryGetValue(handle, out var buffer) && pose.Matches(buffer);

    internal bool TryIncludeRightEntity(EntityView view, int program, int target, bool motion, ReadOnlySpan<NativeTexture> textures)
    {
        // A partial submit (including synchronous readback) seals every prior command.
        // Never touch the mapped slot after its recording has ended.
        if (!_frameActive || view.Serial != _frames.Current.RecordingSerial || view.Target != target ||
            prefixCount != consumedPrefix || !textures.SequenceEqual(view.Textures) ||
            !_frameGlobals.AsSpan().SequenceEqual(view.Globals) ||
            target != primarySource || _targets.Get(target)?.DepthLayer != 1) return false;
        var source = _programs[program];
        if (!source.UniformShadow.AsSpan().SequenceEqual(view.Record) ||
            !source.PushShadow.AsSpan().SequenceEqual(view.Push) ||
            !MatchesPose("Animation", view.Pose) || (motion && !MatchesPose("AnimationPrev", view.PreviousPose)))
            return false;
        view.Command->FirstInstance = 3;
        return true;
    }

    internal string? PrepareEntityView(EntityView view, NativePipeline stock, int target, int meshId,
        bool motion, WorldEyeInputs right, out NativePipeline? pipeline)
    {
        pipeline = null;
        if (_meshes.Get(meshId) is not { } mesh) return "missing body mesh";
        foreach (var binding in mesh.Layout.Bindings)
            if (binding.PerInstance) return "per-instance vertex binding";
        var source = stock.Program;
        string variant = NativeVariantOf(stock.ProgramId);
        int animation = _clientUniformBuffers.BoundBlocks.GetValueOrDefault("Animation");
        int previous = motion ? _clientUniformBuffers.BoundBlocks.GetValueOrDefault("AnimationPrev") : 0;
        if (!source.IsNative || variant.Contains("ALLOWDEPTHOFFSET=1") || variant.Contains("USEOIT=1") ||
            source.PushShadow == null || !_clientUniformBuffers.Buffers.TryGetValue(animation, out var pose) ||
            (motion && !_clientUniformBuffers.Buffers.ContainsKey(previous)))
            return "custom, depth-offset, OIT or missing pose";
        if (!CanPairPrimary(target) || !SupportsIndirectViewMasks ||
            !PrepareOpaqueViews(stock.ProgramId, target, uint.MaxValue, out int stereo))
            return "incompatible native shader or primary";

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

        entityRequest.Blend = stock.Description.Blend;
        entityRequest.ProgramId = stereo;
        entityRequest.VertexLayoutId = stock.Description.VertexLayoutId;
        entityRequest.Targets = NativeTargetFormats(primaryBoth, uint.MaxValue)!;
        pipeline = RequestNativePipeline(entityRequest, out string error, reuseDescription: true);
        if (pipeline == null) return error;
        view.Target = target;
        view.Pose = CapturePose(pose);
        view.PreviousPose = motion ? CapturePose(_clientUniformBuffers.Buffers[previous]) : default;
        pipeline.Program.SetUniform(0, source.UniformShadow);
        source.PushShadow.CopyTo(pipeline.Program.PushShadow!, 0);
        BindRightWorld(pipeline, right);
        return null;
    }

    internal bool DrawStereoEntity(EntityView view, NativePipeline pipeline, int meshId, ReadOnlySpan<NativeTexture> textures)
    {
        if (!NativeMeshIsDrawable(pipeline, meshId, out var mesh)) return false;
        if (!BeginNativeDraw(pipeline, textures, meshId, out var commands, out var target, requirePipeline: true) ||
            target?.Id != primaryBoth) return false;
        SaveTextures(ref view.Textures, textures);
        ReserveEntityPrefix = false;
        Save(ref view.Globals, _frameGlobals);
        view.Command = RecordEntityCommand(commands, mesh!, 1, 1);
        view.Serial = _frames.Current.RecordingSerial;
        return true;
    }

    private DrawIndexedIndirectCommand* RecordEntityCommand(CommandBuffer commands, VulkanMesh mesh, uint instances, uint mask)
    {
        var indirect = AllocateIndirect(1, out ulong offset);
        var command = (DrawIndexedIndirectCommand*)(indirect.Mapped + (nint)offset);
        *command = new DrawIndexedIndirectCommand { IndexCount = (uint)mesh.IndexCount, InstanceCount = instances, FirstInstance = mask };
        _meshes.Bind(commands, mesh);
        _context.Api.CmdDrawIndexedIndirect(commands, indirect.Handle, offset, 1, (uint)sizeof(DrawIndexedIndirectCommand));
        _meshes.NoteSceneDrawCommand();
        NoteNativeDraw(NativeDrawKind.Indirect);
        return command;
    }
}
