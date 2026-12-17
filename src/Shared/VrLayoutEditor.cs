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
        internal string? Notice;
        internal VrCommand? Updated;
        internal long EmphasisUntil;

        internal VrDevice Device(bool right) => (Live ? Active.ForProfile(Profile)
            : new VrDevice(Profile, Profile, VrControls.Supported(Profile))) with { RightPrimaryHand = right, Layouts = Layouts };
    }

    private enum EditStep { Choose, Release, Listen, Confirm }
    private sealed record EditBinding(VrCommand Command, VrControl Source, VrControl Modifier,
        EditStep Step = EditStep.Choose, bool Restore = false)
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
        // Resting fingers and simultaneous pressure/click reports must not block capture.
        var down = (VrControl)mask & device.ForCommand(edit.Command).Available & ~device.Physical(edit.Modifier)
            & ~device.Reserved & ~VrControls.TouchSignals;
        if ((down & VrControl.LeftTrigger) != 0) down &= ~VrControl.LeftTriggerClick;
        if ((down & VrControl.RightTrigger) != 0) down &= ~VrControl.RightTriggerClick;
        if ((down & VrControl.LeftSqueeze) != 0) down &= ~VrControl.LeftSqueezeClick;
        if ((down & VrControl.RightSqueeze) != 0) down &= ~VrControl.RightSqueezeClick;
        if (edit.Step == EditStep.Release)
        {
            if (down == 0) session.Edit = edit with { Step = EditStep.Listen };
            return;
        }
        if (down == 0 || !Enum.IsDefined(down) || !edit.Command.Accepts(down)) return;
        StopCapture();
        session.Edit = edit with { Source = down, Step = EditStep.Choose };
        refresh = true;
    }

    private sealed class LiveLabel(ICoreClientAPI api, string initial, CairoFont font, ElementBounds bounds,
        Func<string> read) : GuiElementDynamicText(api, initial, font, bounds)
    {
        private string current = initial;
        public override void RenderInteractiveElements(float deltaTime)
        {
            string next = read();
            if (current != next) SetNewText(current = next, false, true, false);
            base.RenderInteractiveElements(deltaTime);
        }
    }

    private double ComposeLayout(LayoutSession session, GuiComposer composer, double width, double y,
        Func<bool> editable, SettingsScrollContent? viewport)
    {
        var layouts = session.Layouts;
        string profile = session.Profile;
        bool right = draft[HandKey]?.GetValue<bool>() ?? false;
        var device = session.Device(right);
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
        bool stack = width < 410;
        double column = stack ? width : Math.Min(280, width * .52);
        void Text(string key, string text, CairoFont font, double maxWidth, Func<string>? update = null)
        {
            var bounds = ElementBounds.Fixed(0, y, maxWidth, 1);
            var label = update == null ? new GuiElementDynamicText(composer.Api, text, font, bounds)
                : new LiveLabel(composer.Api, text, font, bounds, update);
            composer.AddInteractiveElement(label, "vr-label-" + key);
            bounds.CalcWorldBounds();
            label.AutoHeight();
            y += bounds.fixedHeight + 8;
        }

        void Buttons(params (string Label, Action Click)[] items)
        {
            var row = new ButtonRow(width, y);
            foreach (var (label, click) in items)
                composer.AddButton(label, () => { Change(click); return true; }, row.Place(label), key: "vr-button-" + label);
            y = row.Y + rowHeight + gap;
        }

        void Choice(string label, string[] values, string[] labels, string selected, Action<string> select, bool rebuild = true)
        {
            double x = width - column;
            double top = y;
            Text(label, label, CairoFont.WhiteSmallishText(), x == 0 ? width : x - 10);
            if (x == 0) top = y;
            var dropdown = new RendererChoiceDropDown(composer.Api, values, labels,
                values.Select(_ => true).ToArray(), Math.Max(0, Array.IndexOf(values, selected)),
                value => { if (rebuild) Change(() => select(value)); else if (Live()) select(value); },
                ElementBounds.Fixed(x, top, width - x, 30), Live);
            composer.AddInteractiveElement(dropdown, "vr-choice-" + label);
            viewport?.Choices.Add(dropdown);
            y = Math.Max(y, top + rowHeight + gap);
        }

        if (session.Notice is { } notice) Text("notice", notice, CairoFont.WhiteSmallText(), width);
        if (session.Edit is { } selectedEdit)
        {
            Edit(selectedEdit);
            return y;
        }
        Browse();
        return y;

        void Edit(EditBinding edit)
        {
            var command = edit.Command;
            var standard = command.Default(device);
            var current = VrLayouts.Assignment(layouts, device, command);
            Text("title", $"{command.Label} / {command.Context}", CairoFont.WhiteMediumText(), width);
            Text("summary", $"Current: {current?.Label ?? "Unbound"}    Default: {standard?.Label ?? "Unbound"}",
                CairoFont.WhiteSmallText(), width);
            var choices = device.ForCommand(command);
            if (edit.Step == EditStep.Confirm)
            {
                var conflicts = layouts.Conflicts(device, command, edit.Candidate);
                Text("conflict", $"Assign {edit.Candidate?.Label} to {command.Label}? This will unbind {string.Join(", ", conflicts.Select(c => c.Label))}.",
                    CairoFont.WhiteSmallishText(), width);
                Buttons(("Go back", () => session.Edit = edit with { Step = EditStep.Choose, Restore = false }),
                    ("Replace", () => Apply(edit, true)));
            }
            else if (edit.Step is EditStep.Release or EditStep.Listen)
            {
                string Prompt() => session.Edit?.Step == EditStep.Release ? "Release held controls." :
                    command.Stick ? "Move one stick." : "Press one button.";
                Text("listen", Prompt(), CairoFont.WhiteSmallishText(), width, Prompt);
                Text("reserved", "Use the list for touch, separate clicks or the pointing trigger.", CairoFont.WhiteSmallText(), width);
                Buttons(("Stop listening", () => { StopCapture(); session.Edit = edit with { Step = EditStep.Choose }; }));
            }
            else
            {
                var allowed = VrControls.Choices.Where(c => (choices.Available & device.Physical(c)) != 0 && command.Accepts(c)).ToArray();
                if (session.Live && allowed.Any(c => (device.Reserved & device.Physical(c)) == 0))
                    Buttons(("Press a control", () =>
                    {
                        session.Edit = edit with { Step = EditStep.Release };
                        RuntimeControl.VrCapture.Publish(session.Capture = new object());
                    }));
                string summary = "";
                void PreviewChoice(EditBinding candidate)
                {
                    edit = candidate;
                    session.Edit = candidate;
                    var conflicts = layouts.Conflicts(device, command, candidate.Candidate);
                    summary = candidate.Source == 0 ? "Choose a control or use Clear." :
                        device.Physical(candidate.Source) == device.Physical(candidate.Modifier) ? "Choose a different modifier." :
                        conflicts.Length == 0 ? $"New: {candidate.Candidate?.Label}" :
                        $"Replacing this binding will unbind {string.Join(", ", conflicts.Select(c => c.Label))}.";
                }
                PreviewChoice(edit);
                void Pick(string title, VrControl current, Action<VrControl> select)
                {
                    var controls = allowed.Prepend(VrControl.None).ToArray();
                    if (!controls.Contains(current)) controls = controls.Append(current).ToArray();
                    Choice(title, controls.Select(c => c.ToString()).ToArray(),
                        controls.Select(c => c.Label() + (c != 0 && !allowed.Contains(c) ? " (unavailable)" : "")).ToArray(),
                        current.ToString(), value => select(Enum.Parse<VrControl>(value)), rebuild: false);
                }
                Pick("Control", edit.Source, v => PreviewChoice(edit with { Source = v }));
                if (!command.Stick && (allowed.Length > 1 || edit.Modifier != 0))
                    Pick("Modifier", edit.Modifier, v => PreviewChoice(edit with { Modifier = v }));
                Text("candidate", summary, CairoFont.WhiteSmallishText(), width, () => summary);
                y += rowHeight;
                if (allowed.Length == 0) Text("missing", "No compatible controls available.", CairoFont.WhiteSmallText(), width);
                Buttons(("Clear", () => Apply(new(command, 0, 0), false)),
                    ("Restore default", () => Apply(new(command, standard?.Source ?? 0, 0, Restore: true), false)));
                Buttons(("Discard edit", () => session.Edit = null), ("Apply", () =>
                {
                    if (edit.Source == 0) throw new ArgumentException("Choose a control or use Clear.");
                    if (device.Physical(edit.Source) == device.Physical(edit.Modifier)) throw new ArgumentException("Choose a different modifier.");
                    Apply(edit, false);
                }));
            }
            void Apply(EditBinding change, bool replace)
            {
                if (!replace && layouts.Conflicts(device, command, change.Candidate).Length != 0)
                {
                    session.Edit = change with { Step = EditStep.Confirm };
                    return;
                }
                layouts.Assign(device, command, change.Candidate, replace, change.Restore);
                draft[LayoutKey] = JsonSerializer.SerializeToNode(layouts);
                session.Edit = null;
                session.Updated = command;
                session.EmphasisUntil = Environment.TickCount64 + 850;
                Preview();
            }
        }
        void Browse()
        {
            Buttons(("Back to VR", () => layout = null));
            string[] profiles = VrControls.Profiles.Concat(layouts.Keys).Append(session.Active.Profile ?? profile)
                .Append(session.Active.LeftProfile ?? profile).Distinct().ToArray();
            Choice("Controller", profiles, profiles.Select(p => VrControls.Name(p) +
                (session.Active.Has(p) ? " (active)" : " (offline)")).ToArray(),
                profile, value => session.SelectedProfile = value == session.Active.Profile ? null : value);
            Choice("Primary Hand", ["Left", "Right"], ["Left", "Right"], right ? "Right" : "Left",
                value => { draft[HandKey] = value == "Right"; Preview(); });
            Text("reserved", "Primary Trigger follows Primary Hand. Secondary Trigger uses the other hand. The pointing trigger or select always clicks in menus.", CairoFont.WhiteSmallText(), width);
            var groups = Enum.GetNames<VrCategory>().Prepend("Common").ToArray();
            Choice("Category", groups, groups, session.Group, value => session.Group = value);
            var commands = session.Group == "Common" ? VrCommands.Common :
                VrCommands.All.Where(c => c.Category == Enum.Parse<VrCategory>(session.Group)).ToArray();
            foreach (var command in commands) Assignment(command);
        }

        void Assignment(VrCommand item)
        {
            var binding = VrLayouts.Assignment(layouts, device, item);
            var physical = VrLayouts.Resolve(layouts, device, item);
            bool changed = layouts.GetValueOrDefault(profile)?.ContainsKey(item.Id) == true;
            string status = binding == null ? "" :
                physical == null ? "Conflict" :
                item.Ui && ((physical.Value.Source | physical.Value.ModifierSource) & device.Reserved) != 0 ? "Reserved" :
                !physical.Value.Available(device.ForCommand(item)) ? "Unavailable" : "";
            string label = binding?.Label ?? "Assign";
            var bounds = StockButtonBounds(label, 0, y);
            double top = y;
            string glyph = stack || binding?.Modifier != null ? "" : binding?.Source.Glyph() ?? "";
            double textWidth = stack ? width : width - column - gap - glyphWidth;
            string title = changed && binding != null ? "* " + item.Label : item.Label;
            if (status == "" && session.Updated == item && Environment.TickCount64 < session.EmphasisUntil)
            {
                string updated = "+ " + item.Label;
                Text(item.Id, updated, CairoFont.WhiteSmallishText(), textWidth,
                    () => Environment.TickCount64 < session.EmphasisUntil ? updated : title);
            }
            else Text(item.Id, title, CairoFont.WhiteSmallishText(), textWidth);
            if (status != "")
            {
                var warning = CairoFont.WhiteSmallText();
                warning.Color = [1, .76, .38, 1];
                Text(item.Id + "-state", status, warning, textWidth);
            }
            if (bounds.fixedWidth > column)
            {
                Text(item.Id + "-assignment", label, CairoFont.WhiteSmallText(), textWidth);
                label = "Change";
            }
            if (stack) top = y;
            bounds.WithFixedPosition(width - column, top).WithFixedSize(column, rowHeight);
            string key = "vr-binding-" + item.Id;
            composer.AddButton(label, () =>
            {
                if (session.Edit == null)
                    Change(() => session.Edit = new(item, binding?.Source ?? 0, binding?.ModifierSource ?? 0));
                return true;
            }, bounds, key: key);
            RuntimeControl.VrBindingRow.Read()?.Invoke(composer.GetButton(key), profile + ":" + key);
            if (glyph != "") RuntimeControl.VrGlyph.Read()?.Invoke(composer, glyph, width - column - glyphWidth, top + 5);
            y = Math.Max(y, top + rowHeight + gap);
        }
    }
}
