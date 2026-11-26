using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed class VrDialogWorkspace
{
    private static readonly VrMenuPanelLayout Layout = new(VrMenuPanelShape.Flat, 2.4f, 1, VrMenuPanelAnchor.OnOpen);
    // Stock bounds are expressed in scaled pixels; give them a consistent layout area in GUI units.
    internal (int Width, int Height) Extent { get; private set; } = ScaledExtent();

    private static (int Width, int Height) ScaledExtent()
    {
        float scale = Math.Max(1f, RuntimeEnv.GUIScale);
        return ((int)MathF.Ceiling(1920 * scale), (int)MathF.Ceiling(1080 * scale));
    }

    internal bool UpdateExtent()
    {
        var extent = ScaledExtent();
        if (extent == Extent) return false;
        positions.Clear();
        Extent = extent;
        return true;
    }

    private readonly List<GuiDialog> dialogs = [];
    private readonly List<Panel> panels = [];
    private bool opened;
    internal bool HasPendingOpen => opened;
    internal readonly record struct Panel(GuiDialog Dialog, VrMenuPanelGeometry Geometry, RasterBounds Bounds);
    internal readonly record struct RasterBounds(double Left, double Top, double Right, double Bottom)
    {
        internal double Width => Right - Left;
    }
    internal IReadOnlyList<Panel> Panels => panels;
    private readonly Dictionary<string, Vec2i> positions = new(StringComparer.Ordinal);
    // Stock title bars may store desktop pixel positions. Keep their XR layout
    // separate so a desktop placement cannot put controls off the logical canvas.
    [ThreadStatic] private static VrDialogWorkspace? activeCanvas;
    internal static VrDialogWorkspace? ActiveCanvas => activeCanvas;
    private Quaternion referenceRotation;
    private VrMenuPanelGeometry? canvasGeometry;
    internal GuiDialog? Modal { get; private set; }
    private Quaternion modalReferenceRotation;
    private VrMenuPanelGeometry? modalCanvas, modalGeometry;
    internal VrMenuPanelGeometry? Geometry => Modal != null
        ? modalGeometry : panels.Count == 1 ? panels[0].Geometry : canvasGeometry;

    internal bool OwnsPlacement(GuiComposer composer) =>
        (Modal != null && Contains(Modal) && Modal.Composers.Values.Contains(composer)) ||
        dialogs.Any(dialog => Includes(dialog) && dialog.Composers.Values.Contains(composer));

    internal static bool Includes(GuiDialog dialog) =>
        dialog.DialogType == EnumDialogType.Dialog && dialog.IsOpened() && dialog.ShouldReceiveMouseEvents();

    internal void Dispatch(GuiDialog dialog, float delta, Action<GuiDialog, float> capture)
    {
        if (Modal != null && !ReferenceEquals(dialog, Modal) && Includes(dialog)) return;
        if (Includes(dialog)) capture(dialog, delta);
        else dialog.OnRenderGUI(delta);
    }

    internal bool Contains(GuiDialog dialog) => Includes(dialog) &&
        (ReferenceEquals(Modal, dialog) || dialogs.Contains(dialog));

    internal (GuiDialog Dialog, Vector3 Position, Vector2 Uv)? Hit(Vector3 origin, Vector3 direction, GuiDialog? modal)
    {
        if (Modal != null)
            return ReferenceEquals(Modal, modal) && modalGeometry is { } geometry ? HitPanel(Modal, geometry) : null;
        foreach (var panel in panels)
        {
            if (modal != null && !ReferenceEquals(panel.Dialog, modal)) continue;
            if (HitPanel(panel.Dialog, panel.Geometry) is { } hit) return hit;
        }
        return null;

        (GuiDialog, Vector3, Vector2)? HitPanel(GuiDialog dialog, VrMenuPanelGeometry geometry)
        {
            if (!Includes(dialog) || geometry.Hit(origin, direction) is not { } hit) return null;
            var (x, y) = Input.MenuGuiPointer.RasterPoint(hit.Uv, Extent);
            foreach (var section in dialog.Composers.Values)
                if (section is { Composed: true, Enabled: true } && section.Bounds.PointInside(x, y))
                    return (dialog, hit.Position, hit.Uv);
            return null;
        }
    }

    internal VrMenuPanelGeometry? GeometryFor(GuiDialog dialog)
    {
        if (Modal != null) return ReferenceEquals(dialog, Modal) ? modalGeometry : null;
        foreach (var panel in panels)
            if (ReferenceEquals(panel.Dialog, dialog)) return panel.Geometry;
        return null;
    }

    internal (Size2i Size, int Width, int Height, VrDialogWorkspace? Previous) EnterCanvas(ClientMain client)
    {
        var size = client.Platform.WindowSize;
        var saved = (size, size.Width, size.Height, activeCanvas);
        activeCanvas = this;
        (size.Width, size.Height) = Extent;
        return saved;
    }

    internal static void ExitCanvas((Size2i Size, int Width, int Height, VrDialogWorkspace? Previous) state)
    {
        (state.Size.Width, state.Size.Height) = (state.Width, state.Height);
        activeCanvas = state.Previous;
    }

    internal void WithCanvas(ClientMain client, Action action)
    {
        var saved = EnterCanvas(client);
        try { action(); }
        finally { ExitCanvas(saved); }
    }

    internal Vec2i? GetPosition(string key) => positions.TryGetValue(key, out var position)
        ? new Vec2i(position.X, position.Y) : null;

    internal void SetPosition(string key, Vec2i? position)
    {
        if (position == null) positions.Remove(key);
        else positions[key] = new Vec2i(position.X, position.Y);
    }

    internal void RenderOnCanvas(ClientMain client, GuiDialog dialog, float delta)
    {
        WithCanvas(client, () =>
        {
            foreach (GuiComposer section in dialog.Composers.Values)
            {
                if (section is not { Composed: true, Enabled: true } ||
                    section.Bounds.ParentBounds is not { RequiresRecalculation: true } root) continue;
                section.Bounds.MarkDirtyRecursive();
                root.CalcWorldBounds();
                section.ReCompose();
            }
            client.GlMatrixModeProjection();
            client.GlPushMatrix();
            client.GlOrtho(0, Extent.Width, Extent.Height, 0, .4, 20001);
            client.GlMatrixModeModelView();
            try { dialog.OnRenderGUI(delta); }
            finally
            {
                client.GlMatrixModeProjection();
                client.GlPopMatrix();
                client.GlMatrixModeModelView();
            }
        });
    }

    internal bool Open(GuiDialog dialog)
    {
        if (Contains(dialog) || !Includes(dialog) || dialog.CaptureAllInputs()) return false;
        dialogs.Insert(dialogs.Count / 2, dialog);
        // A dialog opened behind a modal must not move an already anchored row.
        if (Modal == null || canvasGeometry == null) opened = true;
        return true;
    }

    internal bool SetModal(GuiDialog? dialog)
    {
        if (ReferenceEquals(Modal, dialog)) return false;
        if (dialog != null && canvasGeometry != null) opened = false;
        Modal = dialog;
        modalGeometry = modalCanvas = null;
        return true;
    }

    private bool ArrangeModal(GuiDialog dialog, OpenXrEyeView left, OpenXrEyeView right, Quaternion rotation)
    {
        if (modalCanvas == null || modalReferenceRotation != rotation)
        {
            modalCanvas = SampleCanvas(left, right);
            modalReferenceRotation = rotation;
        }
        var canvas = modalCanvas.Value;
        if (canvas.Extent != Extent) modalCanvas = canvas = Layout.Place(canvas.Anchor, Extent);
        VrMenuPanelGeometry? next = Includes(dialog) && PanelBounds(dialog) is { } bounds
            ? CenterAt(canvas, bounds, 0) : null;
        bool changed = modalGeometry != next;
        modalGeometry = next;
        return changed;
    }

    internal bool Arrange(OpenXrEyeView left, OpenXrEyeView right, Quaternion rotation)
    {
        if (Modal is { } modal) return ArrangeModal(modal, left, right, rotation);
        if (dialogs.Count == 0) return false;
        var oldCanvas = canvasGeometry;
        if (opened || canvasGeometry == null || referenceRotation != rotation)
        {
            canvasGeometry = SampleCanvas(left, right);
            referenceRotation = rotation;
        }
        opened = false;
        var canvas = canvasGeometry.Value;
        if (canvas.Extent != Extent) canvasGeometry = canvas = Layout.Place(canvas.Anchor, Extent);
        Span<RasterBounds> bounds = dialogs.Count <= 32
            ? stackalloc RasterBounds[dialogs.Count] : new RasterBounds[dialogs.Count];
        int count = 0;
        double halfWidth = 0;
        const float gap = .05f;
        double metresPerPixel = canvas.Width / (double)Extent.Width;
        foreach (var dialog in dialogs)
            if (PanelBounds(dialog) is { } b) bounds[count++] = b;
        int mid = count / 2;
        for (int i = 0; i < mid; i++)
            halfWidth += bounds[i].Width * metresPerPixel + gap;
        if (count % 2 != 0) halfWidth += bounds[mid].Width * metresPerPixel / 2;
        else if (count > 0) halfWidth -= gap / 2;

        bool changed = oldCanvas != canvasGeometry || panels.Count != count;
        double edge = -halfWidth;
        int index = 0;
        foreach (var dialog in dialogs)
        {
            if (PanelBounds(dialog) is not { } b) continue;
            double width = b.Width * metresPerPixel;
            var panel = new Panel(dialog, CenterAt(canvas, b, (float)(edge + width / 2)), b);
            if (index == panels.Count) panels.Add(panel);
            else if (panels[index] != panel)
            {
                panels[index] = panel;
                changed = true;
            }
            edge += width + gap;
            index++;
        }
        if (index < panels.Count) panels.RemoveRange(index, panels.Count - index);
        return changed;
    }

    private VrMenuPanelGeometry SampleCanvas(OpenXrEyeView left, OpenXrEyeView right)
    {
        var forward = Vector3.Transform(-Vector3.UnitZ, Quaternion.Slerp(left.Orientation, right.Orientation, .5f));
        float yaw = forward.X * forward.X + forward.Z * forward.Z > 1e-6f
            ? MathF.Atan2(-forward.X, -forward.Z) : 0;
        return Layout.Place(((left.Position + right.Position) * .5f,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw)), Extent);
    }

    private static VrMenuPanelGeometry CenterAt(VrMenuPanelGeometry canvas, RasterBounds bounds, float x)
    {
        var center = canvas.SurfacePoint((float)((bounds.Left + bounds.Right) / (2 * canvas.Extent.Width)),
            (float)((bounds.Top + bounds.Bottom) / (2 * canvas.Extent.Height)));
        return canvas with { Offset = canvas.Offset + new Vector3(x - center.X, -center.Y, 0) };
    }

    private static RasterBounds? PanelBounds(GuiDialog dialog)
    {
        double left = double.PositiveInfinity, top = double.PositiveInfinity;
        double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        foreach (GuiComposer section in dialog.Composers.Values)
        {
            if (section is not { Composed: true, Enabled: true }) continue;
            var bounds = section.Bounds;
            left = Math.Min(left, bounds.absX);
            top = Math.Min(top, bounds.absY);
            right = Math.Max(right, bounds.absX + bounds.OuterWidth);
            bottom = Math.Max(bottom, bounds.absY + bounds.OuterHeight);
        }
        if (!(right > left && bottom > top && double.IsFinite(left + top + right + bottom))) return null;

        return new(left, top, right, bottom);
    }

    internal void Capture(GuiDialog dialog, OpenXrEyeView left, OpenXrEyeView right, Quaternion rotation)
    {
        Open(dialog);
        Arrange(left, right, rotation);
    }

    internal bool RemoveIneligibleDialogs()
    {
        if (dialogs.RemoveAll(dialog => !Includes(dialog) || !dialog.ShouldReceiveRenderEvents()) == 0) return false;
        panels.RemoveAll(panel => !Contains(panel.Dialog) || !panel.Dialog.ShouldReceiveRenderEvents());
        if (dialogs.Count == 0) ClearLayout();
        return true;
    }

    internal bool Close(GuiDialog dialog)
    {
        bool closedModal = ReferenceEquals(Modal, dialog);
        if (closedModal) SetModal(null);
        if (!dialogs.Remove(dialog)) return closedModal;
        panels.RemoveAll(panel => ReferenceEquals(panel.Dialog, dialog));
        if (dialogs.Count == 0) ClearLayout();
        return true;
    }

    internal void Reset()
    {
        SetModal(null);
        dialogs.Clear();
        ClearLayout();
    }

    private void ClearLayout()
    {
        canvasGeometry = null;
        panels.Clear();
        opened = false;
    }
}
