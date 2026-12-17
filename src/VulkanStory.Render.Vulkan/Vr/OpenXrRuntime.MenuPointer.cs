using System.Numerics;
using Silk.NET.OpenXR;
using VulkanStory.Settings;
using XrAction = Silk.NET.OpenXR.Action;
using Slot = VulkanStory.Settings.VrControls.Slot;

namespace VulkanStory.Render.Vulkan.Vr;

internal sealed unsafe partial class OpenXrRuntime
{
    private const string FrameControllerExtension = "XR_VALVE_frame_controller_interaction";
    internal const string FrameControllerProfile = VrControls.Frame;
    private bool frameControllerEnabled, menuActionsAttached;
    private ActionSet menuActionSet;
    private XrAction aimAction, gripAction;
    private readonly List<(VrControls.Physical Input, XrAction Action, XrAction Vertical)> handActions = new();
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
            menuModelExtensionsEnabled = menuModelExtensionsEnabled && !terminal && !lossPending && LoadMenuModelFunctions();
            var actions = new Dictionary<string, XrAction>();
            foreach (var input in VrControls.Inputs)
            {
                if (!frameControllerEnabled && !VrControls.Inputs.Any(other =>
                    other.Action == input.Action && (other.TouchPath != null || other.SimplePath != null))) continue;
                var type = input.Signal is VrControls.Signal.Stick or VrControls.Signal.Pressure
                    ? ActionType.FloatInput : ActionType.BooleanInput;
                handActions.Add((input, Register(input.Action, type),
                    input.Signal == VrControls.Signal.Stick ? Register(VrControls.Scroll, type) : default));
            }

            XrAction Register(VrControls.ActionSpec spec, ActionType type)
            {
                if (!actions.TryGetValue(spec.Name, out var action))
                    actions[spec.Name] = action = CreateOptionalMenuAction(type,
                        System.Text.Encoding.UTF8.GetBytes(spec.Name), System.Text.Encoding.UTF8.GetBytes(spec.Label));
                return action;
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
        ulong resolved;
        if (!GazeCallSucceeded(api.StringToPath(instance, profileName, &resolved))) return;
        ulong profile = resolved;
        profileNames[profile] = profileName;
        var entries = new List<(string Path, ActionSuggestedBinding Binding)>();
        foreach (string side in new[] { "left", "right" })
        {
            Add(aimAction, "aim/pose", side);
            Add(gripAction, "grip/pose", side);
        }
        foreach (var (input, action, vertical) in handActions)
        {
            if (input.Path(profileName) is not { } component) continue;
            string side = input.Hand == VrControls.Hand.Left ? "left" : "right";
            if (input.Signal == VrControls.Signal.Stick)
            {
                Add(action, component + "/x", side);
                Add(vertical, component + "/y", side);
            }
            else Add(action, component, side);
        }
        var bindings = new ActionSuggestedBinding[entries.Count];
        int accepted = 0;
        Suggest(0, entries.Count);
        if (accepted != 0 && profileName == FrameControllerProfile) frameControllerProfilePath = profile;

        // Each successful suggestion replaces the whole profile. Keep the accepted prefix
        // in every retry and bisect only the rejected suffix down to individual paths.
        void Suggest(int start, int count)
        {
            if (count == 0 || terminal || lossPending) return;
            for (int i = 0; i < count; i++) bindings[accepted + i] = entries[start + i].Binding;
            Result result;
            fixed (ActionSuggestedBinding* data = bindings)
            {
                var info = new InteractionProfileSuggestedBinding { Type = StructureType.InteractionProfileSuggestedBinding,
                    InteractionProfile = profile, CountSuggestedBindings = (uint)(accepted + count), SuggestedBindings = data };
                result = api.SuggestInteractionProfileBinding(instance, &info);
            }
            if (GazeCallSucceeded(result))
            {
                accepted += count;
                return;
            }
            if (count == 1)
            {
                Console.WriteLine($"[VulkanStory] OpenXR {profileName} rejected {entries[start].Path}: {result}");
                return;
            }
            Suggest(start, count / 2);
            Suggest(start + count / 2, count - count / 2);
        }

        void Add(XrAction action, string component, string side)
        {
            ulong path;
            string name = $"/user/hand/{side}/input/{component}";
            if (action.Handle != 0 && !terminal && !lossPending &&
                GazeCallSucceeded(api.StringToPath(instance, name, &path)))
                entries.Add((name, new() { Action = action, Binding = path }));
        }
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
        var side = hand == leftHandPath ? VrControls.Hand.Left : VrControls.Hand.Right;
        Span<float?> values = stackalloc float?[(int)Slot.Extra];
        values.Clear();
        VrControl available = VrControl.None, pressed = VrControl.None;
        foreach (var (input, action, vertical) in handActions)
        {
            // Suggested paths are defaults, not a filter on SteamVR's active bindings.
            if (input.Hand != side) continue;
            var slot = input.Action.Slot;
            if (input.Signal is VrControls.Signal.Pressure or VrControls.Signal.Stick)
            {
                values[(int)slot] = ReadMenuAxis(action, hand);
                if (input.Signal == VrControls.Signal.Stick)
                    values[(int)VrControls.Scroll.Slot] = ReadMenuAxis(vertical, hand);
            }
            else if (ReadButton(action, hand) is { } down)
            {
                if (slot != Slot.Extra) values[(int)slot] = down ? 1f : 0f;
                else
                {
                    available |= input.Control;
                    if (down) pressed |= input.Control;
                }
            }
        }
        return HandTracking.FromActions(profile, aimPose, gripPose, values, available, pressed);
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
