using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private bool stockBackdropUnavailable;
    private bool stockMenuVolumetricUnavailable;
    private readonly long menuMotionStart = Stopwatch.GetTimestamp();
    private bool menuEyesCaptured;
    private int curvedMenuMesh;
    private float curvedMenuAspect;
    private string? pendingMenuCaptureName;
    private readonly (VulkanBuffer Buffer, int Width, int Height)?[] pendingBackdropOnly = new (VulkanBuffer, int, int)?[2];
    private readonly (VulkanBuffer Buffer, int Width, int Height)?[] pendingPanelOnly = new (VulkanBuffer, int, int)?[2];
    private readonly (VulkanBuffer Buffer, int Width, int Height)?[] pendingMenuEyes = new (VulkanBuffer, int, int)?[2];
    private static readonly bool CaptureMenuEyes = Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_MENU_EYES") == "1";
    private static readonly bool CaptureComposedMenu =
        Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_MENU_COMPOSED") == "1";
    private static readonly bool DisableStockBackdrop =
        Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_NO_MEADOW") == "1";
    private static readonly bool FailStockBackdropFixture =
        Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_STOCK_MENU_FAIL") == "1";

    private string? MenuCaptureName(string id) =>
        Device.OpenXr is SimulatedXrRuntime && HeadlessHarnessOptions.KeepWindowHidden &&
        HeadlessHarnessOptions.FrameDirectory != null &&
        HeadlessHarnessOptions.Scenario is { Context: "main" } scenario && scenario.Id == id
            ? scenario.Actions.FirstOrDefault(action =>
                action.Tick == scenarioTick && action.Kind == HeadlessScenarioActionKind.Capture)?.Name
            : null;

    private string? PresentationCaptureName => MenuCaptureName("stereo-menu-presentation");

    private bool RenderMenuBackdrop(int panelTexture, bool retainDesktopRaster = false)
    {
        var xr = Device.OpenXr!;
        bool simulated = xr is SimulatedXrRuntime;
        string? hiddenScenario = simulated && HeadlessHarnessOptions.KeepWindowHidden
            ? HeadlessHarnessOptions.Scenario?.Id : null;
        int cloudMode = ClientSettings.CloudRenderMode;
        bool volumetric = cloudMode == 1;
        bool drawBackdrop = !stockBackdropUnavailable && !(volumetric && stockMenuVolumetricUnavailable) &&
            !(simulated && DisableStockBackdrop);
        int shadowQuality = ClientSettings.ShadowMapQuality;
        // Sample once for the stereo pair. Keep the existing cloud settings A/B deterministic.
        double motionSeconds = hiddenScenario switch
        {
            "stereo-menu-clouds" => 0,
            "stereo-menu-motion" => Math.Max(0, scenarioTick.GetValueOrDefault() - 45) * (8.0 / 30),
            _ => Stopwatch.GetElapsedTime(menuMotionStart).TotalSeconds,
        };
        bool swayFoliage = ClientSettings.WavingFoliage && hiddenScenario != "stereo-menu-clouds";
        string? presentationCapture = PresentationCaptureName;
        string? namedCapture = presentationCapture ?? MenuCaptureName("stereo-menu-motion") ??
            MenuCaptureName("stereo-menu-clouds");
        bool capture = false;
        if (simulated && HeadlessHarnessOptions.FrameDirectory != null)
        {
            capture = namedCapture != null ||
                (CaptureMenuEyes && (!CaptureComposedMenu || scenarioTick is >= 20) && !menuEyesCaptured);
        }
        bool composedCapture = namedCapture != null || CaptureComposedMenu;
        try
        {
            var panel = new VulkanDevice.MenuSurface(GetCurvedMenuMesh(xr.ScreenPanelAspect), panelTexture, Opaque: true);
            ReadOnlySpan<VulkanDevice.MenuSurface> panelSurface = [panel];
            for (int eye = 0; eye < 2; eye++)
            {
                var extent = xr.EyeExtent(eye);
                if (retainDesktopRaster) Device.SelectOpenXrLoadingBackdrop(eye);
                else Device.SelectOpenXrDefaultFramebuffer(eye);
                try
                {
                    Device.DrawMenuProjection(eye, [], new Vector4(0, 0, 0, 1));
                    if (drawBackdrop)
                    {
                        try
                        {
                            if (simulated && HeadlessHarnessOptions.KeepWindowHidden && FailStockBackdropFixture && eye == 1)
                                throw new InvalidOperationException("Simulated right-eye backdrop failure.");
                            Graphics.DrawStockMenuBackdrop(eye, cloudMode, ClientSettings.MipMapLevel,
                                services.RendererSettings.EffectiveTerrainLodBias, shadowQuality, motionSeconds, swayFoliage,
                                new VulkanDevice.MenuDisplayAdjustment(ClientSettings.ExtraGammaLevel, ClientSettings.BrightnessLevel,
                                    ClientSettings.ExtraContrastLevel, ClientSettings.SepiaLevel));
                        }
                        catch (GameGraphicsAdapter.StockMenuCloudUnavailableException error)
                        {
                            stockMenuVolumetricUnavailable = true;
                            throw new InvalidOperationException(
                                error.Message + "; keeping the menu against black while Volumetric is selected.", error.InnerException);
                        }
                        catch (Exception error) when (GameGraphicsAdapter.IsStockMenuBackdropFailure(error))
                        {
                            stockBackdropUnavailable = true;
                            throw new InvalidOperationException("Stock VR Menu Backdrop unavailable; keeping the menu against black.", error);
                        }
                    }
                    if (namedCapture != null) QueueMenuEyeCapture(pendingBackdropOnly, eye, extent);
                    if (capture && !composedCapture) QueueMenuEyeCapture(pendingMenuEyes, eye, extent);
                    Device.DrawMenuProjection(eye, panelSurface, null);
                    if (presentationCapture != null) QueueMenuEyeCapture(pendingPanelOnly, eye, extent);
                    Device.DrawMenuProjection(eye, menuHandSurfaces.AsSpan(0, menuHandCount), null);
                    if (capture && composedCapture) QueueMenuEyeCapture(pendingMenuEyes, eye, extent);
                    Device.CopyOpenXrEye(eye);
                }
                finally
                {
                    if (retainDesktopRaster) Device.SelectOpenXrLoadingBackdrop(null);
                }
            }
            xr.MarkComposedMenu(menuHandCount != 0);
            stockBackdropSubmittedThisFrame |= drawBackdrop;
            menuEyesCaptured |= capture;
            if (capture) pendingMenuCaptureName = namedCapture;
            return true;
        }
        catch (InvalidOperationException error)
        {
            xr.DiscardProjection();
            ReleaseMenuEyeCaptures(pendingBackdropOnly, defer: true);
            ReleaseMenuEyeCaptures(pendingPanelOnly, defer: true);
            ReleaseMenuEyeCaptures(pendingMenuEyes, defer: true);
            if (drawBackdrop && (stockBackdropUnavailable || (volumetric && stockMenuVolumetricUnavailable)))
            {
                platform.Logger.Warning("{0} {1}", error.Message, error.InnerException?.Message ?? "");
                if (stockBackdropUnavailable) Graphics.ReleaseStockMenuBackdrop();
                return RenderMenuBackdrop(panelTexture, retainDesktopRaster);
            }
            platform.Logger.Warning("VR stereo menu unavailable; retaining the cylinder panel: {0}", error.Message);
            return false;
        }
        finally { Device.SelectOpenXrDefaultFramebuffer(0); }

    }

    private int GetCurvedMenuMesh(float aspect)
    {
        if (curvedMenuMesh != 0 && curvedMenuAspect == aspect) return curvedMenuMesh;
        const int strips = 96;
        const int vertices = (strips + 1) * 2;
        var xyz = new float[vertices * 3];
        var uv = new float[vertices * 2];
        var rgba = new byte[vertices * 4];
        var indices = new int[strips * 6];
        Array.Fill(rgba, byte.MaxValue);
        float halfHeight = XrRuntime.MenuPanelArcWidth / (2 * aspect);
        for (int strip = 0; strip <= strips; strip++)
        {
            float u = strip / (float)strips;
            float angle = (u - .5f) * XrRuntime.MenuPanelArcWidth / XrRuntime.MenuPanelRadius;
            float x = MathF.Sin(angle) * XrRuntime.MenuPanelRadius;
            float z = -MathF.Cos(angle) * XrRuntime.MenuPanelRadius;
            int bottom = strip * 2, top = bottom + 1;
            xyz[bottom * 3] = xyz[top * 3] = x;
            xyz[bottom * 3 + 1] = -halfHeight;
            xyz[top * 3 + 1] = halfHeight;
            xyz[bottom * 3 + 2] = xyz[top * 3 + 2] = z;
            uv[bottom * 2] = uv[top * 2] = u;
            uv[top * 2 + 1] = 1;
            if (strip == strips) continue;
            int i = strip * 6;
            indices[i] = bottom;
            indices[i + 1] = bottom + 2;
            indices[i + 2] = top;
            indices[i + 3] = bottom + 2;
            indices[i + 4] = top + 2;
            indices[i + 5] = top;
        }
        int next = Device.CreateMesh(new MeshUploadData
        {
            VerticesCount = vertices, IndicesCount = indices.Length, xyz = xyz, Uv = uv, Rgba = rgba, Indices = indices,
        }, staticDraw: true);
        if (curvedMenuMesh != 0) Device.DeleteMesh(curvedMenuMesh);
        curvedMenuAspect = aspect;
        return curvedMenuMesh = next;
    }

    private void QueueMenuEyeCapture((VulkanBuffer Buffer, int Width, int Height)?[] captures, int eye,
        (int Width, int Height) extent)
    {
        var (width, height) = extent;
        var buffer = Device.CreateReadbackBuffer(checked((ulong)width * (ulong)height * 4));
        captures[eye] = (buffer, width, height);
        Device.CopyTextureToReadbackBuffer(Device.DefaultColorTextureId, (uint)width, (uint)height, buffer);
    }

    private void WriteMenuEyeCaptures()
    {
        if (pendingMenuEyes[0] == null) return;
        Device.FinishGlWork();
        var directory = HeadlessHarnessOptions.FrameDirectory!;
        string prefix = pendingMenuCaptureName is { } name ? name + "-" : "";
        try
        {
            Directory.CreateDirectory(directory);
            Write(pendingBackdropOnly, "backdrop");
            Write(pendingPanelOnly, "panel");
            Write(pendingMenuEyes, "eye");
        }
        finally
        {
            pendingMenuCaptureName = null;
            ReleaseMenuEyeCaptures(pendingBackdropOnly, defer: false);
            ReleaseMenuEyeCaptures(pendingPanelOnly, defer: false);
            ReleaseMenuEyeCaptures(pendingMenuEyes, defer: false);
        }

        void Write((VulkanBuffer Buffer, int Width, int Height)?[] captures, string stage)
        {
            for (int eye = 0; eye < captures.Length; eye++)
            {
                if (captures[eye] is not { } capture) continue;
                byte[] bgra = new byte[checked(capture.Width * capture.Height * 4)];
                Marshal.Copy(capture.Buffer.Mapped, bgra, 0, bgra.Length);
                // The default raster attachment is RGBA8; the PNG writer expects BGRA.
                for (int i = 0; i < bgra.Length; i += 4)
                    (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
                WriteHeadlessPng(Path.Combine(directory, $"{prefix}menu-{stage}-{eye}.png"), capture.Width, capture.Height, bgra);
            }
        }
    }

    private void ReleaseMenuEyeCaptures((VulkanBuffer Buffer, int Width, int Height)?[] captures, bool defer)
    {
        for (int eye = 0; eye < captures.Length; eye++)
        {
            if (captures[eye] is { } capture)
            {
                if (defer) Device.DeferBufferDeletion(capture.Buffer);
                else capture.Buffer.Dispose();
            }
            captures[eye] = null;
        }
    }
}
