using System.Text.Json;
using Vintagestory.API.Client;

namespace VulkanStory.Settings;

internal sealed partial class RendererSettingsPanel
{
    private const string LayoutKey = "VrControllerLayouts";
    private const string HandKey = "VrRightPrimaryHand";
    private readonly Dictionary<string, float> scrollPositions = new();
    private LayoutSession? layout;

    private sealed class LayoutSession(VrLayouts layouts)
    {
        internal readonly VrLayouts Layouts = layouts;
        internal VrDevice Active;
        internal string? SelectedProfile;
        internal string Profile => SelectedProfile ?? Active.Profile ?? VrControls.Frame;
        internal bool Live => Active.Has(Profile);
        internal string Group = "Common";
        internal EditBinding? Edit;
        internal object? Capture;
        internal VrControl CaptureModifier;
        internal string? Notice;
        internal VrCommand? Updated;
        internal long EmphasisUntil;

        internal VrDevice Device(bool right) => (Live ? Active.ForProfile(Profile)
            : new VrDevice(Profile, Profile, VrControls.Supported(Profile))) with { RightPrimaryHand = right };
    }

    private enum EditStep { Choose, Release, Listen, Confirm }
    private sealed record EditBinding(VrCommand Command, VrControl Source, VrControl Modifier,
        EditStep Step = EditStep.Choose, bool Restore = false, string? SourceGroup = null, string? ModifierGroup = null,
        bool AddingModifier = false)
    {
        internal VrBinding? Candidate => Source == 0 ? null :
            new(Source.ToString(), Modifier == 0 ? null : Modifier.ToString());
    }

    internal string ViewKey => layout == null ? CurrentPageName : layout.Edit == null
        ? $"VR/list/{layout.Profile}/{layout.Group}" : $"VR/edit/{layout.Edit.Command.Id}/{layout.Edit.Step}";

    internal float ScrollPosition(string? previous, float offset)
    {
        if (previous == ViewKey) return offset;
        if (previous?.StartsWith("VR/list/", StringComparison.Ordinal) == true) scrollPositions[previous] = offset;
        return scrollPositions.GetValueOrDefault(ViewKey);
    }

    private void OpenLayouts()
    {
        try
        {
            layout = new(draft[LayoutKey]?.Deserialize<VrLayouts>() ?? new());
            ReadVrDevice();
            refresh = true;
        }
        catch (JsonException e) { ShowError("Cannot read Controller Layouts: " + e.Message); }
    }

    private void ReadVrDevice()
    {
        if (layout is not { } session) return;
        var data = RuntimeControl.VrDevice.Read()?.Invoke() ?? default;
        var next = new VrDevice(data.Left, data.Right, (VrControl)data.Controls, ScrollAxes: (VrControl)data.Scroll);
        if (next == session.Active) return;
        string profile = session.Profile;
        session.Active = next;
        session.Updated = null;
        if (session.Edit is { } edit)
        {
            StopCapture();
            session.Edit = session.Profile == profile ? edit with { Step = EditStep.Choose, Restore = false } : null;
            session.Notice = "Controller changed. Check the available controls before applying.";
        }
        refresh = true;
    }

    private void StopCapture()
    {
        if (layout?.Capture is not { } token) return;
        RuntimeControl.VrCapture.Withdraw(token);
        layout.Capture = null;
    }

    private void PollLayoutCapture()
    {
        if (layout is not { Edit: { Step: EditStep.Release or EditStep.Listen } edit } session) return;
        ReadVrDevice();
        if (session.Edit != edit) return;
        var device = session.Device(draft[HandKey]?.GetValue<bool>() ?? false);
        if (RuntimeControl.VrPressedControls.Read() is not { } read || !session.Live)
        {
            StopCapture();
            session.Edit = edit with { Step = EditStep.Choose };
            ShowError("Live controller input is unavailable. Choose a control from the list.");
            return;
        }
        if (session.Capture == null || read(session.Capture) is not ulong mask) return;
        var down = VrControls.CapturePriority((VrControl)mask & device.ForCommand(edit.Command).Available)
            & ~session.CaptureModifier & ~device.Reserved;
        if (edit.Step == EditStep.Release)
        {
            if (down == 0)
            {
                session.Edit = edit with { Step = EditStep.Listen };
                refresh = true;
            }
            return;
        }
        if (down == 0 || !Enum.IsDefined(down) || !edit.Command.Accepts(down)) return;
        StopCapture();
        session.Edit = edit with { Source = down, SourceGroup = null, Step = EditStep.Choose };
        refresh = true;
    }

