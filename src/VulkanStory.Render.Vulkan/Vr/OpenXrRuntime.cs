using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Core;
using Silk.NET.Core.Contexts;
using Silk.NET.Core.Native;
using Silk.NET.OpenXR;
using Silk.NET.OpenXR.Extensions.KHR;
using VulkanStory.Render.Vulkan.Core;
using V = Silk.NET.Vulkan;
using Swapchain = Silk.NET.OpenXR.Swapchain;

namespace VulkanStory.Render.Vulkan.Vr;

internal readonly record struct OpenXrEyeView(Vector3 Position, Quaternion Orientation,
    float AngleLeft, float AngleRight, float AngleUp, float AngleDown);

// The renderer owns XR and Vulkan together. The game adapter supplies only eye cameras
// and finished colour; game types and Harmony never enter the runtime.
internal sealed unsafe partial class OpenXrRuntime : XrRuntime
{
    private const string EyeGazeExtension = "XR_EXT_eye_gaze_interaction";
    private bool gazeExtensionEnabled, gazeActionsAttached;
    private ActionSet gazeActionSet;
    private Silk.NET.OpenXR.Action gazeAction;
    private Space gazeSpace;
    private Vector2? leftGaze, rightGaze;
    private Vector3? gazeDirection, gazeOrigin;

    private readonly XR api;
    private Instance instance;
    private KhrVulkanEnable2? vulkan;
    private ulong system;
    private Session session;
    private Space space;
    private bool panelAnchored;
    private Vector3 panelAnchor;
    private Quaternion panelHeading;
    private VulkanContext? context;
    private readonly View[] views = new View[2];
    private readonly ViewConfigurationView[] configuration = new ViewConfigurationView[2];
    private readonly (int Width, int Height)[] eyeExtents = new (int, int)[2];
    // Independent image indices: color 0/1, depth 2/3, motion 4/5.
    private readonly Swapchain[] swapchains = new Swapchain[6];
    private readonly SwapchainImageVulkanKHR[][] images = new SwapchainImageVulkanKHR[6][];
    private readonly uint[] acquired = new uint[6];
    private readonly bool[] imageHeld = new bool[6];
    private readonly bool[] imageReady = new bool[6];
    private const string ExtSynthesis = "XR_EXT_frame_synthesis", FbWarp = "XR_FB_space_warp";
    private bool synthesisEnabled, warpEnabled, motionAvailable;
    private bool NeedsDepth => depthEnabled || synthesisEnabled || warpEnabled;
    private const string DepthExtension = "XR_KHR_composition_layer_depth";
    private const string ValveExtension = "XR_VALVE_app_space_delta_pose";
    private SetValveDelta? setDelta;
    private readonly bool depthRequested;
    private bool depthEnabled;
    private readonly bool[] depthAvailable = new bool[2];
    private readonly XrDepthFrame.End submit;
    internal string DepthStatus { get; private set; } = "";
    private bool frameOpen, terminal, lossPending;
    private long displayTime;
    private long previousDisplayTime;
    private long previousStereoEndFrame;
    private SessionState state;
    private readonly PriorityQueue<(Quaternion Rotation, Vector3 Translation), (long Time, long Order)> localChanges = new();
    private long localChangeOrder;

    private const string RefreshExtension = "XR_FB_display_refresh_rate";
    private readonly StereoPacing stereoPacing;
    private delegate* unmanaged<Session, float*, Result> getRefresh;
    private delegate* unmanaged<Session, float, Result> requestRefresh;
    private long nextRefreshRead;
    internal string PacingStatus => Running ? stereoPacing.Status : "Stereo pacing unavailable.";

    private OpenXrRuntime(XR api, bool halfRate)
    {
        this.api = api;
        submit = EndFrameNative;
        depthRequested = halfRate;
        stereoPacing = new(halfRate);
        menuTracking = new(() => SyncInputActions(includeMenu: true),
            ReadMenuPointer, RefreshMenuModels, ReadMenuController);
    }

    internal static OpenXrRuntime Create(bool halfRate)
    {
        // The game host does not probe VulkanStory's native package directory.
        XR api;
        if (OperatingSystem.IsWindows())
        {
            const string name = "openxr_loader.dll";
            string path = Path.Combine(ReScaleFrame.Vulkan.NativeRuntimePaths.DirectoryContaining(name), name);
            if (ReScaleFrame.Vulkan.NativeRuntimePaths.IsDeployedPayload && !File.Exists(path))
                throw new DllNotFoundException($"VulkanStory OpenXR loader is missing: {path}");
            api = File.Exists(path) ? new XR(new DefaultNativeContext(path)) : XR.GetApi();
        }
        else api = XR.GetApi();
        var runtime = new OpenXrRuntime(api, halfRate);
        try { runtime.CreateInstance(); return runtime; }
        catch { runtime.Dispose(); throw; }
    }

