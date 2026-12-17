namespace VulkanStory.Settings;

[Flags]
internal enum VrControl : ulong
{
    None = 0,
    LeftStick = 1, RightStick = 2,
    LeftTrigger = 4, RightTrigger = 8,
    LeftSelect = 16, RightSelect = 32,
    LeftBumper = 64, RightBumper = 128,
    RightA = 256, RightB = 512, LeftX = 1024, LeftY = 2048,
    RightX = 4096, RightY = 8192,
    LeftMenu = 16384, RightMenu = 32768,
    LeftSqueeze = 65536, RightSqueeze = 131072,
    LeftStickClick = 262144, RightStickClick = 524288,
    PrimaryTrigger = 1048576, SecondaryTrigger = 2097152,
    MovementStickClick = 4194304, TurningStickClick = 8388608,
    LeftDpadUp = 1UL << 24, LeftDpadDown = 1UL << 25, LeftDpadLeft = 1UL << 26, LeftDpadRight = 1UL << 27,
    LeftSqueezeClick = 1UL << 28, RightSqueezeClick = 1UL << 29,
    LeftTriggerClick = 1UL << 30, RightTriggerClick = 1UL << 31,
    LeftDpadUpTouch = 1UL << 32, LeftDpadDownTouch = 1UL << 33,
    LeftDpadLeftTouch = 1UL << 34, LeftDpadRightTouch = 1UL << 35,
    RightATouch = 1UL << 36, RightBTouch = 1UL << 37, RightXTouch = 1UL << 38, RightYTouch = 1UL << 39,
    LeftMenuTouch = 1UL << 40, RightMenuTouch = 1UL << 41,
    LeftBumperTouch = 1UL << 42, RightBumperTouch = 1UL << 43,
    LeftSqueezeTouch = 1UL << 44, RightSqueezeTouch = 1UL << 45,
    LeftTriggerTouch = 1UL << 46, RightTriggerTouch = 1UL << 47,
    LeftStickTouch = 1UL << 48, RightStickTouch = 1UL << 49,
    LeftSystem = 1UL << 50, RightSystem = 1UL << 51,
    LeftSystemTouch = 1UL << 52, RightSystemTouch = 1UL << 53
}

// Shared by the OpenXR runtime and the offline layout editor. Enum names are saved layout keys.
internal static class VrControls
{
    internal const string Frame = "/interaction_profiles/valve/frame_controller_valve";
    internal const string Touch = "/interaction_profiles/oculus/touch_controller";
    internal const string Simple = "/interaction_profiles/khr/simple_controller";
    internal enum Hand { Left, Right }
    internal enum Signal { Click, Touch, Pressure, Stick }
    internal enum Slot { Trigger, Squeeze, StickX, Scroll, Digital }
    internal readonly record struct ActionSpec(Slot Slot, string Name, string Label);
    internal sealed record Physical(VrControl Control, Hand Hand, Signal Signal, string Label, string Group,
        ActionSpec Action, string? FramePath, string? TouchPath = null, string? SimplePath = null,
        string Glyph = "", VrControl Pressure = VrControl.None)
    {
        internal string? Path(string profile) => profile switch
        {
            Frame => FramePath, Touch => TouchPath, Simple => SimplePath, _ => null
        };
    }

    // Both hands share legacy action names. Frame additions have one action per hand.
    internal static readonly ActionSpec Scroll = new(Slot.Scroll, "left_menu_scroll", "Hand scroll");
    internal static readonly Physical[] Inputs = Definitions().OrderBy(d => d.Control).ToArray();
    private static readonly Dictionary<VrControl, Physical> ByControl = Inputs.ToDictionary(d => d.Control);
    private static readonly Physical[] Clicks = Inputs.Where(d => d.Pressure != VrControl.None).ToArray();

