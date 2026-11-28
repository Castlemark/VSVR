using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private float stockScrollStart, stockScrollDown, stockScrollUp;
    private int stockScrollCallbackCount;
    private Vector3? stockSwitchFlatHit;
    private bool WorkspaceStockMotionScenario =>
        workspaceStage is >= WorkspaceScenario.StockOpen and <= WorkspaceScenario.StockClear;
    private bool WorkspaceBakedArtworkEnabled => WorkspaceControlDepthScenario ||
        WorkspaceStockMotionScenario && workspaceStage is not (WorkspaceScenario.StockOpen or WorkspaceScenario.StockFlat) ||
        workspaceStage == WorkspaceScenario.PauseSlider;

    private void PrepareWorkspaceStockMotion(ClientMain world)
    {
        switch (workspaceStage)
        {
            case WorkspaceScenario.StockOpen:
                OpenRowFixture(world, 0, withStockMotion: true);
                break;
            case WorkspaceScenario.StockFlat:
            case WorkspaceScenario.StockSwitchHover:
            case WorkspaceScenario.StockSwitchRelease:
                Sample("switch", 0);
                break;
            case WorkspaceScenario.StockSwitchOn:
            case WorkspaceScenario.StockSwitchOff:
                Sample("switch", 1);
                break;
            case WorkspaceScenario.StockScrollHover:
                Scroll(new(0, -49), 0);
                break;
            case WorkspaceScenario.StockScrollPress:
                Scroll(new(0, -49), 1);
                break;
            case WorkspaceScenario.StockScrollDown:
                Scroll(new(0, 29), 1);
                break;
            case WorkspaceScenario.StockScrollUp:
                Scroll(new(-44, 5), 1); // Still held, outside the stock scrollbar hit area.
                break;
            case WorkspaceScenario.StockScrollRelease:
                Scroll(new(-44, 5), 0);
                break;
            case WorkspaceScenario.StockScrollAfterRelease:
                Scroll(new(-44, -30), 0);
                break;
            case WorkspaceScenario.StockToggleHover:
            case WorkspaceScenario.StockToggleRelease:
                Sample("toggle", 0);
                break;
            case WorkspaceScenario.StockTogglePress:
                Sample("toggle", 1);
                break;
            case WorkspaceScenario.StockDropdownHover:
                Sample("dropdown", 0);
                break;
            case WorkspaceScenario.StockDropdownOpen:
                Sample("dropdown", 1);
                break;
            case WorkspaceScenario.StockDropdownAim:
            case WorkspaceScenario.StockDropdownSelect:
            case WorkspaceScenario.StockDropdownRelease:
                var dialog = rowFixtures[0];
                var dropdown = (GuiElementDropDown)dialog.SingleComposer.GetElement("dropdown");
                var row = VrMenuPanels.DropdownRowCenter(dropdown.listMenu, 1);
                var ray = MenuPanels.WorkspaceControlRayForHarness(dialog, dropdown, row - VrMenuPanels.ControlCenter(dropdown));
                MenuPanels.QueueWorkspaceRaySamplesForHarness(ray, workspaceStage == WorkspaceScenario.StockDropdownSelect ? 1 : 0);
                break;
            case WorkspaceScenario.StockClear:
                ClearRowFixtures(world);
                break;
        }

        void Sample(string key, float trigger) => MenuPanels.QueueWorkspaceControlSampleForHarness(
            rowFixtures[0], rowFixtures[0].SingleComposer.GetElement(key), trigger);

        void Scroll(Vector2 offset, float trigger)
        {
            var dialog = rowFixtures[0];
            var ray = MenuPanels.WorkspaceControlRayForHarness(dialog, dialog.SingleComposer.GetElement("scroll"), offset);
            MenuPanels.QueueWorkspaceRaySamplesForHarness(ray, trigger);
        }
    }

    private object? ObserveWorkspaceStockMotion()
    {
        var (widget, yaw, pitch, held, leftMotion, rightMotion, raster, hit, flatReference) = MenuPanels.StockMotionForHarness;
        if (workspaceStage == WorkspaceScenario.StockClear)
        {
            Require(widget == null && !MenuPanels.HasWorldPanel, "Stock motion survived dialog closure.");
            return null;
        }
        var fixture = rowFixtures[0];
        var composer = fixture.SingleComposer;
        var toggleSwitch = (GuiElementSwitch)composer.GetElement("switch");
        var scroll = (GuiElementScrollbar)composer.GetElement("scroll");
        var toggle = (GuiElementToggleButton)composer.GetElement("toggle");
        var dropdown = (GuiElementDropDown)composer.GetElement("dropdown");
        var (_, depth, leftShift, rightShift) = MenuPanels.WorldControlDepthForHarness;
        double disparity = leftShift - rightShift;
        if (workspaceStage is >= WorkspaceScenario.StockSwitchHover and <= WorkspaceScenario.StockSwitchOff)
            Require(stockSwitchFlatHit is { } flatHit && flatReference is { } switchHit && Vector3.Distance(flatHit, switchHit) < .0001f,
                "The switch fixture moved its reference aim.");
        switch (workspaceStage)
        {
            case WorkspaceScenario.StockFlat:
                Require(widget == null && hit != null && raster is { } flat && toggleSwitch.IsPositionInside(flat.X, flat.Y),
                    "Flat opt-out moved the switch or changed pointer targeting.");
                Require(!VrControlArtwork.CanSeparate(composer, toggleSwitch) && !VrDropdownCapture.HasArtwork(composer, dropdown),
                    "The opt-out fixture cached baked artwork.");
                stockSwitchFlatHit = hit;
                break;
            case WorkspaceScenario.StockSwitchHover:
                Hover(toggleSwitch);
                break;
            case WorkspaceScenario.StockSwitchOn:
                Motion(toggleSwitch, yaw > 0 && pitch == 0);
                break;
            case WorkspaceScenario.StockSwitchOff:
                Motion(toggleSwitch, yaw < 0 && pitch == 0);
                break;
            case WorkspaceScenario.StockScrollHover:
                Hover(scroll);
                break;
            case WorkspaceScenario.StockScrollPress:
                Require(ReferenceEquals(widget, scroll) && held && pitch == 0 && scroll.mouseDownOnScrollbarHandle,
                    "Stock scrollbar did not acquire the drag level.");
                stockScrollStart = scroll.CurrentYPosition;
                break;
            case WorkspaceScenario.StockScrollDown:
                Motion(scroll, yaw == 0 && pitch > 0);
                stockScrollDown = scroll.CurrentYPosition;
                Require(stockScrollDown > stockScrollStart, "Downward motion did not scroll stock content.");
                break;
            case WorkspaceScenario.StockScrollUp:
                Motion(scroll, yaw == 0 && pitch < 0);
                stockScrollUp = scroll.CurrentYPosition;
                Require(stockScrollUp < stockScrollDown && raster is { } outside && !scroll.IsPositionInside(outside.X, outside.Y),
                    "Reversal outside the scrollbar did not retain the stock drag.");
                stockScrollCallbackCount = fixture.ScrollChanges.Count;
                break;
            case WorkspaceScenario.StockScrollRelease:
            case WorkspaceScenario.StockScrollAfterRelease:
                Require(widget == null && !scroll.mouseDownOnScrollbarHandle && scroll.CurrentYPosition == stockScrollUp &&
                    fixture.ScrollChanges.Count == stockScrollCallbackCount, "Stock scrollbar changed after outside release.");
                break;
            case WorkspaceScenario.StockToggleHover:
                Hover(toggle);
                break;
            case WorkspaceScenario.StockTogglePress:
                Motion(toggle, yaw > 0 && pitch == 0);
                break;
            case WorkspaceScenario.StockDropdownHover:
                Hover(dropdown);
                break;
            case WorkspaceScenario.StockDropdownOpen:
            case WorkspaceScenario.StockDropdownAim:
                Require(widget == null && dropdown.listMenu.IsOpened && depth == VrControlDepth.Flat &&
                    MenuPanels.WorldDropdownRowAlphaForHarness(fixture, dropdown) > 32,
                    "The open dropdown did not restore its popup to the stock panel.");
                break;
            case WorkspaceScenario.StockDropdownSelect:
            case WorkspaceScenario.StockDropdownRelease:
                Require(widget == null && !dropdown.listMenu.IsOpened && dropdown.SelectedValue == "second" &&
                    fixture.DropdownChanges.SequenceEqual(["second"]), "The stock list did not select once and close.");
                break;
        }
        int switchChanges = workspaceStage >= WorkspaceScenario.StockSwitchOff ? 2 :
            workspaceStage >= WorkspaceScenario.StockSwitchOn ? 1 : 0;
        Require(fixture.SwitchChanges.SequenceEqual(new[] { true, false }.Take(switchChanges)) &&
            toggleSwitch.On == (switchChanges == 1), "Unexpected stock switch state or callback count.");
        bool toggled = workspaceStage >= WorkspaceScenario.StockTogglePress;
        Require(toggle.On == toggled && fixture.ToggleChanges.Count == (toggled ? 1 : 0),
            "The stock toggle did not select once and stay selected after release.");
        return new { depth = depth.ToString(), disparity, leftShift, rightShift, yaw, pitch, held, leftMotion, rightMotion,
            switchChanges = fixture.SwitchChanges.ToArray(), scroll = scroll.CurrentYPosition,
            scrollCallbacks = fixture.ScrollChanges.Count, toggleChanges = fixture.ToggleChanges.ToArray(),
            dropdownOpen = dropdown.listMenu.IsOpened, dropdownChanges = fixture.DropdownChanges.ToArray() };

        void Hover(GuiElement control) => Require(ReferenceEquals(widget, control) && !held &&
            depth == VrControlDepth.Hover && yaw == 0 && pitch == 0 && disparity > .00005,
            $"{workspaceStage}: expected a level stock hover with stereo lift, got disparity={disparity:G6}.");
        void Motion(GuiElement control, bool direction) => Require(ReferenceEquals(widget, control) && held &&
            depth == VrControlDepth.Hover && direction && leftMotion > 0 && rightMotion > 0,
            $"{workspaceStage}: expected directional motion in both eyes (yaw={yaw}, pitch={pitch}, pixels={leftMotion}/{rightMotion}).");
    }
}