    private enum Tone { Normal, Muted, Accent, Warning, Capture }

    private sealed record BindingOptions(VrControl[] Allowed, string[] Groups, bool CanCapture,
        VrBindingChange Change, string? Reason, Tone Tone);

    private static BindingOptions Evaluate(LayoutSession session, VrDevice device, VrResolvedLayout resolved, EditBinding edit)
    {
        var command = edit.Command;
        var available = device.ForCommand(command).Available;
        var allowed = VrControls.Choices.Where(c => command.Accepts(c) && (available & resolved.Physical(c)) != 0).ToArray();
        var capturable = VrControls.CapturePriority(available) & ~device.Reserved & ~resolved.Physical(edit.Modifier);
        var change = session.Layouts.Preview(device, command, edit.Candidate, edit.Restore);
        bool choosing = edit.Step == EditStep.Choose;
        string? reason = choosing && allowed.Length == 0 ? "No compatible controls available." :
            choosing && edit.Source == 0 ? "Choose a control or use Clear." :
            change.Issue ?? (choosing && edit.AddingModifier && edit.Modifier == 0 ? "Choose a modifier or remove it." : null);
        return new(allowed, allowed.Select(c => c.Group()).Distinct().ToArray(),
            session.Live && allowed.Any(c => (capturable & c) != 0), change, reason,
            allowed.Length == 0 || change.Issue != null ? Tone.Warning : Tone.Muted);
    }

    private void ApplyBinding(LayoutSession session, VrDevice device, EditBinding edit, VrBindingChange shown)
    {
        ReadVrDevice();
        if (refresh) return;
        var latest = session.Device(draft[HandKey]?.GetValue<bool>() ?? false);
        var change = session.Layouts.Preview(latest, edit.Command, edit.Candidate, edit.Restore);
        if (latest != device || !shown.SameImpact(change))
        {
            session.Notice = "Bindings changed. Review the updated result before applying.";
            return;
        }
        if (change.Issue != null) throw new ArgumentException(change.Issue);
        if (change.RequiresConfirmation && edit.Step != EditStep.Confirm)
        {
            session.Edit = edit with { Step = EditStep.Confirm };
            return;
        }
        session.Layouts.Apply(change);
        draft[LayoutKey] = JsonSerializer.SerializeToNode(session.Layouts);
        session.Edit = null;
        session.Updated = edit.Command;
        session.EmphasisUntil = Environment.TickCount64 + UpdateDuration;
        Preview();
    }

    private const int AccentRed = 255, AccentGreen = 227, AccentBlue = 156;
    private const int RowAccent = AccentRed | (AccentGreen << 8) | (AccentBlue << 16);
    private const int ClearAccent = 170 | (190 << 8) | (210 << 16);

    private static CairoFont LayoutFont(Tone tone, bool small = false)
    {
        var font = small ? CairoFont.WhiteSmallText() : CairoFont.WhiteSmallishText();
        font.Color = tone switch
        {
            Tone.Muted => [.78, .76, .71, 1],
            Tone.Accent => [AccentRed / 255d, AccentGreen / 255d, AccentBlue / 255d, 1],
            Tone.Warning => [1, .71, .38, 1],
            Tone.Capture => [.63, .92, .85, 1],
            _ => font.Color
        };
        return font;
    }

    private const int UpdateDuration = 850;
    private sealed class UpdatedLabel(ICoreClientAPI client, string text, CairoFont font, ElementBounds bounds,
        long until, double width) : GuiElementDynamicText(client, text, font, bounds)
    {
        internal double RowHeight;
        internal int Highlight = RowAccent;

        public override void RenderInteractiveElements(float deltaTime)
        {
            var remaining = Math.Clamp((until - Environment.TickCount64) / (float)UpdateDuration, 0, 1);
            if (remaining > 0)
            {
                float fade = remaining * remaining * (3 - 2 * remaining);
                double scale = Bounds.InnerWidth / Bounds.fixedWidth;
                api.Render.RenderRectangle((float)Bounds.renderX, (float)Bounds.renderY, 50,
                    (float)(width * scale), (float)(RowHeight * scale), ((int)(90 * fade) << 24) | Highlight);
            }
            base.RenderInteractiveElements(deltaTime);
        }
    }

