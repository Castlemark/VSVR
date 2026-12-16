using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Game.Input;
using VulkanStory.Settings;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrSettingsControlTests
{
    [Fact]
    public void PreviousOptInIsSavedUnderTheNewNameOnly()
    {
        var settings = RendererSettingsStore.Read("""{"OpenXrHalfRate":true}""");
        Assert.True(settings.OpenXrSubmitReprojectionData);
        var json = System.Text.Json.JsonSerializer.Serialize(settings, RendererSettingsStore.Json);
        Assert.DoesNotContain("OpenXrHalfRate", json);
        Assert.True(RendererSettingsStore.Read(json).OpenXrSubmitReprojectionData);
    }

    [Fact]
    public void ReprojectionChangesRequireRestartInBothDirectionsAndPreserveGraphics()
    {
        var native = RendererSettingsStore.Read("""{"OpenXr":true,"Taa":true,"OpenXrFoveation":false}""");
        var state = new RendererSettingsState(native);
        Assert.False(state.SubmitReprojectionDataAtStartup);
        foreach (bool enabled in new[] { true, false })
        {
            var json = System.Text.Json.JsonSerializer.Serialize(
                state.Settings with { OpenXrSubmitReprojectionData = enabled }, RendererSettingsStore.Json);
            state.Apply(RendererSettingsStore.Read(json));
            Assert.Equal(native with { OpenXrSubmitReprojectionData = enabled }, state.Settings);
            Assert.NotEqual(enabled, state.SubmitReprojectionDataAtStartup);
            Assert.Contains("restart", state.ReprojectionNotice);
            state = new RendererSettingsState(RendererSettingsStore.Read(json));
            Assert.Equal(enabled, state.SubmitReprojectionDataAtStartup);
            Assert.Empty(state.ReprojectionNotice);
        }
    }

    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"VrShowCrosshair\":true}", true)]
    public void VrCrosshairIsHiddenUnlessEnabledInSavedSettings(string json, bool expected)
    {
        Assert.Equal(expected, RendererSettingsStore.Read(json).VrShowCrosshair);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(35.5, 35.5)]
    [InlineData(45, 40)]
    public void TerrainReliefNormalizesSavedValuesToSliderRange(float saved, float expected)
    {
        var settings = new RendererSettings { VrMapHeightCm = saved, VrMapRelief = false }.Normalize();
        Assert.Equal(expected, settings.VrMapHeightCm);
        Assert.False(settings.VrMapRelief);
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("slider")]
    [InlineData("button")]
    public void SettingsViewportFindsFullyVisibleStockWidgetsOnly(string kind)
    {
        Type type = kind switch
        {
            "switch" => typeof(GuiElementSwitch),
            "slider" => typeof(GuiElementSlider),
            _ => typeof(GuiElementTextButton)
        };
        var control = (GuiElement)RuntimeHelpers.GetUninitializedObject(type);
        control.Bounds = Bounds(40, 50, 20, 20);
        AccessTools.Field(typeof(GuiElementControl), "enabled").SetValue(control, true);
        if (control is GuiElementTextButton button) button.Visible = true;
        var child = Composer(control);
        var viewport = Viewport(child);
        var root = Composer(viewport);

        Assert.Same(control, VrControlCapture.TopAt(root, (50, 60)));
        Assert.Same(root, VrControlCapture.FindOwner([root], control));
        Assert.Same(child, VrControlCapture.ArtworkOwner(root, control));
        Assert.Contains(control, VrControlCapture.ControlElements(root));
        Assert.True(VrControlCapture.Contains(root, control));
        Assert.True(VrControlCapture.Eligible(control));

        var scissor = new Stack<ElementBounds>();
        scissor.Push(viewport.Bounds);
        Assert.True(VrControlCapture.IsSettingsScissor(viewport, control, scissor));
        scissor.Push(Bounds(20, 30, 200, 200));
        Assert.False(VrControlCapture.IsSettingsScissor(viewport, control, scissor));
        scissor.Pop();
        AccessTools.Field(typeof(GuiElementControl), "enabled").SetValue(control, false);
        Assert.False(VrControlCapture.Eligible(control));
        control.Bounds = Bounds(40, 25, 20, 20);
        Assert.False(VrControlCapture.IsSettingsScissor(viewport, control, scissor));
        Assert.NotSame(control, VrControlCapture.TopAt(root, (50, 40)));
    }

    [Fact]
    public void SettingsCanLiftTheClosedRendererChoiceAtTheBodyEdgeButNotAcrossTheScrollClip()
    {
        var choice = (RendererChoiceDropDown)RuntimeHelpers.GetUninitializedObject(typeof(RendererChoiceDropDown));
        choice.listMenu = (GuiElementListMenu)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementListMenu));
        choice.Bounds = Bounds(120, 30, 100, 28);
        AccessTools.Field(typeof(GuiElementControl), "enabled").SetValue(choice, true);
        var child = Composer(choice);
        var viewport = Viewport(child);
        var root = Composer(viewport);
        var scissor = new Stack<ElementBounds>([viewport.Bounds]);

        Assert.True(VrDropdownCapture.CanSelect(choice, [root], (300, 300)));
        Assert.Same(choice, VrControlCapture.TopAt(root, (170, 45)));
        Assert.True(VrControlCapture.IsSettingsScissor(viewport, choice, scissor));

        // Same widget after scrolling: even a one-pixel overlap with the clip stays flat.
        choice.Bounds = Bounds(120, 29, 100, 28);
        Assert.False(VrControlCapture.IsSettingsScissor(viewport, choice, scissor));
        Assert.NotSame(choice, VrControlCapture.TopAt(root, (170, 45)));

        // A scissor introduced by the surrounding host is not the settings viewport.
        Assert.False(VrControlCapture.IsSettingsScissor(viewport, choice,
            new Stack<ElementBounds>([Bounds(20, 30, 200, 200)])));

        choice.Bounds = Bounds(120, 30, 100, 28);
        AccessTools.Field(typeof(GuiElementControl), "enabled").SetValue(choice, false);
        Assert.False(VrDropdownCapture.CanSelect(choice, [root], (300, 300)));
    }

    [Fact]
    public void SelectedTabStaysFlatWhileSettingsPopupKeepsStockDrawOrderAndClip()
    {
        var draws = new List<(int Texture, bool Separated, int ClipDepth)>();
        var textures = new List<LoadedTexture>();
        var scissors = new Stack<ElementBounds>();
        bool capturing = false;
        var render = Proxy<IRenderAPI>((method, args) =>
        {
            switch (method.Name)
            {
                case "get_ScissorStack": return scissors;
                case nameof(IRenderAPI.PushScissor): scissors.Push((ElementBounds)args[0]!); break;
                case nameof(IRenderAPI.PopScissor): scissors.Pop(); break;
                case nameof(IRenderAPI.Render2DTexturePremultipliedAlpha):
                case nameof(IRenderAPI.Render2DTexture):
                    draws.Add(((int)args[0]!, capturing, scissors.Count)); break;
            }
            return null;
        });
        var pointer = Proxy<IInputAPI>((method, _) => method.Name == "get_MouseX" ? 150 : 50);
        var gui = Proxy<IGuiAPI>((_, _) => null);
        var api = Proxy<ICoreClientAPI>((method, _) => method.Name switch
        {
            "get_Render" => render,
            "get_Input" => pointer,
            "get_Gui" => gui,
            _ => null
        });
        var tab = new GuiElementToggleButton(api, "", "VulkanStory", null, _ => { }, Bounds(30, 0, 100, 24), toggleable: true);
        tab.SetValue(true);
        Texture(typeof(GuiElementToggleButton), tab, "pressedTexture", 1);
        var choice = (RendererChoiceDropDown)RuntimeHelpers.GetUninitializedObject(typeof(RendererChoiceDropDown));
        choice.Bounds = Bounds(120, 35, 100, 24);
        AccessTools.Field(typeof(GuiElement), "api").SetValue(choice, api);
        AccessTools.Field(typeof(GuiElementControl), "enabled").SetValue(choice, true);
        Texture(typeof(GuiElementDropDown), choice, "currentValueTexture", 2);
        Texture(typeof(GuiElementDropDown), choice, "arrowDownButtonReleased", 3);
        Texture(typeof(GuiElementDropDown), choice, "arrowDownButtonPressed", 4);
        choice.listMenu = (GuiElementListMenu)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementListMenu));
        choice.listMenu.Bounds = choice.Bounds;
        AccessTools.Field(typeof(GuiElement), "api").SetValue(choice.listMenu, api);
        AccessTools.Field(typeof(GuiElementListMenu), "visibleBounds").SetValue(choice.listMenu, Bounds(120, 59, 100, 100));
        choice.listMenu.HoveredIndex = -1;
        Texture(typeof(GuiElementListMenu), choice.listMenu, "dropDownTexture", 5);
        Texture(typeof(GuiElementListMenu), choice.listMenu, "scrollbarTexture", 6);
        var scrollbar = (GuiElementCompactScrollbar)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementCompactScrollbar));
        scrollbar.Bounds = Bounds(204, 59, 16, 100);
        AccessTools.Field(typeof(GuiElement), "api").SetValue(scrollbar, api);
        Texture(typeof(GuiElementCompactScrollbar), scrollbar, "handleTexture", 7);
        AccessTools.Field(typeof(GuiElementListMenu), "scrollbar").SetValue(choice.listMenu, scrollbar);

        var child = Composer(choice);
        var viewport = Viewport(child);
        AccessTools.Field(typeof(GuiElement), "api").SetValue(viewport, api);
        var root = Composer(tab, viewport);
        foreach (var composer in new[] { root, child })
        {
            composer.Api = api;
            AccessTools.Field(typeof(GuiComposer), "onlyDynamicRender").SetValue(composer, true);
            AccessTools.Field(typeof(GuiComposer), "staticElements").SetValue(composer, new Dictionary<string, GuiElement>());
        }
        AccessTools.Field(typeof(GuiComposer), "interactiveElements").SetValue(root,
            new Dictionary<string, GuiElement> { ["vulkanstory"] = tab, ["vulkanstory-content"] = viewport });
        AccessTools.Field(typeof(GuiComposer), "interactiveElements").SetValue(child,
            new Dictionary<string, GuiElement> { ["Upscaler"] = choice });
        var panels = (VrMenuPanels)RuntimeHelpers.GetUninitializedObject(typeof(VrMenuPanels));
        panels.DepthSettings = new();
        AccessTools.Field(typeof(VrMenuPanels), "input").SetValue(panels, RuntimeHelpers.GetUninitializedObject(typeof(GameInputBridge)));
        var harmony = new Harmony("vulkanstory.tests.settings-tab-draw");
        harmony.Patch(AccessTools.DeclaredMethod(typeof(GuiElementToggleButton), nameof(GuiElement.RenderInteractiveElements)),
            prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(VrControlCapture), "BeforeDraw")),
            finalizer: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(VrControlCapture), "AfterDraw")));
        try
        {
            var hovered = VrControlCapture.HoverAt(null, root, (150, 50));
            Assert.Same(choice, hovered);
            Draw(active: tab);
            Assert.Contains((1, true, 0), draws);
            Assert.Contains((2, false, 1), draws);
            Assert.Empty(scissors);
            draws.Clear();

            AccessTools.Field(typeof(GuiElementListMenu), "expanded").SetValue(choice.listMenu, true);
            Draw(active: tab);
            Assert.Contains((1, false, 0), draws);
            Assert.Contains((5, false, 2), draws);
            Assert.True(draws.IndexOf((1, false, 0)) < draws.IndexOf((5, false, 2)));
            Assert.Empty(scissors);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            foreach (var texture in textures) texture.Dispose();
        }

        void Draw(GuiElement? active)
        {
            GuiComposer?[] sections = [null, root];
            var selected = AccessTools.DeclaredMethod(typeof(VrMenuPanels), "SelectPanelControl")
                .Invoke(panels, [sections, active, (300, 300)]);
            if (selected == null) root.Render(0);
            else AccessTools.DeclaredMethod(typeof(VrMenuPanels), "RenderPanelControl").Invoke(panels,
                [(Action)(() => root.Render(0)), selected, sections, (300, 300),
                    (Func<bool>)(() => true), (Func<GuiElement, bool>)(_ => capturing = true),
                    (Action)(() => capturing = false)]);
        }

        void Texture(Type type, GuiElement element, string field, int id)
        {
            var texture = new LoadedTexture(api, id, 16, 16);
            textures.Add(texture);
            AccessTools.Field(type, field).SetValue(element, texture);
        }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[], object?> invoke) where T : class
    {
        var instance = DispatchProxy.Create<T, GuiApiProxy>();
        ((GuiApiProxy)(object)instance).Handler = invoke;
        return instance;
    }

    public class GuiApiProxy : DispatchProxy
    {
        internal Func<MethodInfo, object?[], object?> Handler = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            Handler(method!, args ?? []) ?? (method!.ReturnType.IsValueType && method.ReturnType != typeof(void)
                ? Activator.CreateInstance(method.ReturnType) : null);
    }

    [Fact]
    public void BakedSettingsTrackMayEndAtTheCanvasEdgeButCannotUseAnIncompleteFace()
    {
        Assert.Equal(new VrControlArtwork.Region(96, 0, 104, 32),
            VrControlArtwork.ArtworkRegion(100, 0, 100, 28, 200, 300, fringe: 4)!.Value);
        Assert.Null(VrControlArtwork.ArtworkRegion(100, 0, 101, 28, 200, 300, fringe: 4));
    }

    [Theory]
    [InlineData(typeof(GuiElementTextButton), false)]
    [InlineData(typeof(GuiElementSlider), true)]
    [InlineData(typeof(GuiElementScrollbar), true)]
    [InlineData(typeof(RendererChoiceDropDown), true)]
    [InlineData(typeof(GuiElementSwitch), true)]
    [InlineData(typeof(GuiElementSwitchOld), true)]
    public void RaisedArtworkCorrectionKeepsStockTrackAndToggleOpacity(Type type, bool preserve)
    {
        var control = (GuiElement)RuntimeHelpers.GetUninitializedObject(type);
        Assert.Equal(preserve, VrMenuPanels.PreservesStockOpacity(control));
    }

    private static SettingsScrollContent Viewport(GuiComposer child)
    {
        var viewport = (SettingsScrollContent)RuntimeHelpers.GetUninitializedObject(typeof(SettingsScrollContent));
        viewport.Bounds = Bounds(20, 30, 200, 200);
        AccessTools.Field(typeof(SettingsScrollContent), "<Content>k__BackingField").SetValue(viewport, child);
        AccessTools.Field(typeof(GuiComposer), "bounds").SetValue(child, Bounds(20, 30, 200, 300));
        return viewport;
    }

    private static ElementBounds Bounds(double x, double y, double w, double h) => new()
    {
        absFixedX = x, absFixedY = y, absInnerWidth = w, absInnerHeight = h, ParentBounds = ElementBounds.Empty
    };

    private static GuiComposer Composer(params GuiElement[] elements)
    {
        var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
        composer.Enabled = composer.Composed = true;
        AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder")
            .SetValue(composer, elements.ToList());
        return composer;
    }
}
