using System.Diagnostics;
using System.Numerics;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Settings;
using Slot = VulkanStory.Settings.VrControls.Slot;
using V = Silk.NET.Vulkan;

namespace VulkanStory.Render.Vulkan.Vr;

internal enum XrProfileCall
{
    xrAcquireSwapchainImage,
    xrWaitSwapchainImage,
    xrReleaseSwapchainImage,
    xrEndFrame,
    EndFrameQueueLock,
    EndFrameNative,
    EndFrameGpuCompleteAtEntry,
    EndFrameGpuCompletedBetweenSamples,
    EndFrameGpuPendingAtExit,
    StereoEndFrameToNextWait,
    Count,
}

internal struct XrCallTiming
{
    internal int Calls;
    internal long TotalTicks, MaxTicks;

    internal void Accumulate(int calls, long totalTicks, long maxTicks)
    {
        Calls += calls;
        TotalTicks += totalTicks;
        MaxTicks = Math.Max(MaxTicks, maxTicks);
    }
}

internal abstract unsafe class XrRuntime : IDisposable
{
    internal static readonly bool ProfileTimedRun =
        Environment.GetEnvironmentVariable("VULKANSTORY_OPENXR_PROFILE") == "1";
    internal static readonly bool ProfileEndFrameDetail = ProfileTimedRun &&
        Environment.GetEnvironmentVariable("VULKANSTORY_OPENXR_END_FRAME_DETAIL") == "1";
    internal static readonly bool TimedValidationRequested =
        Environment.GetEnvironmentVariable("VULKANSTORY_OPENXR_TIMED_VALIDATION") == "1";
    internal long? WaitFrameTicks { get; private protected set; }
    private readonly XrCallTiming[]? callTimings = ProfileTimedRun ? new XrCallTiming[(int)XrProfileCall.Count] : null;
    internal ReadOnlySpan<XrCallTiming> CallTimings => callTimings;

    private protected void ResetCallTimings()
    {
        if (callTimings is not null) Array.Clear(callTimings);
    }

    private protected void RecordCallTiming(XrProfileCall call, long started) =>
        RecordCallDuration(call, Stopwatch.GetTimestamp() - started);

    private protected void RecordCallDuration(XrProfileCall call, long ticks)
    {
        if (callTimings is null) return;
        callTimings[(int)call].Accumulate(1, ticks, ticks);
    }
    internal Quaternion LocalToAnchorRotation { get; private protected set; } = Quaternion.Identity;
    internal Vector3 LocalToAnchorTranslation { get; private protected set; }
    internal bool Running { get; private protected set; }
    internal bool ShouldRender { get; private protected set; }
    internal bool WorldSubmittedThisFrame { get; private protected set; }
    internal uint SessionGeneration { get; private protected set; }
    internal abstract (int Width, int Height) EyeExtent(int eye);
    internal V.Format ColorFormat { get; private protected set; }
    internal V.Format TransferFormat => ColorFormat == V.Format.B8G8R8A8Srgb ? V.Format.B8G8R8A8Unorm : V.Format.R8G8B8A8Unorm;
    internal double FrameTimeSeconds { get; private protected set; }
    internal float? FrameElapsedSeconds { get; private protected set; }
    internal float? FrameDeltaSeconds => FrameElapsedSeconds is { } elapsed ? Math.Clamp(elapsed, 0, .1f) : null;
    internal string Status { get; private protected set; } = "OpenXR is starting.";
    internal string RuntimeName { get; private protected set; } = "";
    internal string FrameStatus { get; private protected set; } = "Waiting for session readiness.";

    internal virtual V.Result CreateVulkanInstance(V.Vk vk, V.InstanceCreateInfo* createInfo, out V.Instance created) =>
        vk.CreateInstance(createInfo, null, out created);

    // Null leaves adapter enumeration, preference and usability checks to the context.
    internal virtual V.PhysicalDevice? SelectPhysicalDevice(V.Instance vkInstance) => null;

    internal virtual V.Result CreateVulkanDevice(V.Vk vk, V.PhysicalDevice physical, V.DeviceCreateInfo* createInfo, out V.Device created) =>
        vk.CreateDevice(physical, createInfo, null, out created);

    internal abstract void Attach(VulkanContext device);

