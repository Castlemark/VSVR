using System.Numerics;
using Silk.NET.OpenXR;
using XrAction = Silk.NET.OpenXR.Action;

namespace VulkanStory.Render.Vulkan.Vr;

internal sealed unsafe partial class OpenXrRuntime
{
    private const string FrameControllerExtension = "XR_VALVE_frame_controller_interaction";
    private bool frameControllerEnabled, gripActionsAttached, menuGripsSampled;
    private ActionSet gripActionSet;
    private XrAction gripAction;
    private XrAction aimAction;
    private XrAction leftTriggerAction;
    private Space aimSpace;
    private XrGripPose? menuAim;
    private float? menuLeftTrigger;
    private readonly ulong[] handPaths = new ulong[2];
    private readonly Space[] gripSpaces = new Space[2];
    private readonly bool[] menuHandsCopied = new bool[2];
    private (XrGripPose? Left, XrGripPose? Right) menuGrips;
    internal override bool SupportsMenuHandOverlay => swapchains[FirstHandImageSlot + 1].Handle != 0;
    internal override int AcquireMenuHandImage(int eye) =>
        SupportsMenuHandOverlay && AcquireImage(FirstHandImageSlot + eye) ? FirstHandImageSlot + eye : -1;
    internal override void MarkMenuHandCopied(int eye) => menuHandsCopied[eye] = true;

    private void CreateMenuHandSwapchains()
    {
        try
        {
            for (int eye = 0; eye < 2; eye++) CreateSwapchain(FirstHandImageSlot + eye, EyeExtent(eye));
        }
        catch (InvalidOperationException error)
        {
            for (int slot = FirstHandImageSlot; slot < swapchains.Length; slot++)
            {
                if (swapchains[slot].Handle != 0)
                    CheckDestroy(api.DestroySwapchain(swapchains[slot]), "xrDestroySwapchain (menu hands)");
                swapchains[slot] = default;
                images[slot] = [];
            }
            Console.WriteLine("[VulkanStory] OpenXR menu hand overlay unavailable: " + error.Message);
        }
    }

    private void AttachInputActions()
    {
        bool gaze = gazeExtensionEnabled && TryCreateGazeActions();
        bool grips = SupportsScreenPanel && !terminal && !lossPending && TryCreateGripActions();
        var sets = stackalloc ActionSet[2];
        uint count = 0;
        if (gaze) sets[count++] = gazeActionSet;
        if (grips) sets[count++] = gripActionSet;
        if (count == 0 || terminal || lossPending) return;
        // OpenXR permits only one attach per session, including the existing gaze set.
        var attach = new SessionActionSetsAttachInfo { Type = StructureType.SessionActionSetsAttachInfo,
            CountActionSets = count, ActionSets = sets };
        if (!GazeCallSucceeded(api.AttachSessionActionSets(session, &attach))) return;
        gazeActionsAttached = gaze;
        gripActionsAttached = grips;
    }

