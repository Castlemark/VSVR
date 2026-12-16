using Silk.NET.Vulkan;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private int eyeBorderProgram;

    // Last color operation on the acquired eye. Keep underlying depth for the border.
    internal void ShadeWorldEye(int eye, bool blackout)
    {
        int target = PassDeclaration.DefaultFramebuffer;
        if (blackout)
        {
            ClearNativeColor(target, 0, 0, 0, 0, 1);
            return;
        }

        if (eyeBorderProgram == 0)
        {
            var vertex = new ShaderStageDefinition { Type = ShaderStageType.VertexShader, Code = """
                #version 330 core
                out vec2 screen;
                void main() {
                    vec2 uv = vec2(float((gl_VertexID & 1) << 1), float(gl_VertexID & 2));
                    screen = 2.0 * uv - 1.0;
                    gl_Position = vec4(screen, 0.0, 1.0);
                }
                """ };
            var fragment = new ShaderStageDefinition { Type = ShaderStageType.FragmentShader, Code = """
                #version 330 core
                in vec2 screen;
                layout(location=0) out vec4 shade;
                void main() {
                    float edge = smoothstep(0.62, 1.0, length(screen));
                    shade = vec4(0.0, 0.0, 0.0, 0.22 * edge);
                }
                """ };
            if (!CompileShader(vertex) || !CompileShader(fragment))
                throw new XrCompositionException("Eye border shader staging failed");
            eyeBorderProgram = LinkProgram(new ShaderProgramDefinition("xr-eye-border", vertex, fragment, null, null));
            if (eyeBorderProgram == 0) throw new XrCompositionException("Eye border shader link failed: " + GetError());
        }
        var xr = OpenXr!;
        var (width, height) = xr.EyeExtent(eye);
        if (CanComposeProjection(eye) && PanelTarget(xr, eye) is > 0 and var paired)
            target = paired;
        var blend = AttachmentBlend.For(true, RenderBlendMode.PremultipliedAlpha);
        blend.WriteMask &= ~ColorComponentFlags.ABit;
        var pipeline = RequestNativePipeline(new NativePipelineDescription
        {
            ProgramId = eyeBorderProgram, Targets = NativeTargetFormats(target, 1)!,
            Blend = [blend], DepthTest = false, DepthWrite = false, Cull = CullModeFlags.None
        }, out string reason) ?? throw new XrCompositionException(reason);
        try
        {
            if (!BeginNativePass(new NativePassDescription
                {
                    Name = "XR/EyeBorder", FramebufferId = target, ColorSlots = 1,
                    ViewportWidth = width, ViewportHeight = height
                }) || !DrawNativeFullscreen(pipeline, [], requirePipeline: true))
                throw new XrCompositionException("Eye border: " + NativeDrawRefusal);
        }
        finally { EndNativePass(); }
    }
}
