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
        if (canvasGeometry is { } geometry) canvasGeometry = Layout.Place(geometry.Anchor, extent);
        singlePanel = null;
        return true;
    }

    private readonly HashSet<GuiDialog> dialogs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Vec2i> positions = new(StringComparer.Ordinal);
    // Stock title bars may store desktop pixel positions. Keep their XR layout
    // separate so a desktop placement cannot put controls off the logical canvas.
    [ThreadStatic] private static VrDialogWorkspace? activeCanvas;
    internal static VrDialogWorkspace? ActiveCanvas => activeCanvas;
    private Quaternion referenceRotation;
    private VrMenuPanelGeometry? canvasGeometry;
    private (GuiDialog Dialog, VrMenuPanelGeometry Geometry)? singlePanel;
    internal VrMenuPanelGeometry? Geometry => singlePanel?.Geometry ?? canvasGeometry;

    internal bool OwnsPlacement(GuiComposer composer) =>
        singlePanel is { } panel && Contains(panel.Dialog) &&
        panel.Dialog.Composers.Values.Contains(composer);

    internal static bool Includes(GuiDialog dialog) =>
        dialog.DialogType == EnumDialogType.Dialog && dialog.IsOpened() && dialog.ShouldReceiveMouseEvents();

    internal void Dispatch(GuiDialog dialog, float delta, Action<GuiDialog, float> capture)
    {
        if (Includes(dialog)) capture(dialog, delta);
        else dialog.OnRenderGUI(delta);
    }

    internal bool Contains(GuiDialog dialog) => dialogs.Contains(dialog) && Includes(dialog);

    internal bool HitSections(int x, int y, GuiDialog? modal = null)
    {
        foreach (GuiDialog dialog in dialogs)
            if ((modal == null || ReferenceEquals(dialog, modal)) && Includes(dialog))
                foreach (GuiComposer section in dialog.Composers.Values)
                    if (section is { Composed: true, Enabled: true } && section.Bounds.PointInside(x, y))
                        return true;
        return false;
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

    internal void Capture(GuiDialog dialog, OpenXrEyeView left, OpenXrEyeView right, Quaternion rotation)
    {
        dialogs.Add(dialog);
        if (canvasGeometry == null || referenceRotation != rotation)
        {
            var forward = Vector3.Transform(-Vector3.UnitZ, Quaternion.Slerp(left.Orientation, right.Orientation, .5f));
            float yaw = forward.X * forward.X + forward.Z * forward.Z > 1e-6f
                ? MathF.Atan2(-forward.X, -forward.Z) : 0;
            canvasGeometry = Layout.Place(((left.Position + right.Position) * .5f,
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw)), Extent);
            referenceRotation = rotation;
        }

        singlePanel = dialogs.Count == 1 && TryCenterPanel(dialog, canvasGeometry.Value) is { } geometry
            ? (dialog, geometry) : null;
    }

    private static VrMenuPanelGeometry? TryCenterPanel(GuiDialog dialog, VrMenuPanelGeometry canvas)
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

        // Move the entire image, not its GUI bounds. Rendering and ray hits keep
        // the same raster coordinates, including gaps and draw overflow between sections.
        var center = canvas.SurfacePoint((float)((left + right) / (2 * canvas.Extent.Width)),
            (float)((top + bottom) / (2 * canvas.Extent.Height)));
        return canvas with { Offset = canvas.Offset - new Vector3(center.X, center.Y, 0) };
    }

    internal bool InReferenceSpace(Quaternion rotation) => Geometry != null && referenceRotation == rotation;

    internal bool RemoveIneligibleDialogs()
    {
        if (dialogs.RemoveWhere(dialog => !Includes(dialog)) == 0) return false;
        if (singlePanel is { } panel && !Contains(panel.Dialog)) singlePanel = null;
        if (dialogs.Count == 0) canvasGeometry = null;
        return true;
    }

    internal bool Close(GuiDialog dialog)
    {
        if (!dialogs.Remove(dialog)) return false;
        if (singlePanel is { } panel && ReferenceEquals(panel.Dialog, dialog)) singlePanel = null;
        if (dialogs.Count == 0) canvasGeometry = null;
        return true;
    }

    internal void Reset()
    {
        dialogs.Clear();
        canvasGeometry = null;
        singlePanel = null;
    }
}