    private void CreateInstance()
    {
        const string extension = "XR_KHR_vulkan_enable2";
        // TODO(VR-01): enable optional XR_EXT_debug_utils names/messages when
        // renderer diagnostics are requested, so a headset failure identifies its XR object.
        if (!api.IsInstanceExtensionPresent(null, extension))
            throw new NotSupportedException("The active OpenXR runtime does not expose XR_KHR_vulkan_enable2.");
        gazeExtensionEnabled = api.IsInstanceExtensionPresent(null, EyeGazeExtension);
        frameControllerEnabled = api.IsInstanceExtensionPresent(null, FrameControllerExtension);
        menuModelExtensionsEnabled = MenuModelExtensions.All(name => api.IsInstanceExtensionPresent(null, name));
        menuBatteryEnabled = menuModelExtensionsEnabled && frameControllerEnabled &&
            api.IsInstanceExtensionPresent(null, MenuBatteryExtension);
        nint name = SilkMarshal.StringToPtr(extension);
        nint gazeName = 0;
        nint frameControllerName = 0;
        nint batteryName = 0;
        nint refreshName = 0;
        nint depthName = 0;
        nint valveName = 0;
        nint synthesisName = 0, warpName = 0;
        Span<nint> modelNames = stackalloc nint[3];
        modelNames.Clear();
        try
        {
            if (gazeExtensionEnabled) gazeName = SilkMarshal.StringToPtr(EyeGazeExtension);
            if (frameControllerEnabled) frameControllerName = SilkMarshal.StringToPtr(FrameControllerExtension);
            byte** names = stackalloc byte*[12];
            uint extensionCount = 1;
            names[0] = (byte*)name;
            if (frameControllerEnabled) names[extensionCount++] = (byte*)frameControllerName;
            uint baseExtensionCount = extensionCount;
            if (menuModelExtensionsEnabled)
                for (int i = 0; i < MenuModelExtensions.Length; i++)
                {
                    modelNames[i] = SilkMarshal.StringToPtr(MenuModelExtensions[i]);
                    names[extensionCount++] = (byte*)modelNames[i];
                }
            if (menuBatteryEnabled)
            {
                batteryName = SilkMarshal.StringToPtr(MenuBatteryExtension);
                names[extensionCount++] = (byte*)batteryName;
            }
            var info = new InstanceCreateInfo { Type = StructureType.InstanceCreateInfo,
                EnabledExtensionCount = extensionCount, EnabledExtensionNames = names };
            Encoding.UTF8.GetBytes("VulkanStory", new Span<byte>(info.ApplicationInfo.ApplicationName, 128));
            Encoding.UTF8.GetBytes("VulkanStory", new Span<byte>(info.ApplicationInfo.EngineName, 128));
            info.ApplicationInfo.ApiVersion = 1ul << 48; // OpenXR 1.0, including the Vulkan enable2 extension.
            Instance created;
            bool refreshEnabled = api.IsInstanceExtensionPresent(null, RefreshExtension);
            if (refreshEnabled)
            {
                refreshName = SilkMarshal.StringToPtr(RefreshExtension);
                names[info.EnabledExtensionCount++] = (byte*)refreshName;
            }
            depthEnabled = depthRequested && api.IsInstanceExtensionPresent(null, DepthExtension);
            if (depthEnabled)
            {
                depthName = SilkMarshal.StringToPtr(DepthExtension);
                names[info.EnabledExtensionCount++] = (byte*)depthName;
            }
            bool valveEnabled = depthEnabled && api.IsInstanceExtensionPresent(null, ValveExtension);
            if (valveEnabled)
            {
                valveName = SilkMarshal.StringToPtr(ValveExtension);
                names[info.EnabledExtensionCount++] = (byte*)valveName;
            }
            uint baseCount = info.EnabledExtensionCount;
            synthesisEnabled = depthRequested && api.IsInstanceExtensionPresent(null, ExtSynthesis);
            warpEnabled = depthRequested && api.IsInstanceExtensionPresent(null, FbWarp);
            if (synthesisEnabled)
            {
                synthesisName = SilkMarshal.StringToPtr(ExtSynthesis);
                names[info.EnabledExtensionCount++] = (byte*)synthesisName;
            }
            if (warpEnabled)
            {
                warpName = SilkMarshal.StringToPtr(FbWarp);
                names[info.EnabledExtensionCount++] = (byte*)warpName;
            }
            Result result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
            if (synthesisEnabled && warpEnabled && (int)result < 0)
            {
                warpEnabled = false;
                --info.EnabledExtensionCount;
                result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
                if ((int)result < 0)
                {
                    synthesisEnabled = false;
                    warpEnabled = true;
                    names[baseCount] = (byte*)warpName;
                    result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
                }
            }
            if ((synthesisEnabled || warpEnabled) && (int)result < 0)
            {
                synthesisEnabled = warpEnabled = false;
                info.EnabledExtensionCount = baseCount;
                result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
            }
            if (valveEnabled && (int)result < 0)
            {
                valveEnabled = false;
                --info.EnabledExtensionCount;
                result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
            }
            if (depthEnabled && (int)result < 0)
            {
                depthEnabled = false;
                --info.EnabledExtensionCount;
                result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
            }
            if (depthRequested && !NeedsDepth) DepthStatus = "\nDepth unavailable: " + DepthExtension;
            if (refreshEnabled && (int)result < 0)
            {
                refreshEnabled = false;
                info.EnabledExtensionCount = extensionCount;
                result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
            }
            if (menuBatteryEnabled && (int)result < 0)
            {
                Console.WriteLine("[VulkanStory] OpenXR controller battery display disabled: " + result);
                menuBatteryEnabled = false;
                info.EnabledExtensionCount = --extensionCount;
                result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
            }
            if (menuModelExtensionsEnabled && (int)result < 0)
            {
                Console.WriteLine("[VulkanStory] OpenXR controller models disabled: " + result);
                menuModelExtensionsEnabled = false;
                info.EnabledExtensionCount = extensionCount = baseExtensionCount;
                result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
            }
            if (frameControllerEnabled && result == Result.ErrorExtensionNotPresent)
            {
                frameControllerEnabled = false;
                info.EnabledExtensionCount = 1;
                result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
            }
            Check(result, "xrCreateInstance");
            instance = created;
            api.CurrentInstance = instance;
            if (valveEnabled)
            {
                nint proc = InstanceProc("xrSetAppSpaceDeltaPoseVALVE");
                if (proc != 0) setDelta = Marshal.GetDelegateForFunctionPointer<SetValveDelta>(proc);
            }
            if (depthEnabled && setDelta == null)
                Console.WriteLine("[VulkanStory] OpenXR depth without Valve movement: " + ValveExtension + " unavailable.");
            if (refreshEnabled)
            {
                getRefresh = (delegate* unmanaged<Session, float*, Result>)InstanceProc("xrGetDisplayRefreshRateFB");
                requestRefresh = (delegate* unmanaged<Session, float, Result>)InstanceProc("xrRequestDisplayRefreshRateFB");
            }
        }
        finally
        {
            if (synthesisName != 0) SilkMarshal.Free(synthesisName);
            if (warpName != 0) SilkMarshal.Free(warpName);
            if (valveName != 0) SilkMarshal.Free(valveName);
            if (depthName != 0) SilkMarshal.Free(depthName);
            if (refreshName != 0) SilkMarshal.Free(refreshName);
            if (batteryName != 0) SilkMarshal.Free(batteryName);
            if (frameControllerName != 0) SilkMarshal.Free(frameControllerName);
            if (gazeName != 0) SilkMarshal.Free(gazeName);
            foreach (nint modelName in modelNames)
                if (modelName != 0) SilkMarshal.Free(modelName);
            SilkMarshal.Free(name);
        }
        var properties = new InstanceProperties { Type = StructureType.InstanceProperties };
        Check(api.GetInstanceProperties(instance, &properties), "xrGetInstanceProperties");
        RuntimeName = Marshal.PtrToStringUTF8((nint)properties.RuntimeName) ?? "OpenXR";
        if (!api.TryGetInstanceExtension<KhrVulkanEnable2>(null, instance, out var binding))
            throw new NotSupportedException("OpenXR Vulkan entry points are unavailable.");
        vulkan = binding;
        var systemInfo = new SystemGetInfo { Type = StructureType.SystemGetInfo,
            FormFactor = FormFactor.HeadMountedDisplay };
        ulong selected;
        Check(api.GetSystem(instance, &systemInfo, &selected), "xrGetSystem (connect the headset)");
        system = selected;
        var requirements = new GraphicsRequirementsVulkanKHR { Type = StructureType.GraphicsRequirementsVulkanKhr };
        Check(vulkan.GetVulkanGraphicsRequirements2(instance, system, &requirements), "xrGetVulkanGraphicsRequirements2KHR");
        ulong version = (1ul << 48) | (3ul << 32);
        if (version < requirements.MinApiVersionSupported)
            throw new NotSupportedException("The active OpenXR runtime does not support the renderer's Vulkan 1.3 device.");
        uint count;
        Check(api.EnumerateViewConfigurationView(instance, system, ViewConfigurationType.PrimaryStereo,
            0, &count, null), "xrEnumerateViewConfigurationViews");
        if (count != 2) throw new NotSupportedException("OpenXR primary stereo must supply exactly two eyes.");
        for (int eye = 0; eye < 2; eye++)
            configuration[eye] = new ViewConfigurationView { Type = StructureType.ViewConfigurationView };
        fixed (ViewConfigurationView* output = configuration)
            Check(api.EnumerateViewConfigurationView(instance, system, ViewConfigurationType.PrimaryStereo,
                2, &count, output), "xrEnumerateViewConfigurationViews");
        Check(api.EnumerateEnvironmentBlendModes(instance, system, ViewConfigurationType.PrimaryStereo,
            0, &count, null), "xrEnumerateEnvironmentBlendModes");
        var modes = new EnvironmentBlendMode[count];
        fixed (EnvironmentBlendMode* output = modes)
            Check(api.EnumerateEnvironmentBlendModes(instance, system, ViewConfigurationType.PrimaryStereo,
                count, &count, output), "xrEnumerateEnvironmentBlendModes");
        if (!modes.Contains(EnvironmentBlendMode.Opaque))
            throw new NotSupportedException("The active OpenXR headset does not provide opaque stereo presentation.");
        Status = RuntimeName + ": waiting for the Vulkan session.";
    }

