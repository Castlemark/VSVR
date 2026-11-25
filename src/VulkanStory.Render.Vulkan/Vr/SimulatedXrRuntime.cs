using System.Diagnostics;
using System.Numerics;
using VulkanStory.Render.Vulkan.Core;
using V = Silk.NET.Vulkan;

namespace VulkanStory.Render.Vulkan.Vr;

/// <summary>Fixed stereo views backed by renderer-owned images, without an OpenXR loader.</summary>
/// <remarks>
/// Eyes sit at (-0.032, 0, 0) and (+0.032, 0, 0) metres with identity orientation (64 mm IPD).
/// Left/right FOVs in radians are (-0.907, 0.785) and (-0.785, 0.907); both use up 0.8, down -0.85.
/// The default eye extent is 2064 x 2208 and the fixed reference revision is 1.
/// </remarks>
internal sealed class SimulatedXrRuntime : XrRuntime
{
    private readonly OpenXrEyeView[] eyes = [
        new(new Vector3(-0.032f, 0, 0), Quaternion.Identity, -0.907f, 0.785f, 0.8f, -0.85f),
        new(new Vector3(0.032f, 0, 0), Quaternion.Identity, -0.785f, 0.907f, 0.8f, -0.85f) ];
    private readonly VulkanImage?[] images = new VulkanImage?[5];
    private readonly (int Width, int Height)[] eyeExtents;
    private readonly bool[] copied = new bool[2];
    private long? previousBegin;
    private bool frameOpen, disposed;
    private uint gazeFrame;
    private readonly bool skipFrames = Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_MENU_STANDBY") == "1";
    private readonly float menuLean = float.TryParse(Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_MENU_LEAN"),
        System.Globalization.CultureInfo.InvariantCulture, out float shift) && float.IsFinite(shift) ? shift : 0f;
    internal override bool SupportsScreenPanel { get; } =
        Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_NO_CYLINDER") != "1";
    internal override bool SupportsMenuProjection => SupportsScreenPanel && !panelOnly;
    private readonly bool panelOnly = Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_PANEL_ONLY") == "1";
    internal override int AcquireScreenPanelImage() => SupportsMenuProjection ? PanelImageSlot : 0;
    internal override (Vector3 Position, Quaternion Heading) MenuAnchor => (Vector3.Zero, Quaternion.Identity);
    internal override OpenXrEyeView MenuEye(int eye) => eyes[eye] with
    {
        Position = eyes[eye].Position + new Vector3(menuLean, 0, 0),
    };
    internal int MenuGripFrame { get; private set; }
    private uint lastMenuGripFrame;
    internal bool InjectMenuHands => InjectMenuPointer || injectMenuHands;
    private readonly bool injectMenuHands = Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_MENU_HANDS") == "1";
    internal bool InjectMenuPointer => InjectMenuTrigger || injectMenuPointer;
    private readonly bool injectMenuPointer = Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_MENU_POINTER") == "1";
    internal bool InjectMenuTrigger { get; } = Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_MENU_TRIGGER") == "1";
    internal int? MenuTriggerFixtureTick { get; set; }
    private static readonly XrGripPose SettingsAim =
        new(new(-.24f, -.17f, -.55f), Quaternion.CreateFromYawPitchRoll(.564f, .107f, 0));
    internal override XrGripPose? MenuAim()
    {
        if (!InjectMenuPointer || !ShouldRender) return null;
        MenuGrips();
        if (InjectMenuTrigger)
            return MenuTriggerFixtureTick is >= 16 and < 21 ? null : SettingsAim;
        var origin = new Vector3(-.27f, -.29f, -.55f);
        return MenuGripFrame switch
        {
            // The full-size main-menu fixture places Settings at about (8%, 51%).
            >= 30 => SettingsAim,
            >= 24 => new XrGripPose(origin, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -.75f)),
            >= 18 => null,
            _ => new XrGripPose(origin, Quaternion.Identity),
        };
    }
    internal override float? MenuLeftTrigger() => !InjectMenuTrigger || !ShouldRender || MenuTriggerFixtureTick == null
        ? null : MenuTriggerFixtureTick is (>= 12 and < 26) or (>= 32 and < 38) or (>= 45 and < 48) ? 1f : 0f;
    private readonly bool disableMenuHandOverlay =
        Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_NO_MENU_OVERLAY") == "1";
    internal override bool SupportsMenuHandOverlay => InjectMenuHands && SupportsMenuProjection && !disableMenuHandOverlay;
    private int copiedMenuHands;
    internal bool MenuOverlaySubmitted { get; private set; }
    internal override void MarkMenuHandCopied(int eye) => copiedMenuHands |= 1 << eye;
    internal override int AcquireMenuHandImage(int eye) => SupportsMenuHandOverlay ? FirstHandImageSlot + eye : -1;
    internal override (XrGripPose? Left, XrGripPose? Right) MenuGrips()
    {
        if (!InjectMenuHands || !ShouldRender) return default;
        if (lastMenuGripFrame != gazeFrame)
        {
            lastMenuGripFrame = gazeFrame;
            MenuGripFrame++;
        }
        var left = new XrGripPose(new(-.27f, -.29f, -.55f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -.32f));
        var right = new XrGripPose(new(.30f, -.23f, -.62f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -.45f));
        return MenuGripFrame switch
        {
            >= 30 => (new XrGripPose(new(-.24f, -.17f, -.55f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .64f)),
                      new XrGripPose(new(.29f, -.35f, -.62f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -.58f))),
            >= 24 => (left, null),
            >= 18 => (null, right),
            _ => (left, right),
        };
    }
    internal override bool HasEyeTracking { get; } =
        Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_FOVEATION_GAZE") == "1";

    private SimulatedXrRuntime((int Width, int Height) left, (int Width, int Height) right)
    {
        eyeExtents = [left, right];
        ColorFormat = V.Format.B8G8R8A8Srgb;
        Running = true;
        RuntimeName = "simulated";
        Status = "simulated: waiting for the Vulkan device.";
        FrameStatus = "Waiting for the first simulated frame.";
    }

    internal static SimulatedXrRuntime Create((int Width, int Height) eyeSize, (int Width, int Height) rightEyeSize)
    {
        if (eyeSize == (0, 0)) eyeSize = (2064, 2208);
        if (rightEyeSize == (0, 0)) rightEyeSize = eyeSize;
        if (eyeSize.Width <= 0 || eyeSize.Height <= 0 ||
            rightEyeSize.Width <= 0 || rightEyeSize.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(eyeSize), "Simulated eye dimensions must be positive.");
        return new SimulatedXrRuntime(eyeSize, rightEyeSize);
    }

    internal override void Attach(VulkanContext device)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (images[0] != null) throw new InvalidOperationException("The simulated XR runtime is already attached.");
        const V.ImageUsageFlags usage = V.ImageUsageFlags.TransferDstBit | V.ImageUsageFlags.TransferSrcBit |
            V.ImageUsageFlags.ColorAttachmentBit;
        try
        {
            for (int eye = 0; eye < (SupportsMenuHandOverlay ? images.Length : FirstHandImageSlot); eye++)
            {
                var (width, height) = EyeExtent(eye == PanelImageSlot ? 0 :
                    eye >= FirstHandImageSlot ? eye - FirstHandImageSlot : eye);
                ValidateEyeExtent(device, eye, (uint)width, (uint)height);
                images[eye] = new VulkanImage(device, (uint)width, (uint)height, ColorFormat, usage, V.ImageAspectFlags.ColorBit);
            }
        }
        catch { Dispose(); throw; }
        Status = $"simulated: left {eyeExtents[0].Width}x{eyeExtents[0].Height}, right {eyeExtents[1].Width}x{eyeExtents[1].Height}.";
    }

    internal override void PollEvents() { }

    internal override void BeginFrame()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (frameOpen) throw new InvalidOperationException("The previous simulated XR frame has not ended.");
        if (images[0] == null) throw new InvalidOperationException("The simulated XR runtime is not attached.");
        long now = Stopwatch.GetTimestamp();
        FrameDeltaSeconds = previousBegin is { } previous
            ? (float)Math.Clamp((now - previous) / (double)Stopwatch.Frequency, 0, .1) : null;
        previousBegin = now;
        frameOpen = true;
        gazeFrame++;
        ShouldRender = !skipFrames || gazeFrame % 4 >= 2;
        Array.Clear(copied);
        copiedMenuHands = 0;
        FrameStatus = ShouldRender ? "Simulated eye images ready." : "Simulated runtime requests no rendering.";
    }

    internal override (int Width, int Height) EyeExtent(int eye) => eyeExtents[eye];
    internal override OpenXrEyeView Eye(int eye) => eyes[eye];
    internal override bool TryGetEyeGaze(int eye, out Vector2 uv)
    {
        // Move every frame to exercise slot reuse and map uploads; periodically
        // simulate a lost sample to exercise full-rate rendering.
        float shift = (gazeFrame % 37 - 18f) * .006f;
        uv = eye == 0 ? new Vector2(.42f + shift, .43f - shift) : new Vector2(.57f + shift, .48f - shift);
        return HasEyeTracking && ShouldRender && gazeFrame % 67 != 0;
    }
    internal override V.Image Image(int eye) => images[eye]?.Handle ??
        throw new InvalidOperationException("The simulated XR eye image is not attached.");
    internal override void MarkCopied(int eye) => copied[eye] = true;
    internal override void DiscardProjection() => Array.Clear(copied);
    internal override void SuppressFrame(string? reason)
    {
        ShouldRender = false;
        FrameStatus = reason ?? "Scene transition/loading hold; simulated frame suppressed.";
    }

    internal override void EndFrame(FrameTimeline? submittedTimeline = null, ulong submittedValue = 0)
    {
        if (!frameOpen) return;
        MenuOverlaySubmitted = ShouldRender && ScreenPanelExtent.HasValue &&
            (MenuPanelInProjection ? MenuHandsInProjection && copied[0] && copied[1] : copiedMenuHands == 3);
        if (ShouldRender)
            FrameStatus = ScreenPanelExtent.HasValue
                ? copied[0] && copied[1] ? "Simulated stereo menu projection and panel copied." : "Simulated menu panel copied."
                : copied[0] && copied[1]
                ? "Simulated stereo scene copied."
                : "Simulated frame ended without complete eye copies.";
        frameOpen = ShouldRender = false;
        ScreenPanelExtent = null;
        ClearComposedMenu();
        Array.Clear(copied);
    }

    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        EndFrame();
        Running = ShouldRender = false;
        FrameDeltaSeconds = null;
        // The Vulkan device owner drains GPU work before releasing these images.
        for (int eye = 0; eye < images.Length; eye++)
        {
            images[eye]?.Dispose();
            images[eye] = null;
        }
        Status = "simulated: disposed.";
        FrameStatus = "Simulated stereo stopped.";
    }
}