    private bool TryCreateGripActions()
    {
        fixed (ulong* paths = handPaths)
        {
            if (!GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left", paths)) ||
                !GazeCallSucceeded(api.StringToPath(instance, "/user/hand/right", paths + 1))) return false;
            var setInfo = new ActionSetCreateInfo { Type = StructureType.ActionSetCreateInfo };
            "menu_hands"u8.CopyTo(new Span<byte>(setInfo.ActionSetName, 64));
            "Menu hands"u8.CopyTo(new Span<byte>(setInfo.LocalizedActionSetName, 128));
            ActionSet set;
            Result result = api.CreateActionSet(instance, &setInfo, &set);
            if (result is Result.Success or Result.SessionLossPending) gripActionSet = set;
            if (!GazeCallSucceeded(result)) return false;
            var actionInfo = new ActionCreateInfo { Type = StructureType.ActionCreateInfo,
                ActionType = ActionType.PoseInput, CountSubactionPaths = 2, SubactionPaths = paths };
            "grip_pose"u8.CopyTo(new Span<byte>(actionInfo.ActionName, 64));
            "Grip pose"u8.CopyTo(new Span<byte>(actionInfo.LocalizedActionName, 128));
            XrAction action;
            if (!GazeCallSucceeded(api.CreateAction(set, &actionInfo, &action))) return false;
            gripAction = action;
            actionInfo = new ActionCreateInfo { Type = StructureType.ActionCreateInfo,
                ActionType = ActionType.PoseInput, CountSubactionPaths = 1, SubactionPaths = paths };
            "left_aim_pose"u8.CopyTo(new Span<byte>(actionInfo.ActionName, 64));
            "Left menu aim"u8.CopyTo(new Span<byte>(actionInfo.LocalizedActionName, 128));
            if (GazeCallSucceeded(api.CreateAction(set, &actionInfo, &action))) aimAction = action;
            if (!terminal && !lossPending)
            {
                actionInfo = new ActionCreateInfo { Type = StructureType.ActionCreateInfo,
                    ActionType = ActionType.FloatInput, CountSubactionPaths = 1, SubactionPaths = paths };
                "left_menu_trigger"u8.CopyTo(new Span<byte>(actionInfo.ActionName, 64));
                "Left menu trigger"u8.CopyTo(new Span<byte>(actionInfo.LocalizedActionName, 128));
                if (GazeCallSucceeded(api.CreateAction(set, &actionInfo, &action))) leftTriggerAction = action;
            }
        }

        if (frameControllerEnabled) SuggestGripBinding("/interaction_profiles/valve/frame_controller_valve");
        // SteamVR can remap Touch defaults to Steam Frame when the Valve profile is unavailable.
        if (!terminal && !lossPending) SuggestGripBinding("/interaction_profiles/oculus/touch_controller");
        if (!terminal && !lossPending) SuggestGripBinding("/interaction_profiles/khr/simple_controller");
        for (int hand = 0; hand < 2; hand++)
        {
            if (terminal || lossPending) return false;
            var info = new ActionSpaceCreateInfo { Type = StructureType.ActionSpaceCreateInfo,
                Action = gripAction, SubactionPath = handPaths[hand],
                PoseInActionSpace = new Posef { Orientation = new Quaternionf { W = 1 } } };
            Space created;
            Result result = api.CreateActionSpace(session, &info, &created);
            if (result is Result.Success or Result.SessionLossPending) gripSpaces[hand] = created;
            GazeCallSucceeded(result);
        }
        if (aimAction.Handle != 0 && !terminal && !lossPending)
        {
            var info = new ActionSpaceCreateInfo { Type = StructureType.ActionSpaceCreateInfo,
                Action = aimAction, SubactionPath = handPaths[0],
                PoseInActionSpace = new Posef { Orientation = new Quaternionf { W = 1 } } };
            Space created;
            Result result = api.CreateActionSpace(session, &info, &created);
            if (result is Result.Success or Result.SessionLossPending) aimSpace = created;
            GazeCallSucceeded(result);
        }
        return !terminal && !lossPending && (gripSpaces[0].Handle != 0 || gripSpaces[1].Handle != 0);
    }

