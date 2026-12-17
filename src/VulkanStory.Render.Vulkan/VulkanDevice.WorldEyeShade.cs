using Silk.NET.Vulkan;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private int eyeBorderProgram;
    private const float BorderOpacity = .22f, BorderStart = .62f, BorderEnd = 1f;

    private void PrepareEyeShade()
    {
        if (eyeBorderProgram == 0 || !IsProgram(eyeBorderProgram))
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
                uniform vec4 shadeStrength;
                layout(location=0) out vec4 shade;
                void main() {
                    float edge = smoothstep(shadeStrength.z, shadeStrength.w, length(screen));
                    shade = vec4(0.0, 0.0, 0.0, mix(shadeStrength.y * edge, 1.0, shadeStrength.x));
                }
                """ };
            if (!CompileShader(vertex) || !CompileShader(fragment))
                throw new XrCompositionException("Eye border shader staging failed");
            eyeBorderProgram = LinkProgram(new ShaderProgramDefinition("xr-eye-border", vertex, fragment, null, null));
            if (eyeBorderProgram == 0) throw new XrCompositionException("Eye border shader link failed: " + GetError());
        }
    }

    internal void ShadeWorldEye(int eye, float opacity, float border)
    {
        int target = PassDeclaration.DefaultFramebuffer;
        if (opacity >= 1)
        {
            ClearNativeColor(target, 0, 0, 0, 0, 1);
            return;
        }
        PrepareEyeShade(); // Also handles a shader reload.
        var xr = OpenXr!;
        var (width, height) = xr.EyeExtent(eye);
        // Both projection paths bind the acquired color as the eye default.
        // Leave the paired panel distance attachment untouched.
        var blend = AttachmentBlend.For(true, RenderBlendMode.PremultipliedAlpha);
        blend.WriteMask &= ~ColorComponentFlags.ABit;
        var pipeline = RequestNativePipeline(new NativePipelineDescription
        {
            ProgramId = eyeBorderProgram, Targets = NativeTargetFormats(target, 1)!,
            Blend = [blend], DepthTest = false, DepthWrite = false, Cull = CullModeFlags.None
        }, out string reason) ?? throw new XrCompositionException(reason);
        WriteNative(pipeline, pipeline.Uniform("shadeStrength"), opacity, border * BorderOpacity, BorderStart, BorderEnd);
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
