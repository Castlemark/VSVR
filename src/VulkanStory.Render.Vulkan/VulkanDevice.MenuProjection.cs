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
    internal readonly record struct MenuSurface(int Mesh, int Texture, Matrix4x4? Model = null, bool Opaque = false);
    internal readonly record struct MenuDisplayAdjustment(float ExtraGamma, float Brightness, float Contrast, float Sepia)
    {
        internal Vector4 Parameters => new(1f / Math.Max(ExtraGamma, .01f), Brightness, Contrast, Sepia);

        // The independent sky clear follows the same stock display adjustment
        // as the geometry; neither depends on a world color-grading volume.
        internal Vector4 Apply(Vector4 color)
        {
            var rgb = new Vector3(MathF.Pow(color.X, Parameters.X),
                MathF.Pow(color.Y, Parameters.X), MathF.Pow(color.Z, Parameters.X)) * Brightness;
            var sepia = new Vector3(Vector3.Dot(rgb, new(.393f, .769f, .189f)),
                Vector3.Dot(rgb, new(.349f, .686f, .168f)), Vector3.Dot(rgb, new(.272f, .534f, .131f))) * .85f;
            rgb = Vector3.Lerp(rgb, sepia, Sepia) * (Contrast + 1f) - new Vector3(Contrast);
            return new Vector4(Vector3.Clamp(rgb, Vector3.Zero, Vector3.One), color.W);
        }
    }
    internal readonly record struct MenuShadowMap(int Depth, Matrix4x4 ViewProjection);
    private int menuSceneProgram, menuShadowedSceneProgram, menuShadowCasterProgram;

    internal MenuShadowMap CreateMenuShadowMap(MenuSurface caster, int size, Matrix4x4 lightMatrix)
    {
        const string pass = "XR/MenuSunDepth";
        if (menuShadowCasterProgram == 0) menuShadowCasterProgram = LinkMenuShadowCaster();
        int program = menuShadowCasterProgram;
        int framebuffer = CreateFramebuffer(size, size);
        int depth = 0;
        bool complete = false;
        try
        {
            depth = CreateTexture2D(size, size, TextureInternalFormat.DepthComponent32,
                TexturePixelFormat.DepthComponent, IntPtr.Zero, generateMipmaps: false);
            SetTextureParameter(depth, 0x2800, 0x2600); // Nearest; receiver filters comparison results.
            SetTextureParameter(depth, 0x2801, 0x2600);
            AttachTexture(framebuffer, FramebufferAttachment.DepthAttachment, depth, 0);
            SetMenuMatrix(program, "lightMatrix", caster.Model is { } model ? model * lightMatrix : lightMatrix);
            var targets = NativeTargetFormats(framebuffer, 0)
                ?? throw new InvalidOperationException("Menu sun depth target unavailable.");
            var pipeline = RequestNativePipeline(new NativePipelineDescription
            {
                ProgramId = program, Targets = targets, VertexLayoutId = NativeMeshLayoutId(caster.Mesh),
                Cull = CullModeFlags.None, DepthTest = true, DepthWrite = true,
                DepthBiasConstant = 2, DepthBiasSlope = 1.25f,
            }, out string reason) ?? throw new InvalidOperationException("Menu sun depth pipeline: " + reason);
            ClearNativeDepth(framebuffer, 1);
            if (!BeginNativePass(new NativePassDescription
                {
                    Name = pass, FramebufferId = framebuffer, ColorSlots = 0, Reads = [caster.Texture],
                    ViewportWidth = size, ViewportHeight = size,
                }) || !DrawNativeMesh(pipeline, caster.Mesh,
                    [new(pipeline.Sampler("albedo"), caster.Texture)], requirePipeline: true))
                throw new InvalidOperationException("Menu sun depth draw: " + NativeDrawRefusal);
            complete = true;
            return new(depth, lightMatrix);
        }
        finally
        {
            EndNativePass();
            DeleteFramebuffer(framebuffer);
            if (!complete && depth != 0) DeleteTexture(depth);
        }
    }

    private void SetMenuMatrix(int program, string name, Matrix4x4 matrix) =>
        SetUniformMatrix(program, GetUniformLocation(program, name),
            MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref matrix, 1)).ToArray());

    internal Matrix4x4 MenuViewProjection(int eye, float far)
    {
        var xr = OpenXr!;
        var (origin, heading) = xr.MenuAnchor;
        var view = xr.MenuEye(eye);
        var inverseHeading = Quaternion.Inverse(heading);
        var position = Vector3.Transform(view.Position - origin, inverseHeading);
        var rotation = Quaternion.Concatenate(view.Orientation, inverseHeading);
        var camera = Matrix4x4.CreateTranslation(-position) *
            Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(rotation));
        const float near = .05f;
        // The GL shader translator performs the [-1,1] to [0,1] depth conversion.
        float l = MathF.Tan(view.AngleLeft), r = MathF.Tan(view.AngleRight);
        float b = MathF.Tan(view.AngleDown), t = MathF.Tan(view.AngleUp);
        return camera * new Matrix4x4(
            2 / (r - l), 0, 0, 0, 0, 2 / (t - b), 0, 0,
            (r + l) / (r - l), (t + b) / (t - b), -(far + near) / (far - near), -1,
            0, 0, -2 * near * far / (far - near), 0);
    }

    // Room-space projection, independent of the cylinder and of which scene
    // surfaces are available. No game camera, world attachments or UI state.
    internal void DrawMenuProjection(int eye, ReadOnlySpan<MenuSurface> surfaces, Vector4? clear,
        MenuDisplayAdjustment? display = null, MenuShadowMap? shadow = null, int sceneProgram = 0)
    {
        var (width, height) = OpenXr!.EyeExtent(eye);
        const int target = PassDeclaration.DefaultFramebuffer;
        if (clear is { } color)
        {
            if (display is { } adjustment) color = adjustment.Apply(color);
            ClearNativeColor(target, 0, color.X, color.Y, color.Z, color.W);
            ClearNativeDepth(target, 1);
        }
        if (surfaces.IsEmpty) return;
        Matrix4x4 matrix = MenuViewProjection(eye, 160f);
        int program;
        if (sceneProgram != 0) program = sceneProgram;
        else if (shadow.HasValue)
        {
            if (menuShadowedSceneProgram == 0) menuShadowedSceneProgram = LinkMenuScene(shadows: true);
            program = menuShadowedSceneProgram;
        }
        else
        {
            if (menuSceneProgram == 0) menuSceneProgram = LinkMenuScene(shadows: false);
            program = menuSceneProgram;
        }
        var grade = display?.Parameters ?? new Vector4(1, 1, 0, 0);
        SetUniform(program, GetUniformLocation(program, "displayAdjustment"),
            grade.X, grade.Y, grade.Z, grade.W);
        var formats = NativeTargetFormats(target, 1) ?? throw new InvalidOperationException("Menu targets unavailable.");
        int[] reads = new int[surfaces.Length + (shadow.HasValue ? 1 : 0)];
        for (int i = 0; i < surfaces.Length; i++) reads[i] = surfaces[i].Texture;
        if (shadow is { } depthSource) reads[^1] = depthSource.Depth;
        int opaqueLocation = GetUniformLocation(program, "opaqueTexture");
        try
        {
            if (!BeginNativePass(new NativePassDescription
                {
                    Name = "XR/MenuProjection", FramebufferId = target, ColorSlots = 1,
                    Reads = reads, ViewportWidth = width, ViewportHeight = height,
                }))
                throw new InvalidOperationException("Menu pass: " + NativeDrawRefusal);
            Span<NativeTexture> texture = stackalloc NativeTexture[shadow.HasValue ? 2 : 1];
            foreach (var surface in surfaces)
            {
                SetUniform(program, opaqueLocation, surface.Opaque ? 1f : 0f);
                Matrix4x4 transform = surface.Model is { } model ? model * matrix : matrix;
                SetMenuMatrix(program, "viewProjection", transform);
                if (shadow is { } map)
                    SetMenuMatrix(program, "lightMatrix",
                        surface.Model is { } world ? world * map.ViewProjection : map.ViewProjection);
                var pipeline = RequestNativePipeline(new NativePipelineDescription
                {
                    ProgramId = program, Targets = formats, VertexLayoutId = NativeMeshLayoutId(surface.Mesh),
                    Blend = [AttachmentBlend.Default], DepthTest = true, DepthWrite = true,
                }, out string reason) ?? throw new InvalidOperationException("Menu pipeline: " + reason);
                texture[0] = new(pipeline.Sampler("albedo"), surface.Texture);
                if (shadow is { } mapTexture) texture[1] = new(pipeline.Sampler("sunDepth"), mapTexture.Depth);
                if (!DrawNativeMesh(pipeline, surface.Mesh, texture, requirePipeline: true))
                    throw new InvalidOperationException("Menu draw: " + NativeDrawRefusal);
            }
        }
        finally { EndNativePass(); }
    }

    // A vertex override supplies the same projection uniforms and fragment varyings as the default stage.
    internal int LinkMenuScene(bool shadows, string? vertexStage = null)
    {
        string feature = shadows ? "#define MENU_SUN_SHADOWS 1" : "";
        string vertex = vertexStage ?? $$"""
            #version 330
            {{feature}}
            layout(location=0) in vec3 position;
            layout(location=1) in vec2 uv;
            layout(location=2) in vec4 tint;
            uniform mat4 viewProjection;
            out vec2 texCoord;
            out vec4 lightColor;
            #ifdef MENU_SUN_SHADOWS
            uniform mat4 lightMatrix;
            out vec3 lightClip;
            #endif
            void main() {
                texCoord = uv;
                lightColor = tint;
                #ifdef MENU_SUN_SHADOWS
                lightClip = (lightMatrix * vec4(position, 1.0)).xyz;
                #endif
                gl_Position = viewProjection * vec4(position, 1.0);
            }
            """;
        string fragment = $$"""
            #version 330
            {{feature}}
            in vec2 texCoord;
            in vec4 lightColor;
            uniform sampler2D albedo;
            uniform vec4 displayAdjustment;
            uniform float opaqueTexture;
            #ifdef MENU_SUN_SHADOWS
            uniform sampler2D sunDepth;
            in vec3 lightClip;
            float sunlight() {
                vec3 p = lightClip * 0.5 + 0.5;
                if (any(lessThanEqual(p, vec3(0.0))) || any(greaterThanEqual(p, vec3(1.0)))) return 1.0;
                ivec2 size = textureSize(sunDepth, 0);
                ivec2 center = ivec2(p.xy * vec2(size));
                float occlusion = 0.0;
                for (int y = -1; y <= 1; ++y)
                for (int x = -1; x <= 1; ++x) {
                    ivec2 tap = clamp(center + ivec2(x, y), ivec2(0), size - 1);
                    occlusion += p.z - 0.0007 > texelFetch(sunDepth, tap, 0).r ? 1.0 : 0.0;
                }
                return 1.0 - 0.40 * occlusion / 9.0;
            }
            #endif
            layout(location=0) out vec4 outColor;
            void main() {
                vec4 texel = texture(albedo, texCoord);
                if (opaqueTexture < 0.5 && texel.a < 0.5) discard;
                vec3 color = texel.rgb * lightColor.rgb;
                #ifdef MENU_SUN_SHADOWS
                color *= sunlight();
                #endif
                vec3 rgb = pow(color, vec3(displayAdjustment.x)) * displayAdjustment.y;
                vec3 sepia = vec3(dot(rgb, vec3(.393, .769, .189)),
                    dot(rgb, vec3(.349, .686, .168)), dot(rgb, vec3(.272, .534, .131))) * .85;
                rgb = mix(rgb, sepia, displayAdjustment.w) * (displayAdjustment.z + 1.0) - displayAdjustment.z;
                outColor = vec4(rgb, 1.0);
            }
            """;
        string name = shadows ? "xr-menu-projection-sun" : "xr-menu-projection";
        return LinkMenuProgram(vertexStage is null ? name : name + "-custom-vertex", vertex, fragment);
    }

    private int LinkMenuShadowCaster() => LinkMenuProgram("xr-menu-sun-depth", """
        #version 330
        layout(location=0) in vec3 position;
        layout(location=1) in vec2 uv;
        uniform mat4 lightMatrix;
        out vec2 texCoord;
        void main() {
            texCoord = uv;
            gl_Position = lightMatrix * vec4(position, 1.0);
        }
        """, """
        #version 330
        in vec2 texCoord;
        uniform sampler2D albedo;
        void main() {
            if (textureLod(albedo, texCoord, 0.0).a < 0.5) discard;
        }
        """);

    private int LinkMenuProgram(string name, string vertexSource, string fragmentSource)
    {
        ShaderStageDefinition vertex = new() { Type = ShaderStageType.VertexShader, Code = vertexSource };
        ShaderStageDefinition fragment = new() { Type = ShaderStageType.FragmentShader, Code = fragmentSource };
        if (CompileShader(vertex) && CompileShader(fragment))
        {
            int id = LinkProgram(new ShaderProgramDefinition(name, vertex, fragment, null, null));
            if (id != 0) return id;
        }
        throw new InvalidOperationException($"{name} shader link failed: {GetError()}");
    }
}
