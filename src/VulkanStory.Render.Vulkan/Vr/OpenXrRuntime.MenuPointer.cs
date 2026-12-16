using System.Numerics;
using Silk.NET.OpenXR;
using XrAction = Silk.NET.OpenXR.Action;

namespace VulkanStory.Render.Vulkan.Vr;

internal sealed unsafe partial class OpenXrRuntime
{
    private const string FrameControllerExtension = "XR_VALVE_frame_controller_interaction";
    internal const string FrameControllerProfile = "/interaction_profiles/valve/frame_controller_valve";
    private const string SimpleControllerProfile = "/interaction_profiles/khr/simple_controller";
    private bool frameControllerEnabled, menuActionsAttached;
    private ActionSet menuActionSet;
    private XrAction aimAction, gripAction;
    private XrAction triggerAction, bumperAction, scrollAction;
    private XrAction selectAction, stickXAction, aAction, bAction, xAction, yAction;
    private Space leftAim, rightAim, leftGripSpace, rightGripSpace, headSpace;
    private readonly MenuTracking menuTracking;
    private ulong leftHandPath, rightHandPath;
    private readonly Dictionary<ulong, string> profileNames = new();
    internal bool MenuInputFocused => Running && !terminal && !lossPending && state == SessionState.Focused;

    private void AttachInputActions()
    {
        bool gaze = gazeExtensionEnabled && TryCreateGazeActions();
        bool menu = !terminal && !lossPending && TryCreateMenuActions();
        var sets = stackalloc ActionSet[2];
        uint count = 0;
        if (gaze) sets[count++] = gazeActionSet;
        if (menu) sets[count++] = menuActionSet;
        if (count == 0 || terminal || lossPending) return;
        // OpenXR permits only one attach per session, including the existing gaze set.
        var attach = new SessionActionSetsAttachInfo { Type = StructureType.SessionActionSetsAttachInfo,
            CountActionSets = count, ActionSets = sets };
        if (!GazeCallSucceeded(api.AttachSessionActionSets(session, &attach)))
        {
            if (!gaze || !menu || terminal || lossPending) return;
            // Only a successful attach fixes the session's action sets. Keep
            // controller input available if the optional gaze set was rejected.
            gaze = false;
            sets[0] = menuActionSet;
            attach.CountActionSets = 1;
            if (!GazeCallSucceeded(api.AttachSessionActionSets(session, &attach))) return;
        }
        gazeActionsAttached = gaze;
        menuActionsAttached = menu;
    }

