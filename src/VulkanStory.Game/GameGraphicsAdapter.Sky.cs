using VulkanStory.Render.Vulkan;
using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private readonly NativeMeshPass nativeSky = new("sky", ["modelViewMatrix"], ["sky", "glow"]);
    /// <summary>Draws the sky dome with original sky/glow inputs and model-view transform through a compatible native sky pass.</summary>
    /// <param name="mesh">Owned original sky-dome mesh.</param>
    /// <param name="sky">Original sky texture backend identifier.</param>
    /// <param name="glow">Original glow texture backend identifier.</param>
    /// <param name="modelView">Original current sky model-view matrix.</param>
    internal void RenderSkyDome(MeshRef mesh, int sky, int glow, float[] modelView)
    {
        var renderer = RequireDevice();
        ShaderProgramBase? program = ShaderProgramBase.CurrentShaderProgram;
        if (currentFramebuffer == null || program == null || mesh is not VAO vao || vao.Disposed || vao.VaoId == 0)
        { RenderMesh(mesh); return; }
        int handle = MeshHandle(vao), layout = renderer.NativeMeshLayoutId(handle);
        if (layout < 0) { RenderMesh(mesh); return; }
        RenderTargetFormats? formats = renderer.NativeTargetFormats(CurrentTargetId, uint.MaxValue);
        if (formats == null) { RenderMesh(mesh); return; }
        int count = formats.ColorFormats.Length;
        uint slots = count >= 32 ? uint.MaxValue : (1u << count) - 1u;
        var blend = new AttachmentBlend[Math.Max(count, 1)];
        for (int index = 0; index < blend.Length; index++) blend[index] = AttachmentBlend.Default;
        NativePipeline? pipeline = NativeMeshPipelineFor(nativeSky, program, formats, layout,
            new NativePipelineDescription
            {
                Blend = blend, DepthTest = false, DepthWrite = false,
                Cull = CullModeFlags.None, Topology = PrimitiveTopology.TriangleList,
            });
        if (pipeline == null) { RenderMesh(mesh); return; }
        if (ConsumeBackground(handle, pipeline.ProgramId)) return;
        // Bind the active eye explicitly; do not inherit the preceding eye's frame sampler.
        int liquid = xrWorkspaceCount != 0 ? FramebufferAt(EnumFrameBuffer.LiquidDepth).DepthTextureId : 0;
        int[] reads = liquid != 0 ? [sky, glow, liquid] : [sky, glow];
        var request = StatedViewportPass("Sky/" + CurrentTargetId, CurrentTargetId, slots, reads, PassFlags.AllowSplit);
        Span<NativeTexture> textures = stackalloc NativeTexture[reads.Length];
        textures[0] = new(nativeSky.Samplers[0], sky);
        textures[1] = new(nativeSky.Samplers[1], glow);
        if (liquid != 0) textures[2] = new(pipeline.Sampler("liquidDepth"), liquid);
        if (modelView is { Length: >= 16 }) renderer.WriteNative(pipeline, nativeSky.Uniforms[0], modelView.AsSpan(0, 16));
        if (PairBackground(request, pipeline, handle, textures, request.Reads, true)) return;
        try
        {
            if (renderer.BeginNativePass(request))
            {
                if (renderer.DrawNativeMesh(pipeline, handle, textures))
                {
                    RuntimeStats.drawCallsCount++;
                }
            }
        }
        finally { renderer.EndNativePass(); }
    }
}
