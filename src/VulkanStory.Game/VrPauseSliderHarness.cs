using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal static class VrPauseSliderHarness
{
    internal static readonly bool Enabled = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_PAUSE_SLIDER_HARNESS") == "1";
}

internal sealed partial class VrMenuPanels
{
    private static readonly string[] PauseSliderStages =
        ["off", "hover", "level-press", "right", "left", "settling", "settling", "settling", "level-hold",
            "outside-right", "outside-release", "rearm", "cancel-press", "tracking-lost", "after-cancel"];
    private GuiDialog? pauseSliderOwner;
    private GuiElementSlider? pauseSlider;
    private int pauseSliderStage, pauseSliderCallbacks, pauseSliderBeforeValue, pauseSliderBeforeCallbacks;
    private float pauseSliderOriginalGamma;
    private Vector3? pauseSliderMarker;
    private readonly double[] pauseSliderShift = new double[2];
    private readonly int[] pauseSliderTiltPixels = new int[2];
    private ActionConsumable<int>? pauseSliderCallback;
    private static readonly AccessTools.FieldRef<GuiElementSlider, ActionConsumable<int>> SliderCallback =
        AccessTools.FieldRefAccess<GuiElementSlider, ActionConsumable<int>>("onNewSliderValue");
    internal List<object> PauseSliderChecks { get; } = [];
    internal bool PauseSliderDone => pauseSliderStage == PauseSliderStages.Length;

    internal void StartPauseSliderHarness(GuiDialog dialog)
    {
        pauseSliderOwner = dialog;
        pauseSlider = dialog.SingleComposer.GetSlider("gammaSlider")
            ?? throw new InvalidOperationException("The Pause Graphics options have no stock gamma slider.");
        pauseSliderOriginalGamma = ClientSettings.GammaLevel;
        pauseSliderCallback = SliderCallback(pauseSlider);
        SliderCallback(pauseSlider) = value =>
        {
            pauseSliderCallbacks++;
            return pauseSliderCallback!(value);
        };
    }

    internal void RestorePauseSliderHarness()
    {
        if (pauseSlider == null) return;
        SliderCallback(pauseSlider) = pauseSliderCallback!;
        ClientSettings.GammaLevel = pauseSliderOriginalGamma;
        pauseSlider = null;
        pauseSliderOwner = null;
    }

    private bool TrySamplePauseSliderHarness(GuiManager manager, VrMenuPanelGeometry panel)
    {
        if (pauseSlider is not { } slider || PauseSliderDone) return false;
        if (!ReferenceEquals(workspace.Modal, pauseSliderOwner)) throw new InvalidOperationException("Pause slider host changed.");
        var b = slider.Bounds;
        int stage = pauseSliderStage;
        float fraction = stage switch { 3 or 14 => .75f, >= 4 and <= 8 => .25f, 9 => 1.28f, 10 => 1.45f, _ => .5f };
        Vector2 pixel = ControlCenter(slider) + new Vector2((float)(b.InnerWidth * (fraction - .5f)), 0);
        if (stage is 9 or 10 && slider.IsPositionInside((int)pixel.X, (int)pixel.Y))
            throw new InvalidOperationException("Outside slider stage still targets the slider.");
        var target = workspace.GeometryFor(pauseSliderOwner!)
            ?? throw new InvalidOperationException("Pause slider host has no captured geometry.");
        var pose = stage == 13 ? ((Vector3, Quaternion)?)null : PixelAim(target, pixel);
        if (stage == 3 && pose is { } aim && worldRaised is { } raised)
        {
            var flatPoint = target.SurfacePoint(pixel.X / target.Extent.Width, pixel.Y / target.Extent.Height) + target.Offset;
            pose = (aim.Item1 + Vector3.Transform(RaisedPointForHarness(raised, pixel) - flatPoint, target.Anchor.Heading),
                aim.Item2);
        }
        pauseSliderBeforeValue = slider.GetValue();
        pauseSliderBeforeCallbacks = pauseSliderCallbacks;
        input.ObserveMenuXrFocus(true);
        menuRay = UpdateMenuPointer(new(workspace, null, World: new(manager, workspace)), pose, panel,
            stage is >= 2 and <= 9 or 12 or 13 ? 1f : 0f, false, 0, .05f);
        if (stage == 0) pauseSliderMarker = menuRay?.FlatHit;
        if (stage is 1 or 2 or 11 or 12 &&
            (pauseSliderMarker is not { } flat || menuRay?.FlatHit is not { } hit || Vector3.Distance(flat, hit) > .0001f))
            throw new InvalidOperationException("The Pause slider fixture moved its reference aim.");
        return true;
    }

