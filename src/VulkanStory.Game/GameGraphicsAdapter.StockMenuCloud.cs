using System.Numerics;
using System.Text.RegularExpressions;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Core;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private const string StockMenuCloudPass = "xr-stock-menu-cloud";
    private const int StockCloudTileCount = 32;
    private const float StockCloudTileSize = 50f;
    private const float StockMenuCloudDriftSpeed = 1.5f;
    private const float StockMenuCloudRange = 512f;
    private int stockMenuCloudProgram, stockMenuCloudMesh, stockMenuCloudMap, stockMenuCloudColor;

    internal sealed class StockMenuCloudUnavailableException(Exception inner)
        : InvalidOperationException("Selected stock volumetric clouds unavailable", inner)
    {
    }

    private void DrawStockMenuCloudVolume(VulkanDevice renderer, RenderTargetFormats formats,
        Matrix4x4 viewProjection, int width, int height, double motionSeconds)
    {
        try
        {
            if (stockMenuCloudProgram == 0)
            {
                stockMenuCloudProgram = LinkStockMenuShader(renderer, "cloudvolumetric", StockMenuCloudPass,
                    "#define USEOIT 1\n", AdaptStockCloudOutput);
                InitializeStockMenuCloudInputs(renderer);
            }
            DrawStockMenuCloudPass(renderer, formats, viewProjection, width, height, motionSeconds);
        }
        catch (Exception error) when (IsStockMenuBackdropFailure(error))
        {
            ReleaseStockMenuCloudProof(renderer);
            throw new StockMenuCloudUnavailableException(error);
        }
    }

    // The test raster has one color attachment. With no other translucent geometry,
    // reduce the stock cloud draw's weighted color and revealage to one RGBA sample.
    private static string AdaptStockCloudOutput(string source)
    {
        var outputs = new Regex(@"layout\s*\(\s*location\s*=\s*\d+\s*\)\s*out\s+vec4\s+(OITreveal|outReveal|outGlow|OITaccumulation[012])\s*;");
        var entry = new Regex(@"\bvoid\s+main\s*\(\s*\)");
        if (outputs.Matches(source).Count != 6 || entry.Matches(source).Count != 1)
            throw new InvalidOperationException("Installed cloud shader does not expose the expected stock OIT outputs.");
        // Repeat the fixed map while leaving stock ray traversal in unwrapped coordinates.
        var fetch = new Regex(@"\btexelFetch\((cloudMap|cloudCol),\s*p,\s*0\)");
        if (fetch.Matches(source).Count != 2)
            throw new InvalidOperationException("Installed cloud shader does not expose the expected stock map lookups.");
        var depthLimit = new Regex(
            @"vec3\s+world\s*=\s*unproject\([^;]*texelFetch\(depthTex[^;]*;\s*" +
            @"vec3\s+liquid\s*=\s*unproject\([^;]*texelFetch\(liquidDepth[^;]*;\s*" +
            @"float\s+far\s*=\s*min\(\s*distance\(origin,\s*world\),\s*distance\(origin,\s*liquid\)\s*\);");
        if (depthLimit.Matches(source).Count != 1)
            throw new InvalidOperationException("Installed cloud shader does not expose the expected stock ray distance limit.");
        // The menu has no scene depth at this pass. A planar far depth gives
        // oblique rays a longer reach, so clouds pop in as a ray moves off-center.
        source = depthLimit.Replace(source, "float far = menuCloudRange;");
        source = Regex.Replace(source, @"\buniform\s+sampler2D\s+(?:depthTex|liquidDepth)\s*;", "");
        source = fetch.Replace(source, "texelFetch($1, p & ivec2(int(cloudMapWidth) - 1), 0)");
        return entry.Replace(outputs.Replace(source, "vec4 $1;"),
            "uniform float menuCloudRange;\nvoid drawStockCloudVolume()") + """

            layout(location = 0) out vec4 menuCloudColor;
            void main() {
                drawStockCloudVolume();
                vec4 accum = OITaccumulation0 + OITaccumulation1 + OITaccumulation2;
                menuCloudColor = vec4(accum.rgb / max(accum.a, 0.00001), clamp(1.0 - outReveal.r, 0.0, 1.0));
            }
            """;
    }

    private unsafe void InitializeStockMenuCloudInputs(VulkanDevice renderer)
    {
        // Fixed test fixture in the stock cloud-map output format, not a weather simulation.
        var map = new Vector4[StockCloudTileCount * StockCloudTileCount];
        var colors = new Vector4[map.Length];
        for (int z = 0; z < StockCloudTileCount; z++)
        for (int x = 0; x < StockCloudTileCount; x++)
        {
            int i = z * StockCloudTileCount + x;
            float islands = MathF.Sin(x * .72f) + MathF.Cos(z * .86f) + MathF.Cos((x + z) * .48f);
            float density = Math.Clamp(islands - .45f, 0f, 1.5f);
            map[i] = new Vector4(density, 0, -.25f, .25f + density * .25f);
            colors[i] = new Vector4(.89f, .92f, .96f, 1f);
        }
        fixed (Vector4* tiles = map, tint = colors)
        {
            stockMenuCloudMap = renderer.CreateTexture2DRaw(StockCloudTileCount, StockCloudTileCount, 0x8814, (nint)tiles, 16, false);
            stockMenuCloudColor = renderer.CreateTexture2DRaw(StockCloudTileCount, StockCloudTileCount, 0x8814, (nint)tint, 16, false);
        }

        stockMenuCloudMesh = renderer.CreateMesh(GameMeshLayout.Capture(QuadMeshUtil.GetQuad()), staticDraw: true);
        if (stockMenuCloudMesh <= 0 || stockMenuCloudMap <= 0 || stockMenuCloudColor <= 0)
            throw new InvalidOperationException("Could not upload the stock cloud proof inputs.");
    }

    private void DrawStockMenuCloudPass(VulkanDevice renderer, RenderTargetFormats formats,
        Matrix4x4 viewProjection, int width, int height, double motionSeconds)
    {
        if (!Matrix4x4.Invert(viewProjection, out var inverse))
            throw new InvalidOperationException("Stock cloud eye projection is not invertible.");
        int program = stockMenuCloudProgram;
        int Uniform(string name) => renderer.GetUniformLocation(program, name);
        renderer.SetUniformMatrix(program, Uniform("iMvpMatrix"), MatrixData(inverse));
        renderer.SetUniform(program, Uniform("menuCloudRange"), StockMenuCloudRange);
        renderer.SetUniform(program, Uniform("cloudMapWidth"), (float)StockCloudTileCount);
        float drift = (float)(motionSeconds * StockMenuCloudDriftSpeed % (StockCloudTileCount * StockCloudTileSize));
        renderer.SetUniform(program, Uniform("cloudOffset"), drift, 80f, 0f);
        renderer.SetUniform(program, Uniform("FrameWidth"), width);
        var pipeline = renderer.RequestNativePipeline(new NativePipelineDescription
        {
            ProgramId = program, PassName = StockMenuCloudPass, Targets = formats,
            VertexLayoutId = renderer.NativeMeshLayoutId(stockMenuCloudMesh), Blend = NativeStandardBlend(),
        }, out string reason) ?? throw new InvalidOperationException("Stock cloud pipeline: " + reason);
        try
        {
            if (!renderer.BeginNativePass(new NativePassDescription
                {
                    Name = StockMenuCloudPass, FramebufferId = NativeDefaultTarget, ColorSlots = 1,
                    Reads = [stockMenuCloudMap, stockMenuCloudColor],
                    ViewportWidth = width, ViewportHeight = height,
                }) || !renderer.DrawNativeMesh(pipeline, stockMenuCloudMesh,
                [
                    new(pipeline.Sampler("cloudMap"), stockMenuCloudMap),
                    new(pipeline.Sampler("cloudCol"), stockMenuCloudColor),
                ], requirePipeline: true))
                throw new InvalidOperationException("Stock cloud draw: " + renderer.NativeDrawRefusal);
        }
        finally { renderer.EndNativePass(); }
    }

    private void ReleaseStockMenuCloudProof(VulkanDevice renderer)
    {
        if (stockMenuCloudMesh > 0) renderer.DeleteMesh(stockMenuCloudMesh);
        if (stockMenuCloudProgram > 0) renderer.DeleteProgram(stockMenuCloudProgram);
        foreach (int texture in new[] { stockMenuCloudMap, stockMenuCloudColor })
            if (texture > 0) renderer.DeleteTexture(texture);
        stockMenuCloudProgram = stockMenuCloudMesh = stockMenuCloudMap = stockMenuCloudColor = 0;
    }
}
