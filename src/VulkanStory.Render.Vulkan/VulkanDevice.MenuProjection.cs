using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    internal readonly record struct MenuSurface(int Mesh, int Texture, Matrix4x4? Model = null, bool Opaque = false,
        bool BlendVertexAlpha = false, bool Premultiplied = false, bool PanelDepth = false);
    private int menuProjectionProgram;

    internal static Matrix4x4 MenuViewProjection(OpenXrEyeView view, (Vector3 Position, Quaternion Heading) anchor)
    {
        var (origin, heading) = anchor;
        var inverseHeading = Quaternion.Inverse(heading);
        var position = Vector3.Transform(view.Position - origin, inverseHeading);
        var rotation = Quaternion.Concatenate(view.Orientation, inverseHeading);
        var camera = Matrix4x4.CreateTranslation(-position) *
            Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(rotation));
        const float near = .05f, far = 160f;
        // The GL shader translator performs the [-1,1] to [0,1] depth conversion.
        float l = MathF.Tan(view.AngleLeft), r = MathF.Tan(view.AngleRight);
        float b = MathF.Tan(view.AngleDown), t = MathF.Tan(view.AngleUp);
        return camera * new Matrix4x4(
            2 / (r - l), 0, 0, 0, 0, 2 / (t - b), 0, 0,
            (r + l) / (r - l), (t + b) / (t - b), -(far + near) / (far - near), -1,
            0, 0, -2 * near * far / (far - near), 0);
    }

    internal void DrawMenuProjection(int eye, ReadOnlySpan<MenuSurface> surfaces, Vector4? clear,
        (Vector3 Position, Quaternion Heading)? anchor = null)
    {
        var (width, height) = OpenXr!.EyeExtent(eye);
        const int target = PassDeclaration.DefaultFramebuffer;
        if (clear is { } color)
        {
            ClearNativeColor(target, 0, color.X, color.Y, color.Z, color.W);
            ClearNativeDepth(target, 1);
        }
        if (surfaces.IsEmpty) return;
        var xr = OpenXr!;
        Matrix4x4 matrix = MenuViewProjection(xr.MenuEye(eye), anchor ?? xr.MenuAnchor);
        if (menuProjectionProgram == 0) menuProjectionProgram = LinkMenuProjection();
        int program = menuProjectionProgram;
        var formats = NativeTargetFormats(target, 1) ?? throw new XrCompositionException("Menu targets unavailable");
        int[] reads = new int[surfaces.Length];
        for (int i = 0; i < surfaces.Length; i++) reads[i] = surfaces[i].Texture;
        int opaqueLocation = GetUniformLocation(program, "opaqueTexture");
        int vertexAlphaLocation = GetUniformLocation(program, "blendVertexAlpha");
        int premultipliedLocation = GetUniformLocation(program, "premultiplied");
        int projectionLocation = GetUniformLocation(program, "viewProjection");
        try
        {
            if (!BeginNativePass(new NativePassDescription
                {
                    Name = "XR/MenuProjection", FramebufferId = target, ColorSlots = 1,
                    Reads = reads, ViewportWidth = width, ViewportHeight = height,
                }))
                throw new XrCompositionException("Menu pass: " + NativeDrawRefusal);
            Span<NativeTexture> texture = stackalloc NativeTexture[1];
            foreach (var surface in surfaces)
            {
                SetUniform(program, opaqueLocation, surface.Opaque ? 1f : 0f);
                SetUniform(program, vertexAlphaLocation, surface.BlendVertexAlpha ? 1f : 0f);
                SetUniform(program, premultipliedLocation, surface.Premultiplied ? 1f : 0f);
                Matrix4x4 transform = surface.Model is { } model ? model * matrix : matrix;
                SetUniformMatrix(program, projectionLocation,
                    MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref transform, 1)).ToArray());
                var blend = AttachmentBlend.Default;
                if (surface.Premultiplied)
                    blend = AttachmentBlend.For(true, RenderBlendMode.PremultipliedAlpha);
                else if (surface.BlendVertexAlpha)
                {
                    blend.Enabled = true;
                    blend.WriteMask &= ~ColorComponentFlags.ABit;
                }
                var pipeline = RequestNativePipeline(new NativePipelineDescription
                {
                    ProgramId = program, Targets = formats, VertexLayoutId = NativeMeshLayoutId(surface.Mesh),
                    Blend = [blend], DepthTest = surface.PanelDepth || !surface.Premultiplied,
                    DepthWrite = surface.PanelDepth || (!surface.BlendVertexAlpha && !surface.Premultiplied),
                    Cull = surface.BlendVertexAlpha ? CullModeFlags.BackBit : CullModeFlags.None,
                }, out string reason) ?? throw new XrCompositionException($"Menu pipeline ({formats}): {reason}");
                texture[0] = new(pipeline.Sampler("albedo"), surface.Texture);
                if (!DrawNativeMesh(pipeline, surface.Mesh, texture, requirePipeline: true))
                    throw new XrCompositionException("Menu draw: " + NativeDrawRefusal);
            }
        }
        finally { EndNativePass(); }
    }

    private int LinkMenuProjection()
    {
        ShaderStageDefinition vertex = new() { Type = ShaderStageType.VertexShader, Code = """
            #version 330
            layout(location=0) in vec3 position;
            layout(location=1) in vec2 uv;
            layout(location=2) in vec4 tint;
            uniform mat4 viewProjection;
            out vec2 texCoord;
            out vec4 lightColor;
            void main() {
                texCoord = uv;
                lightColor = tint;
                gl_Position = viewProjection * vec4(position, 1.0);
            }
            """ };
        ShaderStageDefinition fragment = new() { Type = ShaderStageType.FragmentShader, Code = """
            #version 330
            in vec2 texCoord;
            in vec4 lightColor;
            uniform sampler2D albedo;
            uniform float opaqueTexture;
            uniform float blendVertexAlpha;
            uniform float premultiplied;
            layout(location=0) out vec4 outColor;
            void main() {
                vec4 texel = texture(albedo, texCoord);
                if (premultiplied > 0.5) {
                    if (texel.a == 0.0) discard;
                    outColor = texel;
                    return;
                }
                if (opaqueTexture < 0.5 && texel.a < 0.5) discard;
                outColor = vec4(texel.rgb * lightColor.rgb, blendVertexAlpha > 0.5 ? lightColor.a : 1.0);
            }
            """ };
        if (CompileShader(vertex) && CompileShader(fragment))
        {
            int id = LinkProgram(new ShaderProgramDefinition("xr-menu-projection", vertex, fragment, null, null));
            if (id != 0) return id;
        }
        throw new XrCompositionException($"Menu projection shader link failed: {GetError()}");
    }
}
