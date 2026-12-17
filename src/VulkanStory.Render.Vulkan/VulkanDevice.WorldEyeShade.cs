using System.Numerics;
using Silk.NET.Vulkan;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

internal sealed class EyeOcclusion
{
    internal bool Blocked;
    internal Vector3 Centre, Right, Up;
    internal readonly List<(Vector3 Min, Vector3 Max)> Boxes = new();
    internal bool Active => Blocked || Boxes.Count != 0;
}

public sealed unsafe partial class VulkanDevice
{
    private int eyeBorderProgram;
    private const float BorderOpacity = .66f, BorderStart = .42f, BorderEnd = 1f;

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
                uniform vec3 rayCentre;
                uniform vec3 rayRight;
                uniform vec3 rayUp;
                uniform vec3 boxMin;
                uniform vec3 boxMax;
                layout(location=0) out vec4 shade;
                void main() {
                    float edge = smoothstep(shadeStrength.z, shadeStrength.w, length(screen));
                    float alpha = mix(shadeStrength.y * edge, 1.0, shadeStrength.x);
                    if (boxMin.x < boxMax.x) {
                        // Parameter 0 is the eye and 1 is this pixel on its near plane.
                        vec3 ray = rayCentre + screen.x * rayRight + screen.y * rayUp;
                        vec3 inv = mix(vec3(-1.0), vec3(1.0), greaterThanEqual(ray, vec3(0.0)))
                            / max(abs(ray), vec3(1e-12));
                        vec3 a = boxMin * inv, b = boxMax * inv;
                        vec3 lo = min(a, b), hi = max(a, b);
                        float enter = max(0.0, max(lo.x, max(lo.y, lo.z)));
                        float leave = min(1.0, min(hi.x, min(hi.y, hi.z)));
                        if (enter <= leave) alpha = 1.0;
                    }
                    shade = vec4(0.0, 0.0, 0.0, alpha);
                }
                """ };
            if (!CompileShader(vertex) || !CompileShader(fragment))
                throw new XrCompositionException("Eye border shader staging failed");
            eyeBorderProgram = LinkProgram(new ShaderProgramDefinition("xr-eye-border", vertex, fragment, null, null));
            if (eyeBorderProgram == 0) throw new XrCompositionException("Eye border shader link failed: " + GetError());
        }
    }

    internal void ShadeWorldEye(int eye, float opacity, float border, EyeOcclusion? mask)
    {
        if (opacity <= 0 && border <= 0 && mask?.Active != true) return;
        int target = PassDeclaration.DefaultFramebuffer;
        if (opacity >= 1 || mask?.Blocked == true)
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
        void Set(string name, Vector3 v) => WriteNative(pipeline, pipeline.Uniform(name), v.X, v.Y, v.Z);
        Set("rayCentre", mask?.Centre ?? default);
        Set("rayRight", mask?.Right ?? default);
        Set("rayUp", mask?.Up ?? default);
        try
        {
            if (!BeginNativePass(new NativePassDescription
                {
                    Name = "XR/EyeBorder", FramebufferId = target, ColorSlots = 1,
                    ViewportWidth = width, ViewportHeight = height
                }))
                throw new XrCompositionException("Eye border: " + NativeDrawRefusal);
            int count = mask?.Boxes.Count ?? 0;
            for (int i = 0; i < Math.Max(1, count); i++)
            {
                var box = count == 0 ? default : mask!.Boxes[i];
                Set("boxMin", box.Min);
                Set("boxMax", box.Max);
                // Additional boxes contribute only opaque intersections, not another border.
                WriteNative(pipeline, pipeline.Uniform("shadeStrength"), i == 0 ? opacity : 0,
                    i == 0 ? border * BorderOpacity : 0, BorderStart, BorderEnd);
                if (!DrawNativeFullscreen(pipeline, [], requirePipeline: true))
                    throw new XrCompositionException("Eye obstruction: " + NativeDrawRefusal);
            }
        }
        finally { EndNativePass(); }
    }
}
