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
    private XrAction leftTriggerAction;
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
        if (!GazeCallSucceeded(api.AttachSessionActionSets(session, &attach))) return;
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

    private void SuggestMenuBindings(string profileName)
    {
        ulong profile, aim;
        if (!GazeCallSucceeded(api.StringToPath(instance, profileName, &profile)) ||
            !GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left/input/aim/pose", &aim))) return;
        var bindings = stackalloc ActionSuggestedBinding[4];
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
        var info = new InteractionProfileSuggestedBinding { Type = StructureType.InteractionProfileSuggestedBinding,
            InteractionProfile = profile, CountSuggestedBindings = count, SuggestedBindings = bindings };
        Result result = api.SuggestInteractionProfileBinding(instance, &info);
        if (!GazeCallSucceeded(result) && !terminal && !lossPending && count != pointerBindingCount)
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

    internal override (XrGripPose? Aim, float? Trigger) SampleMenuPointer() =>
        ShouldRender && menuActionsAttached && MenuInputFocused ? menuTracking.Pointer() : default;

    internal override (XrMenuControllerModel? Left, XrMenuControllerModel? Right) SampleMenuControllers() =>
        ShouldRender && menuActionsAttached && MenuInputFocused && menuModelAction.Handle != 0
            ? menuTracking.Controllers() : default;

    private (XrGripPose? Aim, float? Trigger) ReadMenuPointer()
    {
        var aim = LocateMenuAim();
        if (!MenuInputFocused || aim == null) return default;
        if (leftTriggerAction.Handle == 0) return (aim, null);
        var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo,
            Action = leftTriggerAction, SubactionPath = leftHandPath };
        var trigger = new ActionStateFloat { Type = StructureType.ActionStateFloat };
        bool valid = GazeCallSucceeded(api.GetActionStateFloat(session, &get, &trigger)) &&
            trigger.IsActive != 0 && float.IsFinite(trigger.CurrentState);
        return MenuInputFocused ? (aim, valid ? trigger.CurrentState : null) : default;
    }

    internal sealed class MenuTracking(
        Func<bool> sync,
        Func<(XrGripPose? Aim, float? Trigger)> readPointer,
        System.Action refreshModels,
        Func<int, XrMenuControllerModel?> readModel)
    {
        private bool? synced;
        private bool pointerSampled, modelsSampled, modelsDirty = true;
        private (XrGripPose? Aim, float? Trigger) pointer;
        private (XrMenuControllerModel? Left, XrMenuControllerModel? Right) controllers;

        internal (XrGripPose? Aim, float? Trigger) Pointer()
        {
            if (!pointerSampled && (synced ??= sync()))
            {
                pointer = readPointer();
                pointerSampled = true;
            }
            return pointer;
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
