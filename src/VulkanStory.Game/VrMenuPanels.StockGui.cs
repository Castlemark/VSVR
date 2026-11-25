using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private GuiScreen? frontEndScreen;
    private OpenAnchor? screenAnchor, dialogAnchor;
    private VrMenuPanelGeometry frontEndGeometry;
    private bool frontEndUsesRuntimeAnchor;
    private bool frontEndMatchesNativeCylinder;
    private bool frontEndProjectionFailed;
    private GuiDialog? worldDialog, capturedDialog;
    private VrWorldDialogPanel? worldDefinition;
    private GuiComposer? worldComposer;
    private bool capturing;
    private readonly System.Func<int, int, bool> worldButtonFilter;
    private static readonly AccessTools.FieldRef<ScreenManager, GuiComposer> MainMenuComposer =
        AccessTools.FieldRefAccess<ScreenManager, GuiComposer>("mainMenuComposer");
    private static readonly AccessTools.FieldRef<ScreenManager, GuiCompositeMainMenuLeft> MainMenuNavigation =
        AccessTools.FieldRefAccess<ScreenManager, GuiCompositeMainMenuLeft>("guiMainmenuLeft");
    private static readonly AccessTools.FieldRef<GuiComposer, Dictionary<string, GuiElement>> DialogControls =
        AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("interactiveElements");
    private static readonly AccessTools.FieldRef<GuiElementTextButton, ActionConsumable> StockButtonAction =
        AccessTools.FieldRefAccess<GuiElementTextButton, ActionConsumable>("onClick");

    internal bool CanProjectFrontEnd => Xr.SupportsMenuProjection && !frontEndProjectionFailed;
    internal Vector2? NativeCylinderPointerUv => frontEndMatchesNativeCylinder ? menuRay?.PanelUv : null;

    internal void PrepareFrontEnd(GuiScreen screen, (int Width, int Height) extent)
    {
        if (!ReferenceEquals(frontEndScreen, screen))
        {
            frontEndScreen = screen;
            screenAnchor = null;
        }
        var layout = CanProjectFrontEnd ? catalog.ForScreen(screen.GetType()) : VrMenuPanelCatalog.NativeFallback;
        frontEndMatchesNativeCylinder = layout == VrMenuPanelCatalog.NativeFallback;
        frontEndUsesRuntimeAnchor = layout.Anchor == VrMenuPanelAnchor.RuntimeMenu;
        frontEndGeometry = layout.Place(ResolveAnchor(layout, ref screenAnchor), extent);
        if (!GameInputBridge.AllowsMenuPointer(screen) || !Xr.ShouldRender || !Xr.SupportsScreenPanel)
        {
            EndPointer(enteringGameplay: false);
            return;
        }
        var navigation = screen.ShowMainMenu ? MainMenuNavigation(screen.ScreenManager) : null;
        SampleMenuPointer(new(screen, navigation != null ? MainMenuComposer(screen.ScreenManager) : null,
            screen.ElementComposer, PrimaryPress: navigation == null ? null : navigation.OnMouseDown), frontEndGeometry, Xr);
    }

    internal void DrawFrontEnd(int texture, bool retained = false, bool interactive = false)
    {
        try
        {
            var geometry = retained && frontEndUsesRuntimeAnchor
                ? frontEndGeometry with { Anchor = Xr.MenuAnchor } : frontEndGeometry;
            var visuals = PrepareVisuals(geometry, texture, overlay: false, interactive: !retained && interactive);
            for (int eye = 0; eye < 2; eye++)
            {
                if (retained) Device.SelectOpenXrCompositionScratch(eye);
                else Device.SelectOpenXrDefaultFramebuffer(eye);
                try
                {
                    DrawEye(eye, visuals, retained ? new Vector4(0, 0, 0, 1) : MenuSkyBlue);
                    Device.CopyOpenXrEye(eye);
                }
                finally
                {
                    if (retained) Device.SelectOpenXrCompositionScratch(null);
                }
            }
            Xr.MarkComposedMenu();
        }
        catch (InvalidOperationException error)
        {
            frontEndProjectionFailed = true;
            Xr.DiscardProjection();
            EndPointer(enteringGameplay: false);
            logger.Warning("VR stereo menu unavailable; retaining the native cylinder panel: {0}", error.Message);
        }
        finally { Device.SelectOpenXrDefaultFramebuffer(0); }
    }

    internal void StartWorldFrame(bool interactive)
    {
        frontEndScreen = null;
        screenAnchor = null;
        menuRay = null;
        if (!interactive || worldDialog is not { } dialog || !dialog.IsOpened() ||
            worldDefinition is not { } definition ||
            ConfiguredComposer(dialog, definition) is not { Composed: true, Enabled: true } composer ||
            !Xr.ShouldRender || (dialogAnchor is { } saved && saved.LocalRotation != Xr.LocalToAnchorRotation))
        {
            EndPointer(enteringGameplay: true);
            worldComposer = null;
            return;
        }
        if (!ReferenceEquals(worldComposer, composer))
        {
            EndPointer(enteringGameplay: true);
            worldComposer = composer;
        }
        var geometry = definition.Layout.Place(ResolveAnchor(definition.Layout, ref dialogAnchor), graphics.WorldDialogImage().Extent);
        // The capture covers the whole raster, but only the composer occupies it.
        var bounds = composer.Bounds;
        int left = (int)bounds.renderX, top = (int)bounds.renderY;
        geometry = geometry with { RasterHitBounds = (left, top, left + bounds.OuterWidthInt, top + bounds.OuterHeightInt) };
        SampleMenuPointer(new(composer, composer, CanPress: definition.ButtonActions == null ? null : worldButtonFilter),
            geometry, Xr);
        if (worldComposer == null) menuRay = null;
    }

    internal static GuiComposer? ConfiguredComposer(GuiDialog dialog, VrWorldDialogPanel definition) =>
        dialog.SingleComposer is { } composer && composer.DialogName == definition.ComposerName ? composer : null;

    private bool CanPressWorldButton(int x, int y)
    {
        foreach (GuiElement element in DialogControls(worldComposer!).Values)
        {
            if (element is not GuiElementTextButton { Visible: true, Enabled: true } button ||
                !button.Bounds.PointInside(x, y)) continue;
            var action = StockButtonAction(button);
            if (ReferenceEquals(action.Target, worldDialog) &&
                worldDefinition!.ButtonActions!.Contains(action.Method.Name, StringComparer.Ordinal)) return true;
        }
        return false;
    }

    internal void BeginWorldCaptureFrame() => capturedDialog = null;

    internal bool BeginDialogCapture(int eye, GuiDialog dialog, out DialogCapture? capture)
    {
        capture = null;
        if (eye < 0 || !graphics.UiScopeOpen || !dialog.IsOpened() ||
            catalog.ForDialog(dialog.GetType()) is not { } definition || ConfiguredComposer(dialog, definition) == null)
            return true;
        if (eye != 0) return !ReferenceEquals(capturedDialog, dialog);
        // A world frame has one interactive panel. Other dialogs keep their stock draw path.
        if (capturing || capturedDialog != null) return true;
        capture = new(this, dialog, definition, graphics.BeginWorldDialogCapture());
        capturing = true;
        return true;
    }

    internal void EndDialogCapture(DialogCapture capture, bool completed)
    {
        capturing = false;
        graphics.SelectWorldDialogFramebuffer(capture.PreviousFramebuffer);
        if (!completed || !capture.Dialog.IsOpened()) return;
        if (!ReferenceEquals(worldDialog, capture.Dialog))
        {
            ResetWorldDialog();
            worldDialog = capture.Dialog;
            worldDefinition = capture.Definition;
        }
        ResolveAnchor(capture.Definition.Layout, ref dialogAnchor);
        capturedDialog = capture.Dialog;
    }

    internal void CloseDialog(GuiDialog dialog)
    {
        if (ReferenceEquals(worldDialog, dialog)) ResetWorldDialog();
    }

    internal void FinishWorldCaptureFrame()
    {
        if (capturedDialog == null) ResetWorldDialog();
    }

    internal void ResetWorldDialog()
    {
        if (worldComposer != null) EndPointer(enteringGameplay: true);
        capturedDialog = worldDialog = null;
        worldDefinition = null;
        dialogAnchor = null;
        worldComposer = null;
    }

    internal bool PrepareWorldVisuals(out Visuals visuals, bool mirror, out int mirrorTexture)
    {
        visuals = default;
        mirrorTexture = 0;
        if (capturedDialog == null || worldDefinition is not { } definition) return false;
        var (texture, extent) = graphics.WorldDialogImage();
        if (mirror) mirrorTexture = DrawWorldMirror(texture);
        visuals = PrepareVisuals(definition.Layout.Place(ResolveAnchor(definition.Layout, ref dialogAnchor), extent),
            texture, overlay: true, interactive: true);
        return true;
    }

    internal void DrawWorldEye(int eye, Visuals visuals)
    {
        if (capturedDialog != null) DrawEye(eye, visuals);
    }

    private int DrawWorldMirror(int texture)
    {
        var (width, height) = Xr.EyeExtent(0);
        int source = Device.DefaultColorTextureId;
        Device.SelectOpenXrCompositionScratch(0);
        try
        {
            int mirror = Device.DefaultColorTextureId;
            TextureBlitRectangle bounds = new(0, 0, width, height);
            Device.BlitTextureRectangle(source, 0, 0, mirror, 0, 0, bounds, bounds,
                width, height, width, height, null, linear: false);
            graphics.ComposeUiImage(texture, width, height);
            return mirror;
        }
        finally { Device.SelectOpenXrCompositionScratch(null); }
    }

    internal readonly record struct DialogCapture(VrMenuPanels Owner, GuiDialog Dialog,
        VrWorldDialogPanel Definition, int PreviousFramebuffer);
}
