using System.Text.Json;
using System.Text.Json.Nodes;
using Vintagestory.API.Client;

namespace VulkanStory.Settings;

internal sealed partial class RendererSettingsPanel
{
    private const string LayoutKey = "VrControllerLayouts";
    private bool layoutOpen;
    private VrDevice activeDevice;
    private string? selectedProfile;
    private VrCommand? editing;
    private VrControl? layoutModifier;
    private VrBinding? pendingBinding;
    private int actionPage;
    private string? deviceError;

    private void OpenLayouts()
    {
        layoutOpen = true;
        selectedProfile = null;
        editing = null;
        layoutModifier = null;
        pendingBinding = null;
        actionPage = 0;
        ReadVrDevice();
        refresh = true;
    }

    private void ReadVrDevice()
    {
        VrDevice next = default;
        string? error = null;
        try
        {
            if (RuntimeControl.VrDevice.Read() is { } read) next = JsonSerializer.Deserialize<VrDevice>(read());
            else error = "Live VR controls are unavailable.";
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            error = "Could not read the active VR controller.";
        }
        if (next == activeDevice && error == deviceError) return;
        if (selectedProfile == null && activeDevice.Profile != next.Profile) editing = null;
        activeDevice = next;
        layoutModifier = null;
        deviceError = error;
        pendingBinding = null;
        refresh = true;
    }

