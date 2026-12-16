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
    private Vector3 eyeCentre, headToRightEye;
    private readonly ViewConfigurationView[] configuration = new ViewConfigurationView[2];
    private readonly (int Width, int Height)[] eyeExtents = new (int, int)[2];
    private readonly Swapchain[] swapchains = new Swapchain[XrSlot.Count];
    private readonly SwapchainImageVulkanKHR[][] images = new SwapchainImageVulkanKHR[XrSlot.Count][];
    private readonly uint[] acquired = new uint[XrSlot.Count];
    private readonly bool[] imageHeld = new bool[XrSlot.Count];
    private readonly bool[] imageReady = new bool[XrSlot.Count];
    private const string ExtSynthesis = "XR_EXT_frame_synthesis", FbWarp = "XR_FB_space_warp";
    private XrReprojection support;
    private bool motionAvailable;
    private const string DepthExtension = "XR_KHR_composition_layer_depth";
    private const string ValveExtension = "XR_VALVE_app_space_delta_pose";
    private SetValveDelta? setDelta;
    private readonly bool depthRequested;
    private readonly bool[] depthAvailable = new bool[2];
    private readonly XrDepthFrame.End submit;
    internal string ReprojectionStatus => depthRequested ? Depth.Status : "";
    internal override bool NeedsMovement => (support.Valve && (imageReady[XrSlot.Depth(0)] ||
        imageReady[XrSlot.Depth(1)])) || NeedsMotion;
    internal override bool NeedsMotion => motionAvailable && imageReady[XrSlot.Motion(0)] && imageReady[XrSlot.Motion(1)];
    private bool frameOpen, terminal, lossPending;
    private long displayTime;
    private long previousDisplayTime;
    private long previousStereoEndFrame;
    private SessionState state;
    private readonly PriorityQueue<(Quaternion Rotation, Vector3 Translation), (long Time, long Order)> localChanges = new();
    private long localChangeOrder;

    private OpenXrRuntime(XR api, bool submitReprojectionData)
    {
        this.api = api;
        submit = EndFrameNative;
        depthRequested = submitReprojectionData;
        menuTracking = new(SyncInputActions,
            ReadHands, RefreshMenuModels, ReadMenuController);
    }

    internal static OpenXrRuntime Create(bool submitReprojectionData)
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
        var runtime = new OpenXrRuntime(api, submitReprojectionData);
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
            Instance created = default;
            Result result = Result.ErrorExtensionNotPresent;
            nint Optional(string extensionName) => depthRequested && api.IsInstanceExtensionPresent(null, extensionName)
                ? SilkMarshal.StringToPtr(extensionName) : 0;
            depthName = Optional(DepthExtension);
            if (depthName != 0) valveName = Optional(ValveExtension);
            synthesisName = Optional(ExtSynthesis);
            warpName = Optional(FbWarp);
            var advertised = new XrReprojection(depthName != 0, valveName != 0, synthesisName != 0, warpName != 0);
            foreach (var candidate in advertised.Candidates())
            {
                info.EnabledExtensionCount = extensionCount;
                if (candidate.Khr) names[info.EnabledExtensionCount++] = (byte*)depthName;
                if (candidate.Valve) names[info.EnabledExtensionCount++] = (byte*)valveName;
                if (candidate.Ext) names[info.EnabledExtensionCount++] = (byte*)synthesisName;
                if (candidate.Fb) names[info.EnabledExtensionCount++] = (byte*)warpName;
                result = CreateInstanceWithOptionalGaze(&info, gazeName, &created);
                if ((int)result < 0) continue;
                support = candidate;
                break;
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
            if (support.Valve)
            {
                nint proc = InstanceProc("xrSetAppSpaceDeltaPoseVALVE");
                if (proc != 0) setDelta = Marshal.GetDelegateForFunctionPointer<SetValveDelta>(proc);
            }
            if (setDelta == null) support = support with { Valve = false };
            if (depthRequested) Console.WriteLine($"[VulkanStory] OpenXR reprojection: {support}");
            if (support.Khr && setDelta == null)
                Console.WriteLine("[VulkanStory] OpenXR depth without Valve movement: " + ValveExtension + " unavailable.");
        }
        finally
        {
            if (synthesisName != 0) SilkMarshal.Free(synthesisName);
            if (warpName != 0) SilkMarshal.Free(warpName);
            if (valveName != 0) SilkMarshal.Free(valveName);
            if (depthName != 0) SilkMarshal.Free(depthName);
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
        reference.ReferenceSpaceType = ReferenceSpaceType.View;
        Space head;
        Check(api.CreateReferenceSpace(session, &reference, &head), "xrCreateReferenceSpace (view)");
        headSpace = head;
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
                complete = TryCreateSwapchain(XrSlot.Color(0), EyeExtent(0), ref rejection) &&
                    TryCreateSwapchain(XrSlot.Color(1), EyeExtent(1), ref rejection);
                if (complete)
                {
                    if (support.NeedsDepth)
                    {
                        for (int eye = 0; eye < 2; eye++)
                        {
                            try
                            {
                                if (!formats.Contains((long)V.Format.D32Sfloat)) continue;
                                if (support.Fb)
                                {
                                    depthAvailable[eye] = TryCreateSwapchain(XrSlot.Depth(eye), EyeExtent(eye), ref rejection, true);
                                    if (!depthAvailable[eye]) support = support with { Fb = false };
                                }
                                if (!depthAvailable[eye])
                                    depthAvailable[eye] = TryCreateSwapchain(XrSlot.Depth(eye), EyeExtent(eye), ref rejection);
                            }
                            catch (InvalidOperationException error)
                            {
                                Console.WriteLine($"[VulkanStory] XR depth eye {eye}: {error.Message}");
                            }
                        }
                        if (support.Vectors && depthAvailable[0] && depthAvailable[1] &&
                            formats.Contains((long)V.Format.R16G16B16A16Sfloat))
                        {
                            try
                            {
                                motionAvailable = TryCreateSwapchain(XrSlot.Motion(0), EyeExtent(0), ref rejection) &&
                                    TryCreateSwapchain(XrSlot.Motion(1), EyeExtent(1), ref rejection);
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
        bool depth = XrSlot.IsDepth(slot), motion = XrSlot.IsMotion(slot);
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

    internal override void PollEvents()
    {
        if (terminal || session.Handle == 0) return;
        while (true)
        {
            var buffer = new EventDataBuffer { Type = StructureType.EventDataBuffer };
            Result result = api.PollEvent(instance, &buffer);
            if (result == Result.EventUnavailable) return;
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
                    referenceChange->ReferenceSpaceType == ReferenceSpaceType.Local)
                {
                    var orientation = referenceChange->PoseValid != 0 ? referenceChange->PoseInPreviousSpace.Orientation : new Quaternionf { W = 1 };
                    var position = referenceChange->PoseValid != 0 ? referenceChange->PoseInPreviousSpace.Position : default;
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
            if (state == SessionState.Focused && change->State != state) inputRevision++;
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
                SessionGeneration++;
                eyeCentre = default;
                headToRightEye = new(.032f, 0, 0);
                Depth.Discard();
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
        Tracking = default;
        var pacing = Pacing;
        if (pacing is not null)
            pacing.Sample = new() { SubmitReprojectionData = depthRequested };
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
        ClearProjection();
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
            eyeCentre = default;
            inputRevision++;
            Depth.ResetHistory();
            LocalToAnchorTranslation += Vector3.Transform(pose.Translation, LocalToAnchorRotation);
            LocalToAnchorRotation = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotation, LocalToAnchorRotation));
            panelAnchored = false;
        }
        SampleTracking();
        if (terminal || lossPending) return;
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
        if (count != 2 || !PrepareEyePoses(viewState.ViewStateFlags))
        {
            Tracking = Tracking with { Head = Tracking.Head with { Orientation = null, OrientationTracked = false } };
            FrameStatus = "Eye orientation unavailable; submitting no scene layer.";
            return;
        }
        try
        {
            for (int eye = 0; eye < 2; eye++)
                if (!AcquireImage(XrSlot.Color(eye))) return;
            for (int eye = 0; eye < 2; eye++)
            {
                if (!depthAvailable[eye] || (!support.Khr && !motionAvailable)) continue;
                try { if (!AcquireImage(XrSlot.Depth(eye))) return; }
                catch (Exception error) when (error is InvalidOperationException or TimeoutException)
                {
                    Depth.Invalidate(eye);
                    if (terminal || lossPending) return;
                }
            }
            if (motionAvailable && imageReady[XrSlot.Depth(0)] && imageReady[XrSlot.Depth(1)])
            {
                try { if (!AcquireImage(XrSlot.Motion(0)) || !AcquireImage(XrSlot.Motion(1))) return; }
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

    private bool PrepareEyePoses(ViewStateFlags flags)
    {
        if ((flags & ViewStateFlags.OrientationValidBit) == 0 ||
            !TryGetUnitRotation(views[0].Pose.Orientation, out var left) ||
            !TryGetUnitRotation(views[1].Pose.Orientation, out var right)) return false;

        // Projection submission reads these poses directly, not the normalized
        // rotations used below to reconstruct stereo separation.
        views[0].Pose.Orientation = new() { X = left.X, Y = left.Y, Z = left.Z, W = left.W };
        views[1].Pose.Orientation = new() { X = right.X, Y = right.Y, Z = right.Z, W = right.W };

        // A valid inferred pose can still be submitted, but cannot drive travel.
        var head = Tracking.Head;
        bool positions = (flags & ViewStateFlags.PositionValidBit) != 0 &&
            float.IsFinite(Eye(0).Position.LengthSquared()) && float.IsFinite(Eye(1).Position.LengthSquared());
        Tracking = Tracking with { Head = head with
        {
            OrientationTracked = head.OrientationTracked && (flags & ViewStateFlags.OrientationTrackedBit) != 0,
            PositionTracked = head.PositionTracked && positions && (flags & ViewStateFlags.PositionTrackedBit) != 0
        } };

        var rotation = Quaternion.Slerp(left, right, .5f);
        if (positions)
        {
            var a = Eye(0).Position;
            var b = Eye(1).Position;
            eyeCentre = (a + b) * .5f;
            headToRightEye = Vector3.Transform((b - a) * .5f, Quaternion.Conjugate(rotation));
        }
        else
        {
            // Rotation-only rendering: rotate the last stereo separation, never
            // feed reconstructed eye positions back into the physical sample.
            var radius = Vector3.Transform(headToRightEye, rotation);
            for (int eye = 0; eye < 2; eye++)
            {
                var p = eyeCentre + (eye == 0 ? -radius : radius);
                views[eye].Pose.Position = new() { X = p.X, Y = p.Y, Z = p.Z };
            }
        }
        return true;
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

    private uint inputRevision;

    private void SampleEyeGaze()
    {
        if (!gazeActionsAttached || state != SessionState.Focused) return;
        if (!menuTracking.Sync()) return;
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
    internal override V.Image DepthImage(int eye) => imageReady[XrSlot.Depth(eye)] ? Image(XrSlot.Depth(eye)) : default;
    internal V.Image MotionImage(int eye) => NeedsMotion ? Image(XrSlot.Motion(eye)) : default;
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
                    if (XrSlot.IsMotion(eye)) Depth.InvalidateMotion(XrSlot.Eye(eye));
                    else if (XrSlot.IsDepth(eye)) Depth.Invalidate(XrSlot.Eye(eye));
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
        if (XrSlot.HoldsColor(imageHeld))
        {
            // No further frame calls are safe. Leave reclamation to swapchain
            // destruction after the device owner drains submitted GPU work.
            StopForLoss($"Image cleanup failed after retry. {FrameStatus}");
            ClearFrame();
            return;
        }
        // Quarantine a stuck optional chain until destruction. Never acquire it again.
        if (XrSlot.HoldsMotion(imageHeld)) motionAvailable = false;
        for (int eye = 0; eye < 2; eye++)
            if (imageHeld[XrSlot.Depth(eye)]) depthAvailable[eye] = false;
        motionAvailable &= depthAvailable[0] && depthAvailable[1];
        var ready = lossPending ? Projection.None : ReadyProjection;
        bool submitProjection = ready != Projection.None;
        bool submitWorld = ready == Projection.World;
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
        Depth.Submit(new(SessionGeneration, visible, space, displayTime, views, eyeExtents, swapchains),
            support, submit, session, setDelta);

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
        if (terminal) Depth.Discard();
        ClearProjection();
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
        DestroyTrackingSpaces();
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
