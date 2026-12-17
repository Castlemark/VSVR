using System.Numerics;
using System.Runtime.InteropServices;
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
    private const int BoxesPerDraw = 16;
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
            var fragment = new ShaderStageDefinition { Type = ShaderStageType.FragmentShader, Code = $$"""
                #version 330 core
                in vec2 screen;
                uniform vec4 shadeStrength;
                uniform vec3 rayCentre;
                uniform vec3 rayRight;
                uniform vec3 rayUp;
                uniform vec2 opticalCentre;
                uniform int boxCount;
                uniform vec4 bounds[{{BoxesPerDraw * 2}}];
                layout(location=0) out vec4 shade;
                void main() {
                    float alpha = shadeStrength.x;
                    if (shadeStrength.y > 0.0) {
                        vec2 delta = screen - opticalCentre;
                        vec2 radius = 1.0 - sign(delta) * opticalCentre;
                        float edge = smoothstep(shadeStrength.z, shadeStrength.w, length(delta / radius));
                        alpha = mix(shadeStrength.y * edge, 1.0, alpha);
                    }
                    if (boxCount > 0) {
                        // Parameter 0 is the eye and 1 is this pixel on its near plane.
                        vec3 ray = rayCentre + screen.x * rayRight + screen.y * rayUp;
                        bvec3 parallel = equal(ray, vec3(0.0));
                        vec3 inv = 1.0 / mix(ray, vec3(1.0), parallel);
                        for (int i = 0; i < boxCount; ++i) {
                            vec3 low = bounds[2*i].xyz, high = bounds[2*i+1].xyz;
                            vec3 a = low * inv, b = high * inv;
                            // Parallel axes constrain the whole segment or exclude it.
                            vec3 lo = mix(min(a, b), step(vec3(0.0), low), parallel);
                            vec3 hi = mix(max(a, b), 1.0 - step(high, vec3(0.0)), parallel);
                            float enter = max(0.0, max(lo.x, max(lo.y, lo.z)));
                            float leave = min(1.0, min(hi.x, min(hi.y, hi.z)));
                            if (enter < leave) {
                                alpha = 1.0;
                                break;
                            }
                        }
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

    internal void ShadeWorldEye(int eye, float opacity, float border, EyeOcclusion? mask, Vector2 opticalCentre = default)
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
        int count = mask?.Boxes.Count ?? 0;
        if (count > 0)
        {
            Set("rayCentre", mask!.Centre);
            Set("rayRight", mask.Right);
            Set("rayUp", mask.Up);
        }
        if (border > 0) WriteNative(pipeline, pipeline.Uniform("opticalCentre"), opticalCentre.X, opticalCentre.Y);
        try
        {
            if (!BeginNativePass(new NativePassDescription
                {
                    Name = "XR/EyeBorder", FramebufferId = target, ColorSlots = 1,
                    ViewportWidth = width, ViewportHeight = height
                }))
                throw new XrCompositionException("Eye border: " + NativeDrawRefusal);
            Span<Vector4> bounds = stackalloc Vector4[BoxesPerDraw * 2];
            for (int i = 0; i < Math.Max(1, count); i += BoxesPerDraw)
            {
                int batch = Math.Min(BoxesPerDraw, count - i);
                for (int j = 0; j < batch; j++)
                {
                    var box = mask!.Boxes[i + j];
                    bounds[j * 2] = new(box.Min, 0);
                    bounds[j * 2 + 1] = new(box.Max, 0);
                }
                WriteNative(pipeline, pipeline.Uniform("boxCount"), batch);
                if (batch > 0)
                    WriteNative(pipeline, pipeline.Uniform("bounds"), MemoryMarshal.AsBytes(bounds[..(2 * batch)]));
                // Additional batches contribute only opaque intersections, not another border.
                WriteNative(pipeline, pipeline.Uniform("shadeStrength"), i == 0 ? opacity : 0,
                    i == 0 ? border * BorderOpacity : 0, BorderStart, BorderEnd);
                if (!DrawNativeFullscreen(pipeline, [], requirePipeline: true))
                    throw new XrCompositionException("Eye obstruction: " + NativeDrawRefusal);
            }
        }
        finally { EndNativePass(); }
    }
}