    private Result CreateInstanceWithOptionalGaze(InstanceCreateInfo* info, nint gazeName, Instance* created)
    {
        if (!gazeExtensionEnabled) return api.CreateInstance(info, created);
        info->EnabledExtensionNames[info->EnabledExtensionCount++] = (byte*)gazeName;
        var result = api.CreateInstance(info, created);
        --info->EnabledExtensionCount;
        if ((int)result >= 0) return result;

        // A runtime can advertise gaze but reject it at instance creation.
        // Retry with the same controller extensions before dropping any of them.
        var withoutGaze = api.CreateInstance(info, created);
        if ((int)withoutGaze < 0) return result;
        gazeExtensionEnabled = false;
        Console.WriteLine("[VulkanStory] OpenXR eye gaze extension disabled: " + result);
        return withoutGaze;
    }

    internal override V.Result CreateVulkanInstance(V.Vk vk, V.InstanceCreateInfo* createInfo, out V.Instance created)
    {
        var info = new VulkanInstanceCreateInfoKHR { Type = StructureType.VulkanInstanceCreateInfoKhr,
            SystemId = system, VulkanCreateInfo = createInfo,
            PfnGetInstanceProcAddr = new PfnVoidFunction((delegate* unmanaged[Cdecl]<void>)vk.Context.GetProcAddress("vkGetInstanceProcAddr")) };
        VkHandle handle = default;
        uint result;
        Check(vulkan!.CreateVulkanInstance(instance, &info, &handle, &result), "xrCreateVulkanInstanceKHR");
        created = new V.Instance(handle.Handle);
        return (V.Result)result;
    }

    internal override V.PhysicalDevice? SelectPhysicalDevice(V.Instance vkInstance)
    {
        var info = new VulkanGraphicsDeviceGetInfoKHR { Type = StructureType.VulkanGraphicsDeviceGetInfoKhr,
            SystemId = system, VulkanInstance = new VkHandle(vkInstance.Handle) };
        VkHandle handle;
        Check(vulkan!.GetVulkanGraphicsDevice2(instance, &info, &handle), "xrGetVulkanGraphicsDevice2KHR");
        return new V.PhysicalDevice(handle.Handle);
    }

    internal override V.Result CreateVulkanDevice(V.Vk vk, V.PhysicalDevice physical, V.DeviceCreateInfo* createInfo, out V.Device created)
    {
        var info = new VulkanDeviceCreateInfoKHR { Type = StructureType.VulkanDeviceCreateInfoKhr,
            SystemId = system, VulkanPhysicalDevice = new VkHandle(physical.Handle), VulkanCreateInfo = createInfo,
            PfnGetInstanceProcAddr = new PfnVoidFunction((delegate* unmanaged[Cdecl]<void>)vk.Context.GetProcAddress("vkGetInstanceProcAddr")) };
        VkHandle handle = default;
        uint result;
        Check(vulkan!.CreateVulkanDevice(instance, &info, &handle, &result), "xrCreateVulkanDeviceKHR");
        created = new V.Device(handle.Handle);
        return (V.Result)result;
    }

    internal override void Attach(VulkanContext device)
    {
        context = device;
        var graphics = new GraphicsBindingVulkanKHR { Type = StructureType.GraphicsBindingVulkanKhr,
            Instance = new VkHandle(device.Instance.Handle), PhysicalDevice = new VkHandle(device.PhysicalDevice.Handle),
            Device = new VkHandle(device.Device.Handle), QueueFamilyIndex = device.GraphicsQueueFamily, QueueIndex = 0 };
        var info = new SessionCreateInfo { Type = StructureType.SessionCreateInfo, Next = &graphics, SystemId = system };
        Session created;
        Check(api.CreateSession(instance, &info, &created), "xrCreateSession");
        session = created;
        var reference = new ReferenceSpaceCreateInfo { Type = StructureType.ReferenceSpaceCreateInfo,
            ReferenceSpaceType = ReferenceSpaceType.Local,
            PoseInReferenceSpace = new Posef { Orientation = new Quaternionf { W = 1 } } };
        Space local;
        Check(api.CreateReferenceSpace(session, &reference, &local), "xrCreateReferenceSpace");
        space = local;
        CreateSwapchains();
        Status = RuntimeName + ": session created; waiting for headset readiness.";
        AttachInputActions();
        Console.WriteLine("[VulkanStory] OpenXR eye gaze capability: " + (gazeActionsAttached ? "available" : "unavailable"));
        if (lossPending && !terminal) StopForLoss("session loss pending");
    }

    private bool TryCreateGazeActions()
    {
        var gazeProperties = new SystemEyeGazeInteractionPropertiesEXT
            { Type = StructureType.SystemEyeGazeInteractionPropertiesExt };
        var properties = new SystemProperties { Type = StructureType.SystemProperties, Next = &gazeProperties };
        if (!GazeCallSucceeded(api.GetSystemProperties(instance, system, &properties)) ||
            gazeProperties.SupportsEyeGazeInteraction == 0) return false;

        var setInfo = new ActionSetCreateInfo { Type = StructureType.ActionSetCreateInfo };
        "eye_gaze"u8.CopyTo(new Span<byte>(setInfo.ActionSetName, 64));
        "Eye gaze"u8.CopyTo(new Span<byte>(setInfo.LocalizedActionSetName, 128));
        ActionSet actionSet;
        if (!GazeCallSucceeded(api.CreateActionSet(instance, &setInfo, &actionSet))) return false;
        gazeActionSet = actionSet;

        var actionInfo = new ActionCreateInfo { Type = StructureType.ActionCreateInfo, ActionType = ActionType.PoseInput };
        "gaze_pose"u8.CopyTo(new Span<byte>(actionInfo.ActionName, 64));
        "Gaze pose"u8.CopyTo(new Span<byte>(actionInfo.LocalizedActionName, 128));
        Silk.NET.OpenXR.Action action;
        if (!GazeCallSucceeded(api.CreateAction(actionSet, &actionInfo, &action))) return false;
        gazeAction = action;

        ulong profile, path;
        if (!GazeCallSucceeded(api.StringToPath(instance, "/interaction_profiles/ext/eye_gaze_interaction", &profile)) ||
            !GazeCallSucceeded(api.StringToPath(instance, "/user/eyes_ext/input/gaze_ext/pose", &path))) return false;
        var binding = new ActionSuggestedBinding { Action = action, Binding = path };
        var bindings = new InteractionProfileSuggestedBinding { Type = StructureType.InteractionProfileSuggestedBinding,
            InteractionProfile = profile, CountSuggestedBindings = 1, SuggestedBindings = &binding };
        if (!GazeCallSucceeded(api.SuggestInteractionProfileBinding(instance, &bindings))) return false;

        var spaceInfo = new ActionSpaceCreateInfo { Type = StructureType.ActionSpaceCreateInfo, Action = action,
            PoseInActionSpace = new Posef { Orientation = new Quaternionf { W = 1 } } };
        Space actionSpace;
        Result created = api.CreateActionSpace(session, &spaceInfo, &actionSpace);
        // A pending-loss success still creates an owned space.
        if (created is Result.Success or Result.SessionLossPending) gazeSpace = actionSpace;
        return GazeCallSucceeded(created);
    }

