using System.Numerics;
using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private RaisedControl? frontEndRaised, worldRaised;
    private readonly record struct RaisedControl(GuiElement Widget, GuiComposer Owner, GuiDialog? Dialog,
        ControlFace Face, VrMenuCellCapture.Part? CellPart = null)
    {
        internal VrMenuPanelGeometry Geometry => Face.Geometry;
        internal ControlPose Pose => Face.Pose;
        internal bool Shelf => Face.Shelf;
    }

    private RaisedControl? RememberRaised(GuiElement widget, IEnumerable<GuiComposer?> sections, GuiDialog? dialog,
        ControlFace face) =>
        VrControlCapture.FindOwner(sections, widget) is { } owner
            ? new(widget, owner, dialog, face) : null;

    private GameInputBridge.MenuRay? UpdateMenuPointer(GameInputBridge.MenuTarget target,
        (Vector3 Position, Quaternion Orientation)? aim, VrMenuPanelGeometry panel, float? trigger,
        bool? bumper = null, float? scroll = null, float delta = 0, bool? mappedPrimary = null)
    {
        // Dispatch against the last presented pose; the current pose is built after stock input.
        var raised = target.World == null ? frontEndRaised : worldRaised;
        if (raised == null)
            return input.UpdateMenuPointer(target, aim, panel, trigger, bumper, scroll, delta, mappedPrimary: mappedPrimary);
        return input.UpdateMenuPointer(target, aim, panel, trigger, bumper, scroll, delta, Probe, SliderProbe, mappedPrimary);

        float? SliderProbe(GuiElementSlider slider, Vector3 origin, Vector3 direction)
        {
            if (raised is not { } control || !IsCurrent(control)) return null;
            if (!ReferenceEquals(control.Widget, slider) || !VrControlCapture.Contains(control.Owner, slider)) return null;
            if (HitRaised(control, panel, origin, direction) is { } hit)
                return hit.Uv.X * panel.Extent.Width;
            var geometry = control.Face.Support;
            var pivot = control.Pose.Pivot;
            var center = geometry.ControlPoint(pivot.X, pivot.Y, control.Pose.Depth, onShelf: control.Shelf);
            var model = RaisedModel(control, panel);
            if (!Matrix4x4.Invert(model, out var inverse)) return null;
            var rayStart = Vector3.Transform(origin, inverse);
            var rayDirection = Vector3.TransformNormal(direction, inverse);
            var normal = geometry.InwardNormal(center + geometry.Offset);
            float denominator = Vector3.Dot(rayDirection, normal);
            if (denominator >= -1e-5f) return null;
            float distance = Vector3.Dot(center - rayStart, normal) / denominator;
            if (distance <= 0) return null;
            var point = rayStart + rayDirection * distance;
            float u = geometry.Shape == VrMenuPanelShape.Cylinder
                ? .5f + MathF.Atan2(point.X, -point.Z) * geometry.CurveRadius / geometry.Width
                : .5f + point.X / geometry.Width;
            return u * panel.Extent.Width;
        }

        bool IsCurrent(RaisedControl candidate) => candidate.Dialog is { } dialog
            ? worldControlDepthEnabled && workspace.GeometryFor(dialog) is { } current &&
              WithPanelRelief(dialog, current) == candidate.Geometry &&
              dialog.Composers.Values.Contains(candidate.Owner)
            : ReferenceEquals(frontEndScreen, target.Owner) && candidate.Geometry == panel &&
              (ReferenceEquals(candidate.Owner, target.Primary) || ReferenceEquals(candidate.Owner, target.Secondary));

        GameInputBridge.RaisedMenuHit? Probe(Vector3 origin, Vector3 direction, Vector2? flatUv, GuiDialog? dialog)
        {
            bool blocksFlat = false;
            GameInputBridge.RaisedMenuHit? original = null;
            if (raised is { } active && Test(active) is { } activeHit) return activeHit;
            return original ??
                (blocksFlat ? new GameInputBridge.RaisedMenuHit(default, default, null, default, BlocksFlat: true) : null);

            GameInputBridge.RaisedMenuHit? Test(RaisedControl control)
            {
                if (!IsCurrent(control)) return null;
                if (dialog != null && !ReferenceEquals(dialog, control.Dialog)) return null;
                if (control.CellPart is { } part)
                {
                    if (DepthSettings.VrControlLiftCm <= 0 || !VrMenuCellCapture.IsCurrent(control.Owner, part)) return null;
                    if (flatUv is { } cellUv &&
                        VrMenuCellCapture.At(control.Owner, MenuGuiPointer.RasterPoint(cellUv, panel.Extent)) == part)
                        original = OriginalHit(control, cellUv);
                    return HitRaised(control, panel, origin, direction);
                }
                if (!VrControlCapture.Contains(control.Owner, control.Widget) ||
                    SelectPanelControl(control.Dialog != null ? control.Dialog.Composers.Values : [target.Primary, target.Secondary],
                        control.Widget, panel.Extent) == null)
                    return null;
                if (flatUv is { } uv)
                {
                    var flat = MenuGuiPointer.RasterPoint(uv, panel.Extent);
                    if (control.Pose.PreserveForeground &&
                        VrControlCapture.TopAt(control.Owner, flat, skipPassiveTooltips: true) is { } covering &&
                        !ReferenceEquals(covering, control.Widget)) return null;
                    bool hitsOriginal = ReferenceEquals(TopAt(flat), control.Widget);
                    if (hitsOriginal)
                        original = OriginalHit(control, uv);
                    blocksFlat |= hitsOriginal;
                }

                GameInputBridge.RaisedMenuHit? OriginalHit(RaisedControl control, Vector2 uv)
                {
                    if (!ReferenceEquals(control.Dialog, dialog)) return null;
                    var geometry = control.Geometry;
                    var local = geometry.ControlPoint(uv.X, uv.Y, VrControlDepth.Flat);
                    var from = panel.TransformFrom(geometry);
                    return new(Vector3.Transform(local + geometry.Offset, from), uv, dialog,
                        Vector3.TransformNormal(geometry.InwardNormal(local + geometry.Offset), from),
                        control.Widget as GuiElementSlider, control.Widget);
                }
                if (HitRaised(control, panel, origin, direction) is not { } hit) return null;
                return hit with { Slider = control.Widget as GuiElementSlider, Widget = control.Widget };

                GuiElement? TopAt((int X, int Y) point) => control.Dialog is { } ownerDialog
                    ? VrControlCapture.HoverAt(ownerDialog, point, skipPassiveTooltips: true)
                    : VrControlCapture.HoverAt(target.Primary, target.Secondary, point, skipPassiveTooltips: true);
            }
        }
    }

    private static GameInputBridge.RaisedMenuHit? HitRaised(RaisedControl control, VrMenuPanelGeometry basis,
        Vector3 origin, Vector3 direction)
    {
        var bounds = control.Widget.Bounds;
        var result = HitControlFace(control.Face, RaisedModel(control, basis), origin, direction,
            bounds.renderX, bounds.renderX + bounds.OuterWidth, Contains);
        return result is { } hit ? new(hit.Position, hit.Uv, control.Dialog, hit.Normal) : null;

        bool Contains((int X, int Y) pixel) => control.CellPart is { } part
            ? part.Contains(pixel.X, pixel.Y) : control.Widget.IsPositionInside(pixel.X, pixel.Y);
    }

    internal static (Vector3 Position, Vector2 Uv, Vector3 Normal)? HitControlFace(ControlFace face, Matrix4x4 transform,
        Vector3 origin, Vector3 direction, double pixelLeft, double pixelRight, Func<(int X, int Y), bool> contains)
    {
        var panel = face.Support;
        if (!Matrix4x4.Invert(transform, out var inverse)) return null;
        var localOrigin = Vector3.Transform(origin, inverse);
        var localDirection = Vector3.TransformNormal(direction, inverse);
        float nearest = float.PositiveInfinity;
        Vector2 hitUv = default;
        Vector3 hitNormal = default;
        int strips = panel.MeshStrips;
        int first = Math.Clamp((int)(pixelLeft * strips / panel.Extent.Width), 0, strips - 1);
        int last = Math.Clamp((int)(pixelRight * strips / panel.Extent.Width), first, strips - 1);
        for (int i = first; i <= last; i++)
        {
            var strip = VrReliefMesh.ControlStrip(panel, face.Pose.Depth, face.Shelf, i);
            float left = strip.Left, right = strip.Right;
            Test(strip.BottomLeft, strip.BottomRight, strip.TopLeft, new(left, 1), new(right, 1), new(left, 0));
            Test(strip.BottomRight, strip.TopRight, strip.TopLeft, new(right, 1), new(right, 0), new(left, 0));
        }
        return float.IsFinite(nearest)
            ? (origin + direction * nearest, hitUv,
                Vector3.Normalize(Vector3.TransformNormal(hitNormal, Matrix4x4.Transpose(inverse))))
            : null;

        void Test(Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc)
        {
            var ab = b - a;
            var ac = c - a;
            var p = Vector3.Cross(localDirection, ac);
            float determinant = Vector3.Dot(ab, p);
            if (determinant < 1e-8f) return;
            var offset = localOrigin - a;
            float u = Vector3.Dot(offset, p) / determinant;
            if (u is < 0 or > 1) return;
            var q = Vector3.Cross(offset, ab);
            float v = Vector3.Dot(localDirection, q) / determinant;
            if (v < 0 || u + v > 1) return;
            float distance = Vector3.Dot(ac, q) / determinant;
            if (distance <= 0 || distance >= nearest) return;
            var uv = ua + u * (ub - ua) + v * (uc - ua);
            if (!contains(MenuGuiPointer.RasterPoint(uv, panel.Extent))) return;
            (nearest, hitUv, hitNormal) = (distance, uv, Vector3.Cross(ab, ac));
        }
    }

    private static Matrix4x4 RaisedModel(RaisedControl control, VrMenuPanelGeometry basis) =>
        control.Face.Model(control.Geometry.PanelTransform * basis.TransformFrom(control.Geometry));
}
