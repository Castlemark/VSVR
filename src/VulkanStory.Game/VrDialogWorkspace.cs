using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed class VrDialogWorkspace
{
    internal static readonly (int Width, int Height) Extent = (1920, 1080);
    // One scale for all the stock layout, not one scale per dialog.
    private const float MetersPerPixel = .00125f;
    private static readonly VrMenuPanelLayout Layout = new(VrMenuPanelShape.Flat,
        1920 * MetersPerPixel, 1, VrMenuPanelAnchor.OnOpen);

    private readonly HashSet<GuiDialog> dialogs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Vec2i> positions = new(StringComparer.Ordinal);
    // Stock title bars may store desktop pixel positions. Keep their XR layout
    // separate so a desktop placement cannot put controls off the logical canvas.
    [ThreadStatic] private static VrDialogWorkspace? activeCanvas;
    internal static VrDialogWorkspace? ActiveCanvas => activeCanvas;
    private Quaternion referenceRotation;
    internal VrMenuPanelGeometry? Geometry { get; private set; }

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
        if (Geometry != null && referenceRotation == rotation) return;
        var forward = Vector3.Transform(-Vector3.UnitZ, Quaternion.Slerp(left.Orientation, right.Orientation, .5f));
        float yaw = forward.X * forward.X + forward.Z * forward.Z > 1e-6f
            ? MathF.Atan2(-forward.X, -forward.Z) : 0;
        Geometry = Layout.Place(((left.Position + right.Position) * .5f,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw)), Extent);
        referenceRotation = rotation;
    }

    internal bool InReferenceSpace(Quaternion rotation) => Geometry != null && referenceRotation == rotation;

    internal bool RemoveIneligibleDialogs()
    {
        if (dialogs.RemoveWhere(dialog => !Includes(dialog)) == 0) return false;
        if (dialogs.Count == 0) Geometry = null;
        return true;
    }

    internal bool Close(GuiDialog dialog)
    {
        if (!dialogs.Remove(dialog)) return false;
        if (dialogs.Count == 0) Geometry = null;
        return true;
    }

    internal void Reset()
    {
        dialogs.Clear();
        Geometry = null;
    }
}
