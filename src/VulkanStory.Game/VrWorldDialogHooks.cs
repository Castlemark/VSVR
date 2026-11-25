using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;

namespace VulkanStory.Game;

internal static class VrWorldDialogHooks
{
    internal static void Install(Harmony harmony, IEnumerable<(MethodInfo Target, string Hook)> bindings)
    {
        foreach (var (target, hook) in bindings.Distinct())
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(VrWorldDialogHooks), hook),
                finalizer: hook == nameof(Begin) ? new HarmonyMethod(typeof(VrWorldDialogHooks), nameof(End)) : null);
    }

    internal static bool Begin(GuiDialog __instance, out VrMenuPanels.DialogCapture? __state)
    {
        __state = null;
        if (!MenuSettingsConsumerPatches.Routed) return true;
        var session = RuntimeBootstrap.Current.Session;
        return session.OpenXrEye < 0 || session.MenuPanels.BeginDialogCapture(session.OpenXrEye, __instance, out __state);
    }

    internal static void End(VrMenuPanels.DialogCapture? __state, Exception? __exception)
    {
        if (__state is { } capture) capture.Owner.EndDialogCapture(capture, __exception == null);
    }

    internal static void Close(GuiDialog __instance)
    {
        if (MenuSettingsConsumerPatches.Routed)
            RuntimeBootstrap.Current.Session.CloseVrDialog(__instance);
    }
}