    internal void RecordPauseSliderEye(int eye, Visuals visuals)
    {
        if (pauseSlider is not { } slider || PauseSliderDone) return;
        var sliderCapture = worldControl is WorldWidgetCapture capture && ReferenceEquals(capture.Widget, slider)
            ? capture.Pose : (ControlPose?)null;
        int stage = pauseSliderStage;
        string name = PauseSliderStages[stage];
        var anchor = visuals.Anchor;
        if (stage == 1 && (visuals.Panels[0].SurfaceShadows is not { Length: > 0 } ||
            !dialogReliefs.TryGetValue(pauseSliderOwner!, out var relief) || relief.Layout == null ||
            !VrControlCapture.InteractiveElements(pauseSliderOwner!.SingleComposer).OfType<GuiElementToggleButton>()
                .Any(tab => relief.Layout.DepthAt(ControlCenter(tab).X / workspace.Extent.Width,
                    ControlCenter(tab).Y / workspace.Extent.Height) > 0)))
            throw new InvalidOperationException("The Pause Settings tab backing did not project at raised depth with a shadow.");
        bool expected = stage is >= 1 and <= 9 or 11 or 12 or 14;
        bool held = stage is >= 2 and <= 9 or 12;
        if ((sliderCapture != null) != expected || (input.HeldWorldSlider != null) != held ||
            stage == 13 && menuRay != null)
        {
            var section = pauseSliderOwner!.SingleComposer;
            var top = menuRay?.PanelUv is { } uv
                ? VrControlCapture.TopAt(section, MenuGuiPointer.RasterPoint(uv, workspace.Extent)) : null;
            throw new InvalidOperationException($"Unexpected Pause capture or stock slider gesture at {name}: " +
                $"capture={sliderCapture != null}, held={input.HeldWorldSlider != null}, " +
                $"hitsPause={ReferenceEquals(menuRay?.Dialog, pauseSliderOwner)}, " +
                $"trackRecorded={VrControlArtwork.CanSeparate(section, slider)}, " +
                $"top={top?.GetType().Name ?? "none"}, hitsSlider={ReferenceEquals(top, slider)}.");
        }

        pauseSliderShift[eye] = 0;
        pauseSliderTiltPixels[eye] = 0;
        if (sliderCapture is { } motion)
        {
            int sliderLayer = -1;
            for (int i = 1; i < visuals.Panels.Length; i++)
                if (visuals.Panels[i].Texture == worldControl!.Texture) { sliderLayer = i; break; }
            if (sliderLayer < 0 || workspace.ViewGeometry is not { } panel)
                throw new InvalidOperationException("Pause stock slider, base and foreground were not composed.");
            float tilt = motion.Yaw;
            if (stage is 3 or 9 ? tilt >= 0 : stage is >= 4 and <= 8 ? tilt <= 0 :
                stage == 11 ? tilt >= 0 || tilt <= -.18f : stage == 14 ? Math.Abs(tilt) > .12f : tilt != 0)
                throw new InvalidOperationException($"Unexpected slider tilt {tilt} at {name}.");
            var layer = visuals.Panels[sliderLayer];
            var flat = visuals.Panels[0];
            if (stage == 4 && eye == 0) RequireTrackAndThumb(layer.Texture, slider);
            var projected = Project(layer);
            var level = tilt == 0 ? projected : Project(layer with { Model = flat.Model });
            pauseSliderShift[eye] = Center(level) - Center(Project(layer with { Mesh = flat.Mesh, Model = flat.Model }));
            if (tilt != 0)
            {
                for (int i = 3; i < projected.Bytes!.Length; i += 4)
                    if (Math.Abs(projected.Bytes[i] - level.Bytes![i]) > 12) pauseSliderTiltPixels[eye]++;
                if (pauseSliderTiltPixels[eye] < 8)
                    throw new InvalidOperationException($"Eye {eye} did not render the slider tilt at {name}.");
                var axis = panel.ControlPoint(motion.Pivot.X + .03f, motion.Pivot.Y, VrControlDepth.Hover);
                var angled = Vector3.Transform(axis, motion.Transform(panel));
                var unturned = Vector3.Transform(axis, (motion with { Yaw = 0 }).Transform(panel));
                if (Math.Sign(Vector3.Dot(angled - unturned, panel.InwardNormal(axis + panel.Offset))) != Math.Sign(tilt))
                    throw new InvalidOperationException("Slider geometry did not tip the pulled end away from the viewer.");
            }
        }

        if (eye == 0) return;
        int value = slider.GetValue();
        int calls = pauseSliderCallbacks - pauseSliderBeforeCallbacks;
        int before = pauseSliderBeforeValue;
        if (stage == 3)
        {
            var (min, max, offset) = VrSliderMotion.Rail(slider);
            float aimX = (float)(slider.Bounds.renderX + .75 * slider.Bounds.InnerWidth);
            float expectedValue = 30 + 270 * (aimX - offset - min) / (max - min);
            if (Math.Abs(value - expectedValue) > 3)
                throw new InvalidOperationException($"Slider thumb missed the pointer at three quarters: {value}, expected {expectedValue:F1}.");
        }
        if (expected && pauseSliderShift[0] - pauseSliderShift[1] <= .00005 ||
            stage is 3 or 9 && value <= before || stage == 4 && value >= before || stage == 9 && value != 300 ||
            (stage is 0 or 1 or >= 5 and <= 8 or 10 or 11 or 13 or 14) && value != before ||
            calls != (value == before ? 0 : 1) || Math.Abs(ClientSettings.GammaLevel - value / 100f) > .006f && pauseSliderCallbacks > 0)
            throw new InvalidOperationException($"Unexpected stereo disparity or stock gamma action at {name}: {before}->{value}, {calls} callbacks.");
        PauseSliderChecks.Add(new
        {
            stage = name, held, value, callbacks = calls, tilt = sliderCapture?.Yaw,
            disparity = pauseSliderShift[0] - pauseSliderShift[1], tiltPixels = pauseSliderTiltPixels.ToArray()
        });
        pauseSliderStage++;
        return;

        TextureCaptureData Project(VulkanDevice.MenuSurface surface)
        {
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                Device.DrawMenuProjection(eye, [surface], Vector4.Zero, anchor);
                return Device.ReadTextureForParity(Device.DefaultColorTextureId)
                    ?? throw new InvalidOperationException("Could not read the projected stock slider.");
            }

            finally { Device.SelectOpenXrCompositionScratch(null); }
        }

