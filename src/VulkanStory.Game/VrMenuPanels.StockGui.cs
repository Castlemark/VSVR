using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private GuiScreen? frontEndScreen;
    private OpenAnchor? screenAnchor, dialogAnchor;
    private VrMenuPanelGeometry frontEndGeometry;
    private bool frontEndUsesRuntimeAnchor;
    private string frontEndName = "front end";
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

    internal void PrepareFrontEnd(GuiScreen screen, (int Width, int Height) extent)
    {
        if (!ReferenceEquals(frontEndScreen, screen))
        {
            frontEndScreen = screen;
            frontEndName = screen.GetType().Name;
            screenAnchor = null;
        }
        var layout = catalog.ForScreen(screen.GetType());
        frontEndUsesRuntimeAnchor = layout.Anchor == VrMenuPanelAnchor.RuntimeMenu;
        frontEndGeometry = layout.Place(ResolveAnchor(layout, ref screenAnchor), extent);
        if (!GameInputBridge.AllowsMenuPointer(screen) || !Xr.ShouldRender)
        {
            EndPointer(enteringGameplay: false);
            return;
        }
        var navigation = screen.ShowMainMenu ? MainMenuNavigation(screen.ScreenManager) : null;
        SampleMenuPointer(new(screen, navigation != null ? MainMenuComposer(screen.ScreenManager) : null,
            screen.ElementComposer, PrimaryPress: navigation == null ? null : navigation.OnMouseDown), frontEndGeometry, Xr);
    }

    internal bool DrawFrontEnd(int texture, bool retained = false, bool interactive = false)
    {
        if (!Xr.ShouldRender) return false;
        string panel = retained ? "retained loading" : frontEndName;
        int? preparingEye = null;
        try
        {
            var geometry = retained && frontEndUsesRuntimeAnchor
                ? frontEndGeometry with { Anchor = Xr.MenuAnchor } : frontEndGeometry;
            var visuals = PrepareVisuals(geometry, texture, overlay: false, interactive: !retained && interactive);
            for (int eye = 0; eye < 2; eye++)
            {
                preparingEye = eye;
                if (retained) Device.SelectOpenXrCompositionScratch(eye);
                else Device.SelectOpenXrDefaultFramebuffer(eye);
                try
                {
                    if (!composer.TryEye(Xr, panel, eye, visuals, retained ? new Vector4(0, 0, 0, 1) : MenuSkyBlue))
                    {
                        EndPointer(enteringGameplay: retained);
                        return false;
                    }
                }
                finally
                {
                    if (retained) Device.SelectOpenXrCompositionScratch(null);
                }
            }
            return true;
        }
        catch (XrCompositionException error)
        {
            EndPointer(enteringGameplay: retained);
            return composer.Drop(Xr, panel, preparingEye, "prepare menu image", error);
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

    internal bool HasWorldPanel => capturedDialog != null;

    internal bool TryPrepareWorldVisuals(out Visuals visuals, out int texture)
    {
        visuals = default;
        texture = 0;
        var definition = worldDefinition!;
        try
        {
            var (capturedTexture, extent) = graphics.WorldDialogImage();
            texture = capturedTexture;
            visuals = PrepareVisuals(definition.Layout.Place(ResolveAnchor(definition.Layout, ref dialogAnchor), extent),
                texture, overlay: true, interactive: true);
            return true;
        }
        catch (XrCompositionException error)
        {
            EndPointer(enteringGameplay: true);
            return composer.Drop(Xr, definition.ComposerName, null, "prepare dialog image", error);
        }
    }

    internal bool TryComposeWorldEye(int eye, Visuals visuals, string panel)
    {
        if (composer.TryEye(Xr, panel, eye, visuals)) return true;
        EndPointer(enteringGameplay: true);
        return false;
    }

    internal string WorldPanelName => worldDefinition!.ComposerName;

    internal readonly record struct DialogCapture(VrMenuPanels Owner, GuiDialog Dialog,
        VrWorldDialogPanel Definition, int PreviousFramebuffer);
}
