using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrControllerVisualsTests
{
    [Fact]
    public void RejectedAssetReleasesPartialUploadAndOtherHandAndReplacementStillDraw()
    {
        var gpu = new Resources();
        List<string> warnings = [];
        using var visuals = new VrControllerVisuals(gpu, warnings.Add);
        var invalid = Sample(Triangle(""", {"mode": 1}"""));
        var right = Sample(Triangle());
        var anchor = (Vector3.Zero, Quaternion.Identity);

        Assert.Equal(1, visuals.Build((invalid, right), anchor).Length);
        Assert.Single(gpu.Meshes);
        Assert.Single(gpu.Textures);
        Assert.Equal(1, gpu.DeletedMeshes);
        Assert.Equal(1, gpu.DeletedTextures);
        Assert.Contains("left hand", Assert.Single(warnings));
        Assert.Equal(1, visuals.Build((invalid, right), anchor).Length);
        Assert.Equal(1, gpu.DeletedMeshes);
        Assert.Single(warnings);

        Assert.Equal(2, visuals.Build((Sample(Triangle()), right), anchor).Length);
        visuals.Dispose();
        Assert.Empty(gpu.Meshes);
        Assert.Empty(gpu.Textures);
    }

    [Fact]
    public void RendererFailureReleasesPartialUploadAndStillPropagates()
    {
        var fault = new InvalidOperationException("GPU upload failed");
        var gpu = new Resources { MeshUploadFault = fault };
        List<string> warnings = [];
        using var visuals = new VrControllerVisuals(gpu, warnings.Add);
        var model = Sample(Triangle());

        var thrown = Assert.Throws<InvalidOperationException>(() =>
        {
            visuals.Build((model, null), (Vector3.Zero, Quaternion.Identity));
        });
        Assert.Same(fault, thrown);
        Assert.Empty(gpu.Meshes);
        Assert.Empty(gpu.Textures);
        Assert.Empty(warnings);
        gpu.MeshUploadFault = null;
        Assert.Equal(1, visuals.Build((model, null), (Vector3.Zero, Quaternion.Identity)).Length);
    }

    [Fact]
    public void MalformedJsonShapeWarnsOnlyOnceForTheSameAsset()
    {
        var gpu = new Resources();
        List<string> warnings = [];
        using var visuals = new VrControllerVisuals(gpu, warnings.Add);
        var model = Sample(Glb("""{"asset": []}"""));
        Assert.Equal(0, visuals.Build((model, model), (Vector3.Zero, Quaternion.Identity)).Length);
        Assert.Contains("expected controller glTF object", Assert.Single(warnings), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(gpu.Meshes);
    }

    private static XrRuntime.XrMenuControllerModel Sample(byte[] bytes) =>
        new(bytes, new(Vector3.Zero, Quaternion.Identity), [], [], [], null);

    private static byte[] Triangle(string extra = "") => Glb($$$"""
        {"asset":{"version":"2.0"},"buffers":[{"byteLength":36}],
        "bufferViews":[{"buffer":0,"byteLength":36}],
        "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"}],
        "nodes":[{"mesh":0}],"meshes":[{"primitives":[{"attributes":{"POSITION":0}}{{{extra}}}]}]}
        """);

    private static byte[] Glb(string json)
    {
        byte[] text = Encoding.UTF8.GetBytes(json);
        int paddedLength = (text.Length + 3) & ~3;
        var data = new byte[28 + paddedLength + 36];
        Write(0, 0x46546C67);
        Write(4, 2);
        Write(8, (uint)data.Length);
        Write(12, (uint)paddedLength);
        Write(16, 0x4E4F534A);
        text.CopyTo(data, 20);
        data.AsSpan(20 + text.Length, paddedLength - text.Length).Fill((byte)' ');
        Write(20 + paddedLength, 36);
        Write(24 + paddedLength, 0x004E4942);
        Write(28 + paddedLength + 12, 0x3F800000);
        Write(28 + paddedLength + 28, 0x3F800000);
        return data;

        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }

    private sealed class Resources : VrControllerVisuals.Resources
    {
        private int next;
        public readonly HashSet<int> Meshes = [];
        public readonly HashSet<int> Textures = [];
        public int DeletedMeshes, DeletedTextures;
        public InvalidOperationException? MeshUploadFault;
        public int CreateMesh(MeshUploadData data) => Create(Meshes);
        public int CreateTexture(int width, int height) => Create(Textures);
        public void UploadMesh(int mesh, MeshUploadData data)
        {
            Assert.Contains(mesh, Meshes);
            if (MeshUploadFault is { } fault) throw fault;
        }
        public void UploadTexture(int texture, int width, int height, byte[] rgba) => Assert.Contains(texture, Textures);
        public void DeleteMesh(int mesh) { Assert.True(Meshes.Remove(mesh)); DeletedMeshes++; }
        public void DeleteTexture(int texture) { Assert.True(Textures.Remove(texture)); DeletedTextures++; }
        private int Create(HashSet<int> ids)
        {
            ids.Add(++next);
            return next;
        }
    }
}
