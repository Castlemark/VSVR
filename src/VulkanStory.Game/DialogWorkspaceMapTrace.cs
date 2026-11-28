using System.Numerics;
using HarmonyLib;
using Vintagestory.GameContent;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal static class DialogWorkspaceMapTrace
{
    private static GuiElementMap? target;
    private static (double X1, double Z1, double X2, double Z2)? drawView, heightView, heightGrid;
    private static (double X, double Y, double Width, double Height) drawRect;
    private static int heightTexture;
    internal static bool Active => target != null;
    internal static (double FillMs, double UploadMs, double SnapshotMs, double AgeMs) TextureTiming { get; private set; }
    private static readonly VulkanDevice.MenuSurface?[] eyes = new VulkanDevice.MenuSurface?[2];
    internal static (double X1, double Z1, double X2, double Z2)? DrawView => drawView;
    internal static (double X1, double Z1, double X2, double Z2)? HeightGrid => heightGrid;

    internal static void Install() =>
        new Harmony("vulkanstory.harness.map-pan").Patch(
            AccessTools.DeclaredMethod(typeof(GuiElementMap), nameof(GuiElementMap.RenderInteractiveElements)),
            prefix: new HarmonyMethod(typeof(DialogWorkspaceMapTrace), nameof(RecordDraw)));

    internal static void Begin(GuiElementMap map)
    {
        target = map;
        drawView = heightView = heightGrid = null;
        heightTexture = 0;
        TextureTiming = default;
        Array.Clear(eyes);
    }

    internal static void RecordDraw(GuiElementMap __instance)
    {
        if (!ReferenceEquals(target, __instance)) return;
        var view = __instance.CurrentBlockViewBounds;
        var bounds = __instance.Bounds;
        drawView = (view.X1, view.Z1, view.X2, view.Z2);
        drawRect = (bounds.renderX, bounds.renderY, bounds.InnerWidth, bounds.InnerHeight);
    }

    internal static void RecordHeight((double X1, double Z1, double X2, double Z2) view, int texture,
        double fillMs, double uploadMs, double snapshotMs = 0, double ageMs = 0,
        (double X1, double Z1, double X2, double Z2)? grid = null)
    {
        if (target == null) return;
        heightView = view;
        heightGrid = grid;
        heightTexture = texture;
        TextureTiming = (fillMs, uploadMs, snapshotMs, ageMs);
    }

    internal static void RecordEye(int eye, ReadOnlySpan<VulkanDevice.MenuSurface> panels)
    {
        if (target == null) return;
        foreach (var panel in panels)
            if (panel.HeightField != null) eyes[eye] = panel;
    }

    internal static (double X, double Z, double WorldError, double PixelError, bool SameEyes) Finish((int Width, int Height) extent)
    {
        target = null;
        if (drawView is not { } draw || heightView is not { } height ||
            eyes[0] is not { HeightField: { } left } || eyes[1] is not { HeightField: { } right })
            throw new InvalidOperationException("[DEBUG-map-pan] Missing terrain draw, height texture, or stereo projection.");
        double worldError = Math.Max(Math.Max(Math.Abs(draw.X1 - height.X1), Math.Abs(draw.Z1 - height.Z1)),
            Math.Max(Math.Abs(draw.X2 - height.X2), Math.Abs(draw.Z2 - height.Z2)));
        if (heightGrid is { } grid)
        {
            if (left.ProbeTextureBounds is not { } transform)
                throw new InvalidOperationException("[DEBUG-map-pan] Missing world-to-height-texture mapping.");
            worldError = Math.Max(worldError, Math.Max(
                Math.Max(Math.Abs(draw.X1 - double.Lerp(grid.X1, grid.X2, transform.X)),
                    Math.Abs(draw.X2 - double.Lerp(grid.X1, grid.X2, transform.Z))),
                Math.Max(Math.Abs(draw.Z1 - double.Lerp(grid.Z2, grid.Z1, transform.W)),
                    Math.Abs(draw.Z2 - double.Lerp(grid.Z2, grid.Z1, transform.Y)))));
        }
        Vector4 uv = left.Bounds;
        double pixelError = Math.Max(Math.Max(Math.Abs(uv.X * extent.Width - drawRect.X),
            Math.Abs((1 - uv.W) * extent.Height - drawRect.Y)),
            Math.Max(Math.Abs(uv.Z * extent.Width - (drawRect.X + drawRect.Width)),
                Math.Abs((1 - uv.Y) * extent.Height - (drawRect.Y + drawRect.Height))));
        return (draw.X1, draw.Z1, worldError, pixelError,
            left == right && left.Texture == heightTexture && eyes[0] == eyes[1]);
    }
}