    private static IEnumerable<Physical> Definitions()
    {
        foreach (var hand in new[] { Hand.Left, Hand.Right })
        {
            bool left = hand == Hand.Left;
            VrControl trigger = left ? VrControl.LeftTrigger : VrControl.RightTrigger;
            VrControl squeeze = left ? VrControl.LeftSqueeze : VrControl.RightSqueeze;
            yield return new(left ? VrControl.LeftStick : VrControl.RightStick, hand, Signal.Stick,
                $"{hand} Stick", "Joysticks", new(Slot.StickX, "stick_x", "Stick horizontal"), "thumbstick", "thumbstick");
            yield return new(trigger, hand, Signal.Pressure, $"{hand} Trigger", "Triggers",
                new(Slot.Trigger, "left_menu_trigger", "Hand trigger"), "trigger/value", "trigger/value");
            yield return new(left ? VrControl.LeftSelect : VrControl.RightSelect, hand, Signal.Click,
                $"{hand} Select", "Triggers", new(Slot.Digital, "hand_select", "Hand select"), null, null, "select/click");
            yield return new(left ? VrControl.LeftBumper : VrControl.RightBumper, hand, Signal.Click,
                $"{hand} Bumper", "Bumpers", new(Slot.Digital, "left_menu_bumper", "Hand bumper"), "bumper/click");
            yield return new(left ? VrControl.LeftMenu : VrControl.RightMenu, hand, Signal.Click,
                $"{hand} Menu", "Menu", new(Slot.Digital, "menu_click", "Menu button"),
                left ? "view/click" : "menu/click", left ? "menu/click" : null, "menu/click");
            yield return new(squeeze, hand, Signal.Pressure, $"{hand} Grip Pressure", "Grips",
                new(Slot.Squeeze, "hand_squeeze", "Hand squeeze"), "squeeze/value", "squeeze/value");
            yield return new(left ? VrControl.LeftStickClick : VrControl.RightStickClick, hand, Signal.Click,
                $"{hand} Stick Click", "Joysticks", new(Slot.Digital, "stick_click", "Stick click"),
                "thumbstick/click", "thumbstick/click");

            yield return Extra(left ? VrControl.LeftSqueezeClick : VrControl.RightSqueezeClick, hand,
                $"{hand} Grip Click", "Grips", "squeeze/click", squeeze);
            yield return Extra(left ? VrControl.LeftTriggerClick : VrControl.RightTriggerClick, hand,
                $"{hand} Trigger Click", "Triggers", "trigger/click", trigger);
            yield return Extra(left ? VrControl.LeftSystem : VrControl.RightSystem, hand,
                $"{hand} System", "System", "system/click");
            yield return Contact(left ? VrControl.LeftMenuTouch : VrControl.RightMenuTouch, hand,
                left ? "Left View" : "Right Menu", left ? "view" : "menu");
            yield return Contact(left ? VrControl.LeftBumperTouch : VrControl.RightBumperTouch, hand, $"{hand} Bumper", "bumper");
            yield return Contact(left ? VrControl.LeftSqueezeTouch : VrControl.RightSqueezeTouch, hand, $"{hand} Grip", "squeeze");
            yield return Contact(left ? VrControl.LeftTriggerTouch : VrControl.RightTriggerTouch, hand, $"{hand} Trigger", "trigger");
            yield return Contact(left ? VrControl.LeftStickTouch : VrControl.RightStickTouch, hand, $"{hand} Stick", "thumbstick");
            yield return Contact(left ? VrControl.LeftSystemTouch : VrControl.RightSystemTouch, hand, $"{hand} System", "system");
        }
        foreach (var (click, touch, direction) in new[]
        {
            (VrControl.LeftDpadUp, VrControl.LeftDpadUpTouch, "Up"),
            (VrControl.LeftDpadDown, VrControl.LeftDpadDownTouch, "Down"),
            (VrControl.LeftDpadLeft, VrControl.LeftDpadLeftTouch, "Left"),
            (VrControl.LeftDpadRight, VrControl.LeftDpadRightTouch, "Right")
        })
        {
            string path = "dpad_" + direction.ToLowerInvariant();
            yield return Extra(click, Hand.Left, "D-pad " + direction, "D-pad", path + "/click");
            yield return Contact(touch, Hand.Left, "D-pad " + direction, path);
        }
        foreach (var (right, touch, left, glyph) in new[]
        {
            (VrControl.RightA, VrControl.RightATouch, VrControl.None, "A"),
            (VrControl.RightB, VrControl.RightBTouch, VrControl.None, "B"),
            (VrControl.RightX, VrControl.RightXTouch, VrControl.LeftX, "X"),
            (VrControl.RightY, VrControl.RightYTouch, VrControl.LeftY, "Y")
        })
        {
            string path = glyph.ToLowerInvariant();
            var action = new ActionSpec(Slot.Digital, "face_" + path, "Button " + glyph);
            yield return new(right, Hand.Right, Signal.Click, "Right " + glyph, "Face buttons", action,
                path + "/click", left == VrControl.None ? path + "/click" : null, Glyph: glyph);
            yield return Contact(touch, Hand.Right, "Right " + glyph, path);
            if (left != VrControl.None)
                yield return new(left, Hand.Left, Signal.Click, "Left " + glyph, "Face buttons", action,
                    null, path + "/click", Glyph: glyph);
        }
    }

