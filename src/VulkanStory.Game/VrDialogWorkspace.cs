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
    private List<Panel> destinations = [];
    private List<Panel> nextDestinations = [];
    private readonly Dictionary<GuiDialog, (Vector3 Center, Quaternion Heading)> starts =
        new(ReferenceEqualityComparer.Instance);
    private const float SlideSeconds = .15f;
    private float slideElapsed;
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
    private Quaternion referenceRotation = Quaternion.Identity;
    private Vector3 referenceTranslation;
    private VrMenuPanelGeometry? canvasGeometry;
    internal GuiDialog? Modal { get; private set; }
    private VrMenuPanelGeometry? modalCanvas, modalGeometry;
    internal VrMenuPanelGeometry? Geometry => Modal != null
        ? modalGeometry : panels.Count == 1 ? panels[0].Geometry : canvasGeometry;
    internal VrMenuPanelGeometry? ViewGeometry => Modal != null ? modalGeometry : canvasGeometry;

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
        if (ViewGeometry is not { } basis) return null;
        if (Modal != null)
            return ReferenceEquals(Modal, modal) && HitSection(Modal, basis, out _) is { } modalHit
                ? (Modal, modalHit.Position, modalHit.Uv) : null;
        (GuiDialog Dialog, Vector3 Position, Vector2 Uv)? nearest = null;
        float distance = float.PositiveInfinity;
        GuiComposer? nearestSection = null;
        bool overlaps = false;
        foreach (var panel in panels)
        {
            if ((modal != null && !ReferenceEquals(panel.Dialog, modal)) ||
                HitSection(panel.Dialog, panel.Geometry, out var section) is not { } hit) continue;
            if (!overlaps && nearest is { } first)
            {
                overlaps = true;
                if (ProbeCoverage?.Invoke(first.Dialog, nearestSection!, first.Uv) == false)
                {
                    nearest = null;
                    distance = float.PositiveInfinity;
                }
            }
            if (overlaps && ProbeCoverage?.Invoke(panel.Dialog, section!, hit.Uv) == false) continue;
            float candidate = Vector3.DistanceSquared(origin, hit.Position);
            if (candidate >= distance) continue;
            nearest = (panel.Dialog, hit.Position, hit.Uv);
            nearestSection = section;
            distance = candidate;
        }
        return nearest;

        (Vector3 Position, Vector2 Uv)? HitSection(GuiDialog dialog, VrMenuPanelGeometry geometry, out GuiComposer? matched)
        {
            matched = null;
            if (!Includes(dialog) || HitPanel(basis, geometry, origin, direction) is not { } hit) return null;
            var (x, y) = Input.MenuGuiPointer.RasterPoint(hit.Uv, Extent);
            foreach (var section in dialog.Composers.Values)
                if (section is { Composed: true, Enabled: true } && section.Bounds.PointInside(x, y))
                {
                    matched = section;
                    return hit;
                }
            return null;
        }
    }

    // Unknown coverage keeps rectangle priority instead of clicking through possibly visible artwork.
    internal Func<GuiDialog, GuiComposer, Vector2, bool?>? ProbeCoverage { get; set; }

    internal (Vector3 Position, Vector2 Uv)? HitPanel(GuiDialog dialog, Vector3 origin, Vector3 direction) =>
        ViewGeometry is { } basis && GeometryFor(dialog) is { } geometry
            ? HitPanel(basis, geometry, origin, direction) : null;

    private static (Vector3 Position, Vector2 Uv)? HitPanel(VrMenuPanelGeometry basis, VrMenuPanelGeometry panel,
        Vector3 origin, Vector3 direction)
    {
        if (basis.Anchor == panel.Anchor) return panel.Hit(origin, direction);
        var toPanel = panel.TransformFrom(basis);
        var hit = panel.Hit(Vector3.Transform(origin, toPanel), Vector3.TransformNormal(direction, toPanel));
        if (hit is not { } point) return null;
        return (Vector3.Transform(point.Position, basis.TransformFrom(panel)), point.Uv);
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

    private bool ArrangeModal(GuiDialog dialog, OpenXrEyeView left, OpenXrEyeView right)
    {
        modalCanvas ??= SampleCanvas(left, right);
        var canvas = modalCanvas.Value;
        if (canvas.Extent != Extent) modalCanvas = canvas = Layout.Place(canvas.Anchor, Extent);
        VrMenuPanelGeometry? next = Includes(dialog) && PanelBounds(dialog) is { } bounds
            ? CenterAt(canvas, bounds, 0) : null;
        bool changed = modalGeometry != next;
        modalGeometry = next;
        return changed;
    }

    internal bool Arrange(OpenXrEyeView left, OpenXrEyeView right, Quaternion rotation, float delta = 0,
        Vector3 translation = default)
    {
        bool rebased = Rebase(rotation, translation);
        // The obscured row keeps its last visible pose and does not advance under a modal.
        if (Modal is { } modal) return ArrangeModal(modal, left, right) || rebased;
        if (dialogs.Count == 0) return false;
        var oldCanvas = canvasGeometry;
        if (opened || canvasGeometry == null)
            canvasGeometry = SampleCanvas(left, right);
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

        nextDestinations.Clear();
        double edge = -halfWidth;
        foreach (var dialog in dialogs)
        {
            if (PanelBounds(dialog) is not { } b) continue;
            double width = b.Width * metresPerPixel;
            nextDestinations.Add(new Panel(dialog, CenterAt(canvas, b, (float)(edge + width / 2)), b));
            edge += width + gap;
        }
        bool changed = oldCanvas != canvasGeometry || !destinations.SequenceEqual(nextDestinations);
        if (changed)
        {
            starts.Clear();
            foreach (var panel in panels)
                starts.Add(panel.Dialog, Pose(panel));
            (destinations, nextDestinations) = (nextDestinations, destinations);
            slideElapsed = 0;
        }
        else if (starts.Count == 0 || delta <= 0) return rebased;
        else slideElapsed += delta;

        float progress = Math.Min(1, slideElapsed / SlideSeconds);
        if (progress >= 1) starts.Clear();
        panels.Clear();
        foreach (var destination in destinations)
        {
            var panel = destination;
            if (starts.TryGetValue(panel.Dialog, out var from))
            {
                var to = Pose(panel);
                var heading = Quaternion.Slerp(from.Heading, to.Heading, progress);
                var center = Vector3.Lerp(from.Center, to.Center, progress);
                var geometry = panel.Geometry;
                var offset = Vector3.Transform(center - geometry.Anchor.Position, Quaternion.Inverse(heading))
                    - RasterCenter(geometry, panel.Bounds);
                panel = panel with { Geometry = geometry with { Anchor = (geometry.Anchor.Position, heading), Offset = offset } };
            }
            panels.Add(panel);
        }
        return changed || rebased;
    }

    private bool Rebase(Quaternion rotation, Vector3 translation)
    {
        if (referenceRotation == rotation && referenceTranslation == translation) return false;
        var toLocal = Quaternion.Inverse(rotation);
        var change = Quaternion.Concatenate(referenceRotation, toLocal);
        var offset = Vector3.Transform(referenceTranslation - translation, toLocal);
        referenceRotation = rotation;
        referenceTranslation = translation;
        if (canvasGeometry is { } canvas) canvasGeometry = Move(canvas);
        if (modalCanvas is { } modal) modalCanvas = Move(modal);
        MovePanels(panels);
        MovePanels(destinations);
        // nextDestinations is scratch. The gesture is interrupted, not the slide.
        foreach (var dialog in starts.Keys)
        {
            var start = starts[dialog];
            starts[dialog] = (Vector3.Transform(start.Center, change) + offset,
                Quaternion.Concatenate(start.Heading, change));
        }
        return true;

        VrMenuPanelGeometry Move(VrMenuPanelGeometry geometry) => geometry with
        {
            Anchor = (Vector3.Transform(geometry.Anchor.Position, change) + offset,
                Quaternion.Concatenate(geometry.Anchor.Heading, change))
        };
        void MovePanels(List<Panel> list)
        {
            for (int i = 0; i < list.Count; i++)
                list[i] = list[i] with { Geometry = Move(list[i].Geometry) };
        }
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
        var center = RasterCenter(canvas, bounds);
        return canvas with { Offset = canvas.Offset + new Vector3(x - center.X, -center.Y, 0) };
    }

    private static Vector3 RasterCenter(VrMenuPanelGeometry geometry, RasterBounds bounds) => geometry.SurfacePoint(
        (float)((bounds.Left + bounds.Right) / (2 * geometry.Extent.Width)),
        (float)((bounds.Top + bounds.Bottom) / (2 * geometry.Extent.Height)));

    private static (Vector3 Center, Quaternion Heading) Pose(Panel panel) =>
        (panel.Geometry.Anchor.Position +
            Vector3.Transform(RasterCenter(panel.Geometry, panel.Bounds) + panel.Geometry.Offset, panel.Geometry.Anchor.Heading),
            panel.Geometry.Anchor.Heading);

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
        destinations.Clear();
        nextDestinations.Clear();
        starts.Clear();
        opened = false;
    }
}
