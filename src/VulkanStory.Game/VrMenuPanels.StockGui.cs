using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private GuiScreen? frontEndScreen;
    private OpenAnchor? screenAnchor;
    private VrMenuPanelGeometry frontEndGeometry;
    private bool frontEndUsesRuntimeAnchor;
    private string frontEndName = "front end";
    private readonly VrDialogWorkspace workspace = new();
    private bool capturedWorkspace;
    private VrMenuPanelGeometry? sampledWorldGeometry;
    private static readonly AccessTools.FieldRef<ScreenManager, GuiComposer> MainMenuComposer =
        AccessTools.FieldRefAccess<ScreenManager, GuiComposer>("mainMenuComposer");
    private static readonly AccessTools.FieldRef<ScreenManager, GuiCompositeMainMenuLeft> MainMenuNavigation =
        AccessTools.FieldRefAccess<ScreenManager, GuiCompositeMainMenuLeft>("guiMainmenuLeft");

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

    internal void StartWorldFrame(GuiManager? manager, float delta)
    {
        frontEndScreen = null;
        screenAnchor = null;
        menuRay = null;
        sampledWorldGeometry = null;
        if (workspace.RemoveIneligibleDialogs()) EndPointer(enteringGameplay: workspace.Geometry == null);
        if (workspace.UpdateExtent() || manager == null || !workspace.InReferenceSpace(Xr.LocalToAnchorRotation))
        {
            EndPointer(enteringGameplay: true);
            return;
        }
        if (workspace.Geometry is { } geometry)
        {
            sampledWorldGeometry = geometry;
            if (!TrySampleWorkspaceClickForHarness(manager, geometry))
                SampleMenuPointer(new(workspace, null, World: new(manager, workspace)), geometry, Xr, delta);
        }
    }

    internal void BeginWorldCaptureFrame() => capturedWorkspace = false;

    internal void DispatchWorldDialog(int eye, ClientMain client, GuiDialog dialog, float delta) =>
        workspace.Dispatch(dialog, delta, (item, dt) =>
        {
            // Both eyes project the image captured by the first eye, not two GUI replays.
            if (eye != 0) return;
            int previous = graphics.Stated.UiImageFramebuffer;
            var viewport = graphics.Stated.Viewport;
            var scissor = graphics.Stated.Scissor;
            bool scissorEnabled = graphics.Stated.ScissorEnabled;
            if (capturedWorkspace) graphics.ResumeWorldDialogCapture();
            else graphics.BeginWorldDialogCapture(workspace.Extent);
            try
            {
                WithWorldPointer(client, item, () => workspace.RenderOnCanvas(client, item, dt));
                workspace.Capture(item, Xr.MenuEye(0), Xr.MenuEye(1), Xr.LocalToAnchorRotation);
                capturedWorkspace = true;
            }
            finally
            {
                graphics.SelectWorldDialogFramebuffer(previous);
                graphics.Stated.Viewport = viewport;
                graphics.Stated.Scissor = scissor;
                graphics.Stated.ScissorEnabled = scissorEnabled;
            }
        });

    internal void FinalizeWorldDialog(ClientMain client, GuiDialog dialog, float delta)
    {
        if (workspace.Contains(dialog))
            WithWorldPointer(client, dialog,
                () => workspace.WithCanvas(client, () => dialog.OnFinalizeFrame(delta)));
        else dialog.OnFinalizeFrame(delta);
    }

    private void WithWorldPointer(ClientMain client, GuiDialog dialog, Action render) =>
        MenuGuiPointer.RenderWithPointer(menuRay, workspace.Extent, render, client,
            blocked: MenuGuiPointer.WorldTarget.Modal(client) is { } modal && !ReferenceEquals(dialog, modal));

    internal void CloseDialog(GuiDialog dialog)
    {
        if (!workspace.Close(dialog)) return;
        EndPointer(enteringGameplay: workspace.Geometry == null);
    }

    internal void FinishWorldCaptureFrame()
    {
        if (!capturedWorkspace) ResetWorldDialog();
    }

    internal void ResetWorldDialog()
    {
        if (workspace.Geometry != null) EndPointer(enteringGameplay: true);
        workspace.Reset();
        capturedWorkspace = false;
    }

    internal bool HasWorldPanel => capturedWorkspace && workspace.Geometry != null;
    internal VrDialogWorkspace DialogWorkspace => workspace;

    internal bool TryPrepareWorldVisuals(out Visuals visuals, out int texture)
    {
        visuals = default;
        texture = 0;
        try
        {
            if (sampledWorldGeometry is { } sampled && sampled != workspace.Geometry)
                EndPointer(enteringGameplay: false);
            var (capturedTexture, _) = graphics.WorldDialogImage();
            texture = capturedTexture;
            visuals = PrepareVisuals(workspace.Geometry!.Value,
                texture, overlay: true, interactive: true);
            return true;
        }
        catch (XrCompositionException error)
        {
            EndPointer(enteringGameplay: true);
            return composer.Drop(Xr, WorldPanelName, null, "prepare dialog image", error);
        }
    }

    internal bool TryComposeWorldEye(int eye, Visuals visuals, string panel)
    {
        if (composer.TryEye(Xr, panel, eye, visuals)) return true;
        EndPointer(enteringGameplay: true);
        return false;
    }

    internal const string WorldPanelName = "Dialog Workspace";
}