        static double Center(TextureCaptureData capture)
        {
            long alpha = 0, x = 0;
            for (int i = 3, pixel = 0; i < capture.Bytes!.Length; i += 4, pixel++)
            {
                int a = capture.Bytes[i];
                alpha += a;
                x += (long)a * (pixel % capture.Width);
            }
            if (alpha == 0) throw new InvalidOperationException("The separated stock slider drew no pixels.");
            return (double)x / alpha / capture.Width;
        }
    }

    private bool FlatPauseSliderHarnessReference(GuiElement? selected) =>
        pauseSlider is not null && pauseSliderStage == 0 && ReferenceEquals(selected, pauseSlider);

    private void RequireTrackAndThumb(int texture, GuiElementSlider slider)
    {
        var image = Device.ReadTextureForParity(texture)
            ?? throw new InvalidOperationException("Could not read the separated stock slider texture.");
        var bounds = slider.Bounds;
        // After the left drag, the right side is unfilled. Its visible alpha
        // must be the stock trough, not the fill, thumb, or tooltip.
        int right = (int)(bounds.absX + bounds.InnerWidth * .85);
        var (min, max, centerOffset) = VrSliderMotion.Rail(slider);
        int thumb = (int)(min + (max - min) * (slider.GetValue() - 30) / 270 + centerOffset);
        int mid = (int)(bounds.absY + bounds.InnerHeight / 2);
        int above = (int)bounds.absY - 2;
        int troughAlpha = Alpha(right, mid), thumbAlpha = Alpha(thumb, above);
        if (troughAlpha < 15 || thumbAlpha < 100)
            throw new InvalidOperationException($"The isolated slider is missing its stock trough or thumb: " +
                $"alpha={troughAlpha} at ({right},{mid}), {thumbAlpha} at ({thumb},{above}).");

        // Parity reads the render target bottom-up; GUI coordinates start at the top.
        int Alpha(int x, int y) => image.Bytes![4 * ((image.Height - 1 - y) * image.Width + x) + 3];
    }
}
