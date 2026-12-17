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
        EditStep Step = EditStep.Choose, bool Restore = false, string? SourceGroup = null, string? ModifierGroup = null)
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
    private static CairoFont LayoutFont(Tone tone, bool small = false)
    {
        var font = small ? CairoFont.WhiteSmallText() : CairoFont.WhiteSmallishText();
        font.Color = tone switch
        {
            Tone.Muted => [.78, .76, .71, 1],
            Tone.Accent => [1, .89, .61, 1],
            Tone.Warning => [1, .71, .38, 1],
            Tone.Capture => [.63, .92, .85, 1],
            _ => font.Color
        };
        return font;
    }

    private const int UpdateDuration = 850;
    private sealed class UpdatedLabel(ICoreClientAPI client, string text, CairoFont font, ElementBounds bounds,
        long until) : GuiElementDynamicText(client, text, font, bounds)
    {
        public override void RenderInteractiveElements(float deltaTime)
        {
            var remaining = Math.Clamp((until - Environment.TickCount64) / (float)UpdateDuration, 0, 1);
            if (remaining > 0)
                api.Render.RenderRectangle((float)Bounds.renderX, (float)Bounds.renderY, 50,
                    (float)Bounds.InnerWidth, (float)Bounds.InnerHeight, ((int)(100 * remaining) << 24) | 0x80dcff);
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
        var resolved = new VrResolvedLayout(layouts, device);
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
        var sizing = ResponsiveRow(width, width - Math.Min(300, width * .52) - RowGap, glyphWidth);
        double column = sizing.Control;
        void Text(string key, string text, CairoFont font, double maxWidth, long until = 0)
        {
            var bounds = ElementBounds.Fixed(0, y, maxWidth, 1);
            var label = until <= Environment.TickCount64 ? new GuiElementDynamicText(composer.Api, text, font, bounds)
                : new UpdatedLabel(composer.Api, text, font, bounds, until);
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

        void Choice(string label, string[] values, string[] labels, string selected, Action<string> select)
        {
            double x = labels.Any(l => StockButtonBounds(l, 0, 0).fixedWidth + 30 > column) ? 0 : width - column;
            double top = y;
            Text(label, label, CairoFont.WhiteSmallishText(), x == 0 ? width : x - 10);
            if (x == 0) top = y;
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

        string Describe(VrBinding? value)
        {
            if (value is not { } binding) return "Unbound";
            string Name(VrControl c) => c.IsRole() ? $"{c.Label()} ({resolved.Physical(c).Label()})" : c.Label();
            return binding.Modifier == null ? Name(binding.Source) : $"{Name(binding.ModifierSource)} + {Name(binding.Source)}";
        }

        void Edit(EditBinding edit)
        {
            var command = edit.Command;
            var standard = resolved.Default(command);
            var current = resolved.Assignment(command);
            Text("title", $"{command.Label} / {command.Context}", CairoFont.WhiteMediumText(), width);
            Text("summary", $"Current: {Describe(current)}\nDefault: {Describe(standard)}",
                LayoutFont(Tone.Muted, true), width);
            var choices = device.ForCommand(command);
            if (edit.Step == EditStep.Confirm)
            {
                var conflicts = resolved.Conflicts(command, edit.Candidate);
                Text("conflict", $"Assign {Describe(edit.Candidate)} to {command.Label}? This will unbind {string.Join(", ", conflicts.Select(c => c.Label))}.",
                    LayoutFont(Tone.Warning), width);
                Buttons(("Go back", () => session.Edit = edit with { Step = EditStep.Choose, Restore = false }),
                    ("Replace", () => Apply(edit, true)));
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
                var allowed = VrControls.Choices.Where(c => (choices.Available & resolved.Physical(c)) != 0 && command.Accepts(c)).ToArray();
                var groups = allowed.Select(c => c.Group()).Distinct().ToArray();
                var capturable = VrControls.CapturePriority(choices.Available) & ~device.Reserved & ~resolved.Physical(edit.Modifier);
                if (session.Live && allowed.Any(c => (capturable & c) != 0))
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
                    Choice(title, controls.Select(c => c.ToString()).ToArray(),
                        controls.Select(c => c.Label() + (c != 0 && !allowed.Contains(c) ? " (unavailable)" : "")).ToArray(),
                        selected.ToString(), value => select(Enum.Parse<VrControl>(value)));
                }
                Pick("Control", edit.Source, edit.SourceGroup, g => session.Edit = edit with { SourceGroup = g },
                    v => session.Edit = edit with { Source = v });
                if (!command.Stick && (allowed.Length > 1 || edit.Modifier != 0))
                    Pick("Modifier", edit.Modifier, edit.ModifierGroup, g => session.Edit = edit with { ModifierGroup = g },
                        v => session.Edit = edit with { Modifier = v });
                var conflicts = resolved.Conflicts(command, edit.Candidate);
                string? issue = allowed.Length == 0 ? "No compatible controls available." :
                    edit.Source == 0 ? "Choose a control or use Clear." :
                    !allowed.Contains(edit.Source) || edit.Modifier != 0 && !allowed.Contains(edit.Modifier) ? "Choose an available control and modifier." :
                    resolved.Physical(edit.Source) == resolved.Physical(edit.Modifier) ? "Choose a different modifier." : null;
                Text("candidate", issue ?? $"New: {Describe(edit.Candidate)}",
                    LayoutFont(issue == null ? Tone.Accent : edit.Source == 0 && allowed.Length > 0 ? Tone.Muted : Tone.Warning), width);
                if (issue == null && conflicts.Length != 0)
                    Text("conflict", $"Replacing this binding will unbind {string.Join(", ", conflicts.Select(c => c.Label))}.",
                        LayoutFont(Tone.Warning), width);
                Buttons(("Clear", () => Apply(new(command, 0, 0), false)),
                    ("Restore default", () => Apply(new(command, standard?.Source ?? 0, 0, Restore: true), false)));
                Buttons(("Discard edit", () => session.Edit = null), ("Apply", () =>
                {
                    if (issue != null) throw new ArgumentException(issue);
                    Apply(edit, false);
                }));
            }
            void Apply(EditBinding change, bool replace)
            {
                if (!replace && resolved.Conflicts(command, change.Candidate).Length != 0)
                {
                    session.Edit = change with { Step = EditStep.Confirm };
                    return;
                }
                layouts.Assign(device, command, change.Candidate, replace, change.Restore);
                draft[LayoutKey] = JsonSerializer.SerializeToNode(layouts);
                session.Edit = null;
                session.Updated = command;
                session.EmphasisUntil = Environment.TickCount64 + UpdateDuration;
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
            foreach (var command in commands) Assignment(command);
        }

        void Assignment(VrCommand item)
        {
            var binding = resolved.Assignment(item);
            var physical = resolved.Resolve(item);
            bool changed = layouts.GetValueOrDefault(profile)?.ContainsKey(item.Id) == true;
            string status = binding == null ? "" :
                physical == null ? "Conflict" :
                item.Ui && ((physical.Value.Source | physical.Value.ModifierSource) & device.Reserved) != 0 ? "Reserved" :
                !physical.Value.Available(device.ForCommand(item)) ? "Unavailable" : "";
            string label = binding?.Label ?? "Assign";
            var bounds = StockButtonBounds(label, 0, y);
            double top = y;
            string glyph = sizing.Stack || binding?.Modifier != null ? "" : binding?.Source.Glyph() ?? "";
            double textWidth = sizing.Stack ? width : sizing.Label;
            var tone = binding == null ? Tone.Muted : changed ? Tone.Accent : Tone.Normal;
            Text(item.Id, item.Label, LayoutFont(tone), textWidth, session.Updated == item ? session.EmphasisUntil : 0);
            if (status != "") Text(item.Id + "-state", status, LayoutFont(Tone.Warning, true), textWidth);
            if (physical is { } mapped && mapped != binding)
                Text(item.Id + "-physical", mapped.Label, LayoutFont(Tone.Muted, true), textWidth);
            if (bounds.fixedWidth > column)
            {
                Text(item.Id + "-assignment", label, CairoFont.WhiteSmallText(), textWidth);
                label = "Change";
            }
            if (sizing.Stack) top = y;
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
