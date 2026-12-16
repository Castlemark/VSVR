using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private readonly StereoLayer primaryViews = new();
    private int primarySource => primaryViews.Source?.Id ?? 0;
    private int primaryRight => primaryViews.Right?.Id ?? 0;
    private int primaryBoth => primaryViews.Target;
    internal int StereoPrimaryTarget => primaryBoth;
    internal long PrimaryPasses { get; private set; }
    internal bool ClearBothPrimaryLayers { get; set; }

    internal bool CaptureRightTerrain(int id, OcclusionCamera camera)
    {
        if (splitPrimary != null && splitLeft?.DepthTextureId == id)
        {
            // The right workspace is not active yet. Only the occlusion hierarchy
            // needs this snapshot; the right clear publishes the complete scene
            // (including any intervening paired bodies) before right-eye replay.
            ExtractStereoEye(primaryBoth, splitPrimary.Id, 1, depthOnly: true);
            return StereoOcclusion(1).Capture(splitPrimary.DepthTextureId, camera);
        }
        if (_textures.Get(id) is not { StereoPrimary: true, SamplingLayer: 0 } depth) return false;
        depth.SamplingLayer = 1;
        try { return StereoOcclusion(1).Capture(id, camera); }
        finally { depth.SamplingLayer = 0; }
    }

    internal int CreatePrimaryAttachment(int width, int height, TextureInternalFormat format, bool stereo)
    {
        var native = GlEnums.TextureFormatFrom(format);
        int id = stereo ? CreateStereoImage((uint)width, (uint)height, native, eyeLocal: true)
            : _textures.Create((uint)width, (uint)height, native);
        RecordGlInternalFormat(id, (int)format);
        if (stereo) _textures.Get(id)!.StereoPrimary = true;
        return id;
    }

    internal void ReleasePrimaryViews()
    {
        splitLeft = splitLeftLiquid = splitPrimary = splitLiquid = null;
        ReleaseStereoLayer(primaryViews);
    }

    internal void SelectPrimaryEye(int source, int transparent, int eye)
    {
        var scene = _targets.Get(source);
        if (scene == null || _textures.Get(scene.DepthTextureId) is not { StereoPrimary: true } depth) return;
        EnsureStereoLayer(primaryViews, scene, primary: true);
        uint layer = (uint)eye;
        for (int slot = -1; slot < scene.Color.Length; slot++)
        {
            int id = slot < 0 ? scene.DepthTextureId : scene.Color[slot].TextureId;
            _targets.Attach(primaryBoth, slot, id);
            _targets.Attach(primaryRight, slot, id, 1);
            if (id == 0) continue;
            var texture = _textures.Get(id)!;
            if (!texture.StereoPrimary) throw new InvalidOperationException("Mixed stereo primary attachments");
            _targets.Attach(source, slot, id, layer);
            SelectSamplingLayer(texture, layer);
        }
        if (_targets.Get(transparent)?.DepthTextureId == scene.DepthTextureId)
            _targets.Attach(transparent, -1, scene.DepthTextureId, layer);
    }

    internal bool CanPairPrimary(int target) => _targets.Get(target) is { DepthLayer: 0 } scene &&
        scene == primaryViews.Source && primaryViews.Both is { } both && both == _targets.Get(primaryBoth) &&
        (splitPrimary != null || scene.DepthTextureId == both.DepthTextureId);

    private readonly record struct PushCopy(int From, int To, int Size);
    private readonly record struct StereoProgram(int Id, PushCopy[]? Copies, NativeSamplerSlot RightLiquid = default);

    private StereoProgram PrepareStereoProgram(int source, int id, string? name)
    {
        StereoProgram rejected = new(id, null);
        if (!_programs.TryGetValue(id, out var linked) || !linked.IsNative ||
            NativeVariantOf(id) != NativeVariantOf(source)) return rejected;
        if (name is not ("standard" or "entityanimated" or "sky" or "nightsky" or "celestialobject"))
            return new(id, []);

        var stock = _programs[source].Interface;
        var stereo = linked.Interface;
        // Background and body programs copy the stock uniform record as a prefix.
        if (stock.BlockSize > stereo.BlockSize) return rejected;
        foreach (var member in stock.Members)
            if (!stereo.MembersByName.TryGetValue(member.Name, out var target) ||
                member.Offset != target.Offset || member.Size != target.Size ||
                member.ArrayLength != target.ArrayLength || !member.Type.Equals(target.Type)) return rejected;
        if (!stereo.SamplersByName.TryGetValue("rightLiquidDepth", out var liquid) ||
            liquid.IsFrameTexture || liquid.TypeName != "sampler2D" || stereo.Samplers[^1] != liquid ||
            stereo.Samplers.Count != stock.Samplers.Count + 1 ||
            stereo.PushMembers.Count != stock.PushMembers.Count ||
            !ValidPushLayout(stock) || !ValidPushLayout(stereo)) return rejected;

        // The draw reuses stock NativeTexture slots, including their stage indices.
        for (int i = 0; i < stock.Samplers.Count; i++)
        {
            var a = stock.Samplers[i];
            var b = stereo.Samplers[i];
            if (a.Name != b.Name || a.TypeName != b.TypeName || a.FrameBinding != b.FrameBinding ||
                a.PushOffset != b.PushOffset) return rejected;
        }

        var copies = new List<PushCopy>();
        foreach (var member in stock.PushMembers)
        {
            if (!stereo.PushMembersByName.TryGetValue(member.Name, out var dest) ||
                !member.Type.Equals(dest.Type) || member.ArrayLength != dest.ArrayLength ||
                member.Size != dest.Size) return rejected;
            var last = copies.Count == 0 ? default : copies[^1];
            if (last.Size != 0 &&
                last.From + last.Size == member.Offset && last.To + last.Size == dest.Offset)
                copies[^1] = last with { Size = last.Size + member.Size };
            else copies.Add(new(member.Offset, dest.Offset, member.Size));
        }
        return new(id, copies.ToArray(), new NativeSamplerSlot(stereo.Samplers.Count - 1,
            liquid.PushOffset, liquid.FrameBinding, liquid.Kind));
    }

    private static bool ValidPushLayout(Shaders.ProgramInterfaceLayout layout)
    {
        int end = 0;
        // Manifest sampler slots precede non-sampler members, each in block order
        // except that the runtime sampler list follows the client's texture units.
        foreach (var slot in layout.Samplers.Where(s => !s.IsFrameTexture).OrderBy(s => s.PushOffset))
        {
            if (slot.PushOffset < end || slot.PushOffset > layout.PushConstantSize - Shaders.ProgramInterfaceLayout.SlotBytes)
                return false;
            end = slot.PushOffset + Shaders.ProgramInterfaceLayout.SlotBytes;
        }
        foreach (var member in layout.PushMembers)
        {
            if (member.Offset < end || member.Size <= 0 || member.Offset > layout.PushConstantSize - member.Size)
                return false;
            end = member.Offset + member.Size;
        }
        return layout.PushMembers.Count == layout.PushMembersByName.Count;
    }

    private NativeTexture BindStereoLiquid(NativePipeline stock, NativePipeline stereo)
    {
        var prepared = stereoOpaquePrograms[stock.ProgramId];
        foreach (var copy in prepared.Copies!)
            stock.Program.PushShadow.AsSpan(copy.From, copy.Size).CopyTo(stereo.Program.PushShadow.AsSpan(copy.To));
        return new(prepared.RightLiquid, StereoLiquidDepth, RightEye: splitLiquid == null);
    }

    internal bool DrawStereoBackground(NativePassDescription pass, NativePipeline stock, int mesh,
        ReadOnlySpan<NativeTexture> textures, ReadOnlySpan<int> reads, WorldEyeInputs right, bool follow)
    {
        if (!CanPairPrimary(pass.FramebufferId) ||
            !PrepareOpaqueViews(stock.ProgramId, pass.FramebufferId, pass.ColorSlots, out int stereo)) return false;
        var request = stock.Description.CopyForRetention();
        request.ProgramId = stereo;
        request.PassName = _programNames[stereo];
        request.Targets = NativeTargetFormats(primaryBoth, pass.ColorSlots)!;
        var pipeline = RequestNativePipeline(request, out _, reuseDescription: true);
        if (pipeline == null) return false;
        pipeline.Program.SetUniform(0, stock.Program.UniformShadow);
        BindStereoRaster(pipeline);
        if (_programNames[stock.ProgramId] == "standard") BindRightWorld(pipeline, right);
        else
        {
            Span<float> rotation = stackalloc float[16];
            right.View.CopyTo(rotation);
            if (follow) rotation[12] = rotation[13] = rotation[14] = 0;
            WriteNative(pipeline, pipeline.Uniform("rightView"), rotation);
            WriteNative(pipeline, pipeline.Uniform("rightProjection"), right.Projection);
        }
        Span<NativeTexture> samples = stackalloc NativeTexture[textures.Length + 1];
        Span<int> inputs = stackalloc int[reads.Length + 1];
        textures.CopyTo(samples);
        reads.CopyTo(inputs);
        samples[^1] = BindStereoLiquid(stock, pipeline);
        inputs[^1] = StereoLiquidDepth;
        int source = pass.FramebufferId;
        try
        {
            pass.FramebufferId = primaryBoth;
            if (!BeginNativePass(pass, reads.Contains(StereoLiquidDepth) ? reads : inputs)) return false;
            return DrawNativeMesh(pipeline, mesh, samples, requirePipeline: true);
        }
        finally
        {
            EndNativePass();
            pass.FramebufferId = source;
        }
    }
}
