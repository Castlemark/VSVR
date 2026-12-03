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

    internal void PrepareFrontEnd(GuiScreen screen, (int Width, int Height) extent, bool depthEnabled)
    {
        (depthPrimary, depthSecondary) = (null, null);
        if (!ReferenceEquals(frontEndScreen, screen))
        {
            frontEndRaised = null;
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
        UpdateRelief();
        var target = new GameInputBridge.MenuTarget(screen, depthPrimary, depthSecondary,
            PrimaryPress: navigation == null ? null : navigation.OnMouseDown,
            MenuCellDepth: depthEnabled && DepthSettings.VrControlLiftCm > 0 &&
                (!VrControlDepthScenario.Enabled || ControlDepthScenarioOptIn));
        if (!depthEnabled || VrControlDepthScenario.Enabled && !ControlDepthScenarioOptIn)
        {
            frontEndRaised = null;
        }
        if (!TrySampleControlDepthScenario(screen, target, frontEndGeometry))
            SampleMenuPointer(target, frontEndGeometry, Xr);
        // Stock callbacks can replace the screen during pointer dispatch.
        if (!ReferenceEquals(screen, depthGui.CurrentScreenOf(screen.ScreenManager)))
            (depthPrimary, depthSecondary) = (null, null);
        else
        {
            // A settings page click can replace the composer in the stock render hook.
            // Publish it before building the capture candidates for that render.
            OptionsSettingsOwner.RenderHost(screen);
            if (!ReferenceEquals(depthSecondary, screen.ElementComposer))
            {
                depthSecondary = screen.ElementComposer;
                UpdateRelief();
            }
        }

        void UpdateRelief()
        {
            frontEndRelief = depthEnabled && (!VrControlDepthScenario.Enabled || ControlDepthScenarioOptIn)
                ? VrPanelRelief.Capture(frontEndRelief, [depthPrimary, depthSecondary], extent, PanelRaise, PanelRecess) : null;
            frontEndGeometry = frontEndGeometry with { Relief = frontEndRelief };
        }
    }

    internal void RenderFrontEndControls(Action render, bool enabled, float delta)
    {
        controlSeparated = false;
        frontEndRaised = null;
        frontEndControlPose = default;
        if (!enabled || !ControlLiftEnabled || depthPrimary == null && depthSecondary == null)
        {
            graphics.ReleaseStockControlLayers();
            ResetMenuCellMotion();
            StockControlPose(null, null, frontEndGeometry, world: false, delta);
            render();
            return;
        }
        var held = input.PressedMenuControl;
        GuiComposer?[] sections = [depthPrimary, depthSecondary];
        var hovered = menuRay?.Widget ?? (menuRay?.PanelUv is { } uv
            ? VrControlCapture.HoverAt(depthPrimary, depthSecondary, MenuGuiPointer.RasterPoint(uv, frontEndGeometry.Extent))
            : null);
        var selected = SelectPanelControl(sections, held ?? hovered, frontEndGeometry.Extent);
        if (selected == null && held == null && !VrDropdownCapture.HasOpenPopup(sections) &&
            TryRenderMenuCell(render, delta))
        {
            graphics.ReleaseStockControlLayers();
            return;
        }
        ResetMenuCellMotion();
        frontEndControlPose = StockControlPose(selected, held != null ? input.MenuPressToken : null,
            frontEndGeometry, world: false, delta);
        if (selected != null)
        {
            frontEndControlPose = frontEndControlPose with { PreserveForeground = VrControlCapture.HasAuthoredCover(sections, selected) };
        }
        graphics.ReleaseStockControlLayers();
        if (selected == null) { render(); return; }
        controlDepth = frontEndControlPose.Depth;
        try
        {
            RenderPanelControl(render, selected, sections, frontEndGeometry.Extent,
                () => graphics.CanBeginControlCapture(frontEndGeometry.Extent),
                element => !controlSeparated && (controlSeparated = graphics.TryBeginControlCapture(frontEndGeometry.Extent,
                    allowScissor: VrControlCapture.AllowsSettingsScissor(VrControlCapture.SettingsViewport(sections, element), element))),
                graphics.BeginControlForeground);
        }
        finally
        {
            if (controlSeparated)
            {
                graphics.RestoreControlCapture(frontEndGeometry.Extent);
                frontEndRaised = RememberRaised(selected, sections, null, new(frontEndGeometry, frontEndControlPose));
            }
        }
    }

    private GuiElement? SelectPanelControl(IEnumerable<GuiComposer?> sections, GuiElement? selected,
        (int Width, int Height) extent)
    {
        if (!ControlLiftEnabled || VrControlCapture.IsDisabled(selected)) return null;
        if (selected != null && VrControlCapture.SettingsViewport(sections, selected) is { } viewport &&
            !VrControlCapture.FitsSettingsViewport(viewport, selected))
            return null;
        return selected switch
        {
            GuiElementDropDown dropdown when VrDropdownCapture.CanSelect(dropdown, sections, extent) => dropdown,
            not null when VrControlCapture.Eligible(selected) && !VrDropdownCapture.HasOpenPopup(sections) => selected,
            _ => null
        };
    }

    private void RenderPanelControl(Action render, GuiElement selected, IEnumerable<GuiComposer?> sections,
        (int Width, int Height) extent, Func<bool> allowed, Func<GuiElement, bool> begin, Action end)
    {
        var owner = VrControlCapture.FindOwner(sections, selected);
        if (owner == null) { render(); return; }
        var artworkOwner = VrControlCapture.ArtworkOwner(owner, selected);
        var viewport = VrControlCapture.SettingsViewport(owner, selected);
        if (allowed()) VrControlArtwork.RefreshForOptIn(artworkOwner, selected, input.MenuGestureActive);
        if (selected is GuiElementDropDown dropdown)
            VrControlArtwork.Render(render, artworkOwner, dropdown,
                () => VrDropdownCapture.CanSelect(dropdown, sections, extent) && begin(dropdown), end, viewport);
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

    internal bool DrawFrontEnd(int texture, bool retained = false, bool interactive = false, Action<int>? observeEye = null)
    {
        if (!Xr.ShouldRender) return false;
        string panel = retained ? "retained loading" : frontEndName;
        int? preparingEye = null;
        try
        {
            var geometry = retained && frontEndUsesRuntimeAnchor
                ? frontEndGeometry with { Anchor = Xr.MenuAnchor } : frontEndGeometry;
            if (retained) geometry = geometry with { Relief = null };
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
                    observeEye?.Invoke(eye);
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
        frontEndScreen = null;
        frontEndRaised = null;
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
        capturedMapViews.Clear();
        mapAnnotations.Clear();
        capturedDialogs.Clear();
        worldControl = null;
        dialogShelfLayers.Clear();
        foreach (var relief in dialogReliefs.Values)
        {
            relief.Prepared = false;
            relief.Shelves.Clear();
        }
        graphics.BeginShelfLayers(workspace.Extent, freezeEquipmentTurn: EquipmentFixtureForHarness != null);
        graphics.BeginStockControlLayers(workspace.Extent);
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
                    render =>
                    {
                        CaptureMapView(item);
                        RenderMapAnnotations(item, client.Api as ICoreClientAPI, () => RenderWorldControls(item, render));
                    }));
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
        ReleaseMapElevation();
        if (workspace.Geometry != null) EndPointer(enteringGameplay: true);
        workspace.Reset();
        DisposePanelRelief();
        StockControlPose(null, null, default, world: true, 0);
        capturedDialogs.Clear();
        mapAnnotations.Clear();
        worldControl = null;
        dialogShelfLayers.Clear();
        ResetDialogCoverage();
    }

    internal bool HasWorldPanel => capturedDialogs.Count != 0;
    internal VrDialogWorkspace DialogWorkspace => workspace;

    internal int CapturedDialogTexture(GuiDialog dialog) => graphics.WorldDialogImage(capturedDialogs[dialog]);

    internal bool TryPrepareWorldVisuals(ClientMain? client, VrMapHeightCapture? heights,
        out Visuals visuals, out IReadOnlyList<int> textures, bool probeAnchoredMap)
    {
        visuals = default;
        textures = dialogTextures;
        dialogTextures.Clear();
        TrimControlMeshes();
        dialogSurfaces.Clear();
        dialogItemSurfaces.Clear();
        worldRaised = null;
        int mapReferenceMesh = 0;
        try
        {
            // Capture can make first-time/recomposed bounds available. Compose
            // the final layout, dropping any ray sampled on the superseded one.
            if (ArrangeWorldDialogs()) InvalidateWorldPointer();
            ResolveShelfLayers();
            RecordDialogCoverage();
            PrunePanelRelief();
            PruneMapElevation();
            PublishCompletedElevation(heights?.Cache);
            if (workspace.ViewGeometry is not { } basis) return true;
            bool useReliefDepth = PanelThickness > 0 || worldControlDepthEnabled && (PanelRaise > 0 || PanelRecess > 0);
            if (workspace.Modal is { } modal && workspace.GeometryFor(modal) is { } modalPanel)
                AddSurface(modal, modalPanel, panelDepth: useReliefDepth);
            else
            {
                // Coincident arcs can overlap during a slide. Use the same row order as hit testing,
                // rather than letting differences in tessellation decide which panel is on top.
                bool panelDepth = !workspace.SharesCylinder(basis) || useReliefDepth && !workspace.IsSliding;
                foreach (var panel in workspace.Panels) AddSurface(panel.Dialog, panel.Geometry, panelDepth);
            }
            dialogSurfaces.AddRange(dialogItemSurfaces);
            visuals = PrepareWorldVisuals(basis, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(dialogSurfaces), mapReferenceMesh);
            return true;

            void AddSurface(GuiDialog dialog, VrMenuPanelGeometry geometry, bool panelDepth)
            {
                if (!capturedDialogs.TryGetValue(dialog, out int index)) return;
                int texture = graphics.WorldDialogImage(index);
                dialogTextures.Add(texture);
                geometry = ResolveDialogRelief(dialog, geometry);
                bool stockSlabs = geometry.Relief?.HasStockSlabs == true;
                var slab = PanelThickness > 0 && !stockSlabs ? VrDialogWorkspace.PanelSlabFallback(dialog, geometry.Extent) : null;
                float thickness = stockSlabs || slab.HasValue ? PanelThickness : 0;
                int mapSegments = geometry.Relief?.MapRect != null && DepthSettings.VrHighResolutionMapMesh
                    ? VrPanelRelief.HighResolutionMapSegments : VrPanelRelief.MapSegments;
                bool worldAnchored = geometry.Relief?.CanShiftMapGrid(thickness, slab, mapSegments) == true;
                if (!worldAnchored && mapSegments == VrPanelRelief.HighResolutionMapSegments)
                {
                    mapSegments = VrPanelRelief.MapSegments;
                    worldAnchored = geometry.Relief?.CanShiftMapGrid(thickness, slab, mapSegments) == true;
                }
                int id;
                if (geometry.Relief != null || slab.HasValue)
                {
                    if (!dialogReliefs.TryGetValue(dialog, out var meshes)) dialogReliefs.Add(dialog, meshes = new());
                    id = GetMesh(ref meshes.Mesh, geometry, thickness: thickness, panelBounds: slab,
                        mapPhase: worldAnchored ? new Vector2(.5f) : null, mapSegments: mapSegments);
                }
                else id = GetMesh(ref worldMesh, geometry);
                var surface = new VulkanDevice.MenuSurface(id, texture,
                    geometry.PanelTransform * basis.TransformFrom(geometry), Premultiplied: true, PanelDepth: panelDepth);
                if (worldAnchored && geometry.Relief?.MapRect is { } map && client?.Api is ICoreClientAPI api &&
                    MapElevationTexture(dialog, api.World.BlockAccessor, api.World.SeaLevel, heights,
                        out var textureBounds) is > 0 and var elevation)
                {
                    var phase = MapPhase(dialog, mapSegments);
                    surface = surface with { HeightField = new(new(map.X, 1 - map.W, map.Z, 1 - map.Y),
                        MapHeight, geometry.Shape == VrMenuPanelShape.Cylinder, elevation,
                        textureBounds, GridShift(geometry, phase, mapSegments), mapSegments) };
                    if (probeAnchoredMap && mapReferenceMesh == 0)
                        mapReferenceMesh = GetMesh(ref dialogReliefs[dialog].MapProbeMesh, geometry, thickness: thickness,
                            panelBounds: slab, mapPhase: phase, mapSegments: mapSegments);
                }
                dialogSurfaces.Add(ApplyRestingPanelRelief(surface, geometry));
                AddShelfSurfaces(dialog, geometry);
                AddMapAnnotations(dialog, geometry, surface);
            }

            Vector2 MapPhase(GuiDialog dialog, int mapSegments)
            {
                var view = capturedMapViews[dialog];
                return new(VrPanelRelief.MapGridPhase(view.X1, view.X2, mapSegments), VrPanelRelief.MapGridPhase(view.Z1, view.Z2, mapSegments));
            }

            static Vector4 GridShift(VrMenuPanelGeometry geometry, Vector2 phase, int mapSegments) =>
                new((phase.X - .5f) / mapSegments, (.5f - phase.Y) / mapSegments,
                    geometry.Shape == VrMenuPanelShape.Cylinder ? geometry.Width / geometry.CurveRadius : geometry.Width, geometry.Height);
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
