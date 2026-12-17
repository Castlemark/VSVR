using System.Numerics;
using Silk.NET.OpenXR;
using VulkanStory.Settings;
using XrAction = Silk.NET.OpenXR.Action;

namespace VulkanStory.Render.Vulkan.Vr;

internal sealed unsafe partial class OpenXrRuntime
{
    private const string FrameControllerExtension = "XR_VALVE_frame_controller_interaction";
    internal const string FrameControllerProfile = VrControls.Frame;
    private bool frameControllerEnabled, menuActionsAttached;
    private ActionSet menuActionSet;
    private XrAction aimAction, gripAction;
    private XrAction triggerAction, bumperAction, scrollAction;
    private XrAction selectAction, stickXAction, aAction, bAction, xAction, yAction;
    private XrAction menuClickAction, squeezeAction, stickClickAction;
    private readonly List<(VrControls.FrameButton Button, XrAction Action)> frameButtons = new();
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
            menuClickAction = CreateOptionalMenuAction(ActionType.BooleanInput, "menu_click"u8, "Menu button"u8);
            squeezeAction = CreateOptionalMenuAction(ActionType.FloatInput, "hand_squeeze"u8, "Hand squeeze"u8);
            stickClickAction = CreateOptionalMenuAction(ActionType.BooleanInput, "stick_click"u8, "Stick click"u8);
            stickXAction = CreateOptionalMenuAction(ActionType.FloatInput, "stick_x"u8, "Stick horizontal"u8);
            scrollAction = CreateOptionalMenuAction(ActionType.FloatInput, "left_menu_scroll"u8, "Hand scroll"u8);
            aAction = CreateOptionalMenuAction(ActionType.BooleanInput, "face_a"u8, "Button A"u8);
            bAction = CreateOptionalMenuAction(ActionType.BooleanInput, "face_b"u8, "Button B"u8);
            xAction = CreateOptionalMenuAction(ActionType.BooleanInput, "face_x"u8, "Button X"u8);
            yAction = CreateOptionalMenuAction(ActionType.BooleanInput, "face_y"u8, "Button Y"u8);
            menuModelExtensionsEnabled = menuModelExtensionsEnabled && !terminal && !lossPending && LoadMenuModelFunctions();
            if (frameControllerEnabled)
            {
                bumperAction = CreateOptionalMenuAction(ActionType.BooleanInput, "left_menu_bumper"u8, "Hand bumper"u8);
                foreach (var button in VrControls.FrameButtons)
                {
                    var name = "frame_" + button.Control.ToString().ToLowerInvariant();
                    var action = CreateOptionalMenuAction(ActionType.BooleanInput,
                        System.Text.Encoding.UTF8.GetBytes(name), System.Text.Encoding.UTF8.GetBytes(button.Label));
                    if (action.Handle != 0) frameButtons.Add((button, action));
                }
            }
        }

        if (terminal || lossPending) return false;
        foreach (string profile in VrControls.Profiles)
            if (!terminal && !lossPending && (profile != FrameControllerProfile || frameControllerEnabled))
                SuggestMenuBindings(profile);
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
        var supported = VrControls.Supported(profileName);
        var entries = new List<(BindingGroup Group, ActionSuggestedBinding Binding)>();
        foreach (string side in new[] { "left", "right" })
        {
            Add(BindingGroup.Pointer, aimAction, "aim/pose", side);
            Add(BindingGroup.Grip, gripAction, "grip/pose", side);
        }
        foreach (var control in VrControls.All)
        {
            if ((supported & control) == 0) continue;
            string side = control.IsLeft() ? "left" : "right";
            switch (control)
            {
                case VrControl.LeftStick or VrControl.RightStick:
                    Add(BindingGroup.Controls, stickXAction, "thumbstick/x", side);
                    Add(BindingGroup.Menu, scrollAction, "thumbstick/y", side);
                    break;
                case VrControl.LeftTrigger or VrControl.RightTrigger: Add(BindingGroup.Pointer, triggerAction, "trigger/value", side); break;
                case VrControl.LeftSelect or VrControl.RightSelect: Add(BindingGroup.Pointer, selectAction, "select/click", side); break;
                case VrControl.LeftMenu or VrControl.RightMenu:
                    // Steam Frame calls the left-hand menu button View.
                    Add(BindingGroup.Extra, menuClickAction,
                        profileName == FrameControllerProfile && control == VrControl.LeftMenu ? "view/click" : "menu/click", side);
                    break;
                case VrControl.LeftSqueeze or VrControl.RightSqueeze:
                    Add(profileName == FrameControllerProfile ? BindingGroup.FrameControls : BindingGroup.Extra,
                        squeezeAction, "squeeze/value", side);
                    break;
                case VrControl.LeftStickClick or VrControl.RightStickClick: Add(BindingGroup.Extra, stickClickAction, "thumbstick/click", side); break;
                case VrControl.LeftBumper or VrControl.RightBumper: Add(BindingGroup.Menu, bumperAction, "bumper/click", side); break;
                case VrControl.RightA: Add(BindingGroup.Controls, aAction, "a/click", side); break;
                case VrControl.RightB: Add(BindingGroup.Controls, bAction, "b/click", side); break;
                case VrControl.LeftX or VrControl.RightX: Add(BindingGroup.Controls, xAction, "x/click", side); break;
                case VrControl.LeftY or VrControl.RightY: Add(BindingGroup.Controls, yAction, "y/click", side); break;
            }
        }
        if (profileName == FrameControllerProfile)
        {
            foreach (var (button, action) in frameButtons)
            {
                var group = button.Path.StartsWith("system/", StringComparison.Ordinal) ? BindingGroup.SystemButtons :
                    (button.Control & VrControls.TouchSignals) != 0 ? BindingGroup.Touch : BindingGroup.FrameControls;
                Add(group, action, button.Path, button.Control.IsLeft() ? "left" : "right");
            }
        }
        var bindings = stackalloc ActionSuggestedBinding[entries.Count];
        int previousCount = 0;
        for (var level = BindingGroup.SystemButtons; level >= BindingGroup.Pointer; level--)
        {
            if (terminal || lossPending) return;
            int count = 0;
            foreach (var entry in entries)
                if (entry.Group <= level) bindings[count++] = entry.Binding;
            if (count == 0 || count == previousCount) continue;
            previousCount = count;
            var info = new InteractionProfileSuggestedBinding { Type = StructureType.InteractionProfileSuggestedBinding,
                InteractionProfile = profile, CountSuggestedBindings = (uint)count, SuggestedBindings = bindings };
            var result = api.SuggestInteractionProfileBinding(instance, &info);
            if (GazeCallSucceeded(result))
            {
                if (profileName == FrameControllerProfile) frameControllerProfilePath = profile;
                return;
            }
            Console.WriteLine($"[VulkanStory] OpenXR {profileName} rejected {level} bindings: {result}");
        }

        void Add(BindingGroup group, XrAction action, string component, string side)
        {
            ulong path;
            if (action.Handle != 0 && !terminal && !lossPending &&
                GazeCallSucceeded(api.StringToPath(instance, $"/user/hand/{side}/input/{component}", &path)))
                entries.Add((group, new() { Action = action, Binding = path }));
        }
    }

    private enum BindingGroup { Pointer, Grip, Menu, Controls, Extra, FrameControls, Touch, SystemButtons }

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

    private void SampleTracking()
    {
        var head = LocateTrackedSpace(headSpace);
        var hands = MenuInputFocused && menuActionsAttached ? menuTracking.Pointer() : default;
        if (terminal || lossPending) return;
        Tracking = new(displayTime, SessionGeneration, (ulong)space.Handle, MenuInputFocused, head,
            hands.Left, hands.Right, inputRevision);
    }

    internal override (XrMenuControllerModel? Left, XrMenuControllerModel? Right) SampleMenuControllers() =>
        ShouldRender && menuActionsAttached && MenuInputFocused && menuModelExtensionsEnabled && gripAction.Handle != 0
            ? menuTracking.Controllers() : default;

    private MenuPointerSample ReadHands() => new(ReadHand(leftHandPath, leftAim, leftGripSpace),
        ReadHand(rightHandPath, rightAim, rightGripSpace));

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
        ulong available = 0, pressed = 0;
        if (profile == FrameControllerProfile)
        {
            foreach (var (button, action) in frameButtons)
            {
                if (button.Control.IsLeft() != (hand == leftHandPath) || ReadButton(action, hand) is not { } down) continue;
                available |= (ulong)button.Control;
                if (down) pressed |= (ulong)button.Control;
            }
        }
        return new(profile, aimPose, gripPose, trigger, ReadButton(bumperAction, hand), scroll,
            ReadButton(selectAction, hand), stick, ReadButton(aAction, hand), ReadButton(bAction, hand),
            ReadButton(xAction, hand), ReadButton(yAction, hand), ReadButton(menuClickAction, hand),
            ReadMenuAxis(squeezeAction, hand), ReadButton(stickClickAction, hand), available, pressed);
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
        private (XrMenuControllerModel? Left, XrMenuControllerModel? Right) controllers;

        internal bool Sync() => synced ??= sync();

        internal MenuPointerSample Pointer()
        {
            if (!pointerSampled && Sync())
            {
                pointer = readPointer();
                pointerSampled = true;
            }
            return pointer;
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
