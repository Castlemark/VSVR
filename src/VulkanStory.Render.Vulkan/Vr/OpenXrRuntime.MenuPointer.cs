using System.Numerics;
using Silk.NET.OpenXR;
using XrAction = Silk.NET.OpenXR.Action;

namespace VulkanStory.Render.Vulkan.Vr;

internal sealed unsafe partial class OpenXrRuntime
{
    private const string FrameControllerExtension = "XR_VALVE_frame_controller_interaction";
    private const string FrameControllerProfile = "/interaction_profiles/valve/frame_controller_valve";
    private bool frameControllerEnabled, menuActionsAttached;
    private ActionSet menuActionSet;
    private XrAction aimAction;
    private XrAction leftTriggerAction, leftBumperAction, leftScrollAction;
    private Space aimSpace;
    private readonly MenuTracking menuTracking;
    private ulong leftHandPath;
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
        {
            var setInfo = new ActionSetCreateInfo { Type = StructureType.ActionSetCreateInfo };
            // Preserve the action set identifier used by existing SteamVR bindings.
            "menu_hands"u8.CopyTo(new Span<byte>(setInfo.ActionSetName, 64));
            "Menu pointer"u8.CopyTo(new Span<byte>(setInfo.LocalizedActionSetName, 128));
            ActionSet set;
            Result result = api.CreateActionSet(instance, &setInfo, &set);
            if (result is Result.Success or Result.SessionLossPending) menuActionSet = set;
            if (!GazeCallSucceeded(result)) return false;
            var actionInfo = new ActionCreateInfo { Type = StructureType.ActionCreateInfo,
                ActionType = ActionType.PoseInput, CountSubactionPaths = 1, SubactionPaths = &path };
            XrAction action;
            "left_aim_pose"u8.CopyTo(new Span<byte>(actionInfo.ActionName, 64));
            "Left menu aim"u8.CopyTo(new Span<byte>(actionInfo.LocalizedActionName, 128));
            if (!GazeCallSucceeded(api.CreateAction(set, &actionInfo, &action))) return false;
            aimAction = action;
            if (!terminal && !lossPending)
            {
                actionInfo = new ActionCreateInfo { Type = StructureType.ActionCreateInfo,
                    ActionType = ActionType.FloatInput, CountSubactionPaths = 1, SubactionPaths = &path };
                "left_menu_trigger"u8.CopyTo(new Span<byte>(actionInfo.ActionName, 64));
                "Left menu trigger"u8.CopyTo(new Span<byte>(actionInfo.LocalizedActionName, 128));
                if (GazeCallSucceeded(api.CreateAction(set, &actionInfo, &action))) leftTriggerAction = action;
            }
            if (menuModelExtensionsEnabled && !terminal && !lossPending)
                CreateMenuModelAction(set);
            if (frameControllerEnabled)
            {
                leftBumperAction = CreateOptionalMenuAction(ActionType.BooleanInput, "left_menu_bumper"u8, "Left menu bumper"u8);
                leftScrollAction = CreateOptionalMenuAction(ActionType.FloatInput, "left_menu_scroll"u8, "Left menu scroll"u8);
            }
        }

