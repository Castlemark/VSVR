using System.Numerics;
using Vintagestory.API.Client;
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

    internal static void WithCanvas(ClientMain client, Action action)
    {
        var size = client.Platform.WindowSize;
        var saved = (size.Width, size.Height);
        (size.Width, size.Height) = Extent;
        try { action(); }
        finally { (size.Width, size.Height) = saved; }
    }

    internal static void RenderOnCanvas(ClientMain client, GuiDialog dialog, float delta)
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