    private void SuggestGripBinding(string profileName)
    {
        ulong profile, left, right;
        if (!GazeCallSucceeded(api.StringToPath(instance, profileName, &profile)) ||
            !GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left/input/grip/pose", &left)) ||
            !GazeCallSucceeded(api.StringToPath(instance, "/user/hand/right/input/grip/pose", &right))) return;
        var bindings = stackalloc ActionSuggestedBinding[4];
        bindings[0] = new() { Action = gripAction, Binding = left };
        bindings[1] = new() { Action = gripAction, Binding = right };
        uint count = 2;
        ulong aim;
        if (aimAction.Handle != 0 && GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left/input/aim/pose", &aim)))
            bindings[count++] = new() { Action = aimAction, Binding = aim };
        ulong trigger;
        if (leftTriggerAction.Handle != 0 && profileName != "/interaction_profiles/khr/simple_controller" &&
            GazeCallSucceeded(api.StringToPath(instance, "/user/hand/left/input/trigger/value", &trigger)))
            bindings[count++] = new() { Action = leftTriggerAction, Binding = trigger };
        var info = new InteractionProfileSuggestedBinding { Type = StructureType.InteractionProfileSuggestedBinding,
            InteractionProfile = profile, CountSuggestedBindings = count, SuggestedBindings = bindings };
        Result result = api.SuggestInteractionProfileBinding(instance, &info);
        if (!GazeCallSucceeded(result) && profileName == "/interaction_profiles/valve/frame_controller_valve")
            Console.WriteLine("[VulkanStory] Steam Frame grip binding not accepted: " + result);
    }

    private bool SyncInputActions(bool includeGrips)
    {
        var sets = stackalloc ActiveActionSet[2];
        uint count = 0;
        if (gazeActionsAttached) sets[count++] = new() { ActionSet = gazeActionSet };
        if (includeGrips && gripActionsAttached) sets[count++] = new() { ActionSet = gripActionSet };
        var sync = new ActionsSyncInfo { Type = StructureType.ActionsSyncInfo, CountActiveActionSets = count,
            ActiveActionSets = sets };
        return count != 0 && GazeCallSucceeded(api.SyncAction(session, &sync));
    }

    internal override (XrGripPose? Left, XrGripPose? Right) MenuGrips()
    {
        if (!ShouldRender || !gripActionsAttached || terminal || lossPending || state != SessionState.Focused) return default;
        if (menuGripsSampled) return menuGrips;
        menuGripsSampled = true;
        menuAim = null;
        menuLeftTrigger = null;
        if (SyncInputActions(includeGrips: true))
        {
            menuGrips = (LocateMenuPose(gripAction, gripSpaces[0], 0), LocateMenuPose(gripAction, gripSpaces[1], 1));
            menuAim = LocateMenuPose(aimAction, aimSpace, 0);
            if (menuAim.HasValue && !terminal && !lossPending && leftTriggerAction.Handle != 0)
            {
                var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo,
                    Action = leftTriggerAction, SubactionPath = handPaths[0] };
                var trigger = new ActionStateFloat { Type = StructureType.ActionStateFloat };
                if (GazeCallSucceeded(api.GetActionStateFloat(session, &get, &trigger)) &&
                    trigger.IsActive != 0 && float.IsFinite(trigger.CurrentState))
                    menuLeftTrigger = trigger.CurrentState;
            }
        }
        return terminal || lossPending ? default : menuGrips;
    }

    internal override XrGripPose? MenuAim()
    {
        if (!ShouldRender || !gripActionsAttached || terminal || lossPending || state != SessionState.Focused) return null;
        MenuGrips(); // Both grips and aim use the same action sync and predicted display time.
        return terminal || lossPending ? null : menuAim;
    }

    internal override float? MenuLeftTrigger() => MenuAim().HasValue ? menuLeftTrigger : null;

    private XrGripPose? LocateMenuPose(XrAction action, Space actionSpace, int hand)
    {
        if (terminal || lossPending || actionSpace.Handle == 0) return null;
        var get = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo, Action = action,
            SubactionPath = handPaths[hand] };
        var pose = new ActionStatePose { Type = StructureType.ActionStatePose };
        if (!GazeCallSucceeded(api.GetActionStatePose(session, &get, &pose)) || pose.IsActive == 0) return null;
        var location = new SpaceLocation { Type = StructureType.SpaceLocation };
        if (!GazeCallSucceeded(api.LocateSpace(actionSpace, space, displayTime, &location))) return null;
        const SpaceLocationFlags tracked = SpaceLocationFlags.OrientationValidBit | SpaceLocationFlags.OrientationTrackedBit |
            SpaceLocationFlags.PositionValidBit | SpaceLocationFlags.PositionTrackedBit;
        var p = location.Pose.Position;
        if ((location.LocationFlags & tracked) != tracked || !float.IsFinite(p.X) || !float.IsFinite(p.Y) ||
            !float.IsFinite(p.Z) || !TryGetUnitRotation(location.Pose.Orientation, out var rotation)) return null;
        return new(new Vector3(p.X, p.Y, p.Z), rotation);
    }

    private void DestroyGripSpaces()
    {
        foreach (var gripSpace in gripSpaces)
            if (gripSpace.Handle != 0) CheckDestroy(api.DestroySpace(gripSpace), "xrDestroySpace (menu grip)");
        Array.Clear(gripSpaces);
        if (aimSpace.Handle != 0) CheckDestroy(api.DestroySpace(aimSpace), "xrDestroySpace (menu aim)");
        aimSpace = default;
    }
}
