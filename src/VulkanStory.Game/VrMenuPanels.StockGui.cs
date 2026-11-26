using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;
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
    private readonly Dictionary<GuiDialog, int> capturedDialogs = new(ReferenceEqualityComparer.Instance);
    private readonly List<VulkanDevice.MenuSurface> dialogSurfaces = [];
    private readonly List<int> dialogTextures = [];
    private bool suppressWorldHover;
    private bool samplingWorldPointer;
    private uint worldPointerRevision;
    private static readonly AccessTools.FieldRef<ScreenManager, GuiComposer> MainMenuComposer =
        AccessTools.FieldRefAccess<ScreenManager, GuiComposer>("mainMenuComposer");
    private static readonly AccessTools.FieldRef<ScreenManager, GuiCompositeMainMenuLeft> MainMenuNavigation =
        AccessTools.FieldRefAccess<ScreenManager, GuiCompositeMainMenuLeft>("guiMainmenuLeft");
    private GuiComposer? depthPrimary, depthSecondary;
    private readonly GameGuiBindings depthGui = new();
    private bool controlSeparated;
    private VrControlDepth controlDepth;
    private readonly VrDropdownCapture dropdownCapture = new();
    private float? dropdownHinge;

    internal void PrepareFrontEnd(GuiScreen screen, (int Width, int Height) extent, bool depthEnabled)
    {
        (depthPrimary, depthSecondary) = (null, null);
        if (!ReferenceEquals(frontEndScreen, screen))
        {
            dropdownCapture.ClearPointer();
            dropdownCapture.Dispose();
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
        depthPrimary = navigation != null ? MainMenuComposer(screen.ScreenManager) : null;
        depthSecondary = screen.ElementComposer;
        var target = new GameInputBridge.MenuTarget(screen, depthPrimary, depthSecondary,
            PrimaryPress: navigation == null ? null : navigation.OnMouseDown);
        if (!depthEnabled) dropdownCapture.ClearPointer();
        using (new VrDropdownCapture.PointerScope(depthEnabled ? dropdownCapture : null))
        {
            if (!TrySampleControlDepthScenario(screen, target, frontEndGeometry))
                SampleMenuPointer(target, frontEndGeometry, Xr);
        }
        // Stock callbacks can replace the screen during pointer dispatch.
        if (!ReferenceEquals(screen, depthGui.CurrentScreenOf(screen.ScreenManager)))
            (depthPrimary, depthSecondary) = (null, null);
        else
            depthSecondary = screen.ElementComposer;
        if (menuRay == null) dropdownCapture.ClearPointer();
        else dropdownCapture.PrunePointer(opened => VrControlCapture.FindOwner([depthPrimary, depthSecondary], opened));
    }

    internal void RenderFrontEndControls(Action render, bool enabled, float delta)
    {
        controlSeparated = false;
        dropdownHinge = null;
        frontEndControlPose = default;
        if (!enabled)
        {
            dropdownCapture.ClearPointer();
            dropdownCapture.Dispose();
        }
        if (!enabled || menuRay == null || (depthPrimary == null && depthSecondary == null))
        {
            StockControlPose(null, null, frontEndGeometry, world: false, delta);
            render();
            return;
        }
        var held = input.PressedMenuControl;
        GuiComposer?[] sections = [depthPrimary, depthSecondary];
        var hovered = menuRay.Value.PanelUv is { } uv
            ? VrControlCapture.HoverAt(depthPrimary, depthSecondary, MenuGuiPointer.RasterPoint(uv, frontEndGeometry.Extent))
            : null;
        var selected = SelectPanelControl(sections, dropdownCapture.OpenedByPointer ?? held ?? hovered, frontEndGeometry.Extent);
        frontEndControlPose = StockControlPose(selected is GuiElementDropDown ? null : selected, held != null ? input.MenuPressToken : null,
            frontEndGeometry, world: false, delta);
        if (selected == null) { render(); return; }
        controlDepth = selected is GuiElementDropDown ? VrControlDepth.Hover : frontEndControlPose.Depth;
        dropdownHinge = selected is GuiElementDropDown dropdown ? VrDropdownCapture.Hinge(dropdown, frontEndGeometry.Extent.Height) : null;
        try
        {
            RenderPanelControl(render, selected, sections, frontEndGeometry.Extent,
                () => graphics.CanBeginControlCapture(frontEndGeometry.Extent),
                _ => !controlSeparated && (controlSeparated = graphics.TryBeginControlCapture(frontEndGeometry.Extent)),
                graphics.BeginControlForeground);
        }
        finally
        {
            if (controlSeparated) graphics.RestoreControlCapture(frontEndGeometry.Extent);
        }
    }

    private GuiElement? SelectPanelControl(IEnumerable<GuiComposer?> sections, GuiElement? selected, (int Width, int Height) extent)
    {
        return selected switch
        {
            GuiElementDropDown dropdown when dropdownCapture.CanSelect(dropdown, sections, extent) => dropdown,
            not null when VrControlCapture.Eligible(selected) && VrDropdownCapture.PopupAllowsCapture(sections, selected) => selected,
            _ => null
        };
    }

    private void RenderPanelControl(Action render, GuiElement selected, IEnumerable<GuiComposer?> sections,
        (int Width, int Height) extent, Func<bool> allowed, Func<GuiElement, bool> begin, Action end)
    {
        var owner = VrControlCapture.FindOwner(sections, selected);
        if (owner == null) { render(); return; }
        if (allowed()) VrControlArtwork.RefreshForOptIn(owner, selected, input.MenuGestureActive);
        if (selected is GuiElementDropDown dropdown)
            dropdownCapture.Render(render, owner, dropdown,
                () => allowed() && dropdownCapture.CanSelect(dropdown, sections, extent), () => begin(dropdown), end);
        else
            VrControlCapture.Render(render, selected, sections, begin, end);
    }

    internal void FlattenFrontEndControls()
    {
        if (!controlSeparated) return;
        controlSeparated = false;
        // The conventional mirror and retained loading backdrop still see a flat stock GUI.
        var (control, foreground) = graphics.ControlImages;
        var (width, height) = frontEndGeometry.Extent;
        Device.SelectOpenXrMenuFramebuffer(frontEndGeometry.Extent);
        try
        {
            graphics.ComposeUiImage(control, width, height);
            graphics.ComposeUiImage(foreground, width, height);
        }
        finally { Device.SelectOpenXrMenuFramebuffer(null); }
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
                    if (!retained) RecordControlDepthEye(eye, visuals);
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

    internal void StartWorldFrame(GuiManager? manager, float delta, bool controlDepthEnabled)
    {
        worldControlDepthEnabled = manager != null && controlDepthEnabled;
        if (frontEndScreen != null || !worldControlDepthEnabled)
        {
            dropdownCapture.ClearPointer();
            dropdownCapture.Dispose();
        }
        frontEndScreen = null;
        screenAnchor = null;
        menuRay = null;
        worldControlFrameDelta = DialogWorkspaceHarness.Enabled ? .05f : delta;
        suppressWorldHover = false;
        BeginDialogCoverageFrame();
        if (workspace.RemoveIneligibleDialogs()) InvalidateWorldPointer();
        bool extentChanged = workspace.UpdateExtent();
        if (manager == null)
        {
            EndPointer(enteringGameplay: true);
            return;
        }
        var target = new MenuGuiPointer.WorldTarget(manager, workspace);
        bool modalChanged = workspace.SetModal(target.ModalDialog);
        // Sample three deterministic steps even on a slow diagnostic readback.
        bool layoutChanged = ArrangeWorldDialogs(modalChanged ? 0 : DialogWorkspaceHarness.Enabled ? .05f : delta);
        if (extentChanged || modalChanged || layoutChanged) InvalidateWorldPointer();
        if (workspace.ViewGeometry is { } geometry)
        {
            uint revision = worldPointerRevision;
            var sampledModal = workspace.Modal;
            samplingWorldPointer = true;
            try
            {
                using var popups = new VrDropdownCapture.PointerScope(worldControlDepthEnabled ? dropdownCapture : null);
                if (!TrySamplePauseSliderHarness(manager, geometry) && !TrySampleWorkspaceClickForHarness(manager, geometry))
                    SampleMenuPointer(new(workspace, null, World: target), geometry, Xr, delta);
            }
            finally { samplingWorldPointer = false; }
            if (manager.World is not ClientMain { disposed: false, exitToMainMenu: false, exitToDisconnectScreen: false })
            {
                InvalidateWorldPointer();
                return;
            }
            // Stock callbacks may open another dialog, replace a page or close
            // the modal (including through the close hook). Do not sample twice.
            workspace.SetModal(target.ModalDialog);
            bool removed = workspace.RemoveIneligibleDialogs();
            bool rearranged = ArrangeWorldDialogs();
            if (removed || rearranged || revision != worldPointerRevision ||
                !ReferenceEquals(sampledModal, workspace.Modal)) InvalidateWorldPointer();
            else if (menuRay != null) suppressWorldHover = false;
        }
        if (menuRay == null) dropdownCapture.ClearPointer();
        else dropdownCapture.PrunePointer(opened => VrControlCapture.FindOwner(workspace.Modal is { } modal
            ? modal.Composers.Values
            : workspace.Panels.SelectMany(panel => panel.Dialog.Composers.Values), opened));
        if (!worldControlDepthEnabled || menuRay == null || menuRay.Value.Dialog == null && !input.WorldPointerPressed)
            StockControlPose(null, null, default, world: true, 0);
    }

    private bool ArrangeWorldDialogs(float delta = 0) =>
        workspace.Arrange(Xr.MenuEye(0), Xr.MenuEye(1), Xr.LocalToAnchorRotation, delta, Xr.LocalToAnchorTranslation);

    private void InvalidateWorldPointer()
    {
        worldPointerRevision++;
        suppressWorldHover = true;
        EndPointer(enteringGameplay: workspace.ViewGeometry == null);
    }

    internal void BeginWorldCaptureFrame()
    {
        capturedDialogs.Clear();
        worldControl = null;
        dialogShelfLayers.Clear();
        graphics.BeginShelfLayers(workspace.Extent);
    }

    internal void DispatchWorldDialog(int eye, ClientMain client, GuiDialog dialog, float delta) =>
        workspace.Dispatch(dialog, delta, (item, dt) =>
        {
            // Both eyes project the image captured by the first eye, not two GUI replays.
            if (eye != 0) return;
            int previous = graphics.Stated.UiImageFramebuffer;
            var viewport = graphics.Stated.Viewport;
            var scissor = graphics.Stated.Scissor;
            bool scissorEnabled = graphics.Stated.ScissorEnabled;
            int index = capturedDialogs.Count;
            try
            {
                graphics.BeginWorldDialogCapture(index, workspace.Extent);
                // Also covers dialogs promoted from HUD without a stock open event.
                if (workspace.Open(item)) InvalidateWorldPointer();
                WithWorldPointer(client, item, () => workspace.RenderOnCanvas(client, item, dt,
                    render => RenderWorldControls(item, render)));
                capturedDialogs.Add(item, index);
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
            blocked: suppressWorldHover || (menuRay is { } ray && !ReferenceEquals(ray.Dialog, dialog)) ||
                (MenuGuiPointer.WorldTarget.Modal(client) is { } modal && !ReferenceEquals(dialog, modal)));

    internal void CloseDialog(GuiDialog dialog)
    {
        // Stock page navigation can close and reopen the same modal host in
        // one callback. Keep its anchor until stock dispatch settles priority.
        if (samplingWorldPointer && ReferenceEquals(workspace.Modal, dialog))
        {
            InvalidateWorldPointer();
            return;
        }
        if (!workspace.Close(dialog)) return;
        InvalidateWorldPointer();
    }

    internal void FinishWorldCaptureFrame()
    {
        if (capturedDialogs.Count == 0 && workspace.Modal == null) ResetWorldDialog();
        graphics.EndShelfLayers();
        graphics.ReleaseWorldDialogCapture(capturedDialogs.Count);
    }

    internal void ResetWorldDialog()
    {
        if (workspace.Geometry != null) EndPointer(enteringGameplay: true);
        workspace.Reset();
        StockControlPose(null, null, default, world: true, 0);
        capturedDialogs.Clear();
        worldControl = null;
        dialogShelfLayers.Clear();
        ResetDialogCoverage();
    }

    internal bool HasWorldPanel => capturedDialogs.Count != 0;
    internal VrDialogWorkspace DialogWorkspace => workspace;

    internal int CapturedDialogTexture(GuiDialog dialog) => graphics.WorldDialogImage(capturedDialogs[dialog]);

    internal bool TryPrepareWorldVisuals(out Visuals visuals, out IReadOnlyList<int> textures)
    {
        visuals = default;
        textures = dialogTextures;
        dialogTextures.Clear();
        dialogSurfaces.Clear();
        try
        {
            // Capture can make first-time/recomposed bounds available. Compose
            // the final layout, dropping any ray sampled on the superseded one.
            if (ArrangeWorldDialogs()) InvalidateWorldPointer();
            ResolveWorldControlCapture();
            ResolveShelfLayers();
            RecordDialogCoverage();
            if (workspace.ViewGeometry is not { } basis) return true;
            if (workspace.Modal is { } modal && workspace.GeometryFor(modal) is { } modalPanel)
                AddSurface(modal, modalPanel, panelDepth: false);
            else
            {
                // Coincident arcs can overlap during a slide. Use the same row order as hit testing,
                // rather than letting differences in tessellation decide which panel is on top.
                bool panelDepth = !workspace.SharesCylinder(basis);
                foreach (var panel in workspace.Panels) AddSurface(panel.Dialog, panel.Geometry, panelDepth);
            }
            visuals = PrepareWorldVisuals(basis, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(dialogSurfaces));
            return true;

            void AddSurface(GuiDialog dialog, VrMenuPanelGeometry geometry, bool panelDepth)
            {
                if (!capturedDialogs.TryGetValue(dialog, out int index)) return;
                int texture = graphics.WorldDialogImage(index);
                dialogTextures.Add(texture);
                dialogSurfaces.Add(new(GetMesh(ref worldMesh, geometry), texture,
                    geometry.PanelTransform * basis.TransformFrom(geometry), Premultiplied: true, PanelDepth: panelDepth));
                AddWorldControlSurfaces(dialog, geometry);
                AddShelfSurfaces(dialog, geometry);
            }
        }
        catch (XrCompositionException error)
        {
            EndPointer(enteringGameplay: true);
            return composer.Drop(Xr, WorldPanelName, null, "prepare dialog image", error);
        }
    }

    internal bool TryComposeWorldEye(int eye, Visuals visuals, string panel)
    {
        if (composer.TryEye(Xr, panel, eye, visuals))
        {
            RecordPauseSliderEye(eye, visuals);
            return true;
        }
        EndPointer(enteringGameplay: true);
        return false;
    }

    internal const string WorldPanelName = "Dialog Workspace";
}
