using System.Collections.Concurrent;
using System.Text.Json;
using Vintagestory.API.Config;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

// Only framework delegates and JSON cross into the ordinary mod. It never loads
// game integration/renderer/native assemblies to create a second session.
/// <summary>Publishes process-local delegates through AppContext so the ordinary mod entry can reach the early runtime without creating a second owner.</summary>
internal sealed class RuntimeControlBridge
{
    private readonly List<Action> withdrawals = [];

    private void Register<T>(RuntimeControl.Key<T> key, T value) where T : Delegate
    {
        withdrawals.Add(() => key.Withdraw(value));
        key.Publish(value);
    }

    /// <summary>Publishes framework-only delegate entry points for the ordinary mod/UI to reach this runtime.</summary>
    /// <param name="runtime">Existing early process runtime; no additional graphics owner is created.</param>
    internal void Install(ProcessRuntime runtime)
    {
        Register(RuntimeControl.ReadSettings, runtime.ReadSettings);
        Register(RuntimeControl.VrDevice, () =>
        {
            if (!runtime.IsActive) return default;
            var device = runtime.Session.Input.Input.Frame.Device;
            return (device.LeftProfile, device.RightProfile, (ulong)device.Available, (ulong)device.ScrollAxes);
        });
        Register(RuntimeControl.VrPressedControls, token =>
        {
            if (!runtime.IsActive) return null;
            var frame = runtime.Session.Input.Input.Frame;
            return ReferenceEquals(token, frame.Capture) ? (ulong)frame.Captured : null;
        });
        Register(RuntimeControl.VrBindingRow, VrControlLift.RememberRow);
        Register(RuntimeControl.VrGlyph, (owner, glyph, x, y) =>
        {
            var composer = (GuiComposer)owner;
            var bounds = ElementBounds.Fixed(x, y, 30, 30);
            composer.AddStaticCustomDraw(bounds, (ctx, _, area) => Input.ControllerGlyphs.Draw(ctx, composer.Api, area, glyph));
        });
        Register(RuntimeControl.SettingsAvailability, () => runtime.IsActive ? runtime.Session.SettingsAvailability : "{}");
        Register(RuntimeControl.ImageStatus, () => runtime.IsActive ? runtime.Session.ImageStatusJson : "null");
        Register(RuntimeControl.PerformanceCapture, Performance.PerformanceCaptureControl.Command);
        Register(RuntimeControl.FpsText, () => runtime.IsActive ? runtime.Session.FpsText : "Renderer inactive");
        Register(RuntimeControl.ShowFpsCounter, () => runtime.IsActive && runtime.Session.ShowFpsCounter);
        Register(RuntimeControl.Presentation, () =>
            (runtime.IsActive ? runtime.Session.Presentation : "Renderer inactive: " + runtime.Status) +
            "\n" + ModCompatibilityConsumerPatches.Status + "\n" + Performance.PerformancePatchSet.Status);
        Register(RuntimeControl.ApplySettings, runtime.SaveSettings);
        Register(RuntimeControl.PreviewSettings, runtime.PreviewSettings);
        Register(RuntimeControl.ReloadSettings, runtime.ReloadSettings);
        Register(RuntimeControl.WorldReady, runtime.QueueWorldReady);
        Register(RuntimeControl.WorldLeft, runtime.QueueWorldLeft);
        Register(RuntimeControl.ControllerSettings, runtime.RequestControllerSettings);
        Register(RuntimeControl.ControllerSettingsAfterSave, runtime.RequestControllerSettingsAfterSave);
        if (HeadlessHarnessOptions.Enabled)
            Register(RuntimeControl.DiagnosticOptions, runtime.RequestDiagnosticOptions);
    }
    /// <summary>Clears all VulkanStory-owned AppContext control delegates during runtime shutdown.</summary>
    internal void Remove()
    {
        if (withdrawals.Count == 0) return;
        try { Performance.PerformanceCaptureControl.Stop(); }
        finally
        {
            foreach (var withdraw in withdrawals) withdraw();
            withdrawals.Clear();
        }
    }
}

