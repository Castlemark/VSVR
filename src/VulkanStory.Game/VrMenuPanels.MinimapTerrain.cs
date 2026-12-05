using System.Numerics;
using Vintagestory.API.Client;
using static VulkanStory.Render.Vulkan.VulkanDevice;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private int minimapTerrainMesh;
    private (VrMenuPanelGeometry, Vector4, PixelRect, (int, int), int) minimapTerrainKey;

    private MenuSurface WithMinimapTerrain(MenuSurface surface, VrMenuPanelGeometry panel, GuiDialog dialog,
        Vector4 viewport, PixelRect crop, (int Width, int Height) extent, ICoreClientAPI api,
        VrMapHeightCapture? heights, Func<int, int, ushort[]?>? fixture)
    {
        if (MapHeight <= 0 || viewport.X < crop.Left || viewport.Y < crop.Top ||
            viewport.Z > crop.Right || viewport.W > crop.Bottom ||
            viewport.Z <= viewport.X || viewport.W <= viewport.Y) return surface;
        int segments = DepthSettings.VrHighResolutionMapMesh
            ? VrPanelRelief.HighResolutionMapSegments : VrPanelRelief.MapSegments;
        if (SampleMapElevation(dialog, api.World.BlockAccessor, api.World.SeaLevel, heights, segments,
            fixture, trackMissingEdges: true) is not { } elevation) return surface;
        var textureBounds = elevation.Bounds;
        var cropOrigin = new Vector2(crop.Left, crop.Top);
        var cropSize = new Vector2(crop.Right - crop.Left, crop.Bottom - crop.Top);
        var textureSize = new Vector2(extent.Width, extent.Height);
        var uvScale = cropSize / textureSize;
        var textureRect = viewport / new Vector4(textureSize, textureSize.X, textureSize.Y);
        var key = (panel, viewport, crop, extent, segments);
        if (minimapTerrainMesh == 0 || minimapTerrainKey != key)
        {
            var min = (new Vector2(viewport.X, viewport.Y) - cropOrigin) / cropSize;
            var max = (new Vector2(viewport.Z, viewport.W) - cropOrigin) / cropSize;
            var layout = new VrPanelRelief([], 0, 0, new(min, max.X, max.Y));
            var geometry = panel;
            if (panel.Shape == VrMenuPanelShape.Cylinder)
            {
                // The relief grid is authored at zero depth. Preserve the cylinder's arc when offsetting it.
                float radius = panel.CurveRadius - panel.SurfaceOffset;
                geometry = panel with { CurveRadius = radius, Width = panel.Width * radius / panel.CurveRadius,
                    ExplicitHeight = panel.Height };
            }
            var mesh = layout.Mesh(geometry, VrControlDepth.Flat, shelf: false, mapPhase: new Vector2(.5f),
                mapSegments: segments);
            if (panel.Shape == VrMenuPanelShape.Flat && panel.SurfaceOffset != 0)
            {
                var positions = mesh.xyz!;
                for (int z = 2; z < positions.Length; z += 3) positions[z] += panel.SurfaceOffset;
            }
            var uv = mesh.Uv!;
            var offset = new Vector2(crop.Left / (float)extent.Width, 1 - crop.Bottom / (float)extent.Height);
            for (int i = 0; i < uv.Length; i += 2)
            {
                uv[i] = offset.X + uv[i] * uvScale.X;
                uv[i + 1] = offset.Y + uv[i + 1] * uvScale.Y;
            }
            int next = Device.CreateMesh(mesh, staticDraw: true);
            ReleaseMinimapTerrain();
            minimapTerrainMesh = next;
            minimapTerrainKey = key;
        }
        // Grid shifting preserves a maximum per-axis triangle span of one cell. Add one texel
        // to reach a missing sample center and one for the filtered distance texture footprint.
        float band = MathF.Max(textureBounds.Z - textureBounds.X, textureBounds.W - textureBounds.Y) *
            ElevationSamples / segments + 2;
        var field = MapHeightField(panel, textureRect, elevation.Texture, textureBounds, elevation.Phase, segments, uvScale);
        // A rotated sample grid cannot use the north-up mesh's per-axis world alignment.
        if (surface.MapSampling.HasValue) field = field with { ProbeGridShift = default };
        return surface with { Mesh = minimapTerrainMesh, HeightField = field with { MissingElevationBand = band } };
    }

    private void ReleaseMinimapTerrain()
    {
        if (minimapTerrainMesh != 0) Device.DeleteMesh(minimapTerrainMesh);
        minimapTerrainMesh = 0;
    }
}
