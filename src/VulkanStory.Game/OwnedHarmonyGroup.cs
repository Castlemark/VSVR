using HarmonyLib;

namespace VulkanStory.Game;

internal static class OwnedHarmonyGroup
{
    internal static StartupPatchGroup Create(string name, string harmonyId, Action validate, Action claim,
        Action<Harmony> install, Action release)
    {
        var harmony = new Harmony(harmonyId);
        bool attempted = false;
        return new StartupPatchGroup(name, validate, () =>
        {
            claim();
            attempted = true;
            install(harmony);
        }, () =>
        {
            if (!attempted) return;
            harmony.UnpatchAll(harmonyId);
            release();
            attempted = false;
        });
    }
}