    protected static void ValidateEyeExtent(VulkanContext device, int eye, uint width, uint height,
        uint maxWidth = uint.MaxValue, uint maxHeight = uint.MaxValue)
    {
        device.Api.GetPhysicalDeviceProperties(device.PhysicalDevice, out V.PhysicalDeviceProperties properties);
        var limits = properties.Limits;
        maxWidth = Math.Min(maxWidth, Math.Min(limits.MaxImageDimension2D,
            Math.Min(limits.MaxFramebufferWidth, limits.MaxViewportDimensions[0])));
        maxHeight = Math.Min(maxHeight, Math.Min(limits.MaxImageDimension2D,
            Math.Min(limits.MaxFramebufferHeight, limits.MaxViewportDimensions[1])));
        // The stock post chain includes quarter-resolution attachments.
        if (width < 4 || height < 4 || width > maxWidth || height > maxHeight ||
            width > int.MaxValue || height > int.MaxValue)
            throw new NotSupportedException($"XR eye {eye} recommended extent {width}x{height} is unsupported " +
                $"(minimum 4x4; runtime/device maximum {maxWidth}x{maxHeight}).");
    }

    internal abstract void PollEvents();
    internal abstract void BeginFrame();
    internal abstract OpenXrEyeView Eye(int eye);
    internal virtual bool HasEyeTracking => false;
    internal virtual Vector3? EyeGazeDirection => null;
    internal virtual Vector3? EyeGazeOrigin => null;
    // Render-owner query for the current focused renderable frame (0 = left, 1 = right).
    // UV is normalized submitted-eye raster space (top-left origin), or default on failure.
    internal virtual bool TryGetEyeGaze(int eye, out Vector2 uv)
    {
        uv = default;
        return false;
    }

    internal abstract V.Image Image(int eye);
    internal enum Projection { None, World, Menu }
    private Projection leftEye, rightEye;
    internal Projection ReadyProjection => ShouldRender && leftEye == rightEye ? leftEye : Projection.None;

    internal void CompleteEye(int eye, Projection projection)
    {
        if (eye == 0) leftEye = projection;
        else if (eye == 1) rightEye = projection;
        else throw new ArgumentOutOfRangeException(nameof(eye));
    }

    internal XrDepthFrame Depth { get; } = new();
    internal virtual bool NeedsMovement => false;
    internal virtual bool NeedsMotion => false;
    internal virtual Silk.NET.Vulkan.Image DepthImage(int eye) => default;
    internal void DiscardProjection()
    {
        Depth.Discard();
        ClearProjection();
    }
    protected void ClearProjection() => leftEye = rightEye = Projection.None;
    internal readonly record struct MenuPointerSample(HandTracking Left, HandTracking Right)
    {
        internal XrGripPose? Aim => Left.Aim.FullyTracked;
        internal float? Trigger => Left.TriggerOrSelect;
        internal MenuPointerSample(XrGripPose aim, float trigger) : this(default(HandTracking) with
        {
            Aim = new(aim.Position, aim.Orientation, true, true), Trigger = trigger
        }, default) { }
    }
    internal readonly record struct TrackedPose(Vector3? Position, Quaternion? Orientation,
        bool PositionTracked, bool OrientationTracked)
    {
        internal XrGripPose? FullyTracked => PositionTracked && OrientationTracked &&
            Position is { } p && Orientation is { } q ? new(p, q) : null;
    }

