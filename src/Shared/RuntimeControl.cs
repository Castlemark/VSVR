namespace VulkanStory;

internal static class RuntimeControl
{
    internal sealed class Key<T>(string name) where T : class
    {
        private readonly string slot = "VulkanStory.Runtime." + name;

        internal T? Read() => AppContext.GetData(slot) as T;
        internal void Publish(T value) => AppContext.SetData(slot, value);

        internal void Withdraw(T value)
        {
            if (ReferenceEquals(Read(), value)) AppContext.SetData(slot, null);
        }
    }

    internal static readonly Key<string> Status = new(nameof(Status));
    internal static readonly Key<Func<string>> ReadSettings = new(nameof(ReadSettings));
    internal static readonly Key<Func<string>> SettingsAvailability = new(nameof(SettingsAvailability));
    internal static readonly Key<Func<(string? Left, string? Right, ulong Controls, ulong Scroll)>> VrDevice = new(nameof(VrDevice));
    internal static readonly Key<object> VrCapture = new(nameof(VrCapture));
    internal static readonly Key<Func<object, ulong?>> VrPressedControls = new(nameof(VrPressedControls));
    internal static readonly Key<Action<object, string>> VrBindingRow = new(nameof(VrBindingRow));
    internal static readonly Key<Action<object, string, double, double>> VrGlyph = new(nameof(VrGlyph));
    internal static readonly Key<Func<string, string>> PerformanceCapture = new(nameof(PerformanceCapture));
    internal static readonly Key<Func<string>> FpsText = new(nameof(FpsText));
    internal static readonly Key<Func<bool>> ShowFpsCounter = new(nameof(ShowFpsCounter));
    internal static readonly Key<Func<string>> Presentation = new(nameof(Presentation));
    internal static readonly Key<Func<string>> ImageStatus = new(nameof(ImageStatus));
    internal static readonly Key<Func<string, string?>> ApplySettings = new(nameof(ApplySettings));
    internal static readonly Key<Func<string, string?>> PreviewSettings = new(nameof(PreviewSettings));
    internal static readonly Key<Func<string?>> ReloadSettings = new(nameof(ReloadSettings));
    internal static readonly Key<Action<object>> WorldReady = new(nameof(WorldReady));
    internal static readonly Key<Action<object>> WorldLeft = new(nameof(WorldLeft));
    internal static readonly Key<Func<string?>> ControllerSettings = new(nameof(ControllerSettings));
    internal static readonly Key<Func<string, Func<bool>, Action<string?>, string?>> ControllerSettingsAfterSave = new(nameof(ControllerSettingsAfterSave));
    internal static readonly Key<Func<string, string?>> DiagnosticOptions = new(nameof(DiagnosticOptions));
}
