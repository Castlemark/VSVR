using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrDropdownCompositionTests
{
    [Fact]
    public void LiveOptInRecomposesStockOnceWithoutRefocusingAndDefersDuringGestures()
    {
        var dropdown = StockDropdown();
        var composer = Composer(dropdown);
        var calls = new List<bool>();
        interceptedComposer = composer;
        focusRequests = calls;
        var harmony = new Harmony("vulkanstory.tests.depth-refresh");
        try
        {
            VrControlArtwork.Install(harmony);
            VrDropdownCapture.Install(harmony);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(GuiComposer), nameof(GuiComposer.Compose), [typeof(bool)]),
                prefix: new HarmonyMethod(typeof(VrDropdownCompositionTests), nameof(ObserveCompose)) { priority = Priority.Last });

            VrControlArtwork.RefreshForOptIn(composer, dropdown, gestureActive: false);
            using (new VrControlArtwork.RecordingScope(true))
            {
                VrControlArtwork.RefreshForOptIn(composer, dropdown, gestureActive: true);
                SetExpanded(dropdown, true);
                VrControlArtwork.RefreshForOptIn(composer, dropdown, gestureActive: false);
                Assert.Empty(calls);

                SetExpanded(dropdown, false);
                VrControlArtwork.RefreshForOptIn(composer, dropdown, gestureActive: false);
                VrControlArtwork.RefreshForOptIn(composer, dropdown, gestureActive: false);
                Assert.Equal(new[] { false }, calls);
            }

            // A stock rebuild while off discards the old capture state.
            composer.ReCompose();
            using (new VrControlArtwork.RecordingScope(true))
                VrControlArtwork.RefreshForOptIn(composer, dropdown, gestureActive: false);
            Assert.Equal(new[] { false, false, false }, calls);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            interceptedComposer = null;
            focusRequests = null;
        }
    }

    [Fact]
    public void NonVrPopupBlocksDepthAndClippedOrOverflowingDropdownStaysFlat()
    {
        var dropdown = StockDropdown();
        var other = StockDropdown();
        var owner = Composer(dropdown, other);
        Assert.True(VrDropdownCapture.CanSelect(dropdown, [owner], (300, 200)));
        SetExpanded(other, true);
        Assert.False(VrDropdownCapture.CanSelect(dropdown, [owner], (300, 200)));
        Assert.False(VrDropdownCapture.CanSelect(other, [owner], (300, 200)));
        SetExpanded(other, false);
        Assert.False(VrDropdownCapture.CanSelect(dropdown, [owner], (4, 4)));
        dropdown.InsideClipBounds = ElementBounds.Fixed(0, 0, 40, 40);
        Assert.False(VrDropdownCapture.CanSelect(dropdown, [owner], (300, 200)));
    }

    private static GuiElementDropDown StockDropdown()
    {
        var dropdown = (GuiElementDropDown)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementDropDown));
        dropdown.listMenu = (GuiElementListMenu)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementListMenu));
        dropdown.Bounds = ElementBounds.Fixed(20, 20, 120, 25).WithParent(ElementBounds.Empty);
        dropdown.Bounds.absFixedX = dropdown.Bounds.absFixedY = 20;
        dropdown.Bounds.absInnerWidth = 120;
        dropdown.Bounds.absInnerHeight = 25;
        dropdown.Enabled = true;
        return dropdown;
    }

    private static void SetExpanded(GuiElementDropDown dropdown, bool expanded) =>
        AccessTools.Field(typeof(GuiElementListMenu), "expanded").SetValue(dropdown.listMenu, expanded);

    private static GuiComposer Composer(params GuiElement[] elements)
    {
        var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
        composer.Enabled = composer.Composed = true;
        AccessTools.Field(typeof(GuiComposer), "premultipliedAlpha").SetValue(composer, true);
        AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder").SetValue(composer, elements.ToList());
        AccessTools.Field(typeof(GuiComposer), "staticElements").SetValue(composer,
            elements.Select((element, index) => (element, index)).ToDictionary(x => x.index.ToString(), x => x.element));
        return composer;
    }

    [ThreadStatic] private static GuiComposer? interceptedComposer;
    [ThreadStatic] private static List<bool>? focusRequests;

    private static bool ObserveCompose(GuiComposer __instance, bool __0, ref GuiComposer __result)
    {
        if (!ReferenceEquals(interceptedComposer, __instance)) return true;
        focusRequests!.Add(__0);
        __instance.Composed = true;
        __result = __instance;
        return false; // No Cairo upload or graphics device in the test.
    }

    [Fact]
    public void HarnessSaveGuardPassesThroughWhileDormantAndUnpatchesOnCommitFailure()
    {
        var harmony = new Harmony("vulkanstory.tests.depth-save-guard");
        var save = VrControlDepthScenario.SaveMethod;
        using var transaction = new StartupRoutingTransaction(StartupRoutingTransaction.RequiredGroups.Select(name =>
            new StartupPatchGroup(name, () => { },
                () => { if (name == "graphics-api") VrControlDepthScenario.InstallSaveGuard(harmony); },
                () => { if (name == "graphics-api") harmony.UnpatchAll(harmony.Id); })));
        transaction.Prepare();
        var prefix = Assert.Single(Harmony.GetPatchInfo(save).Prefixes, patch => patch.owner == harmony.Id).PatchMethod;
        object[] args = [false];
        Assert.Equal(true, prefix.Invoke(null, args)); // Call the prefix, not stock Save.
        Assert.Equal(false, args[0]);
        Assert.Throws<InvalidOperationException>(() => transaction.Commit(() => throw new InvalidOperationException()));
        Assert.DoesNotContain(Harmony.GetPatchInfo(save)?.Prefixes.Select(patch => patch.owner) ?? [], id => id == harmony.Id);
    }

    [Fact]
    public void DropdownCaptureCanInstallAgainstTheSupportedStockComposer()
    {
        var harmony = new Harmony("vulkanstory.tests.dropdown-capture");
        try
        {
            VrDropdownCapture.Install(harmony);
            Assert.Contains(harmony.GetPatchedMethods(), method =>
                method.DeclaringType == typeof(GuiComposer) && method.Name == nameof(GuiComposer.Compose));
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

}
