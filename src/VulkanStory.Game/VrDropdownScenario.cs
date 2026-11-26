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
    private static readonly string[] DropdownStages = ["mouse-tab", "dropdown-hover", "dropdown-open",
        "dropdown-aim-option", "dropdown-selected", "dropdown-release", "dropdown-reopen",
        "dropdown-release-open", "dropdown-dismissed"];
    private int dropdownScenarioStage = -1;
    private int dropdownCallbacks, selectedRow;
    private GuiElementDropDown? scenarioDropdown;
    private string? expectedDropdownValue, initialDropdownValue;
    private int initialCollectMode;
    private Vector2 dropdownOptionPixel;
    private readonly double[] closedCoverage = new double[2], dropdownEyeShifts = new double[2];
    private readonly double[] dropdownGeometryShifts = new double[2];

    private bool SampleDropdownScenario(GameInputBridge.MenuTarget target, VrMenuPanelGeometry panel)
    {
        int stage = dropdownScenarioStage;
        var secondary = target.Secondary;
        if (stage <= 0)
        {
            if (secondary?.GetElement("mouse") is not GuiElementToggleButton tab)
                throw new InvalidOperationException("The stock Mouse settings tab was not found.");
            // Changing screens disarms the trigger until a neutral sample.
            Aim(Center(tab.Bounds), click: stage == 0);
            return true;
        }

        if (scenarioDropdown == null)
        {
            if (secondary?.GetElement("itemCollectionMode") is not GuiElementDropDown dropdown)
                throw new InvalidOperationException("The stock item collection dropdown was not found.");
            scenarioDropdown = dropdown;
            initialCollectMode = ClientSettings.ItemCollectMode;
            initialDropdownValue = dropdown.SelectedValue;
            selectedRow = dropdown.listMenu.SelectedIndex == 0 ? 1 : 0;
            expectedDropdownValue = dropdown.listMenu.Values[selectedRow];
            var field = AccessTools.DeclaredField(typeof(GuiElementDropDown), "onSelectionChanged");
            var stock = (SelectionChangedDelegate)field.GetValue(dropdown)!;
            field.SetValue(dropdown, (SelectionChangedDelegate)((value, selected) =>
            {
                dropdownCallbacks++;
                stock(value, selected);
            }));
        }

        Vector2 pixel = Center(scenarioDropdown.Bounds);
        if (stage == 3)
        {
            var list = scenarioDropdown.listMenu;
            double line = AccessTools.DeclaredField(typeof(GuiElementListMenu), "unscaledLineHeight").GetValue(list) is double h
                ? h * list.Scale * Vintagestory.API.Config.RuntimeEnv.GUIScale
                : throw new InvalidOperationException("Missing list row geometry.");
            pixel.Y = (float)(list.Bounds.renderY + list.Bounds.InnerHeight + (selectedRow + .5) * line);
            dropdownOptionPixel = pixel;
        }
        if (stage == 4) pixel = dropdownOptionPixel;
        Aim(pixel, click: stage is 2 or 4 or 6 or 8);

        bool expectedOpen = stage is 2 or 3 or 6 or 7;
        string? value = stage < 4 ? initialDropdownValue : expectedDropdownValue;
        if (scenarioDropdown.listMenu.IsOpened != expectedOpen || scenarioDropdown.SelectedValue != value ||
            dropdownCallbacks != (stage < 4 ? 0 : 1) ||
            ClientSettings.ItemCollectMode != (stage < 4 ? initialCollectMode : int.Parse(expectedDropdownValue!)))
            throw new InvalidOperationException($"Unexpected stock dropdown state at {DropdownStages[stage]}.");
        return true;

        static Vector2 Center(ElementBounds b) =>
            new((float)(b.renderX + b.InnerWidth * .5), (float)(b.renderY + b.InnerHeight * .5));

        void Aim(Vector2 pixel, bool click)
        {
            if (Xr is SimulatedXrRuntime simulated)
            {
                var center = panel.SurfacePoint(pixel.X / panel.Extent.Width, .5f) + panel.Offset;
                simulated.SetHeadYaw(MathF.Atan2(-center.X, -center.Z));
            }
            input.ObserveMenuXrFocus(true);
            menuRay = input.UpdateMenuPointer(target, PixelAim(panel, pixel), panel, click ? 1 : 0);
        }
    }

    private void RecordDropdownScenarioEye(int eye, Visuals visuals)
    {
        int stage = dropdownScenarioStage;
        if (stage < 0)
        {
            if (eye == 1) dropdownScenarioStage = 0;
            return;
        }
        string name = DropdownStages[stage];
        bool open = scenarioDropdown?.listMenu.IsOpened == true;
        bool separated = visuals.Panels.Length == 3;
        bool expectedSeparation = stage is not (0 or 4);
        if (expectedSeparation && !separated || (dropdownHinge != null) != open)
            throw new InvalidOperationException($"The stock dropdown was not separated as one unit at {name}.");

        var image = Device.ReadTextureForParity(Device.DefaultColorTextureId)
            ?? throw new InvalidOperationException("Could not read the composed dropdown eye.");
        string path = Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{name}-eye{eye}.ppm");
        if (!HeadlessHarnessOptions.WriteFrame(path, image.Width, image.Height, image.Bytes!, bgra: false))
            throw new InvalidOperationException("Could not write " + path);

        if (expectedSeparation)
        {
            var (coverage, center) = ReadLayer(visuals.Panels[1]);
            var (_, flatCenter) = ReadLayer(visuals.Panels[1] with { Mesh = visuals.Panels[0].Mesh });
            dropdownEyeShifts[eye] = center - flatCenter;
            var geometry = frontEndGeometry;
            var b = scenarioDropdown!.Bounds;
            float u = (float)((b.renderX + b.InnerWidth * .5) / geometry.Extent.Width);
            float v = (float)((b.renderY + b.InnerHeight * .5) / geometry.Extent.Height);
            var matrix = geometry.PanelTransform * VulkanDevice.MenuViewProjection(Xr.MenuEye(eye), geometry.Anchor);
            var raised = Vector4.Transform(new Vector4(geometry.ControlPoint(u, v, controlDepth, dropdownHinge), 1), matrix);
            var flat = Vector4.Transform(new Vector4(geometry.SurfacePoint(u, v), 1), matrix);
            dropdownGeometryShifts[eye] = .5 * (raised.X / raised.W - flat.X / flat.W);
            if (stage == 1) closedCoverage[eye] = coverage;
            if (open ? coverage < closedCoverage[eye] * 1.5 : coverage > closedCoverage[eye] * 1.2)
                throw new InvalidOperationException($"Projected list visibility did not follow the stock gesture at {name}, eye {eye}.");
        }

        if (eye != 1) return;
        double disparity = dropdownEyeShifts[0] - dropdownEyeShifts[1];
        if (expectedSeparation && disparity <= .00005)
            throw new InvalidOperationException($"The dropdown did not lift in stereo at {name}: {disparity:G9}; " +
                $"left={dropdownEyeShifts[0]:G9}, right={dropdownEyeShifts[1]:G9}, " +
                $"expected={dropdownGeometryShifts[0] - dropdownGeometryShifts[1]:G9}.");
        ControlDepthScenarioChecks.Add(new
        {
            stage = name, open, selectedValue = scenarioDropdown?.SelectedValue, selectionCallbacks = dropdownCallbacks,
            disparity = expectedSeparation ? disparity : 0
        });
        dropdownScenarioStage++;

        (double Coverage, double Center) ReadLayer(VulkanDevice.MenuSurface surface)
        {
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                Device.DrawMenuProjection(eye, [surface], Vector4.Zero, frontEndGeometry.Anchor);
                var capture = Device.ReadTextureForParity(Device.DefaultColorTextureId)
                    ?? throw new InvalidOperationException("Could not read the projected dropdown.");
                var bytes = capture.Bytes!;
                long xSum = 0, alpha = 0;
                for (int i = 3, pixel = 0; i < bytes.Length; i += 4, pixel++)
                {
                    alpha += bytes[i];
                    xSum += (long)bytes[i] * (pixel % capture.Width);
                }
                if (alpha == 0) throw new InvalidOperationException("The dropdown layer was empty.");
                return ((double)alpha / capture.Width / capture.Height, (double)xSum / alpha / capture.Width);
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }
        }
    }

    internal void RestoreDropdownScenario()
    {
        if (scenarioDropdown != null) ClientSettings.ItemCollectMode = initialCollectMode;
    }
}
