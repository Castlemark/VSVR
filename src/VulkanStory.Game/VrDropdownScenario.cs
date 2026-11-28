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
    private float dropdownScenarioYaw;
    private readonly double[] dropdownEyeShifts = new double[2];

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
            pixel.Y = DropdownRowY(scenarioDropdown.listMenu);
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
                dropdownScenarioYaw = MathF.Atan2(-center.X, -center.Z);
                simulated.SetHeadYaw(dropdownScenarioYaw);
            }
            input.ObserveMenuXrFocus(true);
            var aim = PixelAim(panel, pixel);
            menuRay = UpdateMenuPointer(target, aim, panel, click ? 1 : 0);
        }
    }

    private float DropdownRowY(GuiElementListMenu list)
    {
        double line = AccessTools.DeclaredField(typeof(GuiElementListMenu), "unscaledLineHeight").GetValue(list) is double h
            ? h * list.Scale * Vintagestory.API.Config.RuntimeEnv.GUIScale
            : throw new InvalidOperationException("Missing list row geometry.");
        return (float)(list.Bounds.renderY + list.Bounds.InnerHeight + (selectedRow + .5) * line);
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
        bool expectedSeparation = stage == 1;
        if (expectedSeparation && !separated || open && separated)
            throw new InvalidOperationException($"Unexpected stock dropdown separation at {name}.");

        var image = Device.ReadTextureForParity(Device.DefaultColorTextureId)
            ?? throw new InvalidOperationException("Could not read the composed dropdown eye.");
        string path = Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{name}-eye{eye}.ppm");
        if (!HeadlessHarnessOptions.WriteFrame(path, image.Width, image.Height, image.Bytes!, bgra: false))
            throw new InvalidOperationException("Could not write " + path);

        if (expectedSeparation)
        {
            if (eye == 0)
            {
                var layer = Device.ReadTextureForParity(visuals.Panels[frontEndControlPose.PreserveForeground ? 1 : 2].Texture)
                    ?? throw new InvalidOperationException("Could not read the separated dropdown.");
                var b = scenarioDropdown!.Bounds;
                int x = (int)(b.renderX + b.InnerWidth * .5), y = layer.Height - 1 - (int)DropdownRowY(scenarioDropdown.listMenu);
                int alpha = layer.Bytes![4 * (y * layer.Width + x) + 3];
                if (alpha != 0)
                    throw new InvalidOperationException($"Closed dropdown drew popup artwork at {name}: row alpha={alpha}.");
            }
            var artwork = visuals.Panels[frontEndControlPose.PreserveForeground ? 1 : 2];
            var flatSurface = artwork with { Mesh = visuals.Panels[0].Mesh };
            dropdownEyeShifts[eye] = ReadCenter(artwork) - ReadCenter(flatSurface);
            // Thin antialiased artwork can change its centroid with subpixel raster phase.
            // Measure across symmetric nearby viewpoints, retaining stock IPD and eye size.
            if (Xr is SimulatedXrRuntime simulated)
            {
                try
                {
                    for (int step = -4; step <= 4; step++)
                    {
                        if (step == 0) continue;
                        simulated.SetHeadYaw(dropdownScenarioYaw + step * .00017f);
                        dropdownEyeShifts[eye] += ReadCenter(artwork) - ReadCenter(flatSurface);
                    }
                    dropdownEyeShifts[eye] /= 9;
                }
                finally { simulated.SetHeadYaw(dropdownScenarioYaw); }
            }
        }

        if (eye != 1) return;
        double disparity = dropdownEyeShifts[0] - dropdownEyeShifts[1];
        if (expectedSeparation && disparity <= .00005)
            throw new InvalidOperationException($"The dropdown did not lift in stereo at {name}: {disparity:G9}; " +
                $"left={dropdownEyeShifts[0]:G9}, right={dropdownEyeShifts[1]:G9}.");
        ControlDepthScenarioChecks.Add(new
        {
            stage = name, open, selectedValue = scenarioDropdown?.SelectedValue, selectionCallbacks = dropdownCallbacks,
            disparity = expectedSeparation ? disparity : 0
        });
        dropdownScenarioStage++;

        double ReadCenter(VulkanDevice.MenuSurface surface)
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
                return (double)xSum / alpha / capture.Width;
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }
        }
    }

    internal void RestoreDropdownScenario()
    {
        if (scenarioDropdown != null) ClientSettings.ItemCollectMode = initialCollectMode;
    }
}