    private static Physical Extra(VrControl control, Hand hand, string label, string group, string path,
        VrControl pressure = VrControl.None) => new(control, hand, Signal.Click, label, group,
        new(Slot.Digital, "frame_" + control.ToString().ToLowerInvariant(), label), path, Pressure: pressure);

    private static Physical Contact(VrControl control, Hand hand, string label, string path) =>
        Extra(control, hand, label + " Touch", "Touch", path + "/touch") with { Signal = Signal.Touch };

    private static VrControl Mask(Func<Physical, bool> include) =>
        Inputs.Where(include).Aggregate(VrControl.None, (mask, d) => mask | d.Control);
    internal static readonly VrControl TouchSignals = Mask(d => d.Signal == Signal.Touch);
    internal static readonly VrControl Left = Mask(d => d.Hand == Hand.Left);
    internal static readonly VrControl Sticks = Mask(d => d.Signal == Signal.Stick);

    internal static readonly string[] Profiles = [Frame, Touch, Simple];
    internal static readonly VrControl[] Choices = Enum.GetValues<VrControl>().Where(c => c != VrControl.None).ToArray();
    // Role names belong to layouts, never to the physical OpenXR input mask.
    internal static readonly VrControl[] All = Inputs.Select(d => d.Control).ToArray();
    internal static bool IsRole(this VrControl control) => control is VrControl.PrimaryTrigger or VrControl.SecondaryTrigger
        or VrControl.MovementStickClick or VrControl.TurningStickClick;

    private static readonly Dictionary<string, VrControl> Support = Profiles.ToDictionary(p => p,
        p => Mask(d => d.Path(p) != null));
    internal static VrControl Supported(string profile) => Support.GetValueOrDefault(profile);

    // A successful OpenXR suggestion replaces the whole profile. Retain its prefix
    // and bisect only the rejected suffix. Null stops retries on session loss.
    internal static int SuggestBindings<T>(T[] entries, Func<T[], int, bool?> suggest, Action<int> reject)
    {
        var bindings = new T[entries.Length];
        int accepted = 0;
        TryRange(0, entries.Length);
        return accepted;

        bool TryRange(int start, int count)
        {
            if (count == 0) return true;
            Array.Copy(entries, start, bindings, accepted, count);
            bool? result = suggest(bindings, accepted + count);
            if (result == null) return false;
            if (result.Value) accepted += count;
            else if (count == 1) reject(start);
            else return TryRange(start, count / 2) && TryRange(start + count / 2, count - count / 2);
            return true;
        }
    }

    internal static void CheckOptionalBindings()
    {
        string[] paths = ["aim/pose", "trigger/value", "trigger/touch", "thumbstick/x", "thumbstick/y", "system/click", "grip/pose"];
        string[] installed = [];
        var rejected = new List<string>();
        int accepted = SuggestBindings(paths, (bindings, count) =>
        {
            var proposed = bindings.AsSpan(0, count);
            if (proposed.Contains("trigger/touch") || proposed.Contains("system/click")) return false;
            installed = proposed.ToArray();
            return true;
        }, index => rejected.Add(paths[index]));
        if (accepted != installed.Length ||
            !installed.SequenceEqual(["aim/pose", "trigger/value", "thumbstick/x", "thumbstick/y", "grip/pose"]) ||
            !rejected.SequenceEqual(["trigger/touch", "system/click"]))
            throw new InvalidOperationException("Optional OpenXR path rejection lost or replaced accepted bindings.");
    }

    internal static VrControl CapturePriority(VrControl down)
    {
        foreach (var click in Clicks)
            if ((down & click.Pressure) != 0) down &= ~click.Control;
        return down & ~TouchSignals;
    }

    internal static string Name(string profile) => profile switch
    {
        Frame => "Steam Frame",
        Touch => "Touch",
        Simple => "Simple Controller",
        _ => profile.Replace("/interaction_profiles/", "").Replace('_', ' ')
    };

    internal static bool IsLeft(this VrControl control) => (control & Left) != 0;
    internal static bool IsStick(this VrControl control) => (control & Sticks) != 0;
    internal static string Glyph(this VrControl control) => ByControl.GetValueOrDefault(control)?.Glyph ?? "";
    internal static string Group(this VrControl control) => control.IsRole() ? "Relative controls" :
        ByControl.GetValueOrDefault(control)?.Group ?? "";
    internal static string Label(this VrControl control) => control switch
    {
        VrControl.PrimaryTrigger => "Primary Trigger", VrControl.SecondaryTrigger => "Secondary Trigger",
        VrControl.MovementStickClick => "Movement Stick Click", VrControl.TurningStickClick => "Turning Stick Click",
        _ => ByControl.GetValueOrDefault(control)?.Label ?? control.ToString()
    };
}