    private bool GazeCallSucceeded(Result result) => !Lost(result) && result == Result.Success;

    private void CreateSwapchains()
    {
        var properties = new SystemProperties { Type = StructureType.SystemProperties };
        Check(api.GetSystemProperties(instance, system, &properties), "xrGetSystemProperties");
        for (int eye = 0; eye < 2; eye++)
        {
            var view = configuration[eye];
            uint width = view.RecommendedImageRectWidth, height = view.RecommendedImageRectHeight;
            ValidateEyeExtent(context!, eye, width, height,
                Math.Min(view.MaxImageRectWidth, properties.GraphicsProperties.MaxSwapchainImageWidth),
                Math.Min(view.MaxImageRectHeight, properties.GraphicsProperties.MaxSwapchainImageHeight));
            eyeExtents[eye] = ((int)width, (int)height);
        }
        uint count;
        Check(api.EnumerateSwapchainFormats(session, 0, &count, null), "xrEnumerateSwapchainFormats");
        var formats = new long[count];
        fixed (long* values = formats)
            Check(api.EnumerateSwapchainFormats(session, count, &count, values), "xrEnumerateSwapchainFormats");
        string rejection = "";
        foreach (V.Format candidate in new[] { V.Format.R8G8B8A8Srgb, V.Format.B8G8R8A8Srgb })
        {
            if (!formats.Contains((long)candidate)) continue;
            context!.Api.GetPhysicalDeviceFormatProperties(context.PhysicalDevice, candidate, out V.FormatProperties output);
            const V.FormatFeatureFlags direct = V.FormatFeatureFlags.ColorAttachmentBit | V.FormatFeatureFlags.TransferDstBit;
            if ((output.OptimalTilingFeatures & direct) != direct) continue;
            // Blend encoded SDR through the mutable view. Transfer destination is used for clears.
            V.Format transfer = candidate == V.Format.B8G8R8A8Srgb ? V.Format.B8G8R8A8Unorm : V.Format.R8G8B8A8Unorm;
            context!.Api.GetPhysicalDeviceFormatProperties(context.PhysicalDevice, transfer, out V.FormatProperties formatProperties);
            const V.FormatFeatureFlags required = direct | V.FormatFeatureFlags.ColorAttachmentBlendBit;
            if ((formatProperties.OptimalTilingFeatures & required) != required) continue;
            ColorFormat = candidate;
            bool complete = false;
            try
            {
                complete = TryCreateSwapchain(0, EyeExtent(0), ref rejection) &&
                    TryCreateSwapchain(1, EyeExtent(1), ref rejection);
                if (complete)
                {
                    if (NeedsDepth)
                    {
                        for (int eye = 0; eye < 2; eye++)
                        {
                            try
                            {
                                if (!formats.Contains((long)V.Format.D32Sfloat)) continue;
                                if (warpEnabled)
                                {
                                    depthAvailable[eye] = TryCreateSwapchain(eye + 2, EyeExtent(eye), ref rejection, true);
                                    if (!depthAvailable[eye]) warpEnabled = false;
                                }
                                if (!depthAvailable[eye])
                                    depthAvailable[eye] = TryCreateSwapchain(eye + 2, EyeExtent(eye), ref rejection);
                            }
                            catch (InvalidOperationException error)
                            {
                                Console.WriteLine($"[VulkanStory] XR depth eye {eye}: {error.Message}");
                            }
                        }
                        if ((synthesisEnabled || warpEnabled) && depthAvailable[0] && depthAvailable[1] &&
                            formats.Contains((long)V.Format.R16G16B16A16Sfloat))
                        {
                            try
                            {
                                motionAvailable = TryCreateSwapchain(4, EyeExtent(0), ref rejection) &&
                                    TryCreateSwapchain(5, EyeExtent(1), ref rejection);
                            }
                            catch (InvalidOperationException error)
                            {
                                Console.WriteLine($"[VulkanStory] XR motion unavailable: {error.Message}");
                            }
                        }
                    }
                    return;
                }
            }
            finally
            {
                if (!complete) DestroySwapchains();
            }
        }
        ColorFormat = V.Format.Undefined;
        throw new NotSupportedException("OpenXR requires mutable RGBA8 or BGRA8 sRGB SDR eyes with matching blendable UNORM views and clear support." + rejection);
    }

    private bool TryCreateSwapchain(int slot, (int Width, int Height) extent, ref string rejection, bool sampled = false)
    {
        var (width, height) = extent;
        bool depth = slot is 2 or 3, motion = slot >= 4;
        var info = new SwapchainCreateInfo { Type = StructureType.SwapchainCreateInfo,
            UsageFlags = SwapchainUsageFlags.TransferDstBit | (sampled ? SwapchainUsageFlags.SampledBit : 0) |
                (depth ? SwapchainUsageFlags.DepthStencilAttachmentBit :
                motion ? SwapchainUsageFlags.ColorAttachmentBit | SwapchainUsageFlags.SampledBit :
                SwapchainUsageFlags.ColorAttachmentBit | SwapchainUsageFlags.MutableFormatBit),
            Format = (long)(depth ? V.Format.D32Sfloat : motion ? V.Format.R16G16B16A16Sfloat : ColorFormat), SampleCount = 1,
            Width = (uint)width, Height = (uint)height, FaceCount = 1, ArraySize = 1, MipCount = 1 };
        Swapchain chain;
        Result result = api.CreateSwapchain(session, &info, &chain);
        if (result is Result.ErrorSwapchainFormatUnsupported or Result.ErrorFeatureUnsupported ||
            (sampled && result == Result.ErrorValidationFailure))
        {
            rejection += $" {ColorFormat} eye {slot}: {result}.";
            return false;
        }
        Check(result, motion ? $"xrCreateSwapchain (motion slot {slot})" : depth ? $"xrCreateSwapchain (D32 depth slot {slot})" :
            $"xrCreateSwapchain (mutable sRGB SDR {ColorFormat} with {TransferFormat} view required, slot {slot}, {width}x{height})");
        swapchains[slot] = chain;
        uint count;
        Check(api.EnumerateSwapchainImages(chain, 0, &count, null), "xrEnumerateSwapchainImages");
        if (count == 0) throw new InvalidOperationException("OpenXR created a swapchain without images.");
        images[slot] = new SwapchainImageVulkanKHR[count];
        for (int index = 0; index < count; index++)
            images[slot][index] = new SwapchainImageVulkanKHR { Type = StructureType.SwapchainImageVulkanKhr };
        fixed (SwapchainImageVulkanKHR* output = images[slot])
            Check(api.EnumerateSwapchainImages(chain, count, &count, (SwapchainImageBaseHeader*)output), "xrEnumerateSwapchainImages");
        return true;
    }

