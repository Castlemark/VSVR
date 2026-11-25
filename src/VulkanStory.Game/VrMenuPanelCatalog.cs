using System.Numerics;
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

internal sealed class VrMenuPanelCatalog(
    VrMenuPanelLayout frontEnd,
    IReadOnlyDictionary<Type, VrMenuPanelLayout>? screens = null)
{
    internal static readonly VrMenuPanelLayout DefaultFrontEnd = new(
        VrMenuPanelShape.Cylinder, XrRuntime.MenuPanelArcWidth, XrRuntime.MenuPanelRadius, VrMenuPanelAnchor.RuntimeMenu);
    internal static VrMenuPanelCatalog Stock { get; } = new(DefaultFrontEnd);

    internal VrMenuPanelLayout ForScreen(Type type) =>
        screens != null && screens.TryGetValue(type, out var layout) ? layout : frontEnd;

}
