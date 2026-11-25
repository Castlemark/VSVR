using System.Numerics;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using SkiaSharp;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;
using VulkanStory.Game.Input;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private readonly VulkanDevice.MenuSurface[] stockMenuGeometry = new VulkanDevice.MenuSurface[1];
    private int stockMenuGeometryAtlas;
    private (int MipLevel, float LodBias)? stockMenuSampling;
    private VulkanDevice.MenuShadowMap? stockMenuShadow;
    private int stockMenuShadowSize;
    private string? stockMenuWindSource;
    private int stockMenuWindProgram, stockMenuWindShadowedProgram;

    private unsafe void InitializeStockMenuGeometry(VulkanDevice renderer)
    {
        string root = Path.Combine(GamePaths.AssetsPath, "survival");
        const int atlasSize = 512, slot = 128;
        using var atlas = new SKBitmap(atlasSize, atlasSize, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(atlas);
        canvas.Clear(SKColors.Transparent);
        int nextSlot = 0;
        TextureAtlasPosition Put(string path, string? overlay = null, SKColor? tint = null, bool repeat = false)
        {
            using var image = Load(path);
            int columns = atlasSize / slot;
            int x = nextSlot % columns * slot + (slot - image.Width) / 2;
            int y = nextSlot++ / columns * slot + (slot - image.Height) / 2;
            if (image.Width > slot - 8 || image.Height > slot - 8 || y + image.Height >= atlasSize)
                throw new InvalidOperationException("Stock menu atlas slot is too small: " + path);
            using var layer = overlay == null ? null : Load(overlay);
            int radius = repeat ? 1 : 0;
            for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                int px = x + dx * image.Width, py = y + dy * image.Height;
                canvas.DrawBitmap(image, px, py);
                if (layer != null) canvas.DrawBitmap(layer, new SKRect(px, py, px + image.Width, py + image.Height));
                if (tint is { } color)
                {
                    using var paint = new SKPaint { Color = color, BlendMode = SKBlendMode.SrcATop };
                    canvas.DrawRect(px, py, image.Width, image.Height, paint);
                }
            }
            return new TextureAtlasPosition
            {
                x1 = x / (float)atlasSize, y1 = y / (float)atlasSize,
                x2 = (x + image.Width) / (float)atlasSize, y2 = (y + image.Height) / (float)atlasSize,
            };
        }
        SKBitmap Load(string path) => SKBitmap.Decode(Path.Combine(root, "textures", path + ".png"))
            ?? throw new IOException("Unable to decode installed stock texture: " + path);

        var grassTint = new SKColor(66, 122, 34, 135);
        var sides = Put("block/clay/hardened/red", "block/clay/overlay/flowerpot-sides");
        var rim = Put("block/clay/hardened/red", "block/clay/overlay/flowerpot-topbot");
        var flint = Put("block/stone/flint");
        var north = Put("block/plant/tallgrass/free/tall-north", tint: grassTint);
        var south = Put("block/plant/tallgrass/free/tall-south", tint: grassTint);
        var turf = Put("block/soil/fertmedium", "block/plant/grasscoverage/normal-top", grassTint, repeat: true);
        var soil = Put("block/soil/fertmedium", repeat: true);
        var stone = Put("block/stone/cobblestone/andesite1");
        var plank = Put("block/wood/planks/oak1");
        var tile = Put("block/clay/shingles/red");
        var bark = Put("block/wood/bark/oak");
        var trunk = Put("block/wood/treetrunk/oak");
        var leaf = Put("block/plant/leaves/large/oak1", tint: new SKColor(55, 102, 27, 150));
        var crate = Put("block/wood/crate/oak-sides");
        var frame = Put("block/wood/crate/frame-generic");
        var transparent = new TextureAtlasPosition
        {
            x1 = 504 / (float)atlasSize, y1 = 504 / (float)atlasSize, x2 = 1, y2 = 1,
        };
        canvas.Flush();
        fixed (byte* rgba = SdlBitmapPixels.ToRgba(atlas))
            stockMenuGeometryAtlas = renderer.CreateTexture2DRaw(atlasSize, atlasSize, 0x1908, (nint)rgba, 4, true);
        if (stockMenuGeometryAtlas <= 0)
            throw new InvalidOperationException("Unable to upload the stock geometry proof atlas.");

        var tessellator = new ShapeTesselator(null!, null!, null!, null!);
        var positions = new List<float>();
        var uvs = new List<float>();
        var colors = new List<byte>();
        var flags = new List<int>();
        var indices = new List<int>();
        var ground = Tessellate("block/basic/flat", new() { ["-1"] = turf });
        var track = Tessellate("block/basic/flat", new() { ["-1"] = soil });
        var masonry = Cube(stone, stone);
        var boards = Cube(plank, plank);
        var logs = Cube(bark, trunk);
        var leaves = Cube(leaf, leaf);
        var roof = Tessellate("block/roofing/main/shingles-clay-free", new() { ["material"] = tile });
        var fence = Tessellate("block/wood/fence/ew", new() { ["horizontal"] = plank, ["vertical"] = bark });
        var storage = Tessellate("block/wood/crate/normal-closed", new() { ["sides"] = crate, ["frame-generic"] = frame });
        var pot = Tessellate("block/clay/flowerpot/empty", new() { ["topbottom"] = rim, ["sides"] = sides });
        var flintMesh = Tessellate("item/resource/flint", new() { ["flint"] = flint, ["null"] = transparent });
        var grass = Tessellate("block/basic/cross", new() { ["north"] = north, ["south"] = south, ["null"] = transparent });
        const float lawn = -1.65f;
        var random = new Random(4103);
        for (int z = -31; z <= 3; z++)
        for (int x = -24; x <= 23; x++)
        {
            bool path = z >= -12 && Math.Abs(x - (int)MathF.Sin(z * .37f)) <= 1;
            Place(path ? track : ground, x, lawn, z, shade: random.Next(215, 253));
            if (!path && random.Next(5) == 0 && z < -2 &&
                !(x is >= -10 and <= -3 && z is >= -12 and <= -5) &&
                !(x is >= 3 and <= 9 && z is >= -9 and <= -4))
                Place(grass, x + .24f, lawn + .06f, z + .22f, random.Next(4));
        }

        for (int z = -12; z <= -8; z++)
        for (int x = -10; x <= -5; x++)
        {
            Place(masonry, x + 1, lawn, z - 3);
            int edge = Math.Min(x + 10, -5 - x);
            if (z is -12 or -8 || x is -10 or -5)
                for (int y = 1; y <= 2 + (z is -12 or -8 ? edge : 0); y++)
                    if (!(z == -8 && ((x == -7 && y < 3) || (x == -9 && y == 2))))
                        Place(x is -10 or -5 ? logs : boards, x + 1, lawn + y, z - 3, shade: z == -8 ? 242 : 217);
            Place(roof, x + 1, lawn + 3 + edge, z - 3, x < -7 ? 1 : 3);
        }
        for (int x = -12; x <= -4; x++)
            if (x != -7) Place(fence, x + 1, lawn + .02f, -8);
        Place(pot, -4.8f, lawn + .03f, -9.5f);

        // An open-front trader stall with a sloping stock-tile awning and wares.
        for (int x = 4; x <= 8; x++)
        {
            for (int z = -8; z <= -6; z++) Place(boards, x - 1, lawn - .82f, z - 3);
            if (x is > 4 and < 8) Place(boards, x - 1, lawn + .15f, -9, shade: 225);
            for (int z = -8; z <= -6; z++) Place(roof, x - 1, lawn + 2.85f, z - 3, 0);
        }
        foreach (int x in new[] { 4, 8 })
        foreach (int z in new[] { -8, -6 })
        for (int y = 0; y < 3; y++)
            Place(logs, x - 1, lawn + y, z - 3);
        Place(storage, 6.6f, lawn, -7.6f, 1);
        Place(storage, 7.6f, lawn, -8, 0);
        Place(pot, 4.2f, lawn + 1.15f, -8.9f);
        Place(flintMesh, 5.35f, lawn + 1.15f, -8.9f);

        foreach (var (x, z, height) in new[] { (-13, -12, 4), (11, -9, 4), (-3, -17, 5), (5, -19, 5), (-17, -23, 6), (15, -22, 6) })
        {
            for (int y = 0; y < height; y++) Place(logs, x, lawn + y, z);
            for (int dy = -1; dy <= 2; dy++)
            for (int dz = -2; dz <= 2; dz++)
            for (int dx = -2; dx <= 2; dx++)
                if (Math.Abs(dx) + Math.Abs(dz) + Math.Abs(dy) <= 4 && (dx != 0 || dz != 0 || dy >= 0))
                    Place(leaves, x + dx, lawn + height + dy, z + dz, random.Next(4), random.Next(186, 246));
        }

        int id = renderer.CreateMesh(new MeshUploadData
        {
            VerticesCount = positions.Count / 3, IndicesCount = indices.Count, xyz = positions.ToArray(),
            Uv = uvs.ToArray(), Rgba = colors.ToArray(), Flags = flags.ToArray(), Indices = indices.ToArray(),
        }, staticDraw: true);
        if (id <= 0) throw new InvalidOperationException("Unable to upload the stock meadow.");
        stockMenuGeometry[0] = new VulkanDevice.MenuSurface(id, stockMenuGeometryAtlas);

        MeshData Cube(TextureAtlasPosition side, TextureAtlasPosition top) =>
            Tessellate("block/basic/cube-nozfight", new()
            {
                ["north"] = side, ["south"] = side, ["east"] = side, ["west"] = side, ["down"] = side, ["up"] = top,
            });

        MeshData Tessellate(string path, Dictionary<string, TextureAtlasPosition> materials)
        {
            string relative = "shapes/" + path + ".json";
            var asset = new Asset(File.ReadAllBytes(Path.Combine(root, relative)), new AssetLocation("game", relative), null);
            Shape shape;
            try
            {
                shape = asset.ToObject<Shape>() ?? throw new JsonSerializationException("Expected a shape object.");
            }
            catch (JsonException error)
            {
                throw new InvalidOperationException("Invalid installed stock shape " + relative + ": " + error.Message, error);
            }
            shape.ResolveReferences(platform!.Logger, path);
            tessellator.TesselateShape(path, shape, out var mesh, new StockMenuProofAtlas(materials, atlasSize));
            if (mesh.VerticesCount == 0 || mesh.IndicesCount == 0)
                throw new InvalidOperationException("Stock tessellator returned an empty mesh: " + path);
            return mesh;
        }

        void Place(MeshData mesh, float x, float y, float z, int turn = 0, int shade = 255)
        {
            var rotation = Matrix4x4.CreateRotationY(turn * MathF.PI / 2);
            int first = positions.Count / 3;
            for (int i = 0; i < mesh.VerticesCount; i++)
            {
                var vertex = Vector3.Transform(new Vector3(mesh.xyz[i * 3] - .5f, mesh.xyz[i * 3 + 1],
                    mesh.xyz[i * 3 + 2] - .5f), rotation);
                positions.Add(vertex.X + x + .5f);
                positions.Add(vertex.Y + y);
                positions.Add(vertex.Z + z + .5f);
                uvs.Add(mesh.Uv[i * 2]);
                uvs.Add(mesh.Uv[i * 2 + 1]);
                for (int channel = 0; channel < 3; channel++)
                    colors.Add((byte)(mesh.Rgba[i * 4 + channel] * shade / 255));
                colors.Add(mesh.Rgba[i * 4 + 3]);
                // Shapes are tessellated without block context. Restore the stock free grass and leaf modes,
                // leaving grass roots and all non-vegetation vertices at rest.
                flags.Add(mesh == leaves ? (int)EnumWindBitModeMask.Leaves
                    : mesh == grass && vertex.Y > .01f ? (int)EnumWindBitModeMask.NormalWind | (2 << VertexFlags.WindDataBitsPos)
                    : 0);
            }
            for (int i = 0; i < mesh.IndicesCount; i++) indices.Add(first + mesh.Indices[i]);
        }
    }

    private void DrawStockMenuGeometry(VulkanDevice renderer, int eye, VulkanDevice.MenuDisplayAdjustment display,
        VulkanDevice.MenuShadowMap? shadow, bool swayFoliage, double motionSeconds)
    {
        int program = 0;
        if (swayFoliage)
        {
            ref int cached = ref (shadow.HasValue ? ref stockMenuWindShadowedProgram : ref stockMenuWindProgram);
            if (cached == 0)
            {
                // Keep the installed warp algorithm, but give its inputs program-local names: the
                // gameplay FrameGlobals must neither supply nor receive the menu's wind state.
                string source = stockMenuWindSource!;
                foreach (Match uniform in Regex.Matches(source, @"\buniform\s+\w+\s+(\w+)"))
                {
                    string name = uniform.Groups[1].Value;
                    source = Regex.Replace(source, $@"\b{name}\b", "menu_" + name);
                }
                cached = renderer.LinkMenuScene(shadow.HasValue, $$"""
                    #version 330
                    {{(shadow.HasValue ? "#define MENU_SUN_SHADOWS 1" : "")}}
                    #define WAVINGSTUFF 1
                    layout(location=0) in vec3 position;
                    layout(location=1) in vec2 uv;
                    layout(location=2) in vec4 tint;
                    layout(location=3) in int flags;
                    {{source}}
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
                        vec4 world = vec4(position, 1.0);
                        // Keep the backdrop's cached rest-pose shadow projection.
                        #ifdef MENU_SUN_SHADOWS
                        lightClip = (lightMatrix * world).xyz;
                        #endif
                        gl_Position = viewProjection * applyVertexWarping(flags, world);
                    }
                    """);
            }
            program = cached;
            const float breeze = .35f;
            void Set(string name, float value) => renderer.SetUniform(program, renderer.GetUniformLocation(program, name), value);
            Set("menu_windSpeed", breeze);
            Set("menu_windWaveIntensity", 1f);
            // Stock DefaultShaderUniforms wave rates evaluated at a constant breeze, with no glitch effect.
            Set("menu_windWaveCounter", (float)(motionSeconds * (.5 + 2 * breeze) % 6000));
            Set("menu_windWaveCounterHighFreq", (float)(motionSeconds * (.4 + breeze / 10 + .5 + 5 * breeze) % 6000));
        }
        renderer.DrawMenuProjection(eye, stockMenuGeometry, null, display, shadow, program);
    }

    private void UpdateStockMenuGeometrySampling(VulkanDevice renderer, int mipLevel, float lodBias)
    {
        if (stockMenuSampling == (mipLevel, lodBias)) return;
        renderer.SetTextureParameter(stockMenuGeometryAtlas, 0x813D, mipLevel);
        renderer.SetTextureParameter(stockMenuGeometryAtlas, 0x2801, mipLevel > 0 ? 0x2702 : 0x2600);
        renderer.SetTextureParameter(stockMenuGeometryAtlas, 0x8501, lodBias);
        stockMenuSampling = (mipLevel, lodBias);
    }

    private void ReleaseStockMenuGeometry(VulkanDevice renderer)
    {
        ReleaseStockMenuShadow(renderer);
        if (stockMenuWindProgram != 0) renderer.DeleteProgram(stockMenuWindProgram);
        if (stockMenuWindShadowedProgram != 0) renderer.DeleteProgram(stockMenuWindShadowedProgram);
        stockMenuWindProgram = stockMenuWindShadowedProgram = 0;
        stockMenuWindSource = null;
        for (int i = 0; i < stockMenuGeometry.Length; i++)
        {
            if (stockMenuGeometry[i].Mesh > 0) renderer.DeleteMesh(stockMenuGeometry[i].Mesh);
            stockMenuGeometry[i] = default;
        }
        if (stockMenuGeometryAtlas > 0) renderer.DeleteTexture(stockMenuGeometryAtlas);
        stockMenuGeometryAtlas = 0;
        stockMenuSampling = null;
    }

    private VulkanDevice.MenuShadowMap? GetStockMenuShadow(VulkanDevice renderer, int quality, Vec3f sun)
    {
        if (quality <= 0) return null;
        int size = quality == 1 ? 1024 : 2048;
        if (stockMenuShadow is { } cached && stockMenuShadowSize == size) return cached;

        // Fit the static light frustum to the meadow, not to either eye or the room pose.
        var direction = Vector3.Normalize(new Vector3(sun.X, sun.Y, sun.Z));
        var center = new Vector3(0, 0, -14);
        var view = Matrix4x4.CreateLookAt(center + direction * 80, center, Vector3.UnitY);
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (float x in new[] { -25f, 25f })
        foreach (float y in new[] { -3f, 8f })
        foreach (float z in new[] { -32f, 5f })
        {
            var point = Vector3.Transform(new Vector3(x, y, z), view);
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }
        var projection = Matrix4x4.CreateOrthographicOffCenter(min.X, max.X, min.Y, max.Y, -max.Z, -min.Z);
        // Native GLSL programs take GL clip depth; the translator maps it back to Vulkan depth.
        projection.M33 *= 2;
        projection.M43 = projection.M43 * 2 - 1;
        ReleaseStockMenuShadow(renderer);
        stockMenuShadow = renderer.CreateMenuShadowMap(stockMenuGeometry[0], size, view * projection);
        stockMenuShadowSize = size;
        return stockMenuShadow;
    }

    private void ReleaseStockMenuShadow(VulkanDevice renderer)
    {
        if (stockMenuShadow is { } shadow) renderer.DeleteTexture(shadow.Depth);
        stockMenuShadow = null;
    }

    private sealed class StockMenuProofAtlas(Dictionary<string, TextureAtlasPosition> materials, int size) : ITexPositionSource
    {
        public Size2i AtlasSize { get; } = new(size, size);
        public TextureAtlasPosition this[string textureCode] =>
            materials.TryGetValue(textureCode, out var position) ? position :
                throw new InvalidOperationException("Unmapped stock geometry proof material: " + textureCode);
    }
}