    private nint InstanceProc(string name)
    {
        PfnVoidFunction function = default;
        return api.GetInstanceProcAddr(instance, name, &function) == Result.Success ? (nint)function.Handle : 0;
    }

    private void ReadActiveRefresh()
    {
        if (!Running || getRefresh == null || Environment.TickCount64 < nextRefreshRead) return;
        nextRefreshRead = Environment.TickCount64 + 500;
        float hz = 0;
        Result result = getRefresh(session, &hz);
        if (!Lost(result)) stereoPacing.ObserveRefresh(result == Result.Success ? hz : 0);
    }

    internal override void PollEvents()
    {
        if (terminal || session.Handle == 0) return;
        while (true)
        {
            var buffer = new EventDataBuffer { Type = StructureType.EventDataBuffer };
            Result result = api.PollEvent(instance, &buffer);
            if (result == Result.EventUnavailable) { ReadActiveRefresh(); return; }
            if (Lost(result)) return;
            Check(result, "xrPollEvent");
            if (buffer.Type == StructureType.EventDataInstanceLossPending)
            {
                StopForLoss("runtime disconnecting");
                return;
            }
            if (buffer.Type == StructureType.EventDataReferenceSpaceChangePending)
            {
                var referenceChange = (EventDataReferenceSpaceChangePending*)&buffer;
                if (referenceChange->Session.Handle == session.Handle &&
                    referenceChange->ReferenceSpaceType == ReferenceSpaceType.Local && referenceChange->PoseValid != 0)
                {
                    var orientation = referenceChange->PoseInPreviousSpace.Orientation;
                    var position = referenceChange->PoseInPreviousSpace.Position;
                    localChanges.Enqueue((new(orientation.X, orientation.Y, orientation.Z, orientation.W),
                        new(position.X, position.Y, position.Z)),
                        (referenceChange->ChangeTime, localChangeOrder++));
                }
            }
            if (buffer.Type != StructureType.EventDataInteractionProfileChanged ||
                ((EventDataInteractionProfileChanged*)&buffer)->Session.Handle == session.Handle)
                menuTracking.ObserveEvent(buffer.Type);
            if (buffer.Type != StructureType.EventDataSessionStateChanged) continue;
            var change = (EventDataSessionStateChanged*)&buffer;
            if (change->Session.Handle != session.Handle) continue;
            state = change->State;
            if (state != SessionState.Focused) leftGaze = rightGaze = null;
            if (state == SessionState.Ready && !Running)
            {
                var begin = new SessionBeginInfo { Type = StructureType.SessionBeginInfo,
                    PrimaryViewConfigurationType = ViewConfigurationType.PrimaryStereo };
                result = api.BeginSession(session, &begin);
                if (Lost(result)) return;
                Check(result, "xrBeginSession");
                if (lossPending) { StopForLoss("session loss pending"); return; }
                Running = true;
                nextRefreshRead = 0;
                stereoPacing.BeginSession(requestRefresh == null ? null : hz =>
                {
                    Result requested = requestRefresh(session, hz);
                    return !Lost(requested) && requested == Result.Success;
                });
                if (terminal) return;
                SessionGeneration++;
                previousDisplayTime = 0;
            }
            else if (state == SessionState.Stopping && Running)
            {
                result = api.EndSession(session);
                if (Lost(result)) return;
                Check(result, "xrEndSession");
                if (lossPending) { StopForLoss("session loss pending"); return; }
                Running = false;
                previousDisplayTime = 0;
            }
            else if (state is SessionState.Exiting or SessionState.LossPending)
            {
                StopForLoss(state.ToString());
                return;
            }
            var left = EyeExtent(0);
            var right = EyeExtent(1);
            Status = $"{RuntimeName}: {state}; left {left.Width}x{left.Height}, right {right.Width}x{right.Height}.";
        }
    }

    internal XrFramePacing? Pacing { get; } = string.IsNullOrEmpty(XrFramePacing.OutputPath) ? null : new();