    private void ComposeLayout(GuiComposer composer, double width, Func<bool> editable, Action<string> text,
        Func<double> getY, Action<double> setY, Action<string, double> rowText)
    {
        int sequence = 0;
        void Buttons(params (string Label, Action Click)[] buttons)
        {
            double x = 0, y = getY();
            foreach (var (label, click) in buttons)
            {
                var bounds = StockButtonBounds(label, x, y);
                if (x > 0 && x + bounds.fixedWidth > width)
                {
                    x = 0;
                    y += 52;
                    bounds = StockButtonBounds(label, x, y);
                }
                composer.AddButton(label, () =>
                {
                    if (!editable() || refresh) return true;
                    try { click(); }
                    catch (Exception e) when (e is ArgumentException or JsonException or InvalidOperationException)
                    {
                        ShowError("Could not edit the layout: " + e.Message);
                    }
                    refresh = true;
                    return true;
                }, bounds, key: "vulkanstory-layout-" + sequence++);
                x += bounds.fixedWidth + 12;
            }
            if (buttons.Length > 0) setY(y + 52);
        }

        VrLayouts layouts;
        try { layouts = draft[LayoutKey]?.Deserialize<VrLayouts>() ?? new(); }
        catch (JsonException)
        {
            text("Cannot read saved Controller Layouts. Cancel to keep your saved settings.");
            Buttons(("Back to VR", () => layoutOpen = false));
            return;
        }
        string profile = selectedProfile ?? activeDevice.Profile ?? VrDevice.Frame;
        bool live = profile == activeDevice.Profile || profile == activeDevice.OtherProfile;
        var device = live ? activeDevice.ForProfile(profile) : new VrDevice(profile, VrDevice.Supported(profile));
        device = device with { RightPrimaryHand = draft["VrRightPrimaryHand"]?.GetValue<bool>() ?? false };
        if (deviceError != null) text(deviceError);
        text($"Controller Layout: {VrDevice.Name(profile)} ({(live ? "active" : "offline")})");
        if (editing is not { } command)
        {
            string[] profiles = layouts.Keys.Append(VrDevice.Frame).Append(VrDevice.Touch).Append(VrDevice.Simple)
                .Append(activeDevice.Profile ?? profile).Append(activeDevice.OtherProfile ?? profile).Distinct().ToArray();
            Buttons(("Back to VR", () => layoutOpen = false), ("Next layout", () =>
            {
                var next = profiles[(Array.IndexOf(profiles, profile) + 1) % profiles.Length];
                selectedProfile = next == activeDevice.Profile ? null : next;
            }));
            text("The Primary Hand trigger or select always clicks on panels.");
            const int pageSize = 4;
            int pages = (VrCommands.All.Length + pageSize - 1) / pageSize;
            Buttons(("Previous", () => actionPage = (actionPage + pages - 1) % pages),
                ($"Next ({actionPage + 1}/{pages})", () => actionPage = (actionPage + 1) % pages));
            foreach (var item in VrCommands.All.Skip(actionPage * pageSize).Take(pageSize))
            {
                double start = getY();
                Buttons(("Edit", () => { editing = item; layoutModifier = null; }));
                double end = getY();
                double offset = StockButtonBounds("Edit", 0, 0).fixedWidth + 12;
                if (width > offset + 180) setY(start + 6);
                else offset = 0;
                rowText($"{item.Label}: {Describe(item)}", offset);
                setY(Math.Max(end, getY()));
            }
            return;
        }

        text($"{command.Context} / {command.Label}: {Describe(command)}");
        if (pendingBinding is { } candidate)
        {
            var conflicts = layouts.Conflicts(device, command, candidate);
            text($"{candidate.Label} is assigned to {string.Join(", ", conflicts.Select(other => other.Label))}. " +
                $"Clear that assignment and use it for {command.Label}?");
            Buttons(("Keep both as is", () => pendingBinding = null), ("Replace", () => Apply(candidate, true)));
            return;
        }
        Buttons(("Back", () => editing = null), ("Clear", () => Apply(null, false)));
        var choices = new List<(string, Action)>();
        var choicesDevice = device.ForCommand(command);
        var controls = Enum.GetValues<VrControl>().Where(source => (choicesDevice.Available & source) != 0).ToArray();
        if (layoutModifier == VrControl.None)
        {
            text("Choose a button to hold:");
            choices.Add(("No modifier", () => layoutModifier = null));
            foreach (var modifier in controls.Where(VrBinding.IsButton))
                if (controls.Any(source => source != modifier && VrBinding.IsButton(source) && command.Accepts(source)))
                    choices.Add((new VrBinding(modifier.ToString()).Label, () => layoutModifier = modifier));
            Buttons(choices.ToArray());
            return;
        }
        if (controls.Count(VrBinding.IsButton) > 1 && controls.Any(source => VrBinding.IsButton(source) && command.Accepts(source)))
            Buttons((layoutModifier == null ? "Add modifier" : "Change modifier", () => layoutModifier = VrControl.None));
        foreach (var source in controls)
        {
            var binding = new VrBinding(source.ToString(), layoutModifier?.ToString());
            if (!command.Accepts(source) || !binding.Available(choicesDevice)) continue;
            choices.Add((binding.Label, () => Apply(binding, false)));
        }
        text(choices.Count == 0 ? "No compatible controls available." : "Choose a control:");
        Buttons(choices.ToArray());

        string Describe(VrCommand item)
        {
            var current = VrLayouts.Resolve(layouts, device, item);
            var standard = item.Default(device);
            string label = current?.Label ?? "Unbound";
            if (current is { } assigned && !assigned.Available(device.ForCommand(item))) label += " (unavailable)";
            if (current == null && layouts.GetValueOrDefault(profile)?.ContainsKey(item.Id) == true)
                label += " (cleared)";
            if (current == null && standard == null) return label;
            return label + (current == standard ? " (default)" : $" · Default: {standard?.Label ?? "Unbound"}");
        }

        void Apply(VrBinding? binding, bool replace)
        {
            if (!replace && layouts.Conflicts(device, command, binding).Length != 0)
            {
                pendingBinding = binding;
                return;
            }
            layouts.Assign(device, command, binding, replace);
            draft[LayoutKey] = JsonSerializer.SerializeToNode(layouts);
            pendingBinding = null;
            editing = null;
            Preview();
        }
    }
}