internal sealed partial class VrMenuPanels
{
    internal static Vector2 DropdownRowCenter(GuiElementListMenu list, int row)
    {
        double line = AccessTools.FieldRefAccess<GuiElementListMenu, double>("unscaledLineHeight")(list) *
            list.Scale * Vintagestory.API.Config.RuntimeEnv.GUIScale;
        return new((float)(list.Bounds.renderX + list.Bounds.InnerWidth * .5),
            (float)(list.Bounds.renderY + list.Bounds.InnerHeight + (row + .5) * line));
    }

    internal int WorldDropdownRowAlphaForHarness(GuiDialog dialog, GuiElementDropDown dropdown)
    {
        var image = Device.ReadTextureForParity(CapturedDialogTexture(dialog))
            ?? throw new InvalidOperationException("Could not read the stock world dropdown.");
        var point = DropdownRowCenter(dropdown.listMenu, 1);
        return image.Bytes![4 * ((image.Height - 1 - (int)point.Y) * image.Width + (int)point.X) + 3];
    }

    internal (GuiElement? Widget, float Yaw, float Pitch, bool Held, int LeftMotion, int RightMotion,
        (int X, int Y)? Raster, Vector3? Hit, Vector3? FlatHit)
        StockMotionForHarness
    {
        get
        {
            var raster = menuRay?.PanelUv is { } uv ? MenuGuiPointer.RasterPoint(uv, workspace.Extent) : ((int, int)?)null;
            return worldControl is WorldWidgetCapture capture
                ? (capture.Widget, capture.Pose.Yaw, capture.Pose.Pitch, capture.Held,
                    stockMotionEyePixels[0], stockMotionEyePixels[1], raster, menuRay?.Hit, menuRay?.FlatHit)
                : (null, 0, 0, false, 0, 0, raster, menuRay?.Hit, menuRay?.FlatHit);
        }
    }
}
