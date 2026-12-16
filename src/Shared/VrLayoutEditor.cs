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
        internal bool Live => Profile == Active.Profile || Profile == Active.OtherProfile;
        internal string Group = "Common";
        internal EditBinding? Edit;
        internal string? Notice;
        internal VrCommand? Updated;
        internal long EmphasisUntil;

        internal VrDevice Device(bool right) => (Live ? Active.ForProfile(Profile)
            : new VrDevice(Profile, VrControls.Supported(Profile))) with { RightPrimaryHand = right };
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
        VrDevice next;
        try
        {
            next = RuntimeControl.VrDevice.Read() is { } read ? JsonSerializer.Deserialize<VrDevice>(read()) : default;
        }
        catch (JsonException e) { ShowError("Cannot read the active controller: " + e.Message); return; }
        if (next == session.Active) return;
        string profile = session.Profile;
        session.Active = next;
        if (session.Edit is { } edit)
        {
            session.Edit = session.Profile == profile ? edit with { Step = EditStep.Choose, Restore = false } : null;
            session.Notice = "Controller changed. Check the available controls before applying.";
        }
        refresh = true;
    }

    private void PollLayoutCapture()
    {
        if (layout is not { Edit: { Step: EditStep.Release or EditStep.Listen } edit } session) return;
        var device = session.Device(draft[HandKey]?.GetValue<bool>() ?? false);
        if (RuntimeControl.VrPressedControls.Read() is not { } read || !session.Live)
        {
            session.Edit = edit with { Step = EditStep.Choose };
            ShowError("Live controller input is unavailable. Choose a control from the list.");
            return;
        }
        var down = (VrControl)read() & device.ForCommand(edit.Command).Available & ~edit.Modifier & ~device.Reserved;
        if (edit.Step == EditStep.Release)
        {
            if (down == 0) session.Edit = edit with { Step = EditStep.Listen };
            return;
        }
        if (down == 0 || !Enum.IsDefined(down) || !edit.Command.Accepts(down)) return;
        session.Edit = edit with { Source = down, Step = EditStep.Choose };
        refresh = true;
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

        void Text(string key, string text, CairoFont font, double maxWidth)
        {
            var bounds = ElementBounds.Fixed(0, y, maxWidth, 1);
            var label = new GuiElementDynamicText(composer.Api, text, font, bounds);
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
            y = row.Y + 52;
        }

        void Choice(string label, string[] values, string[] labels, string selected, Action<string> select)
        {
            double x = width >= 410 ? 150 : 0;
            double top = y;
            Text(label, label, CairoFont.WhiteSmallishText(), x == 0 ? width : x - 10);
            if (x == 0) top = y;
            var dropdown = new RendererChoiceDropDown(composer.Api, values, labels,
                values.Select(_ => true).ToArray(), Math.Max(0, Array.IndexOf(values, selected)),
                value => { if (value != selected) Change(() => select(value)); },
                ElementBounds.Fixed(x, top, width - x, 30), Live);
            composer.AddInteractiveElement(dropdown, "vr-choice-" + label);
            viewport?.Choices.Add(dropdown);
            y = Math.Max(y, top + 44);
        }

        if (session.Notice is { } notice) Text("notice", notice, CairoFont.WhiteSmallText(), width);
        if (session.Edit is { } edit)
        {
            var command = edit.Command;
            var standard = command.Default(device);
            Text("title", $"{command.Label} / {command.Context}", CairoFont.WhiteMediumText(), width);
            Text("summary", $"{VrControls.Name(profile)}   Default: {standard?.Label ?? "Unbound"}",
                CairoFont.WhiteSmallText(), width);
            var choices = device.ForCommand(command);
            if (edit.Step == EditStep.Confirm)
            {
                var conflicts = layouts.Conflicts(device, command, edit.Candidate);
                Text("conflict", $"Replace {edit.Candidate?.Label} on {string.Join(", ", conflicts.Select(c => c.Label))}?",
                    CairoFont.WhiteSmallishText(), width);
                Buttons(("Go back", () => session.Edit = edit with { Step = EditStep.Choose, Restore = false }),
                    ("Replace", () => Apply(edit, true)));
            }
            else if (edit.Step is EditStep.Release or EditStep.Listen)
            {
                Text("listen", "Release the controls, then press one button or move one stick. Use the list for the pointing trigger.",
                    CairoFont.WhiteSmallishText(), width);
                Buttons(("Stop listening", () => session.Edit = edit with { Step = EditStep.Choose }));
            }
            else
            {
                var allowed = VrControls.All.Where(c => (choices.Available & c) != 0 && command.Accepts(c)).ToArray();
                void Pick(string title, VrControl current, VrControl skip, Action<VrControl> select)
                {
                    var controls = allowed.Where(c => c != skip).Prepend(VrControl.None).ToArray();
                    if (!controls.Contains(current)) controls = controls.Append(current).ToArray();
                    Choice(title, controls.Select(c => c.ToString()).ToArray(),
                        controls.Select(c => c.Label() + (c != 0 && !allowed.Contains(c) ? " (unavailable)" : "")).ToArray(),
                        current.ToString(), value => select(Enum.Parse<VrControl>(value)));
                }
                if (!command.Stick && (allowed.Length > 1 || edit.Modifier != 0))
                    Pick("Modifier", edit.Modifier, edit.Source, v => session.Edit = edit with { Modifier = v });
                Pick("Control", edit.Source, edit.Modifier, v => session.Edit = edit with { Source = v });
                if (session.Live && allowed.Any(c => c != edit.Modifier && (device.Reserved & c) == 0))
                    Buttons(("Press a control", () =>
                    {
                        session.Edit = edit with { Step = EditStep.Release };
                        PollLayoutCapture();
                    }));
                if (allowed.Length == 0) Text("missing", "No compatible controls available.", CairoFont.WhiteSmallText(), width);
                Buttons(("Clear", () => Apply(new(command, 0, 0), false)),
                    ("Restore default", () => Apply(new(command, standard?.Source ?? 0, 0, Restore: true), false)));
                Buttons(("Discard edit", () => session.Edit = null), ("Apply", () =>
                {
                    if (edit.Source == 0) throw new ArgumentException("Choose a control or use Clear.");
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
                session.EmphasisUntil = Environment.TickCount64 + 1400;
                Preview();
            }
        }
        else
        {
            Buttons(("Back to VR", () => layout = null));
            string[] profiles = VrControls.Profiles.Concat(layouts.Keys).Append(session.Active.Profile ?? profile)
                .Append(session.Active.OtherProfile ?? profile).Distinct().ToArray();
            Choice("Controller", profiles, profiles.Select(p => VrControls.Name(p) +
                (p == session.Active.Profile || p == session.Active.OtherProfile ? " (active)" : " (offline)")).ToArray(),
                profile, value => session.SelectedProfile = value == session.Active.Profile ? null : value);
            Choice("Primary Hand", ["Left", "Right"], ["Left", "Right"], right ? "Right" : "Left",
                value => { draft[HandKey] = value == "Right"; Preview(); });
            Text("reserved", "The pointing trigger or select always clicks.", CairoFont.WhiteSmallText(), width);
            var groups = Enum.GetNames<VrCategory>().Prepend("Common").ToArray();
            Choice("Category", groups, groups, session.Group, value => session.Group = value);
        }

        var commands = session.Group == "Common" ? VrCommands.Common :
            VrCommands.All.Where(c => c.Category == Enum.Parse<VrCategory>(session.Group)).ToArray();
        foreach (var item in commands)
        {
            var binding = VrLayouts.Resolve(layouts, device, item);
            bool changed = layouts.GetValueOrDefault(profile)?.ContainsKey(item.Id) == true;
            string status = binding == null ? changed ? "Cleared" : "Unbound" :
                item.Ui && ((binding.Value.Source | binding.Value.ModifierSource) & device.Reserved) != 0 ? "Reserved" :
                !binding.Value.Available(device.ForCommand(item)) ? "Unavailable" : changed ? "Custom" : "Default";
            string label = binding?.Label ?? "Assign";
            var bounds = StockButtonBounds(label, 0, y);
            double buttonWidth = Math.Max(bounds.fixedWidth, Math.Min(265, width * .5));
            bool stack = width - buttonWidth < 170;
            double top = y;
            string glyph = stack || width - buttonWidth < 220 || binding?.Modifier != null ? "" :
                binding?.Source switch
                {
                    VrControl.RightA => "A", VrControl.RightB => "B",
                    VrControl.LeftX or VrControl.RightX => "X", VrControl.LeftY or VrControl.RightY => "Y",
                    _ => ""
                };
            double textWidth = stack ? width : width - buttonWidth - (glyph.Length == 0 ? 12 : 46);
            Text(item.Id, item.Label, CairoFont.WhiteSmallishText(), textWidth);
            var font = CairoFont.WhiteSmallText();
            font.Color = status is "Unavailable" or "Reserved" ? [1, .76, .38, 1] : [.8, .79, .74, 1];
            var highlighted = session.Updated == item && Environment.TickCount64 < session.EmphasisUntil;
            Text(item.Id + "-state", highlighted ? "Updated" : status, font, textWidth);
            if (highlighted)
            {
                var labelWidget = composer.GetDynamicText("vr-label-" + item.Id + "-state");
                refreshVisibleText = () =>
                {
                    if (!Live()) { refreshVisibleText = null; return; }
                    if (Environment.TickCount64 < session.EmphasisUntil) return;
                    labelWidget.SetNewText(status, false, true, false);
                    refreshVisibleText = null;
                };
            }
            if (stack) top = y;
            if (buttonWidth > width)
            {
                Text(item.Id + "-assignment", label, CairoFont.WhiteSmallText(), width);
                label = "Change";
                top = y;
                buttonWidth = width;
            }
            bounds.WithFixedPosition(stack ? 0 : width - buttonWidth, top).WithFixedSize(buttonWidth, 40);
            string key = "vr-binding-" + item.Id;
            composer.AddButton(label, () =>
            {
                if (session.Edit == null)
                    Change(() => session.Edit = new(item, binding?.Source ?? 0, binding?.ModifierSource ?? 0));
                return true;
            }, bounds, key: key);
            var button = composer.GetButton(key);
            button.Enabled = session.Edit == null;
            RuntimeControl.VrBindingRow.Read()?.Invoke(composer, key, glyph);
            y = Math.Max(y, top + 52);
        }
        return y;
    }
}