    internal override void BeginFrame()
    {
        if (frameOpen) throw new InvalidOperationException("The previous OpenXR frame has not ended.");
        leftGaze = rightGaze = null;
        gazeDirection = null;
        gazeOrigin = null;
        menuTracking.ClearFrame();
        var pacing = Pacing;
        if (pacing is not null)
            pacing.Sample = new() { ActiveHz = stereoPacing.ActiveRefresh, HalfRate = depthRequested };
        WorldSubmittedThisFrame = false;
        if (ProfileTimedRun)
        {
            WaitFrameTicks = null;
            ResetCallTimings();
        }
        ShouldRender = false;
        FrameElapsedSeconds = null;
        long stereoEndFrame = previousStereoEndFrame;
        previousStereoEndFrame = 0;
        if (!Running || terminal) return;
        var wait = new FrameWaitInfo { Type = StructureType.FrameWaitInfo };
        var frame = new FrameState { Type = StructureType.FrameState };
        long waitEnter = ProfileTimedRun || pacing is not null ? Stopwatch.GetTimestamp() : 0;
        var result = api.WaitFrame(session, &wait, &frame);
        long waitExit = waitEnter != 0 ? Stopwatch.GetTimestamp() : 0;
        if (ProfileTimedRun) WaitFrameTicks = waitExit - waitEnter;
        if (pacing is not null)
        {
            pacing.Sample.WaitEnter = waitEnter;
            pacing.Sample.WaitExit = waitExit;
            pacing.Sample.PredictedDisplayTime = frame.PredictedDisplayTime;
            pacing.Sample.PredictedDisplayPeriod = frame.PredictedDisplayPeriod;
        }
        if (stereoEndFrame != 0)
            RecordCallDuration(XrProfileCall.StereoEndFrameToNextWait, waitEnter - stereoEndFrame);
        if (Lost(result)) return;
        Check(result, "xrWaitFrame");
        var begin = new FrameBeginInfo { Type = StructureType.FrameBeginInfo };
        lock (context!.QueueLock)
        {
            if (pacing is not null) pacing.Sample.BeginEnter = Stopwatch.GetTimestamp();
            result = api.BeginFrame(session, &begin);
            if (pacing is not null) pacing.Sample.BeginExit = Stopwatch.GetTimestamp();
        }
        if (Lost(result)) return;
        Check(result, "xrBeginFrame");
        frameOpen = true;
        displayTime = frame.PredictedDisplayTime;
        DiscardProjection();
        // Even when wait/begin reports pending loss, finish the begun frame empty.
        if (lossPending) return;
        long elapsed = previousDisplayTime != 0 && displayTime > previousDisplayTime
            ? displayTime - previousDisplayTime : frame.PredictedDisplayPeriod;
        previousDisplayTime = displayTime;
        if (elapsed > 0) FrameElapsedSeconds = (float)(elapsed / 1e9);
        FrameTimeSeconds = displayTime / 1e9;
        // Locate and submit in the current LOCAL space. Accumulate the transform
        // back to the original space for anchored content and camera rotation.
        // Consume every due change even if this frame cannot locate usable eyes.
        while (localChanges.TryPeek(out var pose, out var change) && change.Time <= displayTime)
        {
            localChanges.Dequeue();
            Depth.Movement.Rebase();
            LocalToAnchorTranslation += Vector3.Transform(pose.Translation, LocalToAnchorRotation);
            LocalToAnchorRotation = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotation, LocalToAnchorRotation));
            panelAnchored = false;
        }
        if (frame.ShouldRender == 0) { FrameStatus = "Runtime requests no rendering."; return; }
        for (int eye = 0; eye < 2; eye++) views[eye] = new View { Type = StructureType.View };
        var locate = new ViewLocateInfo { Type = StructureType.ViewLocateInfo,
            ViewConfigurationType = ViewConfigurationType.PrimaryStereo, DisplayTime = displayTime, Space = space };
        var viewState = new ViewState { Type = StructureType.ViewState };
        uint count;
        fixed (View* output = views)
            result = api.LocateView(session, &locate, &viewState, 2, &count, output);
        if (Lost(result)) return;
        Check(result, "xrLocateViews");
        if (lossPending) return;
        const ViewStateFlags valid = ViewStateFlags.OrientationValidBit | ViewStateFlags.PositionValidBit;
        // Offsets require both valid positions, not necessarily actively tracked
        // positions. Keep the per-session heading when a frame has no usable pair.
        if (count != 2 || (viewState.ViewStateFlags & valid) != valid)
        { FrameStatus = "Eye tracking is not valid; submitting no scene layer."; return; }
        try
        {
            for (int eye = 0; eye < 2; eye++)
                if (!AcquireImage(eye)) return;
            for (int eye = 0; eye < 2; eye++)
            {
                if (!depthAvailable[eye]) continue;
                try { if (!AcquireImage(eye + 2)) return; }
                catch (Exception error) when (error is InvalidOperationException or TimeoutException)
                {
                    Depth.Invalidate(eye);
                    if (terminal || lossPending) return;
                }
            }
            if (motionAvailable && imageReady[2] && imageReady[3])
            {
                try { if (!AcquireImage(4) || !AcquireImage(5)) return; }
                catch (Exception error) when (error is InvalidOperationException or TimeoutException)
                {
                    if (terminal || lossPending) return;
                }
            }
            SampleEyeGaze();
        }
        catch
        {
            ShouldRender = false;
            EndFrame();
            throw;
        }
        if (terminal || lossPending) return;
        ShouldRender = true;
        FrameStatus = "Eye images acquired and ready.";
    }

    private bool AcquireImage(int slot)
    {
        var acquire = new SwapchainImageAcquireInfo { Type = StructureType.SwapchainImageAcquireInfo };
        uint index;
        long acquireStart = ProfileTimedRun ? Stopwatch.GetTimestamp() : 0;
        Result result;
        lock (context!.QueueLock) result = api.AcquireSwapchainImage(swapchains[slot], &acquire, &index);
        if (ProfileTimedRun) RecordCallTiming(XrProfileCall.xrAcquireSwapchainImage, acquireStart);
        if (Lost(result)) return false;
        Check(result, "xrAcquireSwapchainImage");
        acquired[slot] = index; imageHeld[slot] = true;
        if (index >= images[slot].Length) throw new InvalidOperationException("OpenXR acquired an invalid image index.");
        // If acquire itself reported pending loss, EndFrame will wait and release.
        return !lossPending && WaitForImage(slot) && !lossPending;
    }

    private void SampleEyeGaze()
    {
        if (!gazeActionsAttached || state != SessionState.Focused) return;
        if (!SyncInputActions(includeMenu: false)) return;
        var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo, Action = gazeAction };
        var pose = new ActionStatePose { Type = StructureType.ActionStatePose };
        if (!GazeCallSucceeded(api.GetActionStatePose(session, &get, &pose)) || pose.IsActive == 0) return;

        var location = new SpaceLocation { Type = StructureType.SpaceLocation };
        if (!GazeCallSucceeded(api.LocateSpace(gazeSpace, space, displayTime, &location))) return;
        const SpaceLocationFlags tracked = SpaceLocationFlags.OrientationValidBit | SpaceLocationFlags.OrientationTrackedBit;
        if ((location.LocationFlags & tracked) != tracked ||
            !TryGetUnitRotation(location.Pose.Orientation, out var orientation)) return;

        // The extension supplies a combined ray, not fixation depth. Project its
        // direction at infinity instead of inventing a depth-dependent stereo offset.
        Vector3 direction = Vector3.Transform(-Vector3.UnitZ, orientation);
        gazeDirection = direction;
        var position = location.Pose.Position;
        if ((location.LocationFlags & SpaceLocationFlags.PositionValidBit) != 0 &&
            float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z))
            gazeOrigin = new(position.X, position.Y, position.Z);
        leftGaze = ProjectGaze(direction, views[0]);
        rightGaze = ProjectGaze(direction, views[1]);
    }

    private static Vector2? ProjectGaze(Vector3 direction, View view)
    {
        if (!TryGetUnitRotation(view.Pose.Orientation, out var orientation)) return null;
        Vector3 ray = Vector3.Transform(direction, Quaternion.Conjugate(orientation));
        if (!float.IsFinite(ray.Z) || ray.Z >= -1e-6f) return null;
        double x = ray.X / -(double)ray.Z, y = ray.Y / -(double)ray.Z;
        double left = FrustumTangent(view.Fov.AngleLeft), right = FrustumTangent(view.Fov.AngleRight);
        double bottom = FrustumTangent(view.Fov.AngleDown), top = FrustumTangent(view.Fov.AngleUp);
        if (!(left < right && bottom < top) || !double.IsFinite(x) || !double.IsFinite(y) ||
            x < left || x > right || y < bottom || y > top) return null;

        // OpenXR +Y is up; submitted-eye Vulkan raster UV increases downward.
        // The GL-style source render has the opposite Y before the XR blit flips it.
        return new Vector2((float)((x - left) / (right - left)), (float)((top - y) / (top - bottom)));
    }

    private static double FrustumTangent(float angle) =>
        Math.Abs(angle) < Math.PI / 2 ? Math.Tan(angle) : double.NaN;

    private static bool TryGetUnitRotation(Quaternionf value, out Quaternion rotation)
    {
        rotation = new Quaternion(value.X, value.Y, value.Z, value.W);
        float error = Math.Abs(rotation.LengthSquared() - 1f);
        if (!(error <= 0.01f)) return false;
        rotation = Quaternion.Normalize(rotation);
        return true;
    }

    internal override bool HasEyeTracking => gazeActionsAttached;

    private bool CanReadGaze => frameOpen && Running && ShouldRender && !terminal && !lossPending &&
        state == SessionState.Focused;
    internal override Vector3? EyeGazeDirection => CanReadGaze ? gazeDirection : null;
    internal override Vector3? EyeGazeOrigin => CanReadGaze ? gazeOrigin : null;

    internal override bool TryGetEyeGaze(int eye, out Vector2 uv)
    {
        uv = default;
        if (!CanReadGaze)
            return false;
        Vector2? gaze = eye switch { 0 => leftGaze, 1 => rightGaze, _ => null };
        if (gaze is not Vector2 current) return false;
        uv = current;
        return true;
    }

    internal override (int Width, int Height) EyeExtent(int eye) => eyeExtents[eye];

    internal override OpenXrEyeView Eye(int eye)
    {
        View view = views[eye];
        return new(new Vector3(view.Pose.Position.X, view.Pose.Position.Y, view.Pose.Position.Z),
            new Quaternion(view.Pose.Orientation.X, view.Pose.Orientation.Y, view.Pose.Orientation.Z, view.Pose.Orientation.W),
            view.Fov.AngleLeft, view.Fov.AngleRight, view.Fov.AngleUp, view.Fov.AngleDown);
    }

    private bool WaitForImage(int eye)
    {
        var wait = new SwapchainImageWaitInfo { Type = StructureType.SwapchainImageWaitInfo, Timeout = long.MaxValue };
        long waitStart = ProfileTimedRun ? Stopwatch.GetTimestamp() : 0;
        Result result = api.WaitSwapchainImage(swapchains[eye], &wait);
        if (ProfileTimedRun) RecordCallTiming(XrProfileCall.xrWaitSwapchainImage, waitStart);
        if (Lost(result)) return false;
        // XR_TIMEOUT_EXPIRED is positive; XR_SUCCEEDED alone does not grant image access.
        if (result == Result.TimeoutExpired) throw new TimeoutException("The infinite OpenXR image wait expired; image ownership is retained.");
        Check(result, "xrWaitSwapchainImage");
        imageReady[eye] = true;
        return true;
    }

    internal override V.Image Image(int eye) => imageReady[eye] ? new(images[eye][acquired[eye]].Image) :
        throw new InvalidOperationException("OpenXR eye image has not completed its acquire/wait sequence.");
    internal override V.Image DepthImage(int eye) => imageReady[eye + 2] ? Image(eye + 2) : default;
    internal V.Image MotionImage(int eye) => motionAvailable && imageReady[4] && imageReady[5] ? Image(eye + 4) : default;
    internal override void SuppressFrame(string? reason)
    {
        if (terminal || lossPending) return;
        leftGaze = rightGaze = null;
        ShouldRender = false;
        FrameStatus = reason ?? "Scene transition/loading hold; submitting no scene layer.";
    }

    private void ReleaseHeldImage(int eye)
    {
        if (!imageReady[eye] && !WaitForImage(eye)) return;
        var release = new SwapchainImageReleaseInfo { Type = StructureType.SwapchainImageReleaseInfo };
        long releaseStart = ProfileTimedRun ? Stopwatch.GetTimestamp() : 0;
        Result released;
        lock (context!.QueueLock) released = api.ReleaseSwapchainImage(swapchains[eye], &release);
        if (ProfileTimedRun) RecordCallTiming(XrProfileCall.xrReleaseSwapchainImage, releaseStart);
        if (!Lost(released)) Check(released, "xrReleaseSwapchainImage");
        imageHeld[eye] = imageReady[eye] = false;
    }

    // Called after the renderer has submitted eye writes to the binding's graphics
    // queue. xrEndFrame shares that queue's external-synchronization lock.
    internal override void EndFrame(FrameTimeline? submittedTimeline = null, ulong submittedValue = 0)
    {
        if (!frameOpen) return;
        leftGaze = rightGaze = null;
        if (terminal) { ClearFrame(); return; }
        // A failed wait/release retains ownership. Drain the other eye before
        // retrying, and never submit this pair even if the retry succeeds.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            for (int eye = 0; eye < imageHeld.Length; eye++)
            {
                if (!imageHeld[eye]) continue;
                try { ReleaseHeldImage(eye); }
                catch (Exception error) when (error is InvalidOperationException or TimeoutException)
                {
                    if (eye >= 4) Depth.InvalidateMotion(eye - 4);
                    else if (eye >= 2) Depth.Invalidate(eye - 2);
                    else
                    {
                        ShouldRender = false;
                        FrameStatus = $"Discarding stereo frame: eye {eye}: {error.Message}";
                    }
                }
                if (terminal) { ClearFrame(); return; }
            }
            if (!imageHeld.Contains(true)) break;
        }
        if (imageHeld[0] || imageHeld[1])
        {
            // No further frame calls are safe. Leave reclamation to swapchain
            // destruction after the device owner drains submitted GPU work.
            StopForLoss($"Image cleanup failed after retry. {FrameStatus}");
            ClearFrame();
            return;
        }
        // Quarantine a stuck optional chain until destruction. Never acquire it again.
        if (imageHeld[4] || imageHeld[5]) motionAvailable = false;
        for (int eye = 0; eye < 2; eye++)
            if (imageHeld[eye + 2]) depthAvailable[eye] = false;
        var ready = lossPending ? Projection.None : ReadyProjection;
        bool submitProjection = ready != Projection.None;
        bool submitWorld = ready == Projection.World;
        if (submitProjection && depthEnabled)
            DepthStatus = (Depth.CanSubmit(0, SessionGeneration, views[0], swapchains[2]),
                Depth.CanSubmit(1, SessionGeneration, views[1], swapchains[3])) switch
            {
                (true, true) => "\nDepth: stereo.",
                (true, false) => "\nDepth omitted: right eye unavailable or unmatched.",
                (false, true) => "\nDepth omitted: left eye unavailable or unmatched.",
                _ => "\nDepth omitted: unavailable or unmatched surfaces."
            };
        var pacing = Pacing;
        long endStart = ProfileTimedRun || pacing is not null ? Stopwatch.GetTimestamp() : 0;
        if (pacing is not null) pacing.Sample.EndWithLockEnter = endStart;
        Result ended;
        if (submitWorld && submittedTimeline is not null)
            ended = EndFrameWithTimelineSample(submitProjection, submittedTimeline, submittedValue);
        else
            lock (context!.QueueLock) ended = SubmitProjection(submitProjection);
        if (pacing is not null) pacing.Sample.EndWithLockExit = Stopwatch.GetTimestamp();
        if (ProfileTimedRun) RecordCallTiming(XrProfileCall.xrEndFrame, endStart);
        if (!Lost(ended)) Check(ended, "xrEndFrame");
        if (lossPending && !terminal) StopForLoss("session loss pending");
        if (!terminal && submitProjection && ended == Result.Success)
            stereoPacing.Submitted(Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency));
        else
            stereoPacing.ResetSamples();
        if (!terminal && submitWorld && ended == Result.Success)
        {
            panelAnchored = false;
            FrameStatus = "Stereo scene submitted.";
            WorldSubmittedThisFrame = true;
        }
        else if (!terminal && ready == Projection.Menu && ended == Result.Success)
            FrameStatus = "Stereo front end submitted.";
        ClearFrame();
        if (ProfileEndFrameDetail && WorldSubmittedThisFrame)
            previousStereoEndFrame = Stopwatch.GetTimestamp();
    }

    internal override (Vector3 Position, Quaternion Heading) MenuAnchor
    {
        get
        {
            if (!panelAnchored) AnchorMenuPanel();
            return (panelAnchor, panelHeading);
        }
    }

    private void AnchorMenuPanel()
    {
        var (position, heading) = MenuHeadPose();
        panelAnchor = position;
        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, heading);
        float yaw = forward.X * forward.X + forward.Z * forward.Z > 1e-6f
            ? MathF.Atan2(-forward.X, -forward.Z) : 0;
        panelHeading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        panelAnchored = true;
    }

    private (Vector3 Position, Quaternion Orientation) MenuHeadPose()
    {
        var left = views[0].Pose;
        var right = views[1].Pose;
        var position = new Vector3(left.Position.X + right.Position.X,
            left.Position.Y + right.Position.Y, left.Position.Z + right.Position.Z) * .5f;
        var heading = Quaternion.Slerp(
            new Quaternion(left.Orientation.X, left.Orientation.Y, left.Orientation.Z, left.Orientation.W),
            new Quaternion(right.Orientation.X, right.Orientation.Y, right.Orientation.Z, right.Orientation.W), .5f);
        return (position, heading);
    }

    private Result SubmitProjection(bool visible) =>
        Depth.Submit(SessionGeneration, visible, space, displayTime, views, eyeExtents, swapchains, submit,
            session, setDelta, synthesisEnabled && motionAvailable, warpEnabled && motionAvailable, depthEnabled);

    private Result EndFrameWithTimelineSample(bool visible, FrameTimeline timeline, ulong submittedValue)
    {
        Result result;
        bool completeAtEntry, completeAtExit;
        long lockStart = Stopwatch.GetTimestamp();
        long lockTicks, nativeTicks;
        lock (context!.QueueLock)
        {
            lockTicks = Stopwatch.GetTimestamp() - lockStart;
            completeAtEntry = timeline.FrameCompleted >= submittedValue;
            long nativeStart = Stopwatch.GetTimestamp();
            result = SubmitProjection(visible);
            nativeTicks = Stopwatch.GetTimestamp() - nativeStart;
            completeAtExit = completeAtEntry || timeline.FrameCompleted >= submittedValue;
        }
        RecordCallDuration(XrProfileCall.EndFrameQueueLock, lockTicks);
        RecordCallDuration(XrProfileCall.EndFrameNative, nativeTicks);
        RecordCallDuration(completeAtEntry ? XrProfileCall.EndFrameGpuCompleteAtEntry
            : completeAtExit ? XrProfileCall.EndFrameGpuCompletedBetweenSamples
            : XrProfileCall.EndFrameGpuPendingAtExit, nativeTicks);
        return result;
    }

    private Result EndFrameNative(FrameEndInfo* end)
    {
        var pacing = Pacing;
        if (pacing is not null)
        {
            if (end->LayerCount != 0)
            {
                var projection = (CompositionLayerProjection*)end->Layers[0];
                pacing.Sample.LeftInput = XrFramePacing.Input(projection->Views[0].Next);
                pacing.Sample.RightInput = XrFramePacing.Input(projection->Views[1].Next);
                pacing.Sample.ValveResult = Depth.ValveResult;
            }
            pacing.Sample.EndEnter = Stopwatch.GetTimestamp();
        }
        var result = api.EndFrame(session, end);
        if (pacing is not null) pacing.Sample.EndExit = Stopwatch.GetTimestamp();
        return result;
    }

    private void ClearFrame()
    {
        frameOpen = false; ShouldRender = false;
        DiscardProjection();
        Array.Clear(imageHeld); Array.Clear(imageReady);
    }

    private void DestroySwapchains()
    {
        for (int eye = 0; eye < swapchains.Length; eye++)
        {
            if (swapchains[eye].Handle != 0) CheckDestroy(api.DestroySwapchain(swapchains[eye]), "xrDestroySwapchain");
            swapchains[eye] = default; images[eye] = [];
        }
    }

    public override void Dispose()
    {
        // The Vulkan device owner drains GPU work before disposing XR; its borrowed
        // images must not be destroyed while our submitted commands reference them.
        if (frameOpen) { ShouldRender = false; EndFrame(); }
        DestroySwapchains();
        Array.Clear(eyeExtents);
        DestroyMenuModels();
        DestroyMenuAimSpace();
        if (gazeSpace.Handle != 0) { CheckDestroy(api.DestroySpace(gazeSpace), "xrDestroySpace"); gazeSpace = default; }
        if (space.Handle != 0) { CheckDestroy(api.DestroySpace(space), "xrDestroySpace"); space = default; }
        if (session.Handle != 0) { CheckDestroy(api.DestroySession(session), "xrDestroySession"); session = default; }
        if (menuActionSet.Handle != 0)
            CheckDestroy(api.DestroyActionSet(menuActionSet), "xrDestroyActionSet (menu pointer)");
        // Destroying the set also destroys its action.
        if (gazeActionSet.Handle != 0)
        {
            CheckDestroy(api.DestroyActionSet(gazeActionSet), "xrDestroyActionSet");
            gazeActionSet = default;
            gazeAction = default;
        }
        vulkan?.Dispose(); vulkan = null;
        if (instance.Handle != 0) { CheckDestroy(api.DestroyInstance(instance), "xrDestroyInstance"); instance = default; }
        api.Dispose();
    }

    private static void Check(Result result, string operation)
    {
        if ((int)result < 0) throw new InvalidOperationException(operation + " failed: " + result);
    }

    private void CheckDestroy(Result result, string operation)
    {
        if (terminal && (result is Result.ErrorInstanceLost or Result.ErrorSessionLost)) return;
        Check(result, operation);
    }

    private bool Lost(Result result)
    {
        // Pending loss is a success code: finish any call's ownership changes
        // and close an open frame without layers before abandoning the session.
        if (result == Result.SessionLossPending) lossPending = true;
        if (result is not (Result.ErrorInstanceLost or Result.ErrorSessionLost)) return false;
        StopForLoss(result.ToString());
        return true;
    }

    private void StopForLoss(string reason)
    {
        terminal = true; Running = ShouldRender = false;
        leftGaze = rightGaze = null;
        previousDisplayTime = 0;
        FrameElapsedSeconds = null;
        FrameStatus = "";
        // TODO(VR-01): reconnect through a fresh XR instance/session only after
        // rechecking the Vulkan device binding; never attach a new runtime blindly.
        Status = RuntimeName + ": " + reason + "; desktop remains active. Restart the game to start VR again.";
    }
}
