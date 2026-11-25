using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal enum VrMenuPanelShape { Cylinder, Flat }
internal enum VrMenuPanelAnchor { RuntimeMenu, OnOpen }

internal readonly record struct VrMenuPanelLayout(
    VrMenuPanelShape Shape, float Width, float Distance, VrMenuPanelAnchor Anchor,
    float? Height = null, float Radius = XrRuntime.MenuPanelRadius, float X = 0, float Y = 0)
{
    internal VrMenuPanelGeometry Place((Vector3 Position, Quaternion Heading) anchor, (int Width, int Height) extent)
    {
        float baseDistance = Shape == VrMenuPanelShape.Cylinder ? Radius : XrRuntime.MenuPanelRadius;
        return new(anchor, extent, new(X, Y, baseDistance - Distance), Shape, Width, Height, Radius);
    }
}

internal sealed record VrWorldDialogPanel(
    Type DialogType, string ComposerName, VrMenuPanelLayout Layout, IReadOnlyList<string>? ButtonActions = null);

internal sealed class VrMenuPanelCatalog(
    VrMenuPanelLayout frontEnd, IReadOnlyList<VrWorldDialogPanel> dialogs,
    IReadOnlyDictionary<Type, VrMenuPanelLayout>? screens = null)
{
    internal static readonly VrMenuPanelLayout DefaultFrontEnd = new(
        VrMenuPanelShape.Cylinder, XrRuntime.MenuPanelArcWidth, XrRuntime.MenuPanelRadius, VrMenuPanelAnchor.RuntimeMenu);
    internal static readonly Type EscapeDialog = AccessTools.TypeByName("Vintagestory.Client.NoObf.GuiDialogEscapeMenu");
    internal static VrMenuPanelCatalog Stock { get; } = new(DefaultFrontEnd,
        [new(EscapeDialog, "escapemenu", DefaultFrontEnd with { Distance = 1, Anchor = VrMenuPanelAnchor.OnOpen },
            ["OnBackToGame", "OnLeaveWorld"])]);

    internal VrMenuPanelLayout ForScreen(Type type) =>
        screens != null && screens.TryGetValue(type, out var layout) ? layout : frontEnd;

    internal VrWorldDialogPanel? ForDialog(Type type)
    {
        foreach (var panel in dialogs)
            if (panel.DialogType == type) return panel;
        return null;
    }

    internal IEnumerable<(MethodInfo Target, string Hook)> DialogHooks()
    {
        foreach (var panel in dialogs)
        {
            Type type = panel.DialogType ?? throw new InvalidOperationException("Stock VR dialog type was not found.");
            yield return (AccessTools.Method(type, nameof(GuiDialog.OnRenderGUI), [typeof(float)]), nameof(VrWorldDialogHooks.Begin));
            yield return (AccessTools.Method(type, nameof(GuiDialog.OnGuiClosed), []), nameof(VrWorldDialogHooks.Close));
            yield return (AccessTools.Method(type, nameof(GuiDialog.Dispose), []), nameof(VrWorldDialogHooks.Close));
        }
    }
}