    internal static void CheckBindingRows(ICoreClientAPI api)
    {
        var panel = new RendererSettingsPanel("{}", _ => throw new InvalidOperationException(), _ => { }, () => { });
        var session = new LayoutSession(new VrLayouts
        {
            [VrControls.Frame] = new()
            {
                [VrCommands.WorldMap.Id] = new VrBinding(nameof(VrControl.SecondaryTrigger), nameof(VrControl.MovementStickClick)),
                [VrCommands.PrimaryClick.Id] = new VrBinding(nameof(VrControl.RightY)),
                [VrCommands.Sneak.Id] = null
            }
        })
        {
            Active = new(VrControls.Frame, VrControls.Frame, VrControls.Supported(VrControls.Frame)),
            Updated = VrCommands.WorldMap, EmphasisUntil = long.MaxValue
        };
        panel.layout = session;
        var inventory = api.Input.HotKeys[VrCommands.Inventory.Hotkey!].CurrentMapping;
        int originalKey = inventory.KeyCode;
        try
        {
            inventory.KeyCode = -1;
            CheckInventoryWarning(true);
        }
        finally { inventory.KeyCode = originalKey; }
        CheckInventoryWarning(originalKey is < 0 or >= 240);

        void CheckInventoryWarning(bool expected)
        {
            var body = ElementBounds.Fixed(0, 0, 960, 1);
            using var composer = api.Gui.CreateCompo("vr-inventory-key-check", body);
            body.fixedHeight = panel.ComposeLayout(session, composer, 960, 0, () => false, null);
            composer.Compose();
            var state = composer.GetElement("vr-label-Inventory-state") as GuiElementDynamicText;
            if ((state?.Text == "Game hotkey unavailable") != expected)
                throw new InvalidOperationException($"Inventory warning expected: {expected}; shown: {state?.Text ?? "none"}");
        }

        foreach (int width in new[] { 320, 480, 620, 960 })
        {
            var map = VrCommands.WorldMap.Id;
            Check(null, $"vr-label-{map}", $"vr-label-{map}-physical", $"vr-binding-{map}",
                "vr-binding-PrimaryClick", "vr-label-PrimaryClick-menu", "vr-label-Inventory-menu",
                "vr-label-Sneak-state", "vr-label-PrimaryWorld-state");
            Check(new(VrCommands.Jump, VrControl.RightA, 0), "vr-choice-Control", "vr-button-Add modifier", "vr-button-Apply");
            Check(new(VrCommands.Jump, VrControl.SecondaryTrigger, VrControl.MovementStickClick),
                "vr-label-candidate", "vr-choice-Control", "vr-choice-Modifier", "vr-button-Remove modifier", "vr-label-conflict", "vr-button-Apply");
            Check(new(VrCommands.Jump, VrControl.RightY, 0, EditStep.Confirm),
                "vr-label-current", "vr-label-candidate", "vr-label-conflict", "vr-button-Go back", "vr-button-Confirm");
            Check(new(VrCommands.Inventory, VrControl.LeftBumper, 0, EditStep.Confirm),
                "vr-label-current", "vr-label-candidate", "vr-label-shadow", "vr-button-Confirm");
            Check(new(VrCommands.Character, VrControl.PrimaryTrigger, VrControl.TurningStickClick, EditStep.Confirm),
                "vr-label-current", "vr-label-candidate", "vr-label-shadow", "vr-button-Go back", "vr-button-Confirm");
            Check(new(VrCommands.MiddleClick, VrControl.SecondaryTrigger, VrControl.MovementStickClick),
                "vr-label-candidate", "vr-choice-Control", "vr-choice-Modifier", "vr-label-shadow", "vr-button-Apply");
            Check(new(VrCommands.Turning, VrControl.LeftStick, 0, EditStep.Confirm),
                "vr-label-candidate", "vr-label-conflict", "vr-label-affected", "vr-button-Confirm");
            Check(new(VrCommands.Jump, VrControl.RightA, 0, EditStep.Listen),
                "vr-label-listen", "vr-label-reserved", "vr-button-Stop listening");

            void Check(EditBinding? edit, params string[] keys)
            {
                session.Edit = edit;
                var body = ElementBounds.Fixed(0, 0, width, 1);
                var composer = api.Gui.CreateCompo("vr-binding-check", body);
                try
                {
                    body.fixedHeight = panel.ComposeLayout(session, composer, width, 0, () => false, null);
                    composer.Compose();
                    if (edit == null)
                    {
                        var first = composer.GetButton("vr-binding-Movement").Bounds;
                        foreach (var item in VrCommands.Common)
                        {
                            var button = composer.GetButton("vr-binding-" + item.Id);
                            if (button.Bounds.fixedX != first.fixedX || button.Bounds.fixedWidth != first.fixedWidth ||
                                button.Enabled != item.Supported)
                                throw new InvalidOperationException($"Invalid binding column for {item.Id} at width {width}");
                        }
                    }
                    var seen = new List<ElementBounds>();
                    foreach (var key in keys)
                    {
                        var b = composer.GetElement(key)?.Bounds ?? throw new InvalidOperationException($"Missing {key}");
                        if (b.InnerWidth <= 0 || b.InnerHeight <= 0 || b.renderX < body.renderX - 1 ||
                            b.renderY < body.renderY - 1 || b.renderX + b.OuterWidth > body.renderX + body.InnerWidth + 1 ||
                            b.renderY + b.OuterHeight > body.renderY + body.InnerHeight + 1 ||
                            seen.Any(a => a.renderX < b.renderX + b.OuterWidth && b.renderX < a.renderX + a.OuterWidth &&
                                a.renderY < b.renderY + b.OuterHeight && b.renderY < a.renderY + a.OuterHeight))
                            throw new InvalidOperationException($"Clipped or overlapping {key} at width {width}");
                        seen.Add(b);
                    }
                }
                finally { composer.Dispose(); }
            }
        }
    }