    private bool TryCreateMenuActions()
    {
        ulong path;
        if (!GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left", &path))) return false;
        leftHandPath = path;
        if (!GazeCallSucceeded(api.StringToPath(instance, "/user/hand/right", &path))) return false;
        rightHandPath = path;
        {
            var setInfo = new ActionSetCreateInfo { Type = StructureType.ActionSetCreateInfo };
            // Preserve the action set identifier used by existing SteamVR bindings.
            "menu_hands"u8.CopyTo(new Span<byte>(setInfo.ActionSetName, 64));
            "Menu pointer"u8.CopyTo(new Span<byte>(setInfo.LocalizedActionSetName, 128));
            ActionSet set;
            Result result = api.CreateActionSet(instance, &setInfo, &set);
            if (result is Result.Success or Result.SessionLossPending) menuActionSet = set;
            if (!GazeCallSucceeded(result)) return false;
            aimAction = CreateOptionalMenuAction(ActionType.PoseInput, "left_aim_pose"u8, "Hand aim"u8);
            gripAction = CreateOptionalMenuAction(ActionType.PoseInput, "controller_model_pose"u8, "Hand grip"u8);
            triggerAction = CreateOptionalMenuAction(ActionType.FloatInput, "left_menu_trigger"u8, "Hand trigger"u8);
            selectAction = CreateOptionalMenuAction(ActionType.BooleanInput, "hand_select"u8, "Hand select"u8);
            stickXAction = CreateOptionalMenuAction(ActionType.FloatInput, "stick_x"u8, "Stick horizontal"u8);
            scrollAction = CreateOptionalMenuAction(ActionType.FloatInput, "left_menu_scroll"u8, "Hand scroll"u8);
            aAction = CreateOptionalMenuAction(ActionType.BooleanInput, "face_a"u8, "Button A"u8);
            bAction = CreateOptionalMenuAction(ActionType.BooleanInput, "face_b"u8, "Button B"u8);
            xAction = CreateOptionalMenuAction(ActionType.BooleanInput, "face_x"u8, "Button X"u8);
            yAction = CreateOptionalMenuAction(ActionType.BooleanInput, "face_y"u8, "Button Y"u8);
            menuModelExtensionsEnabled = menuModelExtensionsEnabled && !terminal && !lossPending && LoadMenuModelFunctions();
            if (frameControllerEnabled)
                bumperAction = CreateOptionalMenuAction(ActionType.BooleanInput, "left_menu_bumper"u8, "Hand bumper"u8);
        }

        if (terminal || lossPending) return false;
        if (frameControllerEnabled) SuggestMenuBindings(FrameControllerProfile);
        // SteamVR can remap Touch defaults to Steam Frame when the Valve profile is unavailable.
        if (!terminal && !lossPending) SuggestMenuBindings("/interaction_profiles/oculus/touch_controller");
        if (!terminal && !lossPending) SuggestMenuBindings(SimpleControllerProfile);
        leftAim = CreateHandSpace(aimAction, leftHandPath);
        rightAim = CreateHandSpace(aimAction, rightHandPath);
        leftGripSpace = CreateHandSpace(gripAction, leftHandPath);
        rightGripSpace = CreateHandSpace(gripAction, rightHandPath);
        return !terminal && !lossPending;
    }

    private Space CreateHandSpace(XrAction action, ulong hand)
    {
        if (action.Handle == 0 || terminal || lossPending) return default;
        var info = new ActionSpaceCreateInfo { Type = StructureType.ActionSpaceCreateInfo,
            Action = action, SubactionPath = hand,
            PoseInActionSpace = new Posef { Orientation = new Quaternionf { W = 1 } } };
        Space created;
        Result result = api.CreateActionSpace(session, &info, &created);
        GazeCallSucceeded(result);
        return result is Result.Success or Result.SessionLossPending ? created : default;
    }

    private XrAction CreateOptionalMenuAction(ActionType type, ReadOnlySpan<byte> name, ReadOnlySpan<byte> label)
    {
        if (terminal || lossPending) return default;
        ulong* paths = stackalloc ulong[2] { leftHandPath, rightHandPath };
        var info = new ActionCreateInfo { Type = StructureType.ActionCreateInfo,
            ActionType = type, CountSubactionPaths = 2, SubactionPaths = paths };
        name.CopyTo(new Span<byte>(info.ActionName, 64));
        label.CopyTo(new Span<byte>(info.LocalizedActionName, 128));
        XrAction action;
        return GazeCallSucceeded(api.CreateAction(menuActionSet, &info, &action)) ? action : default;
    }

    private void SuggestMenuBindings(string profileName)
    {
        ulong profile;
        if (!GazeCallSucceeded(api.StringToPath(instance, profileName, &profile))) return;
        profileNames[profile] = profileName;
        var bindings = stackalloc ActionSuggestedBinding[16];
        uint count = 0;
        void Bind(XrAction action, string component)
        {
            BindHand(action, "left", component);
            BindHand(action, "right", component);
        }
        void BindHand(XrAction action, string side, string component)
        {
            ulong path;
            if (action.Handle != 0 && !terminal && !lossPending &&
                GazeCallSucceeded(api.StringToPath(instance, $"/user/hand/{side}/input/{component}", &path)))
                bindings[count++] = new() { Action = action, Binding = path };
        }
        Bind(aimAction, "aim/pose");
        if (profileName == SimpleControllerProfile)
            Bind(selectAction, "select/click");
        else
            Bind(triggerAction, "trigger/value");
        uint pointerBindingCount = count;
        Bind(gripAction, "grip/pose");
        uint legacyBindingCount = count;
        if (profileName == FrameControllerProfile)
            Bind(bumperAction, "bumper/click");
        if (profileName != SimpleControllerProfile)
            Bind(scrollAction, "thumbstick/y");
        uint menuBindingCount = count;
        if (profileName != SimpleControllerProfile)
        {
            Bind(stickXAction, "thumbstick/x");
            BindHand(aAction, "right", "a/click");
            BindHand(bAction, "right", "b/click");
            string xyHand = profileName == FrameControllerProfile ? "right" : "left";
            BindHand(xAction, xyHand, "x/click");
            BindHand(yAction, xyHand, "y/click");
        }
        if (terminal || lossPending || count == 0) return;
        var info = new InteractionProfileSuggestedBinding { Type = StructureType.InteractionProfileSuggestedBinding,
            InteractionProfile = profile, CountSuggestedBindings = count, SuggestedBindings = bindings };
        Result result = api.SuggestInteractionProfileBinding(instance, &info);
        if (!GazeCallSucceeded(result) && !terminal && !lossPending && menuBindingCount != 0 && count != menuBindingCount)
        {
            Console.WriteLine("[VulkanStory] OpenXR common controls unavailable for " + profileName + ": " + result);
            info.CountSuggestedBindings = menuBindingCount;
            result = api.SuggestInteractionProfileBinding(instance, &info);
        }
        if (!GazeCallSucceeded(result) && !terminal && !lossPending && legacyBindingCount != 0 && menuBindingCount != legacyBindingCount)
        {
            Console.WriteLine("[VulkanStory] OpenXR bumper/scroll bindings unavailable for " + profileName + ": " + result);
            info.CountSuggestedBindings = legacyBindingCount;
            result = api.SuggestInteractionProfileBinding(instance, &info);
        }
        if (!GazeCallSucceeded(result) && !terminal && !lossPending && pointerBindingCount != 0 && legacyBindingCount != pointerBindingCount)
        {
            Console.WriteLine("[VulkanStory] OpenXR grip bindings unavailable for " + profileName + ": " + result);
            info.CountSuggestedBindings = pointerBindingCount;
            result = api.SuggestInteractionProfileBinding(instance, &info);
        }
        if (profileName == FrameControllerProfile && result == Result.Success)
            frameControllerProfilePath = profile;
        if (!GazeCallSucceeded(result) && profileName == FrameControllerProfile)
            Console.WriteLine("[VulkanStory] Steam Frame menu pointer bindings not accepted: " + result);
    }

    private bool SyncInputActions()
    {
        var sets = stackalloc ActiveActionSet[2];
        uint count = 0;
        if (gazeActionsAttached) sets[count++] = new() { ActionSet = gazeActionSet };
        if (menuActionsAttached) sets[count++] = new() { ActionSet = menuActionSet };
        var sync = new ActionsSyncInfo { Type = StructureType.ActionsSyncInfo, CountActiveActionSets = count,
            ActiveActionSets = sets };
        return count != 0 && GazeCallSucceeded(api.SyncAction(session, &sync));
    }

    internal bool PointWithRightHand { get; set; }
    private bool sampledRightHand;

    private void SampleTracking()
    {
        var head = LocateTrackedSpace(headSpace);
        bool active = MenuInputFocused && menuTracking.Sync() && menuActionsAttached;
        var left = active ? ReadHand(leftHandPath, leftAim, leftGripSpace) : default;
        var right = active ? ReadHand(rightHandPath, rightAim, rightGripSpace) : default;
        if (terminal || lossPending) return;
        if (sampledRevision != inputRevision || sampledRightHand != PointWithRightHand) menuTracking.ResetAim();
        sampledRevision = inputRevision;
        sampledRightHand = PointWithRightHand;
        Tracking = new(displayTime, SessionGeneration, (ulong)space.Handle, MenuInputFocused, head, left, right, null,
            inputRevision, sampledRightHand);
        if (active)
            Tracking = Tracking with { PointerAim = menuTracking.Pointer(FrameElapsedSeconds, Tracking.PrimaryHand.Profile).Aim };
    }

    internal override (XrMenuControllerModel? Left, XrMenuControllerModel? Right) SampleMenuControllers() =>
        ShouldRender && menuActionsAttached && MenuInputFocused && menuModelExtensionsEnabled && gripAction.Handle != 0
            ? menuTracking.Controllers() : default;

    private MenuPointerSample ReadMenuPointer()
    {
        var hand = Tracking.PrimaryHand;
        return new(hand.Aim.FullyTracked, hand.TriggerOrSelect, hand.Bumper, hand.Scroll);
    }

    private string? ReadProfile(ulong hand)
    {
        var state = new InteractionProfileState { Type = StructureType.InteractionProfileState };
        if (!MenuInputFocused || !GazeCallSucceeded(api.GetCurrentInteractionProfile(session, hand, &state)) ||
            state.InteractionProfile == 0) return null;
        ulong path = state.InteractionProfile;
        if (profileNames.TryGetValue(path, out var name)) return name;
        byte* buffer = stackalloc byte[256]; // XR_MAX_PATH_LENGTH
        uint length;
        if (!GazeCallSucceeded(api.PathToString(instance, path, 256, &length, buffer)) ||
            length is < 2 or > 256) return null;
        return profileNames[path] = System.Text.Encoding.UTF8.GetString(buffer, (int)length - 1);
    }

    private HandTracking ReadHand(ulong hand, Space aim, Space grip)
    {
        var profile = ReadProfile(hand);
        var aimPose = LocateHandPose(aimAction, hand, aim);
        var gripPose = LocateHandPose(gripAction, hand, grip);
        float? trigger = ReadMenuAxis(triggerAction, hand);
        float? horizontal = ReadMenuAxis(stickXAction, hand);
        float? scroll = ReadMenuAxis(scrollAction, hand);
        Vector2? stick = horizontal is { } x && scroll is { } y ? new Vector2(x, y) : null;
        return new(profile, aimPose, gripPose, trigger, ReadButton(bumperAction, hand), scroll,
            ReadButton(selectAction, hand), stick, ReadButton(aAction, hand), ReadButton(bAction, hand),
            ReadButton(xAction, hand), ReadButton(yAction, hand));
    }

    private bool? ReadButton(XrAction action, ulong hand)
    {
        if (!MenuInputFocused || action.Handle == 0) return null;
        var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo,
            Action = action, SubactionPath = hand };
        var state = new ActionStateBoolean { Type = StructureType.ActionStateBoolean };
        return GazeCallSucceeded(api.GetActionStateBoolean(session, &get, &state)) && state.IsActive != 0
            ? state.CurrentState != 0 : null;
    }

