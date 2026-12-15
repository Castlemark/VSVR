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
    private readonly VulkanImage?[] images = new VulkanImage?[2];
    private readonly (int Width, int Height)[] eyeExtents;
    private readonly bool[] copied = new bool[2];
    private long? previousBegin;
    private bool frameOpen, disposed;
    private uint gazeFrame;
    internal override (Vector3 Position, Quaternion Heading) MenuAnchor => (Vector3.Zero, Quaternion.Identity);
    internal override OpenXrEyeView MenuEye(int eye) => eyes[eye];
    internal Vector3? SimulatedGazeDirection { private get; set; }
    internal Vector3? SimulatedGazeOrigin { get; set; }
    internal float? SimulatedFrameInterval { private get; set; }
    internal bool DropRightCopyThisFrame { private get; set; }
    internal override Vector3? EyeGazeDirection => SimulatedGazeDirection;
    internal override Vector3? EyeGazeOrigin => SimulatedGazeDirection != null ? SimulatedGazeOrigin : null;

    internal void SetHeadYaw(float yaw) => SetHeadPose(default, yaw);

    internal void RecenterLocalYaw(float yaw)
    {
        var oldFromNew = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        var newFromOld = Quaternion.Conjugate(oldFromNew);
        LocalToAnchorRotation = Quaternion.Normalize(Quaternion.Concatenate(oldFromNew, LocalToAnchorRotation));
        for (int eye = 0; eye < eyes.Length; eye++)
            eyes[eye] = eyes[eye] with
            {
                Position = Vector3.Transform(eyes[eye].Position, newFromOld),
                Orientation = Quaternion.Concatenate(eyes[eye].Orientation, newFromOld)
            };
    }

    internal void SetHeadPose(Vector3 position, float yaw, float pitch = 0)
    {
        var heading = Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0);
        for (int eye = 0; eye < eyes.Length; eye++)
            eyes[eye] = eyes[eye] with
            {
                Position = position + Vector3.Transform(new(eye == 0 ? -.032f : .032f, 0, 0), heading),
                Orientation = heading
            };
    }
    internal override bool HasEyeTracking { get; } =
        Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_FOVEATION_GAZE") == "1";

    private SimulatedXrRuntime((int Width, int Height) left, (int Width, int Height) right)
    {
        eyeExtents = [left, right];
        ColorFormat = V.Format.B8G8R8A8Srgb;
        Running = true;
        SessionGeneration = 1;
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
            V.ImageUsageFlags.ColorAttachmentBit | V.ImageUsageFlags.SampledBit;
        try
        {
            for (int eye = 0; eye < images.Length; eye++)
            {
                var (width, height) = EyeExtent(eye);
                ValidateEyeExtent(device, eye, (uint)width, (uint)height);
                images[eye] = new VulkanImage(device, (uint)width, (uint)height, ColorFormat, usage,
                    V.ImageAspectFlags.ColorBit, V.ImageCreateFlags.CreateMutableFormatBit);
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
        FrameElapsedSeconds = SimulatedFrameInterval ?? (previousBegin is { } previous
            ? (float)((now - previous) / (double)Stopwatch.Frequency) : (float?)null);
        FrameTimeSeconds += FrameElapsedSeconds ?? 0;
        previousBegin = now;
        frameOpen = true;
        DropRightCopyThisFrame = false;
        WorldSubmittedThisFrame = false;
        gazeFrame++;
        ShouldRender = true;
        Array.Clear(copied);
        FrameStatus = "Simulated eye images ready.";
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
    internal override void MarkCopied(int eye) => copied[eye] = eye != 1 || !DropRightCopyThisFrame;
    internal override void DiscardProjection() => Array.Clear(copied);
    internal override void SuppressFrame(string? reason)
    {
        ShouldRender = false;
        FrameStatus = reason ?? "Scene transition/loading hold; simulated frame suppressed.";
    }

    internal override void EndFrame(FrameTimeline? submittedTimeline = null, ulong submittedValue = 0)
    {
        if (!frameOpen) return;
        bool stereo = ShouldRender && copied[0] && copied[1];
        bool composedMenu = stereo && MenuPanelInProjection;
        WorldSubmittedThisFrame = stereo && !composedMenu;
        if (ShouldRender)
            FrameStatus = composedMenu
                ? "Simulated composed stereo menu copied."
                : stereo
                ? "Simulated stereo scene copied."
                : "Simulated frame ended without complete eye copies.";
        frameOpen = ShouldRender = false;
        ClearComposedMenu();
        Array.Clear(copied);
    }

    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        EndFrame();
        Running = ShouldRender = false;
        FrameElapsedSeconds = null;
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
