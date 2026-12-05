using System.Numerics;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    internal readonly record struct AimPrompt(int Texture, Vector3 Point, PixelRect Crop, (int Width, int Height) Extent,
        bool IsBlock);
    private readonly VulkanDevice.MenuSurface[] aimSurfaces = new VulkanDevice.MenuSurface[3];
    private readonly AimQuad aimInfoQuad = new(), aimHelpQuad = new();

    private sealed class AimQuad
    {
        internal int Mesh;
        internal (PixelRect Crop, (int Width, int Height) Extent) Key;
    }

    private int PromptQuad(AimPrompt prompt, AimQuad quad)
    {
        var key = (prompt.Crop, prompt.Extent);
        if (quad.Mesh != 0 && quad.Key == key) return quad.Mesh;
        var (rect, (width, height)) = key;
        var min = new Vector2(rect.Left / (float)width, rect.Top / (float)height);
        var max = new Vector2(rect.Right / (float)width, rect.Bottom / (float)height);
        int mesh = CreateAimQuad(min, max);
        ReleaseAimQuad(quad);
        quad.Mesh = mesh;
        quad.Key = key;
        return mesh;
    }

    private int CreateAimQuad(Vector2 sourceMin, Vector2 sourceMax)
    {
        var quad = new VrReliefMesh();
        quad.Face(sourceMin, sourceMax, uv =>
        {
            var local = (uv - sourceMin) / (sourceMax - sourceMin);
            return new(local.X - .5f, .5f - local.Y, 0);
        }, byte.MaxValue);
        return Device.CreateMesh(quad.Build(), staticDraw: true);
    }

    private void ReleaseAimQuad(AimQuad quad)
    {
        if (quad.Mesh != 0) Device.DeleteMesh(quad.Mesh);
        quad.Mesh = 0;
    }
}