    private double ComposeLayout(LayoutSession session, GuiComposer composer, double width, double y,
        Func<bool> editable, SettingsScrollContent? viewport)
    {
        var layouts = session.Layouts;
        string profile = session.Profile;
        bool right = draft[HandKey]?.GetValue<bool>() ?? false;
        var device = session.Device(right);
        var resolved = new VrResolvedLayout(layouts, device);
        var live = device.Combined == device ? resolved : new VrResolvedLayout(layouts, device.Combined);
        var shadows = VrCommands.Shortcuts.Select(live.Shadow).OfType<VrMenuShadow>().ToArray();
        bool Live() => !refresh && editable() && session == layout;

        void Change(Action change)
        {
            if (!Live()) return;
            session.Notice = null;
            try { change(); }
            catch (ArgumentException e) { ShowError(e.Message); }
            refresh = true;
        }

        const double gap = 12, rowHeight = 40, glyphWidth = 36;
        UpdatedLabel? Text(string key, string text, CairoFont font, double maxWidth, long until = 0)
        {
            var bounds = ElementBounds.Fixed(0, y, maxWidth, 1);
            var label = until <= Environment.TickCount64 ? new GuiElementDynamicText(composer.Api, text, font, bounds)
                : new UpdatedLabel(composer.Api, text, font, bounds, until, width);
            composer.AddInteractiveElement(label, "vr-label-" + key);
            bounds.CalcWorldBounds();
            label.AutoHeight();
            y += bounds.fixedHeight + 8;
            return label as UpdatedLabel;
        }

        void Buttons(params (string Label, Action Click)[] items)
        {
            var row = new ButtonRow(width, y);
            foreach (var (label, click) in items)
                composer.AddButton(label, () => { Change(click); return true; }, row.Place(label), key: "vr-button-" + label);
            y = row.Y + rowHeight + gap;
        }

        void Choice(string label, string[] values, string[] labels, string selected, Action<string> select)
        {
            var sizing = MeasuredRow(width, TextWidth(label, CairoFont.WhiteSmallishText()),
                labels.Max(l => TextWidth(l, CairoFont.WhiteSmallishText())) + 48);
            double x = width - sizing.Control;
            double top = y;
            Text(label, label, CairoFont.WhiteSmallishText(), sizing.Label);
            if (sizing.Stack) top = y;
            var dropdown = new RendererChoiceDropDown(composer.Api, values, labels,
                values.Select(_ => true).ToArray(), Math.Max(0, Array.IndexOf(values, selected)),
                value => Change(() => select(value)),
                ElementBounds.Fixed(x, top, width - x, 30), Live);
            composer.AddInteractiveElement(dropdown, "vr-choice-" + label);
            viewport?.Choices.Add(dropdown);
            y = Math.Max(y, top + rowHeight + gap);
        }

        if (session.Notice is { } notice) Text("notice", notice, LayoutFont(Tone.Warning, true), width);
        if (session.Edit is { } selectedEdit)
        {
            Edit(selectedEdit);
            return y;
        }
        Browse();
        return y;

        string Name(VrControl c) => c == 0 ? "Choose…" : !c.IsRole() ? c.Label() :
            $"{c.Label()} ({(resolved.Physical(c) == 0 ? "unavailable" : resolved.Physical(c).Label())})";

        string Describe(VrBinding? value)
        {
            if (value is not { } binding) return "Unbound";
            return binding.Modifier == null ? Name(binding.Source) : $"{Name(binding.ModifierSource)} + {Name(binding.Source)}";
        }

        static string Shadow(VrMenuShadow pair) => pair.Pointing
            ? $"In dialogs, pointing reserves this control. {pair.Shortcut.Label} works only in gameplay."
            : $"In dialogs, {pair.Menu.Label} takes priority over {pair.Shortcut.Label}.";

        void MenuStatus(VrCommand item, double space)
        {
            if (live.Assignment(item) != resolved.Assignment(item))
            {
                Text(item.Id + "-menu", "Active pair: " + (live.Resolve(item)?.Label ?? "Unbound"), LayoutFont(Tone.Muted, true), space);
                return;
            }
            var messages = shadows.Where(pair => pair.Shortcut == item || pair.Menu == item).Select(Shadow);
            string message = string.Join(" ", messages);
            if (message.Length != 0) Text(item.Id + "-menu", message, LayoutFont(Tone.Warning, true), space);
        }

        string? Status(VrCommand item)
        {
            if (item.Supported && layouts.GetValueOrDefault(profile)?.TryGetValue(item.Id, out var saved) == true && saved == null)
                return "Cleared";
            var status = resolved.Status(item);
            if (status != null || item.Hotkey is not { } code ||
                item.Execution is not (VrExecution.Hotkey or VrExecution.Travel)) return status;
            var keys = composer.Api.Input?.HotKeys;
            if (keys != null && keys.ContainsKey(code) && keys[code].CurrentMapping is { } mapping)
                return VrCommand.IsKeyboardKey(mapping.KeyCode) ? null : "Game hotkey unavailable";
            // Travel falls back to stock keys when no mapping is registered.
            return item.Execution == VrExecution.Travel ? null : "Game hotkey unavailable";
        }

        void Edit(EditBinding edit)
        {
            var command = edit.Command;
            var standard = resolved.Default(command);
            var current = resolved.Assignment(command);
            Text("title", $"{command.Label} / {command.Context}", CairoFont.WhiteMediumText(), width);
            var options = Evaluate(session, device, resolved, edit);
            var proposed = edit.Restore ? standard : edit.Candidate;
            bool proposing = edit.Step == EditStep.Confirm || edit.Step == EditStep.Choose && options.Reason == null && proposed != current;
            var status = Status(command);
            Text("current", current == null ? $"Current: {status}" : $"Current: {Describe(current)}" + (status != null ? $" — {status}" : ""),
                LayoutFont(Tone.Muted, true), width);
            MenuStatus(command, width);
            if (standard != current && (!proposing || standard != proposed))
                Text("default", $"Default: {Describe(standard)}", LayoutFont(Tone.Muted, true), width);
            if (proposing)
            {
                string title = proposed == standard ? "Proposed (default)" : "Proposed";
                if (proposed == current) title = "Keep current binding";
                Text("candidate", proposed == current ? title : $"{title}: {Describe(proposed)}", LayoutFont(Tone.Accent), width);
            }
            void Impact()
            {
                if (options.Reason is { } reason)
                {
                    Text("reason", reason, LayoutFont(options.Tone), width);
                    return;
                }
                if (options.Change.Conflicts is { Length: > 0 } conflicts)
                    Text("conflict", "Will unbind: " + string.Join(", ", conflicts.Select(c => c.Label)), LayoutFont(Tone.Warning), width);
                if (options.Change.Affected is { Length: > 0 } affected)
                    Text("affected", "Will lose input indirectly: " + string.Join(", ", affected.Select(c => c.Label)), LayoutFont(Tone.Warning), width);
                if (options.Change.Shadows is { Length: > 0 } proposedShadows)
                    Text("shadow", string.Join(" ", proposedShadows.Select(Shadow)), LayoutFont(Tone.Warning), width);
            }
            if (edit.Step == EditStep.Confirm)
            {
                Impact();
                Buttons(("Go back", () => session.Edit = edit with { Step = EditStep.Choose, Restore = false }),
                    ("Confirm", () => ApplyBinding(session, device, edit, options.Change)));
            }
            else if (edit.Step is EditStep.Release or EditStep.Listen)
            {
                string prompt = edit.Step == EditStep.Release ? "Release held controls." :
                    command.Stick ? "Listening: move one stick." : "Listening: press one button.";
                Text("listen", prompt, LayoutFont(Tone.Capture), width);
                if (!command.Stick)
                    Text("reserved", "Use the list for touch or separate clicks. The pointing trigger always clicks in menus.", LayoutFont(Tone.Muted, true), width);
                Buttons(("Stop listening", () => { StopCapture(); session.Edit = edit with { Step = EditStep.Choose }; }));
            }
            else
            {
                var allowed = options.Allowed;
                var groups = options.Groups;
                if (options.CanCapture)
                    Buttons(("Press a control", () =>
                    {
                        session.Edit = edit with { Step = EditStep.Release };
                        session.CaptureModifier = resolved.Physical(edit.Modifier);
                        RuntimeControl.VrCapture.Publish(session.Capture = new object());
                    }));
                void Pick(string title, VrControl selected, string? filter, Action<string> groupChanged, Action<VrControl> select)
                {
                    var group = filter != null && groups.Contains(filter) ? filter :
                        allowed.Contains(selected) ? selected.Group() : groups.FirstOrDefault();
                    if (groups.Length > 1)
                        Choice(title + " group", groups, groups, group!, groupChanged);
                    // Browsing another group must not silently replace the pending choice.
                    var controls = allowed.Where(c => c.Group() == group).Prepend(VrControl.None).ToArray();
                    if (!controls.Contains(selected)) controls = controls.Append(selected).ToArray();
                    string Option(VrControl c)
                    {
                        var name = c != 0 && !allowed.Contains(c) ? c.Label() + " (unavailable)" : Name(c);
                        if (TextWidth(name, CairoFont.WhiteSmallishText()) + 48 > width) name = c.Label();
                        return name;
                    }
                    Choice(title, controls.Select(c => c.ToString()).ToArray(), controls.Select(Option).ToArray(),
                        selected.ToString(), value => select(Enum.Parse<VrControl>(value)));
                }
                Pick("Control", edit.Source, edit.SourceGroup, g => session.Edit = edit with { SourceGroup = g },
                    v => session.Edit = edit with { Source = v });
                if (!command.Stick && (edit.AddingModifier || edit.Modifier != 0))
                {
                    Pick("Modifier", edit.Modifier, edit.ModifierGroup, g => session.Edit = edit with { ModifierGroup = g },
                        v => session.Edit = edit with { Modifier = v, AddingModifier = true });
                    Buttons(("Remove modifier", () => session.Edit = edit with { Modifier = 0, ModifierGroup = null, AddingModifier = false }));
                }
                else if (!command.Stick && allowed.Length > 1)
                    Buttons(("Add modifier", () => session.Edit = edit with { AddingModifier = true }));
                Impact();
                void Request(EditBinding request) => ApplyBinding(session, device, request,
                    layouts.Preview(device, command, request.Candidate, request.Restore));
                Buttons(("Clear", () => Request(new(command, 0, 0))),
                    ("Restore default", () => Request(new(command, standard?.Source ?? 0, standard?.ModifierSource ?? 0, Restore: true))));
                Buttons(("Discard edit", () => session.Edit = null), ("Apply", () =>
                {
                    if (options.Reason == null) ApplyBinding(session, device, edit, options.Change);
                }));
                composer.GetButton("vr-button-Apply").Enabled = options.Reason == null;
            }
        }
        void Browse()
        {
            Buttons(("Back to VR", () => layout = null));
            string[] profiles = VrControls.Profiles.Concat(layouts.Keys).Append(session.Active.Profile ?? profile)
                .Append(session.Active.LeftProfile ?? profile).Distinct().ToArray();
            Choice("Controller", profiles, profiles.Select(p => VrControls.Name(p) +
                (session.Active.Has(p) ? " (active)" : " (offline)")).ToArray(),
                profile, value =>
                {
                    session.SelectedProfile = value == session.Active.Profile ? null : value;
                    session.Updated = null;
                });
            Choice("Primary Hand", ["Left", "Right"], ["Left", "Right"], right ? "Right" : "Left",
                value => { draft[HandKey] = value == "Right"; Preview(); });
            Text("reserved", "Trigger roles follow Primary Hand. Stick clicks follow Movement and Turning. The pointing trigger or select always clicks in menus.", LayoutFont(Tone.Muted, true), width);
            var groups = Enum.GetNames<VrCategory>().Prepend("Common").ToArray();
            Choice("Category", groups, groups, session.Group, value => session.Group = value);
            var commands = session.Group == "Common" ? VrCommands.Common :
                VrCommands.All.Where(c => c.Category == Enum.Parse<VrCategory>(session.Group)).ToArray();
            var sizing = MeasuredRow(width, commands.Max(c => TextWidth(c.Label, LayoutFont(Tone.Normal))),
                new[] { "Assign", "Change", "Unavailable" }.Max(s => StockButtonBounds(s, 0, 0).fixedWidth), glyphWidth);
            foreach (var command in commands) Assignment(command, sizing);
        }

        void Assignment(VrCommand item, (bool Stack, double Label, double Control) sizing)
        {
            var binding = resolved.Assignment(item);
            var physical = resolved.Resolve(item);
            bool changed = layouts.GetValueOrDefault(profile)?.ContainsKey(item.Id) == true;
            string? status = Status(item);
            string label = item.Supported ? binding?.Label ?? "Assign" : "Unavailable";
            var bounds = StockButtonBounds(label, 0, y);
            double start = y;
            string glyph = binding?.Modifier != null ? "" : binding?.Source.Glyph() ?? "";
            var tone = !item.Supported || binding == null ? Tone.Muted : changed ? Tone.Accent : Tone.Normal;
            double column = sizing.Control;
            var accent = Text(item.Id, item.Label, LayoutFont(tone), sizing.Label, session.Updated == item ? session.EmphasisUntil : 0);
            if (status != null) Text(item.Id + "-state", status,
                LayoutFont(item.Supported && binding != null ? Tone.Warning : Tone.Muted, true), sizing.Label);
            if (item.Supported) MenuStatus(item, sizing.Label);
            else if (binding != null) Text(item.Id + "-saved", binding.Value.Label, LayoutFont(Tone.Muted, true), sizing.Label);
            if (physical is { } mapped && mapped != binding)
                Text(item.Id + "-physical", mapped.Label, LayoutFont(Tone.Muted, true), sizing.Label);
            if (bounds.fixedWidth > column)
            {
                Text(item.Id + "-assignment", label, CairoFont.WhiteSmallText(), sizing.Label);
                label = "Change";
            }
            double top = sizing.Stack ? y : start;
            bounds.WithFixedPosition(width - column, top).WithFixedSize(column, rowHeight);
            string key = "vr-binding-" + item.Id;
            composer.AddButton(label, () =>
            {
                if (item.Supported && session.Edit == null)
                    Change(() => session.Edit = new(item, binding?.Source ?? 0, binding?.ModifierSource ?? 0));
                return true;
            }, bounds, key: key);
            var button = composer.GetButton(key);
            button.Enabled = item.Supported;
            if (item.Supported) RuntimeControl.VrBindingRow.Read()?.Invoke(button, profile + ":" + key);
            if (!sizing.Stack && glyph != "") RuntimeControl.VrGlyph.Read()?.Invoke(composer, glyph, width - column - glyphWidth, top + 5);
            y = Math.Max(y, top + rowHeight + gap);
            if (accent != null)
            {
                accent.RowHeight = y - start - 4;
                if (binding == null) accent.Highlight = ClearAccent;
            }
        }
    }
}
