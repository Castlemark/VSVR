using VulkanStory.Render.Vulkan;
using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

// Retained night/celestial/sun native mesh state and sampler declarations.
internal sealed partial class GameGraphicsAdapter
{
    private readonly NativeMeshPass nativeNightSky = new("nightsky", [], ["ctex"]);
    private readonly NativeMeshPass nativeCelestial = new("celestialobject", [], ["tex", "sky", "glow"]);
    private readonly NativeMeshPass nativeSun = new("standard", [], []);
    private readonly NativePassDescription celestialPassRequest = new();
    private readonly NativePipelineDescription celestialPipelineRequest = new();
    private readonly Dictionary<(int Count, bool Enabled, int ReplaceSlot), AttachmentBlend[]> celestialBlends = new();
    private readonly Dictionary<int, string[]> worldSamplerNames = new();
    internal void RenderNightSky(MeshRef mesh) => RenderCelestialMesh(mesh, nativeNightSky, "NightSky", false);
    /// <summary>Draws the current celestial mesh through a native pass, preserving the original shader state when native selection declines.</summary>
    /// <param name="mesh">Original mesh associated with this adapter.</param>
    internal void RenderCelestialBody(MeshRef mesh)
    {
        ShaderProgramBase? program = ShaderProgramBase.CurrentShaderProgram;
        if (ReferenceEquals(program, ShaderPrograms.Standard)) RenderCelestialMesh(mesh, nativeSun, "Sun", true);
        else if (ReferenceEquals(program, ShaderPrograms.Celestialobject)) RenderCelestialMesh(mesh, nativeCelestial, "Celestial", true);
        else RenderMesh(mesh);
    }
    private void RenderCelestialMesh(MeshRef mesh, NativeMeshPass pass, string name, bool blending)
    {
        var renderer = RequireDevice();
        ShaderProgramBase? program = ShaderProgramBase.CurrentShaderProgram;
        if (currentFramebuffer == null || program == null || program.PassName != pass.PassName || mesh is not VAO vao || vao.Disposed || vao.VaoId == 0)
        { RenderMesh(mesh); return; }
        int handle = MeshHandle(vao), layout = renderer.NativeMeshLayoutId(handle);
        RenderTargetFormats? all = renderer.NativeTargetFormats(CurrentTargetId, uint.MaxValue);
        if (layout < 0 || all == null) { RenderMesh(mesh); return; }
        int count = all.ColorFormats.Length;
        uint slots = count >= 32 ? uint.MaxValue : (1u << count) - 1u;
        int motion = FrameState.MotionAttachment;
        if (ReferenceEquals(currentFramebuffer, platform!.FrameBuffers[0]) && motion is >= 0 and < 32)
            slots &= FrameState.MotionWriteActive ? motion == 31 ? uint.MaxValue : (1u << (motion + 1)) - 1u : (1u << motion) - 1u;
        RenderTargetFormats? formats = renderer.NativeTargetFormats(CurrentTargetId, slots);
        if (formats == null || slots == 0) { RenderMesh(mesh); return; }
        int blendCount = Math.Max(formats.ColorFormats.Length, 1);
        int replaceSlot = FrameState.MotionWriteActive && (uint)motion < (uint)blendCount ? motion : -1;
        celestialPipelineRequest.Blend = CelestialBlend(blendCount, blending, replaceSlot);
        NativePipeline? pipeline = NativeMeshPipelineFor(pass, program, formats, layout,
            celestialPipelineRequest, reuseDescription: true);
        if (pipeline == null) { RenderMesh(mesh); return; }
        if (ConsumeBackground(handle, pipeline.ProgramId)) return;
        string[] names = pass.SamplerNames;
        if (names.Length == 0 && !worldSamplerNames.TryGetValue(program.ProgramId, out names!))
            worldSamplerNames.Add(program.ProgramId, names = renderer.SamplerNamesOf(program.ProgramId));
        Span<NativeTexture> textures = names.Length <= RenderLimits.MaxTextureUnits
            ? stackalloc NativeTexture[names.Length] : new NativeTexture[names.Length];
        Span<int> reads = names.Length <= RenderLimits.MaxTextureUnits
            ? stackalloc int[names.Length] : new int[names.Length];
        int readCount = 0;
        for (int index = 0; index < names.Length; index++)
        {
            int texture = programTextures.GetValueOrDefault((program.ProgramId, names[index]));
            textures[index] = new NativeTexture(pipeline.Sampler(names[index]), texture);
            if (texture > 0 && !reads[..readCount].Contains(texture)) reads[readCount++] = texture;
        }
        try
        {
            int target = CurrentTargetId;
            var request = StatedViewportPass(NativeTargetPassName(name, target), target, slots,
                Array.Empty<int>(), PassFlags.AllowSplit, celestialPassRequest);
            if (renderer.BeginNativePass(request, reads[..readCount]) &&
                renderer.DrawNativeMesh(pipeline, handle, textures))
            {
                RuntimeStats.drawCallsCount++;
                renderer.EndNativePass();
                PairBackground(request, pipeline, handle, textures, reads[..readCount], false, !blending);
            }
        }
        finally { renderer.EndNativePass(); }
    }

    private AttachmentBlend[] CelestialBlend(int count, bool enabled, int replaceSlot)
    {
        var key = (count, enabled, replaceSlot);
        if (celestialBlends.TryGetValue(key, out var blend)) return blend;
        blend = new AttachmentBlend[count];
        for (int index = 0; index < blend.Length; index++)
        {
            blend[index] = AttachmentBlend.Default;
            blend[index].Enabled = enabled;
            if (index != replaceSlot) continue;
            blend[index].SrcColor = blend[index].SrcAlpha = BlendFactor.One;
            blend[index].DstColor = blend[index].DstAlpha = BlendFactor.Zero;
        }
        celestialBlends.Add(key, blend);
        return blend;
    }
}