    private float? ReadMenuAxis(XrAction action, ulong hand)
    {
        if (!MenuInputFocused || action.Handle == 0) return null;
        var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo,
            Action = action, SubactionPath = hand };
        var state = new ActionStateFloat { Type = StructureType.ActionStateFloat };
        bool valid = GazeCallSucceeded(api.GetActionStateFloat(session, &get, &state)) &&
            state.IsActive != 0 && float.IsFinite(state.CurrentState);
        return valid ? state.CurrentState : null;
    }

    internal sealed class MenuTracking(
        Func<bool> sync,
        Func<MenuPointerSample> readPointer,
        System.Action refreshModels,
        Func<int, XrMenuControllerModel?> readModel)
    {
        private bool? synced;
        private bool pointerSampled, modelsSampled, modelsDirty = true;
        private MenuPointerSample pointer;
        internal void ResetAim() => previousAim = null;
        private XrGripPose? previousAim;
        private string? previousProfile;
        private (XrMenuControllerModel? Left, XrMenuControllerModel? Right) controllers;

        internal bool Sync() => synced ??= sync();

        internal MenuPointerSample Pointer(float? elapsed = null, string? profile = null)
        {
            if (!pointerSampled && Sync())
            {
                pointer = readPointer();
                if (profile == previousProfile && previousAim is { } previous && pointer.Aim is { } aim && elapsed is > 0 and < .1f)
                    pointer = pointer with { Aim = SmoothAim(previous, aim, elapsed.Value) };
                previousProfile = profile;
                pointerSampled = true;
            }
            return pointer;
        }

        private static XrGripPose SmoothAim(XrGripPose previous, XrGripPose aim, float seconds)
        {
            // Stabilize fine aim, then catch up faster beyond one marker radius at 1 m.
            var from = Vector3.Transform(-Vector3.UnitZ, previous.Orientation);
            var to = Vector3.Transform(-Vector3.UnitZ, aim.Orientation);
            float motion = MathF.Max(Vector3.Distance(from, to), Vector3.Distance(previous.Position, aim.Position));
            float excess = MathF.Max(0, motion / MenuMarkerAngularRadiusTangent - 1);
            float rate = 1 / .050f + excess / .020f;
            float weight = 1 - MathF.Exp(-seconds * rate);
            return new(Vector3.Lerp(previous.Position, aim.Position, weight),
                Quaternion.Normalize(Quaternion.Slerp(previous.Orientation, aim.Orientation, weight)));
        }

        internal (XrMenuControllerModel? Left, XrMenuControllerModel? Right) Controllers()
        {
            if (!modelsSampled && Sync())
            {
                if (modelsDirty)
                {
                    modelsDirty = false;
                    refreshModels();
                }
                controllers = (readModel(0), readModel(1));
                modelsSampled = true;
            }
            return controllers;
        }

        internal void ObserveEvent(StructureType type)
        {
            if (type is StructureType.EventDataInteractionRenderModelsChangedExt or StructureType.EventDataInteractionProfileChanged)
                modelsDirty = true;
        }

        internal void ClearFrame()
        {
            previousAim = pointer.Aim;
            synced = null;
            pointerSampled = modelsSampled = false;
            pointer = default;
            controllers = default;
        }
    }

    private TrackedPose LocateHandPose(XrAction action, ulong hand, Space trackedSpace)
    {
        if (!MenuInputFocused || trackedSpace.Handle == 0) return default;
        var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo, Action = action,
            SubactionPath = hand };
        var pose = new ActionStatePose { Type = StructureType.ActionStatePose };
        if (!GazeCallSucceeded(api.GetActionStatePose(session, &get, &pose)) || pose.IsActive == 0) return default;
        return LocateTrackedSpace(trackedSpace);
    }

    private TrackedPose LocateTrackedSpace(Space trackedSpace)
    {
        if (terminal || lossPending || trackedSpace.Handle == 0) return default;
        var location = new SpaceLocation { Type = StructureType.SpaceLocation };
        if (!GazeCallSucceeded(api.LocateSpace(trackedSpace, space, displayTime, &location))) return default;
        var flags = location.LocationFlags;
        var p = location.Pose.Position;
        Vector3? position = (flags & SpaceLocationFlags.PositionValidBit) != 0 &&
            float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z) ? new Vector3(p.X, p.Y, p.Z) : null;
        Quaternion? orientation = (flags & SpaceLocationFlags.OrientationValidBit) != 0 &&
            TryGetUnitRotation(location.Pose.Orientation, out var rotation) ? rotation : null;
        return new(position, orientation, (flags & SpaceLocationFlags.PositionTrackedBit) != 0,
            (flags & SpaceLocationFlags.OrientationTrackedBit) != 0);
    }

    private void DestroyTrackingSpaces()
    {
        Destroy(ref leftAim);
        Destroy(ref rightAim);
        Destroy(ref leftGripSpace);
        Destroy(ref rightGripSpace);
        Destroy(ref headSpace);

        void Destroy(ref Space tracked)
        {
            if (tracked.Handle != 0) CheckDestroy(api.DestroySpace(tracked), "xrDestroySpace (tracking)");
            tracked = default;
        }
    }
}
