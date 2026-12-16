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
    internal const float MapEdgeFade = .005f;
    internal readonly record struct MenuShadow(int Mesh, Matrix4x4? Model, Vector4 Bounds, float Opacity, float Aspect,
        bool OutsideOnly = false, int ReceiverTexture = 0);
    internal readonly record struct MenuHeightField(Vector4 Bounds, float Height, bool Curved, int Texture,
        Vector4? ProbeTextureBounds = null, Vector4 ProbeGridShift = default, int ProbeGridSegments = 0,
        float MissingElevationBand = 0);
    internal enum MenuMapRegion { Whole, Frame, Relief }
    internal readonly record struct MenuMapSampling(Vector4 Bounds, Matrix3x2 DisplayToMap, Matrix3x2 MapToDisplay,
        float RasterYaw, MenuMapRegion Region = MenuMapRegion.Whole);
    // ArtworkOpacityCorrection is normalized, with vertex alpha as its mask on premultiplied surfaces.
    internal readonly record struct MenuSurface(int Mesh, int Texture, Matrix4x4? Model = null, bool Opaque = false,
        bool BlendVertexAlpha = false, bool Premultiplied = false, bool PanelDepth = false, MenuShadow? Shadow = null,
        MenuShadow[]? SurfaceShadows = null, MenuHeightField? HeightField = null, int RightEyeTexture = 0,
        float ArtworkOpacityCorrection = 0, bool WritePanelDepth = true, Matrix4x4? WallSupport = null,
        Vector4? StraightAlphaTint = null, float Opacity = 1f, MenuMapSampling? MapSampling = null)
    {
        internal int TextureForEye(int eye) => eye == 1 && RightEyeTexture != 0 ? RightEyeTexture : Texture;
    }
    private static readonly SamplerState mapHeightLinearSampling = SamplerState.Default with
    {
        AddressU = SamplerAddressMode.ClampToEdge, AddressV = SamplerAddressMode.ClampToEdge,
        MinFilter = Filter.Linear, MagFilter = Filter.Linear,
    };
    private int menuProjectionProgram, mapDepthProbeProgram;
    private const float MenuNear = .05f, MenuFar = 160f;

    internal static Matrix4x4 MenuViewProjection(OpenXrEyeView view, (Vector3 Position, Quaternion Heading) anchor,
        float near = MenuNear, float far = MenuFar)
    {
        var (origin, heading) = anchor;
        var inverseHeading = Quaternion.Inverse(heading);
        var position = Vector3.Transform(view.Position - origin, inverseHeading);
        var rotation = Quaternion.Concatenate(view.Orientation, inverseHeading);
        var camera = Matrix4x4.CreateTranslation(-position) *
            Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(rotation));
        // The GL shader translator performs the [-1,1] to [0,1] depth conversion.
        float l = MathF.Tan(view.AngleLeft), r = MathF.Tan(view.AngleRight);
        float b = MathF.Tan(view.AngleDown), t = MathF.Tan(view.AngleUp);
        return camera * new Matrix4x4(
            2 / (r - l), 0, 0, 0, 0, 2 / (t - b), 0, 0,
            (r + l) / (r - l), (t + b) / (t - b), -(far + near) / (far - near), -1,
            0, 0, -2 * near * far / (far - near), 0);
    }

    private int[] menuProjectionReadScratch = [];

    private Span<int> MenuProjectionReadScratch(int capacity)
    {
        if (menuProjectionReadScratch.Length < capacity)
            Array.Resize(ref menuProjectionReadScratch, Math.Max(capacity, menuProjectionReadScratch.Length * 2));
        return menuProjectionReadScratch.AsSpan(0, capacity);
    }

    internal void DrawMenuProjection(int eye, ReadOnlySpan<MenuSurface> surfaces, Vector4? clear,
        (Vector3 Position, Quaternion Heading)? anchor = null, bool drawShadows = false, bool mapDepthProbe = false,
        bool timeMapDraw = false, (float Near, float Far)? clip = null)
    {
        var xr = OpenXr!;
        bool direct = !mapDepthProbe && CanComposeProjection(eye);
        if (clear is { } color)
        {
            int target = PassDeclaration.DefaultFramebuffer;
            ClearNativeColor(target, 0, color.X, color.Y, color.Z, color.W);
            ClearNativeDepth(target, 1);
            if (direct && PrepareProjectionDepth(xr, eye, MenuNear, MenuFar))
            {
                ClearNativeDepth(panelDepth[eye].Output, 1);
                xr.Depth.Record(eye, xr.SessionGeneration, MenuNear, MenuFar);
            }
        }
        while (!surfaces.IsEmpty && surfaces[0].Opacity <= 0) surfaces = surfaces[1..];
        if (surfaces.IsEmpty) return;
        Matrix4x4 matrix = clip is { } planes
            ? MenuViewProjection(xr.Eye(eye), anchor ?? xr.MenuAnchor, planes.Near, planes.Far)
            : MenuViewProjection(xr.MenuEye(eye), anchor ?? xr.MenuAnchor);
        int paired = direct ? PanelTarget(xr, eye) : 0;
        if (paired != 0)
        {
            bool started = false;
            try
            {
                if (menuDepthProgram == 0) menuDepthProgram = LinkMenuProjection(false, true);
                DrawMenuPass(eye, surfaces, matrix, drawShadows, timeMapDraw, paired, menuDepthProgram, ref started);
                return;
            }
            catch (XrCompositionException error) when (!started)
            {
                xr.Depth.Invalidate(eye);
                ReportPanelFailure(error.Message);
            }
        }
        ref int cachedProgram = ref (mapDepthProbe ? ref mapDepthProbeProgram : ref menuProjectionProgram);
        if (cachedProgram == 0) cachedProgram = LinkMenuProjection(mapDepthProbe);
        bool drawn = false;
        DrawMenuPass(eye, surfaces, matrix, drawShadows, timeMapDraw, 0, cachedProgram, ref drawn);
    }

    private void DrawMenuPass(int eye, ReadOnlySpan<MenuSurface> surfaces, Matrix4x4 matrix, bool drawShadows,
        bool timeMapDraw, int paired, int program, ref bool drewColor)
    {
        var (width, height) = OpenXr!.EyeExtent(eye);
        int target = paired != 0 ? paired : PassDeclaration.DefaultFramebuffer;
        uint slots = paired != 0 ? 3u : 1u;
        var formats = NativeTargetFormats(target, slots) ?? throw new XrCompositionException("Menu targets unavailable");
        int capacity = surfaces.Length * (drawShadows ? 3 : 2);
        Span<int> reads = capacity <= 96 ? stackalloc int[capacity] : MenuProjectionReadScratch(capacity);
        int readCount = surfaces.Length;
        for (int i = 0; i < surfaces.Length; i++) reads[i] = surfaces[i].TextureForEye(eye);
        foreach (var surface in surfaces)
            if (surface.HeightField is { Texture: > 0 } field && !reads[..readCount].Contains(field.Texture))
                reads[readCount++] = field.Texture;
        if (drawShadows)
            foreach (var surface in surfaces)
                if (surface.Shadow is { ReceiverTexture: > 0 } shadow && !reads[..readCount].Contains(shadow.ReceiverTexture))
                    reads[readCount++] = shadow.ReceiverTexture;
        int opaqueLocation = GetUniformLocation(program, "opaqueTexture");
        int vertexAlphaLocation = GetUniformLocation(program, "blendVertexAlpha");
        int premultipliedLocation = GetUniformLocation(program, "premultiplied");
        int artworkOpacityLocation = GetUniformLocation(program, "artworkOpacityCorrection");
        int opacityLocation = GetUniformLocation(program, "surfaceOpacity");
        int iconTint = GetUniformLocation(program, "iconTint");
        int projectionLocation = GetUniformLocation(program, "viewProjection");
        int wallProjection = GetUniformLocation(program, "supportProjection");
        int wallEnabled = GetUniformLocation(program, "anchorWalls");
        int shadowBounds = GetUniformLocation(program, "shadowBounds");
        int shadowStyle = GetUniformLocation(program, "shadowStyle");
        int heightBounds = GetUniformLocation(program, "heightBounds");
        int heightStyle = GetUniformLocation(program, "heightStyle");
        int probeTextureBounds = GetUniformLocation(program, "probeTextureBounds");
        int probeGridShift = GetUniformLocation(program, "probeGridShift");
        int probeGridSegments = GetUniformLocation(program, "probeGridSegments");
        int mapSampleBounds = GetUniformLocation(program, "mapSampleBounds");
        int mapSampleX = GetUniformLocation(program, "mapSampleX");
        int mapSampleY = GetUniformLocation(program, "mapSampleY");
        int mapRegion = GetUniformLocation(program, "mapRegion");
        try
        {
            if (!BeginNativePass(new NativePassDescription
                {
                    Name = "XR/MenuProjection", FramebufferId = target, ColorSlots = slots,
                    ViewportWidth = width, ViewportHeight = height,
                }, reads[..readCount]))
                throw new XrCompositionException("Menu pass: " + NativeDrawRefusal);
            Span<NativeTexture> texture = stackalloc NativeTexture[2];
            foreach (var surface in surfaces)
            {
                if (surface.Opacity <= 0) continue;
                int image = surface.TextureForEye(eye);
                SetUniform(program, opaqueLocation, surface.Opaque ? 1f : 0f);
                SetUniform(program, vertexAlphaLocation, surface.BlendVertexAlpha ? 1f : 0f);
                SetUniform(program, premultipliedLocation, surface.Premultiplied ? 1f : 0f);
                SetUniform(program, artworkOpacityLocation, surface.ArtworkOpacityCorrection);
                SetUniform(program, opacityLocation, surface.Opacity);
                var tint = surface.StraightAlphaTint ?? new Vector4(0, 0, 0, -1);
                SetUniform(program, iconTint, tint.X, tint.Y, tint.Z, tint.W);
                SetUniform(program, shadowStyle, 0f, 0f, 0f);
                Matrix4x4 transform = surface.Model is { } model ? model * matrix : matrix;
                SetUniformMatrix(program, projectionLocation,
                    MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref transform, 1)));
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
                    Blend = paired != 0 ? [blend, AttachmentBlend.Default] : [blend],
                    DepthTest = surface.PanelDepth || !surface.Premultiplied,
                    DepthWrite = (surface.PanelDepth && surface.WritePanelDepth) ||
                        (!surface.BlendVertexAlpha && !surface.Premultiplied),
                    DepthCompare = surface.PanelDepth ? CompareOp.LessOrEqual : CompareOp.Less,
                    Cull = !surface.BlendVertexAlpha ? CullModeFlags.None :
                        CullModeFlags.BackBit,
                }, out string reason) ?? throw new XrCompositionException($"Menu pipeline ({formats}): {reason}");
                texture[0] = new(pipeline.Sampler("albedo"), image);
                if (drawShadows && surface.Shadow is { } shadow)
                {
                    DrawShadow(shadow, surface.PanelDepth, image);
                    drewColor = true;
                    SetUniform(program, shadowStyle, 0f, 0f, 0f);
                    SetUniformMatrix(program, projectionLocation,
                        MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref transform, 1)));
                }
                if (surface.HeightField is { } field)
                {
                    var b = field.Bounds;
                    SetUniform(program, heightBounds, b.X, b.Y, b.Z, b.W);
                    SetUniform(program, heightStyle, field.Height, field.Curved ? 1f : 0f, field.MissingElevationBand);
                    var t = field.ProbeTextureBounds ?? new Vector4(0, 0, 1, 1);
                    SetUniform(program, probeTextureBounds, t.X, t.Y, t.Z, t.W);
                    var shift = field.ProbeGridShift;
                    SetUniform(program, probeGridShift, shift.X, shift.Y, shift.Z, shift.W);
                    SetUniform(program, probeGridSegments, (float)field.ProbeGridSegments);
                }
                else SetUniform(program, heightStyle, 0f, 0f, 0f);
                if (surface.MapSampling is { } sampling)
                {
                    var b = sampling.Bounds;
                    var t = sampling.Region == MenuMapRegion.Relief ? sampling.MapToDisplay : sampling.DisplayToMap;
                    SetUniform(program, mapSampleBounds, b.X, b.Y, b.Z, b.W);
                    SetUniform(program, mapSampleX, t.M11, t.M21, t.M31);
                    SetUniform(program, mapSampleY, t.M12, t.M22, t.M32);
                }
                else SetUniform(program, mapSampleBounds, 0f, 0f, 0f, 0f);
                SetUniform(program, mapRegion, (float)(surface.MapSampling?.Region ?? MenuMapRegion.Whole));
                SetUniform(program, wallEnabled, surface.WallSupport.HasValue ? 1f : 0f);
                if (surface.WallSupport is { } support)
                {
                    Matrix4x4 anchorProjection = support * matrix;
                    SetUniformMatrix(program, wallProjection,
                        MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref anchorProjection, 1)));
                }
                texture[1] = new(pipeline.Sampler("elevation"), surface.HeightField?.Texture ?? image,
                    surface.HeightField.HasValue ? mapHeightLinearSampling : null);
                using (timeMapDraw && surface.HeightField.HasValue ? BeginGpuSection("XR/MapWorldGrid") : default)
                {
                    if (!DrawNativeMesh(pipeline, surface.Mesh, texture, requirePipeline: true))
                        throw new XrCompositionException("Menu draw: " + NativeDrawRefusal);
                    drewColor = true;
                }
                if (drawShadows && surface.SurfaceShadows is { } shadows)
                    foreach (var restingShadow in shadows)
                        DrawShadow(restingShadow, surface.PanelDepth, image);
            }
        }
        finally { EndNativePass(); }

        void DrawShadow(MenuShadow shadow, bool depthTest, int source)
        {
            SetUniform(program, heightStyle, 0f, 0f, 0f);
            SetUniform(program, mapSampleBounds, 0f, 0f, 0f, 0f);
            SetUniform(program, wallEnabled, 0f);
            var pipeline = RequestNativePipeline(new NativePipelineDescription
            {
                ProgramId = program, Targets = formats, VertexLayoutId = NativeMeshLayoutId(shadow.Mesh),
                // Decorative shadows tint the receiver; never replace its distance or motion mask.
                Blend = [AttachmentBlend.For(true, RenderBlendMode.PremultipliedAlpha), default],
                DepthTest = depthTest, DepthWrite = false, DepthCompare = CompareOp.LessOrEqual, Cull = CullModeFlags.None,
            }, out string reason) ?? throw new XrCompositionException($"Menu shadow pipeline ({formats}): {reason}");
            var shadowTransform = shadow.Model is { } model ? model * matrix : matrix;
            SetUniformMatrix(program, projectionLocation,
                MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref shadowTransform, 1)));
            var bounds = shadow.Bounds;
            SetUniform(program, shadowBounds, bounds.X, bounds.Y, bounds.Z, bounds.W);
            SetUniform(program, shadowStyle, shadow.Opacity, shadow.OutsideOnly ? -shadow.Aspect : shadow.Aspect,
                shadow.ReceiverTexture != 0 ? 1f : 0f);
            Span<NativeTexture> shadowTexture = stackalloc NativeTexture[2];
            shadowTexture[0] = new(pipeline.Sampler("albedo"), shadow.ReceiverTexture != 0 ? shadow.ReceiverTexture : source);
            shadowTexture[1] = new(pipeline.Sampler("elevation"), source);
            if (!DrawNativeMesh(pipeline, shadow.Mesh, shadowTexture, requirePipeline: true))
                throw new XrCompositionException($"Menu shadow draw: {NativeDrawRefusal}");
        }
    }

    // Rasterize signed displacement along the panel normal in UV space, independent of eye angle.
    internal float[] ReadMapDepthProbe(int eye, MenuSurface surface, (Vector3 Position, Quaternion Heading) anchor,
        ReadOnlySpan<float> probeU, float probeV)
    {
        var (width, height) = OpenXr!.EyeExtent(eye);
        int left = width, right = 0;
        foreach (float u in probeU)
        {
            int x = (int)MathF.Floor(u * width - .5f);
            left = Math.Min(x, left);
            right = Math.Max(x + 1, right);
        }
        float y = probeV * height - .5f;
        int top = (int)MathF.Floor(y);
        int length = right - left + 1;
        SelectOpenXrCompositionScratch(eye);
        try
        {
            var probe = surface with
            {
                Opaque = true, Premultiplied = false, BlendVertexAlpha = false,
                PanelDepth = true, WritePanelDepth = true, WallSupport = null
            };
            DrawMenuProjection(eye, [probe], Vector4.Zero, anchor, mapDepthProbe: true);
            var depth = ReadTextureForParity(_defaultDepth, left, top, length, 2)?.Floats
                ?? throw new XrCompositionException("Could not read the map diagnostic depth.");
            var result = new float[probeU.Length];
            for (int i = 0; i < result.Length; i++)
            {
                float x = probeU[i] * width - .5f - left;
                int j = (int)MathF.Floor(x);
                if (!Valid(depth[j]) || !Valid(depth[j + 1]) ||
                    !Valid(depth[j + length]) || !Valid(depth[j + length + 1]))
                    throw new XrCompositionException("The map diagnostic probe missed the displaced mesh.");
                result[i] = float.Lerp(float.Lerp(depth[j], depth[j + 1], x - j),
                    float.Lerp(depth[j + length], depth[j + length + 1], x - j), y - top) - .5f;
            }
            return result;
        }
        finally { SelectOpenXrCompositionScratch(null); }

        static bool Valid(float z) => z is > 0 and < 1;
    }

    private int LinkMenuProjection(bool mapDepthProbe, bool paired = false)
    {
        const string mapSampling = """
            uniform vec4 mapSampleBounds;
            uniform vec3 mapSampleX;
            uniform vec3 mapSampleY;
            uniform float mapRegion;
            bool insideMap(vec2 uv) {
                return all(greaterThanEqual(uv, mapSampleBounds.xy)) && all(lessThan(uv, mapSampleBounds.zw));
            }
            vec2 sampleMap(vec2 uv) {
                // The map transform is authored in top-left raster coordinates.
                vec3 point = vec3(uv.x, 1.0 - uv.y, 1.0);
                return vec2(dot(mapSampleX, point), 1.0 - dot(mapSampleY, point));
            }
            """;
        ShaderStageDefinition vertex = new() { Type = ShaderStageType.VertexShader, Code = FormattableString.Invariant($$"""
            #version 330
            layout(location=0) in vec3 position;
            layout(location=1) in vec2 uv;
            layout(location=2) in vec4 tint;
            uniform mat4 viewProjection;
            uniform mat4 supportProjection;
            uniform float anchorWalls;
            uniform sampler2D albedo;
            uniform sampler2D elevation;
            uniform vec4 heightBounds;
            uniform vec3 heightStyle;
            uniform vec4 probeTextureBounds;
            uniform vec4 probeGridShift;
            uniform float probeGridSegments;
            {{mapSampling}}
            out vec2 texCoord;
            out vec2 displayCoord;
            out vec4 lightColor;
            flat out float controlWall;
            const float edgeFade = {{MapEdgeFade}};
            void main() {
                vec2 mappedUv = uv;
                bool anchored = anchorWalls > 0.5 && tint.a == 0.0;
                lightColor = anchorWalls > 0.5 ? vec4(tint.rgb, 1.0) : tint;
                controlWall = anchorWalls > 0.5 && tint.r < 1.0 ? 1.0 : 0.0;
                vec3 rest = position;
                if (heightStyle.x > 0.0 && probeGridSegments > 0.0 && tint.r == 1.0 &&
                    all(greaterThanEqual(uv, heightBounds.xy)) && all(lessThanEqual(uv, heightBounds.zw))) {
                    vec2 size = heightBounds.zw - heightBounds.xy;
                    vec2 cell = (uv - heightBounds.xy) / size * probeGridSegments;
                    // Only the half-cell reference cuts move; viewport edges and UI cuts stay fixed.
                    vec2 offset = vec2(0.0);
                    if (abs(fract(cell.x) - 0.5) < 0.001 && cell.x > 0.0 && cell.x < probeGridSegments)
                        offset.x = probeGridShift.x * size.x;
                    if (abs(fract(cell.y) - 0.5) < 0.001 && cell.y > 0.0 && cell.y < probeGridSegments)
                        offset.y = probeGridShift.y * size.y;
                    mappedUv += offset;
                    float dx = offset.x * probeGridShift.z;
                    if (heightStyle.y > 0.5 && dx != 0.0) {
                        float s = sin(dx), c = cos(dx);
                        rest.xz = vec2(c * position.x - s * position.z, s * position.x + c * position.z);
                    } else if (heightStyle.y <= 0.5) {
                        rest.x += dx;
                    }
                    rest.y += offset.y * probeGridShift.w;
                }
                texCoord = mappedUv;
                displayCoord = mappedUv;
                if (mapRegion == 2.0) {
                    // Move the already world-aligned geometry, not its height samples.
                    vec2 extent = heightBounds.zw - heightBounds.xy;
                    displayCoord = heightBounds.xy + sampleMap((mappedUv - heightBounds.xy) / extent) * extent;
                    rest.xy += (displayCoord - mappedUv) * probeGridShift.zw;
                }
                vec3 p = rest;
                float meters = 0.0;
                if (heightStyle.x > 0.0 && tint.r == 1.0 &&
                    all(greaterThan(mappedUv, heightBounds.xy)) && all(lessThan(mappedUv, heightBounds.zw))) {
                    vec2 size = heightBounds.zw - heightBounds.xy;
                    vec2 mapUv = (mappedUv - heightBounds.xy) / size;
                    vec2 sampleUv = mix(probeTextureBounds.xy, probeTextureBounds.zw, mapUv);
                    vec3 elevationOffsets = textureLod(elevation, sampleUv, 0.0).rgb;
                    vec2 edgeUv = (displayCoord - heightBounds.xy) / size;
                    vec2 edge = min(edgeUv, 1.0 - edgeUv);
                    float taper = smoothstep(0.0, edgeFade, min(edge.x, edge.y));
                    if (heightStyle.z > 0.0)
                        taper *= smoothstep(heightStyle.z, heightStyle.z + 1.0, elevationOffsets.b * 255.0);
                    meters = (elevationOffsets.r - elevationOffsets.g) * taper * heightStyle.x;
                    vec3 normal = heightStyle.y > 0.5 ? normalize(vec3(-p.x, 0, -p.z)) : vec3(0, 0, 1);
                    p += normal * meters;
                }
                #ifdef MAP_DEPTH_PROBE
                gl_Position = tint.r == 1.0 ? vec4(mappedUv * 2.0 - 1.0, meters * 2.0, 1.0) : vec4(0.0, 0.0, 0.0, 1.0);
                #else
                gl_Position = anchored ? supportProjection * vec4(p, 1.0) : viewProjection * vec4(p, 1.0);
                #endif
            }
            """) };
        const string captureDistance = """
            // Reciprocal eye-space distance, independent of this layer's clip planes.
            visibleDistance = gl_FragCoord.w;
            """;
        ShaderStageDefinition fragment = new() { Type = ShaderStageType.FragmentShader, Code = $$"""
            #version 330
            in vec2 texCoord;
            in vec2 displayCoord;
            in vec4 lightColor;
            flat in float controlWall;
            uniform sampler2D albedo;
            uniform float opaqueTexture;
            uniform float blendVertexAlpha;
            uniform float premultiplied;
            uniform float artworkOpacityCorrection;
            uniform float surfaceOpacity;
            uniform vec4 iconTint;
            uniform vec4 shadowBounds;
            uniform vec3 shadowStyle;
            {{mapSampling}}
            layout(location=0) out vec4 outColor;
            {{(paired ? "layout(location=1) out float visibleDistance;" : "")}}
            void main() {
                {{(paired ? captureDistance : "")}}
                if (shadowStyle.x > 0.0) {
                    vec2 distanceFromEdge = abs(texCoord - shadowBounds.xy) - shadowBounds.zw;
                    distanceFromEdge.x *= abs(shadowStyle.y);
                    float distance = length(max(distanceFromEdge, vec2(0.0))) + min(max(distanceFromEdge.x, distanceFromEdge.y), 0.0);
                    if (shadowStyle.y < 0.0 && distance <= 0.0) discard;
                    float alpha = shadowStyle.x * (1.0 - smoothstep(-0.004, 0.012, distance));
                    if (shadowStyle.z > 0.5) alpha *= texture(albedo, texCoord).a;
                    if (alpha <= 0.0) discard;
                    outColor = vec4(0.0, 0.0, 0.0, alpha);
                    return;
                }
                vec2 artworkUv = texCoord;
                if (blendVertexAlpha > 0.5 && lightColor.a <= 0.0) discard;
                if (mapRegion == 2.0 && !insideMap(displayCoord)) discard;
                if (mapRegion == 1.0 && insideMap(texCoord)) discard;
                if (mapRegion == 0.0 && insideMap(texCoord)) {
                    vec2 size = mapSampleBounds.zw - mapSampleBounds.xy;
                    artworkUv = mapSampleBounds.xy + sampleMap((texCoord - mapSampleBounds.xy) / size) * size;
                }
                vec4 texel = texture(albedo, artworkUv);
                if (iconTint.a >= 0.0) {
                    texel *= iconTint;
                    if (texel.a == 0.0) discard;
                    outColor = vec4(texel.rgb * texel.a, texel.a) * surfaceOpacity;
                    return;
                }
                if (premultiplied > 0.5) {
                    // The silhouette should not extrude the faint antialias fringe into a solid strip.
                    if (texel.a == 0.0 || (controlWall > 0.5 && texel.a < 0.5)) discard;
                    float correction = artworkOpacityCorrection * lightColor.a;
                    if (correction > 0.0 && texel.a < 1.0) {
                        float alpha = mix(texel.a, 1.0, correction);
                        outColor = vec4(texel.rgb * (alpha / texel.a), alpha);
                    } else {
                        outColor = texel;
                    }
                    outColor.rgb *= lightColor.rgb;
                    outColor *= surfaceOpacity;
                    return;
                }
                if (opaqueTexture < 0.5 && texel.a < 0.5) discard;
                outColor = vec4(texel.rgb * lightColor.rgb, blendVertexAlpha > 0.5 ? lightColor.a : 1.0);
            }
            """ };
        if (mapDepthProbe)
            vertex.Code = vertex.Code.Replace("#version 330", "#version 330\n#define MAP_DEPTH_PROBE", StringComparison.Ordinal);
        if (CompileShader(vertex) && CompileShader(fragment))
        {
            int id = LinkProgram(new ShaderProgramDefinition(mapDepthProbe ? "xr-map-depth-probe" :
                paired ? "xr-menu-projection-depth" : "xr-menu-projection",
                vertex, fragment, null, null));
            if (id != 0) return id;
        }
        throw new XrCompositionException($"Menu projection shader link failed: {GetError()}");
    }
}