internal sealed partial class ProcessRuntime
{
    private readonly ConcurrentQueue<Action> pendingControls = new();
    private RendererSettings? requestedSettings;
    private GameSessionServices ControlServices => selectedServices ??= GameSessionServices.Load(GamePaths.DataPath);
    /// <summary>Queues controller settings opening when the renderer and controller option are active.</summary>
    /// <returns>Null when queued; a reason when the request is unavailable.</returns>
    internal string? RequestControllerSettings()
    {
        if (!IsActive) return "VulkanStory renderer is inactive.";
        if (!ControlServices.RendererSettings.Settings.ControllerEnabled)
            return "Enable ControllerEnabled in VulkanStory settings first.";
        pendingControls.Enqueue(() => { if (IsActive) Session.OpenControllerSettings(); });
        return null;
    }
    /// <summary>Latest requested settings, or effective session settings before any request exists.</summary>
    /// <remarks>Reading does not apply or persist a change.</remarks>
    internal RendererSettings RequestedSettings => Volatile.Read(ref requestedSettings) ?? ControlServices.RendererSettings.Settings;
    /// <summary>Serializes <see cref="RequestedSettings" />.</summary>
    /// <returns>Renderer settings JSON for the editor.</returns>
    /// <remarks>Reading does not apply or persist a change.</remarks>
    internal string ReadSettings() => JsonSerializer.Serialize(RequestedSettings, RendererSettingsStore.Json);
    private static RendererSettings ParseSettings(string json) =>
        (JsonSerializer.Deserialize<RendererSettings>(json, RendererSettingsStore.Json) ??
            throw new ArgumentException("Settings are empty.")).Normalize();
    /// <summary>Publishes normalized settings as the latest request and queues their owner-thread application.</summary>
    /// <param name="next">Normalized requested settings.</param>
    /// <param name="services">Session services captured by the caller; used while no session is active.</param>
    /// <param name="latestOnly">Skip application when a newer request superseded this one before the boundary.</param>
    private void EnqueueApply(RendererSettings next, GameSessionServices services, bool latestOnly = false)
    {
        Volatile.Write(ref requestedSettings, next);
        pendingControls.Enqueue(() =>
        {
            if (latestOnly && !ReferenceEquals(Volatile.Read(ref requestedSettings), next)) return;
            if (IsActive) Session.ApplyRendererSettings(next);
            else services.RendererSettings.Apply(next);
        });
    }
    /// <summary>Queues one supported Options/controller diagnostic for the currently loaded isolated harness world.</summary>
    /// <param name="action">Supported harness action identifier.</param>
    /// <returns>Null when queued; a reason when the action or harness context is invalid.</returns>
    internal string? RequestDiagnosticOptions(string action)
    {
        action = string.IsNullOrWhiteSpace(action) ? "open" : action.Trim().ToLowerInvariant();
        if (action is not ("open" or "save" or "cancel" or "inventory" or "inventory-cycles" or "controller-inventory" or "controller-radial" or "controller-gestures" or "controller-modifier")) return "Unknown inventory/options diagnostic action.";
        if (!HeadlessHarnessOptions.Enabled || !IsActive || Session.Temporal.CurrentClient is not { } world)
            return "Options diagnostics require an isolated harness world.";
        pendingControls.Enqueue(() =>
        {
            if (IsActive && ReferenceEquals(Session.Temporal.CurrentClient, world)) Session.OpenDiagnosticOptions(world, action);
        });
        return null;
    }
    /// <summary>Saves renderer options and queues controller-panel opening across two owner-thread boundaries.</summary>
    /// <param name="json">Renderer settings to persist before opening.</param>
    /// <param name="live">Checks whether the originating editor remains active.</param>
    /// <param name="completed">Receives null after opening, or a precise cancellation/application/opening reason.</param>
    /// <returns>Null after enqueueing; an immediate refusal otherwise.</returns>
    /// <remarks>The world/editor are checked again at execution. Saved settings remain persisted after cancellation; application failures still propagate from the owner-thread queue.</remarks>
    internal string? RequestControllerSettingsAfterSave(string json, Func<bool> live, Action<string?> completed)
    {
        if (!IsActive || Session.Temporal.CurrentClient is not { } world)
            return "Controller settings require a loaded world.";
        if (!live()) return "The settings editor is no longer active.";
        try
        {
            RendererSettings next = ParseSettings(json);
            if (!next.ControllerEnabled) return "Enable Controllers before opening controller settings.";
            new RendererSettingsStore(ControlServices.DataPath).Save(next);
            Volatile.Write(ref requestedSettings, next);
            pendingControls.Enqueue(() =>
            {
                if (!IsActive || !ReferenceEquals(Session.Temporal.CurrentClient, world))
                { completed("The settings editor or world closed. Saved settings remain persisted."); return; }
                try { Session.ApplyRendererSettings(next); }
                catch (Exception error)
                {
                    completed("Settings application failed: " + error.Message);
                    throw; // A failed provider drain must still stop dependent frame work.
                }
                if (!live()) { completed("Opening was cancelled. Saved settings remain applied."); return; }
                // Controller enablement/polling follows pending controls. Open at
                // the next boundary, after the device profile can be discovered.
                pendingControls.Enqueue(() =>
                {
                    if (!live() || !IsActive || !ReferenceEquals(Session.Temporal.CurrentClient, world))
                    { completed("The settings editor or world closed. Saved settings remain persisted."); return; }
                    if (!ControlServices.RendererSettings.Settings.ControllerEnabled)
                    { completed("Controllers were disabled before the panel opened."); return; }
                    string? openError;
                    try
                    {
                        openError = Session.TryOpenControllerSettings() && Session.OpenedControllerSettings(world) != null
                            ? null : "Connect a controller to open controller settings. Saved settings remain applied.";
                    }
                    catch (Exception error) { openError = "Controller settings could not open: " + error.Message; }
                    completed(openError);
                });
            });
            return null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
        { return error.Message; }
    }
    /// <summary>Normalizes JSON and queues a live preview, applying only the newest queued preview request.</summary>
    /// <param name="json">Requested renderer settings serialized by the editor.</param>
    /// <returns>Null after enqueueing; a validation/JSON error otherwise.</returns>
    /// <remarks>Preview changes are not persisted. Provider/resource application occurs at the next owner-thread control boundary and may throw there.</remarks>
    internal string? PreviewSettings(string json)
    {
        try
        {
            RendererSettings next = ParseSettings(json);
            // Slider events can arrive faster than frame boundaries. Apply only
            // the latest request, not every intermediate resource rebuild.
            EnqueueApply(next, ControlServices, latestOnly: true);
            return null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        { return error.Message; }
    }
    /// <summary>Persists normalized settings before enqueueing their owner-thread application.</summary>
    /// <param name="json">Requested renderer settings serialized by the editor.</param>
    /// <returns>Null after persistence/enqueueing; a JSON, argument or file error otherwise.</returns>
    /// <remarks>A later application failure does not roll back the already saved settings.</remarks>
    internal string? SaveSettings(string json)
    {
        try
        {
            RendererSettings next = ParseSettings(json);
            var services = ControlServices;
            new RendererSettingsStore(services.DataPath).Save(next);
            EnqueueApply(next, services);
            return null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
        { return error.Message; }
    }
    /// <summary>Reads persisted settings and queues restoration at the next control boundary.</summary>
    /// <returns>Null after enqueueing; a JSON or file error otherwise.</returns>
    internal string? ReloadSettings()
    {
        try
        {
            var services = ControlServices;
            EnqueueApply(new RendererSettingsStore(services.DataPath).Load(), services);
            return null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        { return error.Message; }
    }
    /// <summary>Queues attachment for a client belonging to the current active platform session.</summary>
    /// <param name="world">Original client object supplied by the ordinary mod entry.</param>
    internal void QueueWorldReady(object world) => pendingControls.Enqueue(() =>
    {
        if (IsActive && world is ClientMain client && client.Platform is ClientPlatformWindows platform && Session.Matches(platform))
            Session.NoteWorldReady(client);
    });
    /// <summary>Queues world detachment while retaining the process window/device session.</summary>
    /// <param name="world">Original client object supplied by the ordinary mod entry.</param>
    internal void QueueWorldLeft(object world) => pendingControls.Enqueue(() =>
    {
        if (IsActive && world is ClientMain client) Session.NoteWorldLeft(client);
    });
    /// <summary>Applies a snapshot count of queued controls on the runtime owner thread.</summary>
    /// <remarks>Callbacks enqueued by callbacks wait for the next boundary. Application failures propagate and stop dependent frame work.</remarks>
    internal void ApplyPendingControls()
    {
        RequireOwner();
        // Snapshot the count so callbacks queued during processing wait for the
        // next boundary instead of extending this input frame indefinitely.
        int count = pendingControls.Count;
        for (int index = 0; index < count && pendingControls.TryDequeue(out var action); index++) action();
    }
    /// <summary>Discards outstanding control callbacks after session shutdown.</summary>
    internal void ClearPendingControls() { while (pendingControls.TryDequeue(out _)) { } }
}
