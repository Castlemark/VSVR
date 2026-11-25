using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SkiaSharp;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed class VrControllerVisuals(VrControllerVisuals.Resources resources, Action<string> warn) : IDisposable
{
    private readonly MenuControllerCache[] menuControllerModels = [new(), new()];
    private readonly ConditionalWeakTable<byte[], object> failedMenuControllerAssets = new();
    private VulkanDevice.MenuSurface[] menuControllerSurfaces = [];
    private readonly int[] menuBatteryTextures = new int[5];
    internal VrControllerVisuals(VulkanDevice device, Action<string> warn) : this(new VulkanResources(device), warn) { }

    internal ReadOnlySpan<VulkanDevice.MenuSurface> Build(
        (XrRuntime.XrMenuControllerModel? Left, XrRuntime.XrMenuControllerModel? Right) samples,
        (Vector3 Position, Quaternion Heading) anchor)
    {
        var (left, right) = samples;
        var (origin, heading) = anchor;
        var localToMenu = Quaternion.Inverse(heading);
        int count = 0;
        for (int hand = 0; hand < menuControllerModels.Length; hand++)
        {
            var cache = menuControllerModels[hand];
            var sample = hand == 0 ? left : right;
            // Untracked or disconnected controllers are hidden, but may return with the same asset.
            if (sample is not { Glb: { } glb, Pose: var pose }) continue;
            if (!ReferenceEquals(cache.Asset, glb))
            {
                ReleaseMenuControllerModel(cache);
                cache.Asset = glb;
                if (!failedMenuControllerAssets.TryGetValue(glb, out _))
                {
                    try { LoadModel(cache, glb, sample.Value.NodeNames); }
                    catch (InvalidControllerAssetException error)
                    {
                        cache.Asset = glb;
                        failedMenuControllerAssets.Add(glb, new());
                        warn($"OpenXR menu controller model rejected ({(hand == 0 ? "left" : "right")} hand, {glb.Length} bytes): {error.Message}");
                    }
                }
            }
            if (cache.Parts.Count == 0) continue;

            var rotation = Quaternion.Concatenate(pose.Orientation, localToMenu);
            var position = Vector3.Transform(pose.Position - origin, localToMenu);
            float lengthSquared = rotation.LengthSquared();
            if (!float.IsFinite(lengthSquared) || lengthSquared < .000001f || !IsFiniteMenuControllerPosition(position)) continue;
            // Same LOCAL-to-anchor conversion as MenuViewProjection uses for the eyes.
            var model = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) *
                Matrix4x4.CreateTranslation(position);
            cache.UpdateNodeTransforms(sample.Value.NodePoses, model);
            int needed = count + cache.Parts.Count;
            if (needed > menuControllerSurfaces.Length)
                Array.Resize(ref menuControllerSurfaces, Math.Max(needed, menuControllerSurfaces.Length * 2));
            foreach (var part in cache.Parts)
                if (part.VisibilityNode < 0 || sample.Value.NodeVisibility[part.VisibilityNode])
                    menuControllerSurfaces[count++] = part.Surface with { Model = cache.NodeTransforms[part.Node] };
            // Use the hidden Frame grip mesh as a stencil for our own graphic, never with its atlas.
            if (sample.Value.BatteryLevel is { } level &&
                Array.IndexOf(sample.Value.NodeNames, "status") is int status && status >= 0 &&
                !sample.Value.NodeVisibility[status])
            {
                int texture = 0;
                foreach (var part in cache.Parts)
                    if (part.VisibilityNode == status)
                    {
                        if (texture == 0) texture = GetMenuBatteryTexture((int)MathF.Ceiling(level * 4));
                        if (texture == 0) break;
                        menuControllerSurfaces[count++] = part.Surface with
                        {
                            Model = cache.Nodes[part.Node].RestInModel * model, Texture = texture, Opaque = false,
                        };
                    }
            }
        }
        return menuControllerSurfaces.AsSpan(0, count);
    }

    private void LoadModel(MenuControllerCache cache, byte[] asset, string[] nodeNames)
    {
        bool complete = false;
        try
        {
            MenuControllerGlb.Upload(resources, cache, asset, nodeNames);
            complete = true;
        }
        finally
        {
            if (!complete) ReleaseMenuControllerModel(cache);
        }
    }

    public void Dispose()
    {
        foreach (var cache in menuControllerModels) ReleaseMenuControllerModel(cache);
        foreach (int texture in menuBatteryTextures)
            if (texture != 0) resources.DeleteTexture(texture);
        Array.Clear(menuBatteryTextures);
        menuControllerSurfaces = [];
    }

    private int GetMenuBatteryTexture(int lit)
    {
        if (menuBatteryTextures[lit] != 0) return menuBatteryTextures[lit];
        // Keep the same UV centers and radius, with finer sampling around each edge.
        const int scale = 4;
        const int size = 128 * scale, spacing = 12 * scale, radius = 15;
        const int yCenter = 121 * scale + scale / 2;
        var rgba = new byte[size * size * 4];
        for (int dot = 0; dot < 4; dot++)
        {
            int xCenter = size / 2 + scale / 2 + (2 * dot - 3) * (spacing / 2);
            var (red, green, blue) = dot >= lit ? (12, 12, 12) :
                lit == 1 ? (109, 16, 23) : (43, 119, 53);
            for (int y = -radius; y < radius; y++)
                for (int x = -radius; x < radius; x++)
                    if ((x + .5f) * (x + .5f) + (y + .5f) * (y + .5f) <= radius * radius)
                    {
                        int i = ((yCenter + y) * size + xCenter + x) * 4;
                        (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = ((byte)red, (byte)green, (byte)blue, 255);
                    }
        }
        int texture = resources.CreateTexture(size, size);
        try
        {
            resources.UploadTexture(texture, size, size, rgba);
            return menuBatteryTextures[lit] = texture;
        }
        finally
        {
            if (menuBatteryTextures[lit] == 0) resources.DeleteTexture(texture);
        }
    }

    private void ReleaseMenuControllerModel(MenuControllerCache cache)
    {
        foreach (var part in cache.Parts) resources.DeleteMesh(part.Surface.Mesh);
        foreach (int texture in cache.Textures) resources.DeleteTexture(texture);
        cache.Parts.Clear();
        cache.Nodes.Clear();
        cache.NodeTransforms = [];
        cache.Textures.Clear();
        cache.Asset = null;
    }

    private sealed class MenuControllerCache
    {
        public byte[]? Asset;
        public readonly List<(VulkanDevice.MenuSurface Surface, int Node, int VisibilityNode)> Parts = [];
        public readonly List<MenuControllerNode> Nodes = [];
        public Matrix4x4[] NodeTransforms = [];
        public readonly List<int> Textures = [];

        public void UpdateNodeTransforms(ReadOnlySpan<XrRuntime.XrGripPose?> poses, Matrix4x4 model)
        {
            for (int i = 0; i < Nodes.Count; i++)
            {
                var node = Nodes[i];
                // OpenXR replaces the authored local pose; descendants inherit that replacement.
                var local = node.RuntimeIndex >= 0 && poses[node.RuntimeIndex] is { } pose
                    ? Matrix4x4.CreateFromQuaternion(pose.Orientation) * Matrix4x4.CreateTranslation(pose.Position)
                    : node.RestLocal;
                NodeTransforms[i] = local * (node.Parent >= 0 ? NodeTransforms[node.Parent] : model);
            }
        }
    }

    private readonly record struct MenuControllerNode(int Parent, int RuntimeIndex, Matrix4x4 RestLocal, Matrix4x4 RestInModel);

    private static bool IsFiniteMenuControllerPosition(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    internal interface Resources
    {
        int CreateMesh(MeshUploadData data);
        void UploadMesh(int mesh, MeshUploadData data);
        void DeleteMesh(int mesh);
        int CreateTexture(int width, int height);
        void UploadTexture(int texture, int width, int height, byte[] rgba);
        void DeleteTexture(int texture);
    }

    private sealed class VulkanResources(VulkanDevice device) : Resources
    {
        public int CreateMesh(MeshUploadData data) => device.CreateEmptyMesh(
            data.VerticesCount * 3 * sizeof(float), 0, data.VerticesCount * 2 * sizeof(float), data.VerticesCount * 4,
            0, data.IndicesCount * sizeof(int), null, null, null, null, data.mode, staticDraw: true, ssbo: false);
        public void UploadMesh(int mesh, MeshUploadData data) => device.UpdateMesh(mesh, data);
        public void DeleteMesh(int mesh) => device.DeleteMesh(mesh);
        public int CreateTexture(int width, int height) => device.CreateTexture2D(width, height,
            TextureInternalFormat.Rgba8, TexturePixelFormat.Rgba, nint.Zero, generateMipmaps: false);
        public unsafe void UploadTexture(int texture, int width, int height, byte[] rgba)
        {
            fixed (byte* source = rgba)
                device.UploadTexture2D(texture, 0, 0, 0, width, height, TexturePixelFormat.Rgba, (nint)source);
        }
        public void DeleteTexture(int texture) => device.DeleteTexture(texture);
    }

    private sealed class InvalidControllerAssetException(string reason) : Exception(reason);

    // Narrow glTF 2.0 subset for runtime assets: one embedded buffer, rigid triangle lists,
    // and unlit base color. All traversal/expansion limits apply per hand.
    private sealed class MenuControllerGlb(Resources resources, MenuControllerCache cache, MenuControllerGlb.GlbJson root,
        ReadOnlyMemory<byte> binary, string[] runtimeNodeNames)
    {
        private const int MaxGlbBytes = 16 * 1024 * 1024, MaxJsonBytes = 2 * 1024 * 1024;
        private const int MaxNodes = 256, MaxParts = 128, MaxVertices = 250_000, MaxIndices = 750_000;
        private const int MaxImageSide = 2048, MaxTextureBytes = 32 * 1024 * 1024;
        private readonly Dictionary<(int Image, int MinAlpha), int> textures = [];
        private int vertices, indices, textureBytes, encodedTextureBytes;

        public static void Upload(Resources resources, MenuControllerCache cache, byte[] glb, string[] runtimeNodeNames)
        {
            if (glb.Length is < 28 or > MaxGlbBytes || U32(glb, 0) != 0x46546C67 ||
                U32(glb, 4) != 2 || U32(glb, 8) != glb.Length)
                throw Invalid("Invalid GLB 2.0 header or size.");

            int cursor = 12;
            var json = Chunk(glb, ref cursor, out uint kind);
            if (kind != 0x4E4F534A || json.Length > MaxJsonBytes) throw Invalid("Invalid GLB JSON chunk.");
            var bin = Chunk(glb, ref cursor, out kind);
            if (kind != 0x004E4942) throw Invalid("Missing GLB binary chunk.");
            while (cursor < glb.Length)
            {
                _ = Chunk(glb, ref cursor, out kind);
                if (kind is 0x4E4F534A or 0x004E4942) throw Invalid("Duplicate GLB chunk.");
            }

            using var document = ParseJson(json);
            var root = new GlbJson(document.RootElement);
            if (root.GetProperty("asset").GetProperty("version").GetString() != "2.0" ||
                (root.TryGetProperty("extensionsRequired", out var extensions) && extensions.GetArrayLength() > 0))
                throw Invalid("Unsupported glTF version or required extension.");
            var buffers = root.GetProperty("buffers");
            if (buffers.GetArrayLength() != 1 || buffers[0].TryGetProperty("uri", out _))
                throw Invalid("Controller GLB must use one embedded buffer.");
            int byteLength = buffers[0].GetProperty("byteLength").GetInt32();
            if (byteLength <= 0 || byteLength > bin.Length || bin.Length - byteLength > 3)
                throw Invalid("Invalid GLB buffer length.");
            new MenuControllerGlb(resources, cache, root, bin[..byteLength], runtimeNodeNames).UploadScene();
        }

        private void UploadScene()
        {
            var nodes = root.GetProperty("nodes");
            int nodeCount = nodes.GetArrayLength();
            if (nodeCount is < 1 or > MaxNodes) throw Invalid("Invalid controller node count.");
            var visited = new bool[nodeCount];
            if (root.TryGetProperty("scenes", out var scenes))
            {
                var scene = At(scenes, Int(root, "scene", 0));
                foreach (var node in scene.GetProperty("nodes").EnumerateArray())
                    Visit(node.GetInt32(), -1, 0, -1);
            }
            else
            {
                // glTF permits omitting scenes; in that case render the parentless nodes.
                var hasParent = new bool[nodeCount];
                foreach (var node in nodes.EnumerateArray())
                    if (node.TryGetProperty("children", out var children))
                        foreach (var child in children.EnumerateArray())
                        {
                            int i = child.GetInt32();
                            if ((uint)i >= nodeCount || hasParent[i]) throw Invalid("Invalid controller node graph.");
                            hasParent[i] = true;
                        }
                for (int i = 0; i < nodeCount; i++)
                    if (!hasParent[i]) Visit(i, -1, 0, -1);
                if (Array.IndexOf(visited, false) >= 0) throw Invalid("Cyclic controller node graph.");
            }
            if (cache.Parts.Count == 0) throw Invalid("Controller scene contains no triangles.");
            cache.NodeTransforms = new Matrix4x4[cache.Nodes.Count];

            void Visit(int index, int parent, int depth, int visibilityNode)
            {
                if ((uint)index >= nodeCount || visited[index] || depth >= 64)
                    throw Invalid("Invalid, cyclic or overly deep controller node graph.");
                visited[index] = true;
                var node = nodes[index];
                if (node.TryGetProperty("skin", out _)) throw Invalid("Skinned controllers are not supported.");
                int runtimeIndex = node.TryGetProperty("name", out var name)
                    ? Array.IndexOf(runtimeNodeNames, name.GetString()) : -1;
                if (runtimeIndex >= 0) visibilityNode = runtimeIndex;
                // OpenXR reports hidden animatable ancestors transitively.
                var local = NodeTransform(node);
                var rest = parent < 0 ? local : local * cache.Nodes[parent].RestInModel;
                int nodeIndex = cache.Nodes.Count;
                cache.Nodes.Add(new(parent, runtimeIndex, local, rest));
                if (node.TryGetProperty("mesh", out var mesh))
                    foreach (var primitive in Get("meshes", mesh.GetInt32()).GetProperty("primitives").EnumerateArray())
                        UploadPrimitive(primitive, rest, nodeIndex, visibilityNode);
                if (node.TryGetProperty("children", out var children))
                    foreach (var child in children.EnumerateArray())
                        Visit(child.GetInt32(), nodeIndex, depth + 1, visibilityNode);
            }
        }

        private void UploadPrimitive(GlbJson primitive, Matrix4x4 rest, int nodeIndex, int visibilityNode)
        {
            if (cache.Parts.Count >= MaxParts || Int(primitive, "mode", 4) != 4 ||
                primitive.TryGetProperty("targets", out _))
                throw Invalid("Unsupported controller primitive or too many primitives.");
            var attributes = primitive.GetProperty("attributes");
            var pos = ReadAccessor(attributes.GetProperty("POSITION").GetInt32(), "VEC3", 3);
            if (pos.Component != 5126 || pos.Normalized || pos.Count > MaxVertices - vertices)
                throw Invalid("Unsupported controller positions or too many vertices.");
            vertices += pos.Count;

            var (color, image, texCoord, minAlpha) = Material(primitive);
            var uv = new float[pos.Count * 2];
            if (image >= 0)
            {
                var tex = ReadAccessor(attributes.GetProperty($"TEXCOORD_{texCoord}").GetInt32(), "VEC2", 2);
                if (tex.Count != pos.Count || (tex.Component == 5126 ? tex.Normalized :
                    tex.Component is not (5121 or 5123) || !tex.Normalized))
                    throw Invalid("Invalid controller texture coordinates.");
                for (int i = 0; i < uv.Length; i++)
                {
                    var value = tex.Element(i / 2)[((i % 2) * tex.ComponentSize)..];
                    uv[i] = tex.Component switch { 5121 => value[0] / 255f, 5123 => U16(value) / 65535f, _ => F32(value) };
                    if (!float.IsFinite(uv[i])) throw Invalid("Non-finite controller texture coordinate.");
                }
            }

            bool indexed = primitive.TryGetProperty("indices", out var indexAccessor);
            var elements = indexed ? ReadAccessor(indexAccessor.GetInt32(), "SCALAR", 1) : default;
            int indexCount = indexed ? elements.Count : pos.Count;
            if (indexCount % 3 != 0 || indexCount > MaxIndices - indices ||
                (indexed && (elements.Component is not (5121 or 5123 or 5125) || elements.Normalized ||
                    elements.Stride != elements.ComponentSize)))
                throw Invalid("Invalid controller triangle indices.");
            indices += indexCount;
            var triangles = new int[indexCount];
            for (int i = 0; i < triangles.Length; i++)
            {
                uint index = indexed ? elements.Index(i) : (uint)i;
                if (index >= pos.Count) throw Invalid("Controller triangle index outside vertex range.");
                triangles[i] = (int)index;
            }

            var xyz = new float[pos.Count * 3];
            var rgba = new byte[pos.Count * 4];
            for (int i = 0; i < pos.Count; i++)
            {
                var p = pos.Element(i);
                var v = new Vector3(F32(p), F32(p[4..]), F32(p[8..]));
                var restPosition = Vector3.Transform(v, rest);
                if (!IsFiniteMenuControllerPosition(v) || !IsFiniteMenuControllerPosition(restPosition) ||
                    restPosition.LengthSquared() > 100 * 100)
                    throw Invalid("Invalid controller position after node transform.");
                (xyz[i * 3], xyz[i * 3 + 1], xyz[i * 3 + 2]) = (v.X, v.Y, v.Z);
                (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = color;
            }

            int texture = Texture(image, minAlpha);
            var upload = new MeshUploadData
            {
                VerticesCount = pos.Count, IndicesCount = indexCount, xyz = xyz, Uv = uv, Rgba = rgba, Indices = triangles,
            };
            // Record ownership before uploading so the caller can roll back a partial model.
            int mesh = resources.CreateMesh(upload);
            cache.Parts.Add((new(mesh, texture, Opaque: minAlpha == 0), nodeIndex, visibilityNode));
            resources.UploadMesh(mesh, upload);
        }

        private ((byte R, byte G, byte B, byte A) Color, int Image, int TexCoord, int MinAlpha) Material(GlbJson primitive)
        {
            Span<float> factor = stackalloc float[4];
            factor.Fill(1);
            int image = -1, texCoord = 0, minAlpha = 0;
            if (primitive.TryGetProperty("material", out var materialIndex))
            {
                var material = Get("materials", materialIndex.GetInt32());
                if (material.TryGetProperty("pbrMetallicRoughness", out var pbr))
                {
                    if (pbr.TryGetProperty("baseColorFactor", out var value)) Floats(value, factor);
                    foreach (float component in factor)
                        if (component is < 0 or > 1) throw Invalid("Invalid controller base color factor.");
                    if (pbr.TryGetProperty("baseColorTexture", out var info))
                    {
                        texCoord = Int(info, "texCoord", 0);
                        image = Get("textures", info.GetProperty("index").GetInt32()).GetProperty("source").GetInt32();
                        if (image < 0 || texCoord < 0) throw Invalid("Invalid controller base color texture.");
                    }
                }
                string? mode = material.TryGetProperty("alphaMode", out var alpha) ? alpha.GetString() : "OPAQUE";
                // The menu shader can only discard at a fixed threshold. Precompute cutout alpha.
                float cutoff = mode switch
                {
                    "OPAQUE" => 0,
                    "MASK" => material.TryGetProperty("alphaCutoff", out var cut) ? cut.GetSingle() : .5f,
                    "BLEND" => .5f,
                    _ => throw Invalid("Unsupported controller alpha mode."),
                };
                if (!float.IsFinite(cutoff) || cutoff < 0) throw Invalid("Invalid controller alpha cutoff.");
                if (cutoff > 0)
                    minAlpha = cutoff > factor[3] ? 256 : (int)MathF.Ceiling(cutoff / factor[3] * 255);
            }
            return ((ColorByte(factor[0]), ColorByte(factor[1]), ColorByte(factor[2]), 255), image, texCoord, minAlpha);
        }

        private unsafe int Texture(int image, int minAlpha)
        {
            if (textures.TryGetValue((image, minAlpha), out int texture)) return texture;
            int width = 1, height = 1;
            byte[] pixels;
            if (image < 0)
            {
                ChargeTexture(sizeof(uint));
                pixels = [255, 255, 255, 255];
            }
            else
            {
                var definition = Get("images", image);
                var format = definition.GetProperty("mimeType").GetString() switch
                {
                    "image/png" => SKEncodedImageFormat.Png,
                    "image/jpeg" => SKEncodedImageFormat.Jpeg,
                    _ => throw Invalid("Controller texture must be PNG or JPEG."),
                };
                if (definition.TryGetProperty("uri", out _)) throw Invalid("External controller texture.");
                var (data, stride) = View(definition.GetProperty("bufferView").GetInt32());
                if (stride != 0) throw Invalid("Interleaved controller image.");
                if (data.Length > MaxTextureBytes - encodedTextureBytes)
                    throw Invalid("Controller encoded texture budget exceeded.");
                encodedTextureBytes += data.Length;
                using var encoded = SKData.CreateCopy(data.ToArray());
                using var codec = SKCodec.Create(encoded);
                if (codec is null || codec.EncodedFormat != format) throw Invalid("Invalid controller texture.");
                (width, height) = (codec.Info.Width, codec.Info.Height);
                if (width is < 1 or > MaxImageSide || height is < 1 or > MaxImageSide)
                    throw Invalid("Controller texture dimensions outside limits.");
                int bytes = width * height * 4;
                ChargeTexture(bytes);
                pixels = new byte[bytes];
                var alpha = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
                var info = new SKImageInfo(width, height, SKColorType.Rgba8888, alpha);
                fixed (byte* destination = pixels)
                    if (codec.GetPixels(info, (nint)destination) != SKCodecResult.Success)
                        throw Invalid("Controller texture decode failed.");
            }
            if (minAlpha != 0)
                for (int i = 3; i < pixels.Length; i += 4)
                    pixels[i] = pixels[i] >= minAlpha ? (byte)255 : (byte)0;
            texture = resources.CreateTexture(width, height);
            cache.Textures.Add(texture);
            resources.UploadTexture(texture, width, height, pixels);
            textures.Add((image, minAlpha), texture);
            return texture;
        }

        private void ChargeTexture(int bytes)
        {
            if (bytes > MaxTextureBytes - textureBytes) throw Invalid("Controller texture budget exceeded.");
            textureBytes += bytes;
        }

        private Accessor ReadAccessor(int index, string type, int components)
        {
            var accessor = Get("accessors", index);
            if (accessor.GetProperty("type").GetString() != type || accessor.TryGetProperty("sparse", out _))
                throw Invalid("Invalid or sparse controller accessor.");
            int component = accessor.GetProperty("componentType").GetInt32();
            int size = component switch
            {
                5121 => 1, 5123 => 2, 5125 or 5126 => 4,
                _ => throw Invalid("Unsupported controller accessor component type."),
            };
            var (data, stride) = View(accessor.GetProperty("bufferView").GetInt32());
            int offset = Int(accessor, "byteOffset", 0);
            int count = accessor.GetProperty("count").GetInt32();
            int packed = components * size;
            if (stride == 0) stride = packed;
            if (offset < 0 || offset % size != 0 || count <= 0 || stride < packed || stride % size != 0 ||
                offset + (long)(count - 1) * stride + packed > data.Length)
                throw Invalid("Controller accessor exceeds its buffer view.");
            bool normalized = accessor.TryGetProperty("normalized", out var flag) && flag.GetBoolean();
            return new(data[offset..], count, stride, component, size, normalized);
        }

        private (ReadOnlyMemory<byte> Data, int Stride) View(int index)
        {
            var view = Get("bufferViews", index);
            int offset = Int(view, "byteOffset", 0);
            int length = view.GetProperty("byteLength").GetInt32();
            int stride = Int(view, "byteStride", 0);
            if (view.GetProperty("buffer").GetInt32() != 0 || offset < 0 || length <= 0 ||
                (long)offset + length > binary.Length || (stride != 0 && (stride is < 4 or > 252 || stride % 4 != 0)))
                throw Invalid("Invalid controller buffer view.");
            return (binary.Slice(offset, length), stride);
        }

        private readonly record struct Accessor(ReadOnlyMemory<byte> Data, int Count, int Stride,
            int Component, int ComponentSize, bool Normalized)
        {
            public ReadOnlySpan<byte> Element(int index) => Data.Span[(index * Stride)..];
            public uint Index(int index) => Component switch
            {
                5121 => Element(index)[0], 5123 => U16(Element(index)), _ => U32(Element(index), 0),
            };
        }

        private static Matrix4x4 NodeTransform(GlbJson node)
        {
            Span<float> m = stackalloc float[16];
            if (node.TryGetProperty("matrix", out var matrix))
            {
                Floats(matrix, m);
                if (m[3] != 0 || m[7] != 0 || m[11] != 0 || m[15] != 1)
                    throw Invalid("Non-affine controller node matrix.");
                // glTF's column-major order maps directly to System.Numerics' row-vector matrix.
                return new(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
                    m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
            }
            var scale = Vector3.One;
            var translation = Vector3.Zero;
            var rotation = Quaternion.Identity;
            if (node.TryGetProperty("scale", out var s))
            {
                Floats(s, m[..3]);
                scale = new(m[0], m[1], m[2]);
            }
            if (node.TryGetProperty("translation", out var t))
            {
                Floats(t, m[..3]);
                translation = new(m[0], m[1], m[2]);
            }
            if (node.TryGetProperty("rotation", out var r))
            {
                Floats(r, m[..4]);
                rotation = new(m[0], m[1], m[2], m[3]);
                float norm = rotation.LengthSquared();
                if (!float.IsFinite(norm) || norm < .000001f) throw Invalid("Invalid controller node rotation.");
                rotation = Quaternion.Normalize(rotation);
            }
            return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) *
                Matrix4x4.CreateTranslation(translation);
        }

        private GlbJson Get(string table, int index) => At(root.GetProperty(table), index);
        private static GlbJson At(GlbJson array, int index) => (uint)index < array.GetArrayLength()
            ? array[index] : throw Invalid("Controller glTF index outside array.");
        private static int Int(GlbJson item, string property, int fallback) =>
            item.TryGetProperty(property, out var value) ? value.GetInt32() : fallback;

        private static void Floats(GlbJson array, Span<float> values)
        {
            if (array.GetArrayLength() != values.Length) throw Invalid("Invalid controller glTF vector length.");
            int i = 0;
            foreach (var item in array.EnumerateArray())
            {
                float value = item.GetSingle();
                if (!float.IsFinite(value)) throw Invalid("Non-finite controller glTF number.");
                values[i++] = value;
            }
        }

        private static ReadOnlyMemory<byte> Chunk(byte[] glb, ref int cursor, out uint kind)
        {
            if (glb.Length - cursor < 8) throw Invalid("Truncated GLB chunk header.");
            uint size = U32(glb, cursor);
            kind = U32(glb, cursor + 4);
            cursor += 8;
            if (size % 4 != 0 || size > glb.Length - cursor) throw Invalid("Invalid GLB chunk size.");
            var data = glb.AsMemory(cursor, (int)size);
            cursor += (int)size;
            return data;
        }

        private static ushort U16(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt16LittleEndian(value);
        private static uint U32(ReadOnlySpan<byte> value, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(value[offset..]);
        private static float F32(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadSingleLittleEndian(value);
        private static byte ColorByte(float value) => (byte)MathF.Round(value * 255);
        private static InvalidControllerAssetException Invalid(string message) => new(message);

        private static JsonDocument ParseJson(ReadOnlyMemory<byte> bytes)
        {
            try { return JsonDocument.Parse(bytes); }
            catch (JsonException error)
            {
                throw Invalid($"Malformed GLB JSON at line {error.LineNumber}, byte {error.BytePositionInLine}.");
            }
        }

        public readonly record struct GlbJson(JsonElement Element)
        {
            public bool TryGetProperty(string name, out GlbJson value)
            {
                Require(JsonValueKind.Object);
                bool found = Element.TryGetProperty(name, out var property);
                value = new(property);
                return found;
            }
            public GlbJson GetProperty(string name) => TryGetProperty(name, out var value)
                ? value : throw Invalid($"Missing controller glTF property '{name}'.");
            public int GetArrayLength()
            {
                Require(JsonValueKind.Array);
                return Element.GetArrayLength();
            }
            public GlbJson this[int index] => new(Element[index]);
            public IEnumerable<GlbJson> EnumerateArray()
            {
                Require(JsonValueKind.Array);
                foreach (var value in Element.EnumerateArray()) yield return new(value);
            }
            public string? GetString()
            {
                if (Element.ValueKind == JsonValueKind.Null) return null;
                Require(JsonValueKind.String);
                return Element.GetString();
            }
            public bool GetBoolean() => Element.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Invalid("Expected a controller glTF boolean."),
            };
            public int GetInt32()
            {
                Require(JsonValueKind.Number);
                return Element.TryGetInt32(out int value) ? value : throw Invalid("Invalid controller glTF integer.");
            }
            public float GetSingle()
            {
                Require(JsonValueKind.Number);
                return Element.TryGetSingle(out float value) ? value : throw Invalid("Invalid controller glTF number.");
            }
            private void Require(JsonValueKind kind)
            {
                if (Element.ValueKind != kind) throw Invalid($"Expected controller glTF {kind}; found {Element.ValueKind}.");
            }
        }
    }
}
