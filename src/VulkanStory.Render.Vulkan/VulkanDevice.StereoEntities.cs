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
        internal int Globals;
        internal NativeTexture[] Textures = [];
        internal NativeTexture RightLiquid;
        internal UInt128 Joints;
    }

    internal readonly record struct PoseSnapshot(ClientUniformBuffer Buffer, uint Version, byte[] Bytes)
    {
        internal bool Matches(ClientUniformBuffer current, UInt128 joints)
        {
            if (ReferenceEquals(Buffer, current) && Version == current.Version) return true;
            if (current.Shadow.AsSpan().SequenceEqual(Bytes)) return true;
            if (joints == 0 || current.Shadow.Length != Bytes.Length) return false;
            // Partial uploads may leave another entity's matrices in unused slots.
            while (joints != 0)
            {
                int offset = (int)UInt128.TrailingZeroCount(joints) * 64;
                if (offset + 64 > Bytes.Length ||
                    !current.Shadow.AsSpan(offset, 64).SequenceEqual(Bytes.AsSpan(offset, 64))) return false;
                joints &= joints - 1;
            }
            return true;
        }
    }

    private readonly Dictionary<(ClientUniformBuffer Buffer, uint Version), byte[]> entityPoses = new();
    private readonly List<byte[]> poseStorage = new();
    private readonly NativePipelineDescription entityRequest = new() { DepthTest = true, DepthWrite = true };

    internal void BeginEntityPair()
    {
        entityPoses.Clear();
        globalsCount = 0;
        prefixCount = nextPrefix = enabledPrefix = 0;
        ReserveEntityPrefix = false;
    }

    internal bool ReserveEntityPrefix { get; set; }
    private int prefixCount, nextPrefix, enabledPrefix;
    internal (int Reserved, int Enabled) EntityPrefixCounts => (prefixCount, enabledPrefix);
    private readonly List<PrefixDraw> prefix = new();

    private sealed class PrefixDraw
    {
        internal NativePipeline Pipeline = null!;
        internal VulkanMesh Mesh = null!;
        internal ulong Revision, Serial;
        internal NativeTexture[] Textures = [];
        internal byte[] Push = [];
        internal int Globals;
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
            if (PrimaryPasses != prefixSerial) return false;
            // Only right callbacks enable commands. Left-only reservations stay
            // disabled, and the cursor can never move back across an enabled draw.
            while (nextPrefix < prefixCount)
            {
                var draw = prefix[nextPrefix++];
                if (draw.Serial != _frames.Current.RecordingSerial || draw.State != state ||
                    draw.Pipeline != pipeline || draw.Mesh != mesh || draw.Revision != mesh!.GeometryRevision ||
                    !textures.SequenceEqual(draw.Textures) || !program.PushShadow.AsSpan().SequenceEqual(draw.Push) ||
                    !MatchesGlobals(draw.Globals) ||
                    (draw.Animation.Buffer != null && !MatchesPose("Animation", draw.Animation)) ||
                    (draw.Previous.Buffer != null && !MatchesPose("AnimationPrev", draw.Previous))) continue;
                program.UniformShadow.CopyTo(new Span<byte>((void*)draw.Record, program.UniformShadow.Length));
                draw.Command->InstanceCount = 1;
                enabledPrefix++;
                return true;
            }
            return false;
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
            if (!BeginNativeDraw(pipeline, textures, meshId, out var commands, out _, requirePipeline: true,
                    privateRecord: allocation.Offset)) return false;
            slot.Record = allocation.Pointer;
            slot.Pipeline = pipeline;
            slot.State = state;
            slot.Mesh = mesh!;
            slot.Revision = mesh!.GeometryRevision;
            Save(ref slot.Push, program.PushShadow);
            slot.Globals = CaptureGlobals();
            SaveTextures(ref slot.Textures, textures);
            slot.Command = RecordEntityCommand(commands, mesh, 0, 0);
            slot.Serial = _frames.Current.RecordingSerial;
            prefixCount++;
        }
        finally
        {
            EndNativePass();
            pass.FramebufferId = primarySource;
            SetXrFoveationEye(eye);
        }
        return false;
    }

    private long prefixSerial;
    private readonly List<(uint Version, byte[] Bytes)> globals = new();
    private int globalsCount;

    private int CaptureGlobals()
    {
        if (globalsCount > 0 && globals[globalsCount - 1].Version == _frameGlobalsVersion) return globalsCount - 1;
        if (globalsCount == globals.Count) globals.Add((0, new byte[_frameGlobals.Length]));
        var bytes = globals[globalsCount].Bytes;
        _frameGlobals.CopyTo(bytes, 0);
        globals[globalsCount] = (_frameGlobalsVersion, bytes);
        return globalsCount++;
    }

    private bool MatchesGlobals(int index)
    {
        var snapshot = globals[index];
        return snapshot.Version == _frameGlobalsVersion || _frameGlobals.AsSpan().SequenceEqual(snapshot.Bytes);
    }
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

    private bool MatchesPose(string name, PoseSnapshot pose, UInt128 joints = default) =>
        _clientUniformBuffers.BoundBlocks.TryGetValue(name, out int handle) &&
        _clientUniformBuffers.Buffers.TryGetValue(handle, out var buffer) && pose.Matches(buffer, joints);

    internal string? IncludeRightEntity(EntityView view, int program, int target, bool motion, ReadOnlySpan<NativeTexture> textures)
    {
        // A partial submit (including synchronous readback) seals every prior command.
        // Never touch the mapped slot after its recording has ended.
        if (!_frameActive || view.Serial != _frames.Current.RecordingSerial) return "sealed body recording";
        if (view.Target != target || ReserveEntityPrefix ||
            (splitPrimary != null ? _targets.Get(target) != splitPrimary :
                target != primarySource || _targets.Get(target)?.DepthLayer != 1)) return "changed body target";
        if (!textures.SequenceEqual(view.Textures)) return "changed body textures";
        if (!MatchesGlobals(view.Globals)) return "changed frame globals";
        var source = _programs[program];
        if (!source.UniformShadow.AsSpan().SequenceEqual(view.Record)) return "changed body record";
        if (!source.PushShadow.AsSpan().SequenceEqual(view.Push)) return "changed body push fields";
        if (!MatchesPose("Animation", view.Pose, view.Joints)) return "changed body pose";
        if (motion && !MatchesPose("AnimationPrev", view.PreviousPose, view.Joints)) return "changed previous body pose";
        view.Command->FirstInstance = 3;
        return null;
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
        view.Target = splitPrimary?.Id ?? target;
        if (splitPrimary != null)
        {
            foreach (var member in source.Interface.Members)
            {
                if (member.Name is not ("frameSize" or "taaRenderSize") || member.Size != 8) continue;
                var size = MemoryMarshal.Cast<byte, float>(view.Record.AsSpan(member.Offset, 8));
                size[0] = splitPrimary.Width;
                size[1] = splitPrimary.Height;
            }
        }
        view.Joints = mesh.AnimatedInputs.Revision == mesh.GeometryRevision ? mesh.AnimatedInputs.Joints : 0;
        view.Pose = CapturePose(pose);
        view.PreviousPose = motion ? CapturePose(_clientUniformBuffers.Buffers[previous]) : default;
        pipeline.Program.SetUniform(0, source.UniformShadow);
        view.RightLiquid = BindStereoLiquid(stock, pipeline);
        BindRightWorld(pipeline, right);
        return null;
    }

    internal bool DrawStereoEntity(EntityView view, NativePipeline pipeline, int meshId, ReadOnlySpan<NativeTexture> textures)
    {
        if (!NativeMeshIsDrawable(pipeline, meshId, out var mesh)) return false;
        Span<NativeTexture> samples = stackalloc NativeTexture[textures.Length + 1];
        textures.CopyTo(samples);
        samples[^1] = view.RightLiquid;
        if (!BeginNativeDraw(pipeline, samples, meshId, out var commands, out var target, requirePipeline: true) ||
            target?.Id != primaryBoth) return false;
        SaveTextures(ref view.Textures, textures);
        ReserveEntityPrefix = false;
        view.Globals = CaptureGlobals();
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
