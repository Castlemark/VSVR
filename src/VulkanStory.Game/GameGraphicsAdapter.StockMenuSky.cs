using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Core;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private const string StockMenuSkyPass = "xr-stock-menu-sky";
    private const string StockMenuSunPass = "xr-stock-menu-sun";
    private bool stockMenuFlatCloudsReported;
    private int stockMenuSkyProgram, stockMenuSkyMesh, stockMenuSkyColor, stockMenuSkyGlow, stockMenuSkyDryDepth;
    private int stockMenuSunProgram, stockMenuSunMesh, stockMenuSunTexture;
    private Vec3f? stockMenuSun;
    private float stockMenuDaylight;
    private Matrix4x4 stockMenuSunModel;

    internal void DrawStockMenuBackdrop(int eye, int cloudMode, int mipLevel, float lodBias, int shadowQuality, double motionSeconds,
        bool swayFoliage, VulkanDevice.MenuDisplayAdjustment display)
    {
        var renderer = RequireDevice();
        if (stockMenuSkyMesh == 0) InitializeStockMenuBackdrop();
        var xr = renderer.OpenXr!;
        var (width, height) = xr.EyeExtent(eye);
        var view = xr.MenuEye(eye);
        var rotation = Quaternion.Concatenate(view.Orientation, Quaternion.Inverse(xr.MenuAnchor.Heading));
        // The dome is at infinity for the menu camera: rotate, don't translate.
        var sun = stockMenuSun!;
        // Center the probe on the calendar's sun to keep it inside both eye frusta.
        Matrix4x4 modelView = Matrix4x4.CreateLookAt(Vector3.Zero, new Vector3(sun.X, sun.Y, sun.Z), Vector3.UnitY) *
            Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(rotation));
        const float near = .05f, far = 512f; // Enclose the stock radius-250 dome.
        float l = MathF.Tan(view.AngleLeft), r = MathF.Tan(view.AngleRight);
        float b = MathF.Tan(view.AngleDown), t = MathF.Tan(view.AngleUp);
        Matrix4x4 projection = new(
            2 / (r - l), 0, 0, 0, 0, 2 / (t - b), 0, 0,
            (r + l) / (r - l), (t + b) / (t - b), -(far + near) / (far - near), -1,
            0, 0, -2 * near * far / (far - near), 0);

        int program = stockMenuSkyProgram;
        int Uniform(string name) => renderer.GetUniformLocation(program, name);
        renderer.SetUniformMatrix(program, Uniform("projectionMatrix"), MatrixData(projection));
        renderer.SetUniformMatrix(program, Uniform("modelViewMatrix"), MatrixData(modelView));
        renderer.SetUniform(program, Uniform("sunPosition"), sun.X, sun.Y, sun.Z);
        renderer.SetUniform(program, Uniform("dayLight"), stockMenuDaylight);
        renderer.SetUniform(program, Uniform("horizontalResolution"), width);
        renderer.SetUniform(program, Uniform("frameSize"), (float)width, (float)height);
        renderer.SetUniform(program, Uniform("zNear"), near);
        renderer.SetUniform(program, Uniform("zFar"), far);
        // Dry, clear air: no fog, water or perception effects. The new
        // program's zero-initialized uniform shadow owns those inputs.
        renderer.SetUniform(program, Uniform("rgbaFogIn"), 0f, 0f, 0f, 1f);

        var formats = renderer.NativeTargetFormats(NativeDefaultTarget, 1)
            ?? throw new InvalidOperationException("Stock sky eye target unavailable.");
        var pipeline = renderer.RequestNativePipeline(new NativePipelineDescription
        {
            ProgramId = program, PassName = StockMenuSkyPass, Targets = formats,
            VertexLayoutId = renderer.NativeMeshLayoutId(stockMenuSkyMesh), Blend = [AttachmentBlend.Default],
        }, out string reason) ?? throw new InvalidOperationException("Stock sky pipeline: " + reason);
        try
        {
            if (!renderer.BeginNativePass(new NativePassDescription
                {
                    Name = StockMenuSkyPass, FramebufferId = NativeDefaultTarget, ColorSlots = 1,
                    Reads = [stockMenuSkyColor, stockMenuSkyGlow, stockMenuSkyDryDepth],
                    ViewportWidth = width, ViewportHeight = height,
                }) || !renderer.DrawNativeMesh(pipeline, stockMenuSkyMesh,
                [
                    new(pipeline.Sampler("sky"), stockMenuSkyColor),
                    new(pipeline.Sampler("glow"), stockMenuSkyGlow),
                    new(pipeline.Sampler("liquidDepth"), stockMenuSkyDryDepth),
                ], requirePipeline: true))
                throw new InvalidOperationException("Stock sky draw: " + renderer.NativeDrawRefusal);
        }
        finally { renderer.EndNativePass(); }

        DrawStockMenuSunDisc(renderer, formats, modelView, projection, width, height);
        if (cloudMode == 1)
            DrawStockMenuCloudVolume(renderer, formats, renderer.MenuViewProjection(eye, far), width, height, motionSeconds);
        if (cloudMode == 2 && !stockMenuFlatCloudsReported)
        {
            stockMenuFlatCloudsReported = true;
            platform!.Logger.Warning("Stock VR Menu Backdrop does not yet support the selected non-volumetric cloud mode.");
        }
        UpdateStockMenuGeometrySampling(renderer, mipLevel, lodBias);
        DrawStockMenuGeometry(renderer, eye, display, GetStockMenuShadow(renderer, shadowQuality, sun),
            swayFoliage, motionSeconds);
    }

    private void DrawStockMenuSunDisc(VulkanDevice renderer, RenderTargetFormats formats,
        Matrix4x4 view, Matrix4x4 projection, int width, int height)
    {
        int program = stockMenuSunProgram;
        int Uniform(string name) => renderer.GetUniformLocation(program, name);
        renderer.SetUniformMatrix(program, Uniform("modelMatrix"), MatrixData(stockMenuSunModel));
        renderer.SetUniformMatrix(program, Uniform("viewMatrix"), MatrixData(view));
        renderer.SetUniformMatrix(program, Uniform("projectionMatrix"), MatrixData(projection));
        renderer.SetUniform(program, Uniform("rgbaTint"), 1f, 1f, 1f, 1f);
        renderer.SetUniform(program, Uniform("rgbaAmbientIn"), 1f, 1f, 1f);
        renderer.SetUniform(program, Uniform("rgbaLightIn"), 1f, 1f, 1f, 1f);
        renderer.SetUniform(program, Uniform("rgbaFogIn"), 0f, 0f, 0f, 1f);
        renderer.SetUniform(program, Uniform("alphaTest"), .01f);
        renderer.SetUniform(program, Uniform("skyShaded"), 1);
        renderer.SetUniform(program, Uniform("dontWarpVertices"), 1);
        // Standard fades geometry by world distance; the menu has no world uniforms.
        renderer.SetUniform(program, Uniform("viewDistance"), 512f);
        var pipeline = renderer.RequestNativePipeline(new NativePipelineDescription
        {
            ProgramId = program, PassName = StockMenuSunPass, Targets = formats,
            VertexLayoutId = renderer.NativeMeshLayoutId(stockMenuSunMesh), Blend = NativeStandardBlend(),
        }, out string reason) ?? throw new InvalidOperationException("Stock sun pipeline: " + reason);
        try
        {
            if (!renderer.BeginNativePass(new NativePassDescription
                {
                    Name = StockMenuSunPass, FramebufferId = NativeDefaultTarget, ColorSlots = 1,
                    Reads = [stockMenuSunTexture], ViewportWidth = width, ViewportHeight = height,
                }) || !renderer.DrawNativeMesh(pipeline, stockMenuSunMesh,
                [new(pipeline.Sampler("tex"), stockMenuSunTexture)], requirePipeline: true))
                throw new InvalidOperationException("Stock sun draw: " + renderer.NativeDrawRefusal);
        }
        finally { renderer.EndNativePass(); }
    }

    private static float[] MatrixData(Matrix4x4 matrix) =>
        MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref matrix, 1)).ToArray();

    internal static bool IsStockMenuBackdropFailure(Exception error) =>
        error is InvalidOperationException or IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException;

    private static string StockMenuGameAssets => Path.Combine(GamePaths.AssetsPath, "game");

    private static string ReadStockMenuShaderInclude(AssetLocation name)
    {
        if (name.Domain != "game" || Path.GetFileName(name.Path) != name.Path || name.Path is "." or "..")
            throw new InvalidOperationException("Non-stock sky include: " + name);
        return File.ReadAllText(Path.Combine(StockMenuGameAssets, "shaderincludes", name.Path));
    }

    private int LinkStockMenuShader(VulkanDevice renderer, string name, string pass,
        string extraDefines = "", System.Func<string, string>? adaptFragment = null)
    {
        var includes = new HashSet<string>(StringComparer.Ordinal);
        ShaderStageDefinition Stage(string ext, ShaderStageType type, System.Func<string, string>? adapt = null)
        {
            string source = ExpandOwnedShaderIncludes(
                File.ReadAllText(Path.Combine(StockMenuGameAssets, "shaders", name + "." + ext)),
                includes, ReadStockMenuShaderInclude);
            return new ShaderStageDefinition
            {
                Type = type,
                Code = adapt == null ? source : adapt(source),
                // The menu has a color/depth eye target, not a world G-buffer.
                PrefixCode = "#define SSAOLEVEL 0\n#define SHADOWQUALITY 0\n#define GODRAYS 0\n" + extraDefines,
            };
        }

        var vertex = Stage("vsh", ShaderStageType.VertexShader);
        var fragment = Stage("fsh", ShaderStageType.FragmentShader, adaptFragment);
        int program = renderer.CompileShader(vertex) && renderer.CompileShader(fragment)
            ? renderer.LinkProgram(new ShaderProgramDefinition(pass, vertex, fragment, null, includes)) : 0;
        return program > 0 ? program : throw new InvalidOperationException($"Installed {name} shader link: " + renderer.GetError());
    }

    private unsafe void InitializeStockMenuBackdrop()
    {
        var renderer = RequireDevice();
        static IAsset TextureAsset(string name)
        {
            string path = "textures/environment/" + name;
            return new Asset(File.ReadAllBytes(Path.Combine(StockMenuGameAssets, "textures", "environment", name)),
                new AssetLocation("game", path), null);
        }
        try
        {
            stockMenuSkyProgram = LinkStockMenuShader(renderer, "sky", StockMenuSkyPass);
            var glow = TextureAsset("sunlight.png");
            const long fixedTime = (48 * 24 + 8) * 3600;
            var calendar = new GameCalendar(glow, worldSeed: 0, totalSecondsStart: fixedTime);
            calendar.Update(); // Recalculate the stock calendar; never start its clock.
            stockMenuSun = calendar.GetSunPosition(new Vec3d(0, 0, 0), calendar.TotalDays);
            stockMenuDaylight = calendar.GetDayLightStrength(0, 0);
            using (var bitmap = calendar.BitmapCreateFromPng(TextureAsset("sky.png")))
                stockMenuSkyColor = LoadTexture(bitmap, clampMode: 1);
            using (var bitmap = calendar.BitmapCreateFromPng(glow))
                stockMenuSkyGlow = LoadTexture(bitmap, linearMag: true, clampMode: 1);
            uint dryDepth = uint.MaxValue; // Far depth everywhere: no liquid surface.
            stockMenuSkyDryDepth = renderer.CreateTexture2DRaw(1, 1, 0x1908, (nint)(&dryDepth), 4, false);
            var dome = ModelIcosahedronUtil.genIcosahedron(3, 250f);
            dome.Uv = null;
            stockMenuSkyMesh = renderer.CreateMesh(GameMeshLayout.Capture(dome), staticDraw: true);
            if (stockMenuSkyMesh <= 0 || stockMenuSkyColor <= 0 || stockMenuSkyGlow <= 0 || stockMenuSkyDryDepth <= 0)
                throw new InvalidOperationException("Could not upload the stock sky mesh or textures.");
            {
                stockMenuSunProgram = LinkStockMenuShader(renderer, "standard", StockMenuSunPass);
                using var bitmap = calendar.BitmapCreateFromPng(TextureAsset("sun.png"));
                stockMenuSunTexture = LoadTexture(bitmap, clampMode: 1);
                const int size = 256;
                var quad = QuadMeshUtilExt.GetCustomQuadModelData(0, 0, 0, size, size, 255, 255, 255, 255);
                quad.Flags = new int[4];
                stockMenuSunMesh = renderer.CreateMesh(GameMeshLayout.Capture(quad), staticDraw: true);
                var direction = new OpenTK.Mathematics.Vector3(stockMenuSun.X, stockMenuSun.Y, stockMenuSun.Z);
                var facing = SystemRenderSunMoon.CreateLookRotation(direction);
                stockMenuSunModel = Matrix4x4.CreateTranslation(-size / 2f, -size / 2f, -size / 2f) *
                    Matrix4x4.CreateScale(.04f) *
                    Matrix4x4.CreateFromQuaternion(new Quaternion(facing.X, facing.Y, facing.Z, facing.W)) *
                    Matrix4x4.CreateTranslation(direction.X * 50, direction.Y * 50, direction.Z * 50);
                if (stockMenuSunMesh <= 0 || stockMenuSunTexture <= 0)
                    throw new InvalidOperationException("Could not upload the stock sun mesh or texture.");
            }
            InitializeStockMenuGeometry(renderer);
            stockMenuWindSource = ExpandOwnedShaderIncludes(
                "#include vertexflagbits.ash\n#include vertexwarp.vsh\n",
                new HashSet<string>(StringComparer.Ordinal), ReadStockMenuShaderInclude);
        }
        catch
        {
            ReleaseStockMenuBackdrop();
            throw;
        }
    }

    internal void ReleaseStockMenuBackdrop()
    {
        var renderer = RequireLifecycleDevice();
        if (stockMenuSkyMesh > 0) renderer.DeleteMesh(stockMenuSkyMesh);
        if (stockMenuSkyProgram > 0) renderer.DeleteProgram(stockMenuSkyProgram);
        if (stockMenuSunMesh > 0) renderer.DeleteMesh(stockMenuSunMesh);
        if (stockMenuSunProgram > 0) renderer.DeleteProgram(stockMenuSunProgram);
        foreach (int texture in new[] { stockMenuSkyColor, stockMenuSkyGlow, stockMenuSkyDryDepth, stockMenuSunTexture })
            if (texture > 0) renderer.DeleteTexture(texture);
        stockMenuSkyMesh = stockMenuSkyProgram = stockMenuSkyColor = stockMenuSkyGlow = stockMenuSkyDryDepth = 0;
        stockMenuSunMesh = stockMenuSunProgram = stockMenuSunTexture = 0;
        stockMenuSun = null;
        ReleaseStockMenuCloudProof(renderer);
        ReleaseStockMenuGeometry(renderer);
    }
}