        if (frameControllerEnabled) SuggestMenuBindings(FrameControllerProfile);
        // SteamVR can remap Touch defaults to Steam Frame when the Valve profile is unavailable.
        if (!terminal && !lossPending) SuggestMenuBindings("/interaction_profiles/oculus/touch_controller");
        if (!terminal && !lossPending) SuggestMenuBindings("/interaction_profiles/khr/simple_controller");
        if (aimAction.Handle != 0 && !terminal && !lossPending)
        {
            var info = new ActionSpaceCreateInfo { Type = StructureType.ActionSpaceCreateInfo,
                Action = aimAction, SubactionPath = leftHandPath,
                PoseInActionSpace = new Posef { Orientation = new Quaternionf { W = 1 } } };
            Space created;
            Result result = api.CreateActionSpace(session, &info, &created);
            if (result is Result.Success or Result.SessionLossPending) aimSpace = created;
            GazeCallSucceeded(result);
        }
        return !terminal && !lossPending && aimSpace.Handle != 0;
    }

    private XrAction CreateOptionalMenuAction(ActionType type, ReadOnlySpan<byte> name, ReadOnlySpan<byte> label)
    {
        if (terminal || lossPending) return default;
        ulong path = leftHandPath;
        var info = new ActionCreateInfo { Type = StructureType.ActionCreateInfo,
            ActionType = type, CountSubactionPaths = 1, SubactionPaths = &path };
        name.CopyTo(new Span<byte>(info.ActionName, 64));
        label.CopyTo(new Span<byte>(info.LocalizedActionName, 128));
        XrAction action;
        return GazeCallSucceeded(api.CreateAction(menuActionSet, &info, &action)) ? action : default;
    }

    private void SuggestMenuBindings(string profileName)
    {
        ulong profile, aim;
        if (!GazeCallSucceeded(api.StringToPath(instance, profileName, &profile)) ||
            !GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left/input/aim/pose", &aim))) return;
        var bindings = stackalloc ActionSuggestedBinding[6];
        bindings[0] = new() { Action = aimAction, Binding = aim };
        uint count = 1;
        ulong trigger;
        if (leftTriggerAction.Handle != 0 && profileName != "/interaction_profiles/khr/simple_controller" &&
            GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left/input/trigger/value", &trigger)))
            bindings[count++] = new() { Action = leftTriggerAction, Binding = trigger };
        uint pointerBindingCount = count;
        ulong leftGrip, rightGrip;
        if (menuModelAction.Handle != 0 &&
            GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left/input/grip/pose", &leftGrip)) &&
            GazeCallSucceeded(api.StringToPath(instance, "/user/hand/right/input/grip/pose", &rightGrip)))
        {
            bindings[count++] = new() { Action = menuModelAction, Binding = leftGrip };
            bindings[count++] = new() { Action = menuModelAction, Binding = rightGrip };
        }
        uint legacyBindingCount = count;
        if (profileName == FrameControllerProfile)
        {
            ulong path;
            if (!terminal && !lossPending && leftBumperAction.Handle != 0 &&
                GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left/input/bumper/click", &path)))
                bindings[count++] = new() { Action = leftBumperAction, Binding = path };
            if (!terminal && !lossPending && leftScrollAction.Handle != 0 &&
                GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left/input/thumbstick/y", &path)))
                bindings[count++] = new() { Action = leftScrollAction, Binding = path };
        }
        if (terminal || lossPending) return;
        var info = new InteractionProfileSuggestedBinding { Type = StructureType.InteractionProfileSuggestedBinding,
            InteractionProfile = profile, CountSuggestedBindings = count, SuggestedBindings = bindings };
        Result result = api.SuggestInteractionProfileBinding(instance, &info);
        if (!GazeCallSucceeded(result) && !terminal && !lossPending && count != legacyBindingCount)
        {
            Console.WriteLine("[VulkanStory] Steam Frame bumper/scroll bindings not accepted: " + result);
            info.CountSuggestedBindings = legacyBindingCount;
            result = api.SuggestInteractionProfileBinding(instance, &info);
        }
        if (!GazeCallSucceeded(result) && !terminal && !lossPending && legacyBindingCount != pointerBindingCount)
        {
            Console.WriteLine("[VulkanStory] OpenXR controller model bindings unavailable for " + profileName + ": " + result);
            info.CountSuggestedBindings = pointerBindingCount;
            result = api.SuggestInteractionProfileBinding(instance, &info);
        }
        if (profileName == FrameControllerProfile && result == Result.Success)
            frameControllerProfilePath = profile;
        if (!GazeCallSucceeded(result) && profileName == FrameControllerProfile)
            Console.WriteLine("[VulkanStory] Steam Frame menu pointer bindings not accepted: " + result);
    }

    private bool SyncInputActions(bool includeMenu)
    {
        var sets = stackalloc ActiveActionSet[2];
        uint count = 0;
        if (gazeActionsAttached) sets[count++] = new() { ActionSet = gazeActionSet };
        if (includeMenu && menuActionsAttached) sets[count++] = new() { ActionSet = menuActionSet };
        var sync = new ActionsSyncInfo { Type = StructureType.ActionsSyncInfo, CountActiveActionSets = count,
            ActiveActionSets = sets };
        return count != 0 && GazeCallSucceeded(api.SyncAction(session, &sync));
    }

    internal override MenuPointerSample SampleMenuPointer() =>
        ShouldRender && menuActionsAttached && MenuInputFocused ? menuTracking.Pointer(FrameElapsedSeconds) : default;

    internal override (XrMenuControllerModel? Left, XrMenuControllerModel? Right) SampleMenuControllers() =>
        ShouldRender && menuActionsAttached && MenuInputFocused && menuModelAction.Handle != 0
            ? menuTracking.Controllers() : default;

    private MenuPointerSample ReadMenuPointer()
    {
        var aim = LocateMenuAim();
        if (!MenuInputFocused || aim == null) return default;
        float? trigger = ReadMenuAxis(leftTriggerAction);
        bool? bumper = null;
        if (MenuInputFocused && leftBumperAction.Handle != 0)
        {
            var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo,
                Action = leftBumperAction, SubactionPath = leftHandPath };
            var state = new ActionStateBoolean { Type = StructureType.ActionStateBoolean };
            if (GazeCallSucceeded(api.GetActionStateBoolean(session, &get, &state)) && state.IsActive != 0)
                bumper = state.CurrentState != 0;
        }
        float? scroll = ReadMenuAxis(leftScrollAction);
        return MenuInputFocused ? new(aim, trigger, bumper, scroll) : default;
    }

    private float? ReadMenuAxis(XrAction action)
    {
        if (!MenuInputFocused || action.Handle == 0) return null;
        var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo,
            Action = action, SubactionPath = leftHandPath };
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
        private XrGripPose? previousAim;
        private (XrMenuControllerModel? Left, XrMenuControllerModel? Right) controllers;

        internal MenuPointerSample Pointer(float? elapsed = null)
        {
            if (!pointerSampled && (synced ??= sync()))
            {
                pointer = readPointer();
                if (previousAim is { } previous && pointer.Aim is { } aim && elapsed is > 0 and < .1f)
                    pointer = pointer with { Aim = SmoothAim(previous, aim, elapsed.Value) };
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
            if (!modelsSampled && (synced ??= sync()))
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

    private XrGripPose? LocateMenuAim()
    {
        if (terminal || lossPending || aimSpace.Handle == 0) return null;
        var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo, Action = aimAction,
            SubactionPath = leftHandPath };
        var pose = new ActionStatePose { Type = StructureType.ActionStatePose };
        if (!GazeCallSucceeded(api.GetActionStatePose(session, &get, &pose)) || pose.IsActive == 0) return null;
        return LocateMenuSpace(aimSpace);
    }

    private XrGripPose? LocateMenuSpace(Space trackedSpace)
    {
        var location = new SpaceLocation { Type = StructureType.SpaceLocation };
        if (!GazeCallSucceeded(api.LocateSpace(trackedSpace, space, displayTime, &location))) return null;
        const SpaceLocationFlags tracked = SpaceLocationFlags.OrientationValidBit | SpaceLocationFlags.OrientationTrackedBit |
            SpaceLocationFlags.PositionValidBit | SpaceLocationFlags.PositionTrackedBit;
        var p = location.Pose.Position;
        if ((location.LocationFlags & tracked) != tracked || !float.IsFinite(p.X) || !float.IsFinite(p.Y) ||
            !float.IsFinite(p.Z) || !TryGetUnitRotation(location.Pose.Orientation, out var rotation)) return null;
        return new(new Vector3(p.X, p.Y, p.Z), rotation);
    }

    private void DestroyMenuAimSpace()
    {
        if (aimSpace.Handle != 0) CheckDestroy(api.DestroySpace(aimSpace), "xrDestroySpace (menu aim)");
        aimSpace = default;
    }
}
