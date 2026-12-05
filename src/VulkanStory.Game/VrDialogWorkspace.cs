using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed class VrDialogWorkspace
{
    private const float CylinderRadius = 1;
    private static readonly VrMenuPanelLayout Layout =
        new(VrMenuPanelShape.Cylinder, 2.4f, CylinderRadius, VrMenuPanelAnchor.OnOpen, Radius: CylinderRadius);
    // Stock composers expose named lookup, but not enumeration of the elements they draw.
    private static readonly AccessTools.FieldRef<GuiComposer, List<GuiElement>> DrawnControls =
        AccessTools.FieldRefAccess<GuiComposer, List<GuiElement>>("interactiveElementsInDrawOrder");
    private static readonly AccessTools.FieldRef<GuiComposer, LoadedTexture> StaticTexture =
        AccessTools.FieldRefAccess<GuiComposer, LoadedTexture>("staticElementsTexture");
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
        InvalidateLayout();
        return true;
    }

    private readonly List<GuiDialog> dialogs = [];
    private readonly List<Panel> visiblePanels = [];
    private List<Panel> targetPanels = [];
    private List<Panel> candidatePanels = [];
    private readonly Dictionary<GuiDialog, VrMenuPanelGeometry> slideStartPoses =
        new(ReferenceEqualityComparer.Instance);
    private const float SlideSeconds = .15f;
    private float slideElapsed;
    private bool opened;
    internal bool HasPendingOpen => opened;
    internal uint LayoutRevision { get; private set; }

    // In-flight stock callbacks can replace content on the same modal before its geometry changes.
    internal void InvalidateLayout() => LayoutRevision++;

    internal readonly record struct Panel(GuiDialog Dialog, VrMenuPanelGeometry Geometry, RasterBounds Bounds);
    internal readonly record struct RasterBounds(double Left, double Top, double Right, double Bottom)
    {
        internal double Width => Right - Left;
        internal bool HasArea => Right > Left && Bottom > Top && double.IsFinite(Left + Top + Right + Bottom);
        internal RasterBounds Union(RasterBounds other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top),
            Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));
        internal RasterBounds Intersect(RasterBounds other) => new(Math.Max(Left, other.Left), Math.Max(Top, other.Top),
            Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));
    }
    internal IReadOnlyList<Panel> Panels => visiblePanels;
    internal bool IsSliding => slideStartPoses.Count != 0;
    internal bool SharesCylinder(VrMenuPanelGeometry basis)
    {
        var up = Vector3.Transform(Vector3.UnitY, basis.Anchor.Heading);
        foreach (var panel in visiblePanels)
        {
            var anchor = panel.Geometry.Anchor;
            if (Vector3.DistanceSquared(anchor.Position, basis.Anchor.Position) > 1e-12f ||
                Vector3.DistanceSquared(Vector3.Transform(Vector3.UnitY, anchor.Heading), up) > 1e-12f)
                return false;
        }
        return true;
    }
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
        ? modalGeometry : visiblePanels.Count == 1 ? visiblePanels[0].Geometry : canvasGeometry;
    internal VrMenuPanelGeometry? ViewGeometry => Modal != null
        ? modalGeometry.HasValue ? modalCanvas : null
        : canvasGeometry;

    internal int LayoutCount => Modal != null ? (modalGeometry.HasValue ? 1 : 0) : visiblePanels.Count;

    internal (GuiDialog Dialog, VrMenuPanelGeometry Geometry) LayoutPanel(int index) =>
        Modal is { } modal && modalGeometry is { } geometry
            ? (modal, geometry)
            : (visiblePanels[index].Dialog, visiblePanels[index].Geometry);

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
        if (Modal != null && !ReferenceEquals(Modal, modal)) return null;
        (GuiDialog Dialog, Vector3 Position, Vector2 Uv)? nearest = null;
        float distance = float.PositiveInfinity;
        GuiComposer? nearestSection = null;
        bool overlaps = false;
        bool sharedCylinder = Modal == null && SharesCylinder(basis);
        for (int i = 0; i < LayoutCount; i++)
        {
            var panel = LayoutPanel(i);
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
            if (!sharedCylinder && candidate >= distance) continue;
            nearest = (panel.Dialog, hit.Position, hit.Uv);
            nearestSection = section;
            distance = candidate;
        }
        return nearest;

        (Vector3 Position, Vector2 Uv)? HitSection(GuiDialog dialog, VrMenuPanelGeometry geometry, out GuiComposer? matched)
        {
            matched = null;
            if (!Includes(dialog) || HitPanel(dialog, basis, geometry, origin, direction) is not { } hit) return null;
            var (x, y) = Input.MenuGuiPointer.RasterPoint(hit.Uv, Extent);
            foreach (var section in dialog.Composers.Values)
                if (SectionContains(section, x, y))
                {
                    matched = section;
                    return hit;
                }
            return null;
        }
    }

    internal static bool SectionContains(GuiComposer section, int x, int y)
    {
        if (section is not { Composed: true, Enabled: true }) return false;
        if (section.Bounds.PointInside(x, y)) return true;
        if (DrawnControls(section) is not { } controls) return false;
        foreach (var control in controls)
            if (control.IsPositionInside(x, y)) return true;
        return false;
    }

    // Unknown coverage keeps rectangle priority instead of clicking through possibly visible artwork.
    internal Func<GuiDialog, GuiComposer, Vector2, bool?>? ProbeCoverage { get; set; }
    internal Func<GuiDialog, VrMenuPanelGeometry, Vector3, Vector3, (Vector3 Position, Vector2 Uv)?>? HitSurface { get; set; }

    internal (Vector3 Position, Vector2 Uv)? HitPanel(GuiDialog dialog, Vector3 origin, Vector3 direction) =>
        ViewGeometry is { } basis && GeometryFor(dialog) is { } geometry
            ? HitPanel(dialog, basis, geometry, origin, direction) : null;

    private (Vector3 Position, Vector2 Uv)? HitPanel(GuiDialog dialog, VrMenuPanelGeometry basis, VrMenuPanelGeometry panel,
        Vector3 origin, Vector3 direction)
    {
        if (basis.Anchor == panel.Anchor) return Hit(origin, direction);
        var toPanel = panel.TransformFrom(basis);
        var hit = Hit(Vector3.Transform(origin, toPanel), Vector3.TransformNormal(direction, toPanel));
        if (hit is not { } point) return null;
        return (Vector3.Transform(point.Position, basis.TransformFrom(panel)), point.Uv);

        (Vector3 Position, Vector2 Uv)? Hit(Vector3 start, Vector3 aim) =>
            HitSurface is { } probe ? probe(dialog, panel, start, aim) : panel.Hit(start, aim);
    }

    internal VrMenuPanelGeometry? GeometryFor(GuiDialog dialog)
    {
        if (Modal != null) return ReferenceEquals(dialog, Modal) ? modalGeometry : null;
        foreach (var panel in visiblePanels)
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

    internal void RenderOnCanvas(ClientMain client, GuiDialog dialog, float delta, Action<Action> draw)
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
            try { draw(() => dialog.OnRenderGUI(delta)); }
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
        if (Modal == null) InvalidateLayout();
        return true;
    }

    internal bool SetModal(GuiDialog? dialog)
    {
        if (ReferenceEquals(Modal, dialog)) return false;
        if (dialog != null && canvasGeometry != null) opened = false;
        Modal = dialog;
        modalGeometry = modalCanvas = null;
        InvalidateLayout();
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
        if (Modal is { } modal)
        {
            bool modalChanged = ArrangeModal(modal, left, right) || rebased;
            if (modalChanged) InvalidateLayout();
            return modalChanged;
        }
        if (dialogs.Count == 0) return false;
        var oldCanvas = canvasGeometry;
        if (opened || canvasGeometry == null)
            canvasGeometry = SampleCanvas(left, right);
        opened = false;
        var canvas = canvasGeometry.Value;
        if (canvas.Extent != Extent) canvasGeometry = canvas = Layout.Place(canvas.Anchor, Extent);

        BuildRowDestinations(canvas);
        bool changed = oldCanvas != canvasGeometry || !targetPanels.SequenceEqual(candidatePanels);
        if (changed)
        {
            // Restart interrupted slides from what the player sees, not the previous targets.
            slideStartPoses.Clear();
            foreach (var panel in visiblePanels)
                slideStartPoses.Add(panel.Dialog, panel.Geometry);
            (targetPanels, candidatePanels) = (candidatePanels, targetPanels);
            slideElapsed = 0;
        }
        else if (slideStartPoses.Count == 0 || delta <= 0)
        {
            if (rebased) InvalidateLayout();
            return rebased;
        }
        else slideElapsed += delta;

        float progress = Math.Min(1, slideElapsed / SlideSeconds);
        if (progress >= 1) slideStartPoses.Clear();
        visiblePanels.Clear();
        foreach (var target in targetPanels)
        {
            visiblePanels.Add(slideStartPoses.TryGetValue(target.Dialog, out var from)
                ? InterpolatePanel(from, target, progress)
                : target);
        }
        // The pointer needs invalidation on reflow or rebase, not on ordinary animation ticks.
        if (changed || rebased) InvalidateLayout();
        return changed || rebased;
    }

    private void BuildRowDestinations(VrMenuPanelGeometry canvas)
    {
        Span<(int DialogIndex, RasterBounds Bounds)> footprints = dialogs.Count <= 32
            ? stackalloc (int, RasterBounds)[dialogs.Count] : new (int, RasterBounds)[dialogs.Count];
        int count = 0;
        for (int i = 0; i < dialogs.Count; i++)
            if (PanelBounds(dialogs[i]) is { } bounds) footprints[count++] = (i, bounds);

        candidatePanels.Clear();
        if (count == 0) return;

        const float gap = .05f;
        double metresPerPixel = canvas.Width / (double)canvas.Extent.Width;
        int middle = count / 2;
        double distanceFromLeftEdgeToRowCenter = 0;
        for (int i = 0; i < middle; i++)
            distanceFromLeftEdgeToRowCenter += footprints[i].Bounds.Width * metresPerPixel + gap;
        // For odd counts, go halfway into the middle panel; for even counts, back up to the middle of the gap.
        distanceFromLeftEdgeToRowCenter += count % 2 != 0
            ? footprints[middle].Bounds.Width * metresPerPixel / 2
            : -gap / 2;

        double edge = -distanceFromLeftEdgeToRowCenter;
        foreach (var (dialogIndex, bounds) in footprints[..count])
        {
            double width = bounds.Width * metresPerPixel;
            var geometry = CenterAt(canvas, bounds, (float)(edge + width / 2));
            candidatePanels.Add(new Panel(dialogs[dialogIndex], geometry, bounds));
            edge += width + gap;
        }
    }

    private static Panel InterpolatePanel(VrMenuPanelGeometry from, Panel destination, float progress)
    {
        var to = destination.Geometry;
        if (from.Anchor == to.Anchor && from.Offset == to.Offset) return destination;
        // Interpolate the cylinder axes and yaw, not a chord between surface points.
        return destination with
        {
            Geometry = to with
            {
                Anchor = (Vector3.Lerp(from.Anchor.Position, to.Anchor.Position, progress),
                    Quaternion.Slerp(from.Anchor.Heading, to.Anchor.Heading, progress)),
                Offset = Vector3.Lerp(from.Offset, to.Offset, progress)
            }
        };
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
        MovePanels(visiblePanels);
        MovePanels(targetPanels);
        // candidatePanels is rebuilt on arrange. The gesture is interrupted, not the slide.
        foreach (var dialog in slideStartPoses.Keys)
            slideStartPoses[dialog] = Move(slideStartPoses[dialog]);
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

    private static VrMenuPanelGeometry CenterAt(VrMenuPanelGeometry canvas, RasterBounds bounds, float arcCenter)
    {
        float u = (float)((bounds.Left + bounds.Right) / (2 * canvas.Extent.Width));
        float v = (float)((bounds.Top + bounds.Bottom) / (2 * canvas.Extent.Height));
        float authoredArc = (u - .5f) * canvas.Width;
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (authoredArc - arcCenter) / canvas.CurveRadius);
        return canvas with
        {
            Anchor = (canvas.Anchor.Position, Quaternion.Concatenate(turn, canvas.Anchor.Heading)),
            Offset = canvas.Offset + new Vector3(0, -canvas.SurfacePoint(u, v).Y, 0)
        };
    }

    internal static RasterBounds? PanelBounds(GuiDialog dialog)
    {
        RasterBounds? panel = null;
        foreach (GuiComposer section in dialog.Composers.Values)
        {
            if (section is not { Composed: true, Enabled: true }) continue;
            Include(Rectangle(section.Bounds));
            if (DrawnControls(section) is not { } controls) continue;
            foreach (var control in controls)
            {
                var bounds = Rectangle(control.Bounds);
                // A scroll region clips its contents, not the whole composer.
                if (control.InsideClipBounds is { } clip) bounds = bounds.Intersect(Rectangle(clip));
                Include(bounds);
            }
        }
        return panel;

        void Include(RasterBounds bounds)
        {
            if (bounds.HasArea) panel = panel?.Union(bounds) ?? bounds;
        }
    }

    private static RasterBounds Rectangle(ElementBounds bounds) =>
        new(bounds.absX, bounds.absY, bounds.absX + bounds.OuterWidth, bounds.absY + bounds.OuterHeight);

    internal static RasterBounds StaticArtworkBounds(GuiComposer section, ElementBounds element,
        (int Width, int Height) extent, double topInset = 0, double bottomInset = 0)
    {
        // GuiComposer.Render blits the Cairo texture at an integer origin and can retain a larger raster.
        var bounds = section.Bounds;
        var texture = StaticTexture(section);
        int x = (int)bounds.renderX, y = (int)bounds.renderY;
        int width = Math.Max(bounds.OuterWidthInt, texture?.Width ?? 0);
        int height = Math.Max(bounds.OuterHeightInt, texture?.Height ?? 0);
        double left = x + element.bgDrawX, top = y + element.bgDrawY;
        return new RasterBounds(left, top + topInset, left + element.OuterWidth, top + element.OuterHeight - bottomInset)
            .Intersect(new(x, y, x + width, y + height)).Intersect(new(0, 0, extent.Width, extent.Height));
    }

    internal static Vector4? PanelSlabFallback(GuiDialog dialog, (int Width, int Height) extent)
    {
        var slab = PanelBounds(dialog)?.Intersect(new(0, 0, extent.Width, extent.Height));
        return slab is { HasArea: true } r
            ? Normalize(r, extent) : null;
    }

    internal static Vector4 Normalize(RasterBounds rect, (int Width, int Height) extent) =>
        new((float)(rect.Left / extent.Width), (float)(rect.Top / extent.Height),
            (float)(rect.Right / extent.Width), (float)(rect.Bottom / extent.Height));

    internal void Capture(GuiDialog dialog, OpenXrEyeView left, OpenXrEyeView right, Quaternion rotation)
    {
        Open(dialog);
        Arrange(left, right, rotation);
    }

    internal bool RemoveIneligibleDialogs()
    {
        if (dialogs.RemoveAll(dialog => !Includes(dialog) || !dialog.ShouldReceiveRenderEvents()) == 0) return false;
        visiblePanels.RemoveAll(panel => !Contains(panel.Dialog) || !panel.Dialog.ShouldReceiveRenderEvents());
        if (dialogs.Count == 0) ClearLayout();
        if (Modal == null) InvalidateLayout();
        return true;
    }

    internal bool Close(GuiDialog dialog)
    {
        bool closedModal = ReferenceEquals(Modal, dialog);
        if (closedModal) SetModal(null);
        if (!dialogs.Remove(dialog)) return closedModal;
        visiblePanels.RemoveAll(panel => ReferenceEquals(panel.Dialog, dialog));
        if (dialogs.Count == 0) ClearLayout();
        if (Modal == null && !closedModal) InvalidateLayout();
        return true;
    }

    internal void Reset()
    {
        bool hadLayout = dialogs.Count != 0 || canvasGeometry != null;
        SetModal(null);
        dialogs.Clear();
        ClearLayout();
        if (hadLayout) InvalidateLayout();
    }

    private void ClearLayout()
    {
        canvasGeometry = null;
        visiblePanels.Clear();
        targetPanels.Clear();
        candidatePanels.Clear();
        slideStartPoses.Clear();
        opened = false;
    }
}