    // Null controls are unavailable, distinct from neutral values.
    internal readonly record struct HandTracking(string? Profile, TrackedPose Aim, TrackedPose Grip,
        ulong DigitalAvailable, ulong DigitalPressed, float? Trigger, float? Squeeze, float? Scroll, Vector2? Stick)
    {
        internal float? TriggerOrSelect => Trigger ?? (Select is { } down ? (down ? 1f : 0f) : (float?)null);

        internal float? ButtonValue(VrControls.Physical input) => input.Action.Slot switch
        {
            Slot.Trigger => Trigger,
            Slot.Squeeze => Squeeze,
            Slot.Digital when Read(input.Control) is { } down => down ? 1f : 0f,
            _ => null
        };

        // Replay hands can be used on either side. Set both bits for paired buttons;
        // the resolver reads only the physical control belonging to that hand.
        public HandTracking(string? Profile, TrackedPose Aim, TrackedPose Grip,
            float? Trigger, bool? Bumper, float? Scroll, bool? Select = null, Vector2? Stick = null,
            bool? A = null, bool? B = null, bool? X = null, bool? Y = null,
            bool? Menu = null, float? Squeeze = null, bool? StickClick = null,
            ulong ExtraAvailable = 0, ulong ExtraPressed = 0)
            : this(Profile, Aim, Grip, ExtraAvailable, ExtraPressed, Trigger, Squeeze, Scroll, Stick)
        {
            this.Bumper = Bumper;
            this.Select = Select;
            this.A = A;
            this.B = B;
            this.X = X;
            this.Y = Y;
            this.Menu = Menu;
            this.StickClick = StickClick;
        }

        private const VrControl Bumpers = VrControl.LeftBumper | VrControl.RightBumper;
        private const VrControl Selects = VrControl.LeftSelect | VrControl.RightSelect;
        private const VrControl Xs = VrControl.LeftX | VrControl.RightX;
        private const VrControl Ys = VrControl.LeftY | VrControl.RightY;
        private const VrControl Menus = VrControl.LeftMenu | VrControl.RightMenu;
        private const VrControl StickClicks = VrControl.LeftStickClick | VrControl.RightStickClick;
        private const ulong Legacy = (ulong)(Bumpers | Selects | Xs | Ys | Menus | StickClicks | VrControl.RightA | VrControl.RightB);
        public ulong ExtraAvailable
        {
            get => DigitalAvailable & ~Legacy;
            init => DigitalAvailable = (DigitalAvailable & Legacy) | (value & ~Legacy);
        }
        public ulong ExtraPressed
        {
            get => DigitalPressed & ~Legacy;
            init => DigitalPressed = (DigitalPressed & Legacy) | (value & ~Legacy);
        }

        private bool? Read(VrControl mask) => (DigitalAvailable & (ulong)mask) == 0 ? null : (DigitalPressed & (ulong)mask) != 0;
        private (VrControl Mask, bool? Down) Button
        {
            init
            {
                ulong mask = (ulong)value.Mask;
                DigitalAvailable = value.Down.HasValue ? DigitalAvailable | mask : DigitalAvailable & ~mask;
                DigitalPressed = value.Down == true ? DigitalPressed | mask : DigitalPressed & ~mask;
            }
        }

        public bool? Bumper { get => Read(Bumpers); init => Button = (Bumpers, value); }
        public bool? Select { get => Read(Selects); init => Button = (Selects, value); }
        public bool? A { get => Read(VrControl.RightA); init => Button = (VrControl.RightA, value); }
        public bool? B { get => Read(VrControl.RightB); init => Button = (VrControl.RightB, value); }
        public bool? X { get => Read(Xs); init => Button = (Xs, value); }
        public bool? Y { get => Read(Ys); init => Button = (Ys, value); }
        public bool? Menu { get => Read(Menus); init => Button = (Menus, value); }
        public bool? StickClick { get => Read(StickClicks); init => Button = (StickClicks, value); }

        internal static HandTracking FromActions(string? profile, TrackedPose aim, TrackedPose grip,
            ReadOnlySpan<float?> values, VrControl available, VrControl pressed)
        {
            float? scroll = values[(int)Slot.Scroll];
            Vector2? stick = values[(int)Slot.StickX] is { } x && scroll is { } y ? new Vector2(x, y) : null;
            return new(profile, aim, grip, (ulong)available, (ulong)pressed,
                values[(int)Slot.Trigger], values[(int)Slot.Squeeze], scroll, stick);
        }
    }
    internal readonly record struct TrackingFrame(long DisplayTime, uint SessionGeneration, ulong LocalSpace,
        bool Focused, TrackedPose Head, HandTracking Left, HandTracking Right, uint InputRevision,
        bool RightPrimaryHand = false)
    {
        internal bool CanLook => Head.OrientationTracked && Head.Orientation != null;
        internal HandTracking PrimaryHand => RightPrimaryHand ? Right : Left;
    }
    internal TrackingFrame Tracking { get; private protected set; }
    internal virtual bool SuppliesGameplayInput => true;
    internal virtual (XrMenuControllerModel? Left, XrMenuControllerModel? Right) SampleMenuControllers() => default;
    internal const float MenuPanelRadius = 2f;
    internal const float MenuPanelArcWidth = 2.5f;
    internal const float MenuMarkerAngularRadiusTangent = .007f;
    internal abstract (Vector3 Position, Quaternion Heading) MenuAnchor { get; }
    internal virtual OpenXrEyeView MenuEye(int eye) => Eye(eye);

    internal readonly record struct XrGripPose(Vector3 Position, Quaternion Orientation);
    internal readonly record struct XrMenuControllerModel(byte[] Glb, XrGripPose Pose, string[] NodeNames,
        bool[] NodeVisibility, XrGripPose?[] NodePoses, float? BatteryLevel);
    internal abstract void SuppressFrame(string? reason = null);
    internal abstract void EndFrame(FrameTimeline? submittedTimeline = null, ulong submittedValue = 0);
    public abstract void Dispose();
}
