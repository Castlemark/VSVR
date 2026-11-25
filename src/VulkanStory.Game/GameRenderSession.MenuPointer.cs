using System.Numerics;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.API.Client;
using VulkanStory.Contracts;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private GameInputBridge.MenuRay? menuRay;
    private int menuPointerMesh, menuPointerTexture;

    private void PrepareMenuPointer(GuiScreen screen, (int Width, int Height) extent)
    {
        menuRay = null;
        if (!GameInputBridge.AllowsMenuPointer(screen) ||
            Device.OpenXr is not { ShouldRender: true, SupportsScreenPanel: true } xr)
        {
            Input.Input.EndMenuPointer(restoreCursor: true, enteringGameplay: screen is GuiScreenRunningGame);
            return;
        }
        if (xr is SimulatedXrRuntime { InjectMenuTrigger: true } simulated)
        {
            simulated.MenuTriggerFixtureTick = scenarioTick;
            if (scenarioTick == 35)
                Input.Input.InjectPhysicalMouseMotion(500, 250, 10, 0);
        }
        var aim = xr.MenuAim();
        var trigger = xr.MenuLeftTrigger();
        if (xr is SimulatedXrRuntime { InjectMenuTrigger: true } && aim != null &&
            scenarioTick is >= 0 and < 53 && screen is not GuiScreenSettings)
        {
            var bounds = GameInputBridge.HeadlessSettingsBounds(screen);
            aim = AimAtMenuPixel(extent, bounds.absX + bounds.InnerWidth / 2, bounds.absY + bounds.InnerHeight / 2);
        }
        bool sliderFixture = xr is SimulatedXrRuntime { InjectMenuTrigger: true } &&
            scenarioTick is >= 55 and <= 72;
        if (sliderFixture)
            (aim, trigger) = SampleStockSlider(screen, extent);
        menuRay = Input.Input.UpdateMenuPointer(screen,
            aim is { } pose ? (pose.Position, pose.Orientation) : null, xr.MenuAnchor, extent,
            trigger);
        if (sliderFixture) CheckStockSlider();
    }

    private float stockSliderPressedValue, stockSliderDraggedValue;

    private (XrRuntime.XrGripPose Aim, float Trigger) SampleStockSlider(GuiScreen screen, (int Width, int Height) extent)
    {
        if (screen is not GuiScreenSettings || screen.ElementComposer?.GetSlider("gammaSlider") is not { } slider)
            throw new InvalidOperationException("Menu trigger fixture did not reach the stock graphics slider.");
        var bounds = slider.Bounds;
        double fraction = scenarioTick < 62 ? .22 : scenarioTick < 65 ? .77 : .42;
        double x = bounds.absX + bounds.InnerWidth * fraction;
        double y = scenarioTick is >= 65 and < 70 ? -.25 * extent.Height : bounds.absY + bounds.InnerHeight / 2;
        return (AimAtMenuPixel(extent, x, y), scenarioTick is >= 58 and < 68 ? 1f : 0f);
    }

    private static XrRuntime.XrGripPose AimAtMenuPixel((int Width, int Height) extent, double x, double y)
    {
        double u = x / extent.Width, v = y / extent.Height;
        float angle = (float)((u - .5) * XrRuntime.MenuPanelArcWidth / XrRuntime.MenuPanelRadius);
        return new XrRuntime.XrGripPose(
            new(XrRuntime.MenuPanelRadius * MathF.Sin(angle),
                (float)((.5 - v) * XrRuntime.MenuPanelArcWidth * extent.Height / extent.Width), 0),
            Quaternion.Identity);
    }

    private void CheckStockSlider()
    {
        float gamma = ClientSettings.GammaLevel;
        switch (scenarioTick)
        {
            case 60: stockSliderPressedValue = gamma; break;
            case 64 when gamma > stockSliderPressedValue + .5f: stockSliderDraggedValue = gamma; break;
            case 64: throw new InvalidOperationException("Held OpenXR trigger did not drag the stock gamma slider.");
            case 66 or 69 or 72 when gamma != stockSliderDraggedValue:
                throw new InvalidOperationException("Stock gamma changed on off-panel hold/release or hover after release.");
            case 72:
                Console.WriteLine($"[VulkanStory] Stock gamma slider dragged {stockSliderPressedValue} -> {gamma}; off-panel release ended the drag.");
                break;
        }
    }

    private void AppendMenuPointerSurfaces()
    {
        if (menuRay is not { } ray) return;
        if (menuPointerMesh == 0) UploadMenuPointerMesh();
        var forward = ray.Direction;
        var up = MathF.Abs(forward.Y) < .98f ? Vector3.UnitY : Vector3.UnitX;
        float length = ray.Hit is { } hit ? Vector3.Distance(hit, ray.Origin) : 2.5f;
        if (length > 0)
        {
            var model = Matrix4x4.CreateScale(.006f, .006f, length) *
                Matrix4x4.CreateWorld(ray.Origin + forward * (length / 2), -forward, up);
            menuHandSurfaces[menuHandCount++] = new(menuPointerMesh, menuPointerTexture, model);
        }
        if (ray.Hit is { } marker)
        {
            var model = Matrix4x4.CreateScale(.016f) *
                Matrix4x4.CreateTranslation(marker - forward * .015f);
            menuHandSurfaces[menuHandCount++] = new(menuPointerMesh, menuPointerTexture, model);
        }
    }

    private unsafe void UploadMenuPointerMesh()
    {
        uint white = uint.MaxValue;
        menuPointerTexture = Device.CreateTexture2DRaw(1, 1, 0x1908, (nint)(&white), 4, false);
        try
        {
            byte[] rgba = new byte[32];
            for (int i = 0; i < rgba.Length; i += 4)
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (36, 255, 227, 255);
            menuPointerMesh = Device.CreateMesh(new MeshUploadData
            {
                VerticesCount = 8, IndicesCount = 36, Uv = new float[16], Rgba = rgba,
                xyz = [-.5f,-.5f,-.5f, .5f,-.5f,-.5f, .5f,.5f,-.5f, -.5f,.5f,-.5f,
                       -.5f,-.5f,.5f, .5f,-.5f,.5f, .5f,.5f,.5f, -.5f,.5f,.5f],
                Indices = [0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,4,7, 0,7,3,
                           1,2,6, 1,6,5, 0,1,5, 0,5,4, 3,7,6, 3,6,2],
            }, staticDraw: true);
        }
        catch
        {
            Device.DeleteTexture(menuPointerTexture);
            throw;
        }
    }
}
