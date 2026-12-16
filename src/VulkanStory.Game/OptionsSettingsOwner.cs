using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Settings;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

// Sidecar state only: the official Options composite and its host remain intact.
/// <summary>Owns the custom editor beside the unchanged original main-menu/world Options composite, using weak host associations and deferred owner-thread returns.</summary>
internal sealed class OptionsSettingsOwner
{
    private static readonly ConditionalWeakTable<GuiCompositeSettings, OptionsSettingsOwner> Owners = new();
    private static readonly List<WeakReference<OptionsSettingsOwner>> Known = new();
    private static readonly FieldInfo Handler = AccessTools.Field(typeof(GuiCompositeSettings), "handler");
    private static readonly FieldInfo Composer = AccessTools.Field(typeof(GuiCompositeSettings), "composer");
    private static readonly FieldInfo BackButtonBounds = AccessTools.Field(typeof(GuiCompositeSettings), "backButtonBounds");
    private static readonly MethodInfo Graphics = AccessTools.Method(typeof(GuiCompositeSettings), "OnGraphicsOptions", [typeof(bool)]);
    private static readonly Type HostInterface = AccessTools.TypeByName("Vintagestory.Client.NoObf.IGuiCompositeHandler");
    private static readonly MethodInfo Load = HostInterface.GetMethod("LoadComposer")!;
    private static readonly MethodInfo ApiGetter = HostInterface.GetProperty("Api")!.GetMethod!;
    private static readonly MethodInfo ManagerGetter = HostInterface.GetProperty("GuiComposers")!.GetMethod!;
    private static readonly MethodInfo Back = HostInterface.GetMethod("OnBackPressed")!;
    private static readonly (string Key, string Label, MethodInfo Action)[] StockTabs =
    [
        ("graphics", "setting-graphics-header", Graphics),
        ("mouse", "setting-mouse-header", AccessTools.Method(typeof(GuiCompositeSettings), "OnMouseOptions", [typeof(bool)])),
        ("controls", "setting-controls-header", AccessTools.Method(typeof(GuiCompositeSettings), "OnControlOptions", [typeof(bool)])),
        ("accessibility", "setting-accessibility-header", AccessTools.Method(typeof(GuiCompositeSettings), "OnAccessibilityOptions", [typeof(bool)])),
        ("sounds", "setting-sound-header", AccessTools.Method(typeof(GuiCompositeSettings), "OnSoundOptions", [typeof(bool)])),
        ("interface", "setting-interface-header", AccessTools.Method(typeof(GuiCompositeSettings), "OnInterfaceOptions", [typeof(bool)])),
        ("developer", "setting-dev-header", AccessTools.Method(typeof(GuiCompositeSettings), "OnDeveloperOptions", [typeof(bool)])),
    ];
    private static readonly FieldInfo Sidebar = AccessTools.Field(typeof(ScreenManager), "guiMainmenuLeft");
    private static readonly MethodInfo SidebarWidth = AccessTools.PropertyGetter(typeof(GuiCompositeMainMenuLeft), "Width");
    private static long sequence;
    private readonly WeakReference<GuiCompositeSettings> composite;
    private readonly WeakReference<object> host;
    private readonly string cachePrefix = "gamesettings-vulkanstory-" + Interlocked.Increment(ref sequence) + "-";
    private long composition;
    private long editingGeneration;
    private RendererSettingsPanel? panel;
    private StockLayout? stockLayout;
    private double? worldGraphicsHeight;
    private GuiComposer? current;
    private string? cacheKey;
    private string? returnTab;
    private bool? savedShowMainMenu;
    private float scrollOffset;
    private long shownErrorRevision;
    private string? composedPage;
    private (int Width, int Height, double Scale)? lastGeometry;
    private (int Width, int Height, double Scale)? failedGeometry;

    private sealed record StockLayout(ElementBounds Root, ElementBounds[] Containers,
        ElementBounds?[] Tabs, ElementBounds VulkanStoryTab, ElementBounds? BackButton,
        double Width, double Height, double OffsetX, double OffsetY, double MainCenterAdjustment);

    /// <summary>Checks the original Options handler, composer and main-menu geometry bindings before routing installation.</summary>
    internal static void ValidateProfile()
    {
        if (Handler == null || Composer?.FieldType != typeof(GuiComposer) ||
            BackButtonBounds?.FieldType != typeof(ElementBounds) || Graphics?.ReturnType != typeof(void) ||
            Load?.ReturnType != typeof(void) || ApiGetter?.ReturnType != typeof(ICoreClientAPI) ||
            ManagerGetter?.ReturnType != typeof(GuiComposerManager) || Sidebar == null || SidebarWidth?.ReturnType != typeof(double) ||
            Back?.ReturnType != typeof(bool) || StockTabs.Any(tab => tab.Action?.ReturnType != typeof(void)))
            throw new InvalidOperationException("Original Options owner bindings changed.");
    }
    private OptionsSettingsOwner(GuiCompositeSettings owner)
    {
        composite = new(owner); host = new(Handler.GetValue(owner)!); Known.Add(new(this));
    }
    /// <summary>Returns the weakly associated settings owner for one unchanged original Options composite.</summary>
    /// <param name="owner">Original main-menu or world Options composite.</param>
    /// <returns>Sidecar state for the exact composite.</returns>
    internal static OptionsSettingsOwner Get(GuiCompositeSettings owner) => Owners.GetValue(owner, value => new(value));
    private ICoreClientAPI Api(object owner) => (ICoreClientAPI)ApiGetter.Invoke(owner, null)!;
    private GuiComposerManager Manager(object owner) => (GuiComposerManager)ManagerGetter.Invoke(owner, null)!;

    /// <summary>Inserts VulkanStory immediately after Graphics in the native tab row.</summary>
    internal void AddTab(GuiComposer composer)
    {
        Clear();
        if (!host.TryGetTarget(out var originalHost)) return;
        var graphics = composer.GetToggleButton("graphics").Bounds;
        var last = (composer.GetToggleButton("developer") ?? composer.GetToggleButton("interface")).Bounds;
        var entryBounds = RendererSettingsPanel.StockButtonBounds("VulkanStory", graphics.fixedX + graphics.fixedWidth + 15, graphics.fixedY);
        double shift = entryBounds.fixedWidth + 15;
        foreach (var tab in StockTabs.Skip(1))
            if (composer.GetToggleButton(tab.Key) is { } button) button.Bounds.fixedX += shift;
        var container = graphics.ParentBounds;
        if (originalHost is GuiScreen)
        {
            double extra = Math.Max(0, last.fixedX + last.fixedWidth + 2 * last.fixedPaddingX - container.fixedWidth);
            for (var bounds = container; extra > 0 && bounds != null && !ReferenceEquals(bounds, composer.Bounds);
                bounds = bounds.ParentBounds)
                bounds.fixedWidth += extra;
        }
        else if (composite.TryGetTarget(out var target) && BackButtonBounds.GetValue(target) is ElementBounds back)
        {
            back.fixedX += shift;
            container.fixedWidth += shift;
            composer.Bounds.fixedWidth += shift;
        }
        var weakState = new WeakReference<OptionsSettingsOwner>(this);
        var weakComposer = new WeakReference<GuiComposer>(composer);
        composer.AddToggleButton("VulkanStory", CairoFont.ButtonText(), on =>
        {
            if (on && weakState.TryGetTarget(out var state) && weakComposer.TryGetTarget(out var entry) &&
                state.host.TryGetTarget(out var owner) && ReferenceEquals(state.Shown(owner), entry)) state.Open(entry, owner);
        },
            entryBounds, "vulkanstory");
        long generation = editingGeneration;
        composer.OnComposed += () =>
        {
            if (weakState.TryGetTarget(out var state) && weakComposer.TryGetTarget(out var entry))
            {
                state.KeepEntryVisible(entry, generation);
                if (entry.DialogName == "gamesettings-graphicsingame" && state.Geometry().Scale is > 0 and var scale)
                    state.worldGraphicsHeight = container.InnerHeight / scale;
            }
        };
    }
    private void KeepEntryVisible(GuiComposer composer, long generation)
    {
        if (!RuntimeBootstrap.IsActive || RuntimeBootstrap.Current.Session.Stopping || !host.TryGetTarget(out var owner) ||
            (generation != editingGeneration && !ReferenceEquals(Shown(owner), composer))) return;
        var entry = composer.GetToggleButton("vulkanstory");
        if (entry == null) return;
        var (width, height, scale) = Geometry();
        if (!double.IsFinite(scale) || scale <= 0 || width <= 16 || height <= 16) return;
        double left = 0;
        if (owner is GuiScreen screen && screen.ShowMainMenu && Sidebar.GetValue(screen.ScreenManager) is { } sidebar)
        {
            left = (double)SidebarWidth.Invoke(sidebar, null)!;
            left = double.IsFinite(left) ? Math.Clamp(left, 0, width) : 0;
            if (width - left < entry.Bounds.OuterWidth + 16)
            {
                savedShowMainMenu ??= screen.ShowMainMenu;
                screen.ShowMainMenu = false;
                left = 0;
            }
        }
        ElementBounds root = composer.Bounds;
        // Move only this composer's root after original composition. Child
        // render/hit coordinates inherit these offsets, as does its text texture.
        // Do not change the header's shared bounds after composition.
        if (owner is not GuiScreen) root.absOffsetX = root.fixedOffsetX * scale;
        root.absOffsetY = root.fixedOffsetY * scale;
        root.absOffsetX += Math.Max(0, left + 8 - entry.Bounds.renderX);
        root.absOffsetY += Math.Max(0, 8 - root.renderY);
        root.absOffsetY -= Math.Max(0, entry.Bounds.renderY + entry.Bounds.OuterHeight - (height - 8));
    }
    private double MainSidebarWidth(GuiScreen screen) =>
        Sidebar.GetValue(screen.ScreenManager) is { } sidebar ? (double)SidebarWidth.Invoke(sidebar, null)! : 0;

    private void Open(GuiComposer stock, object owner)
    {
        if (RuntimeControl.ReadSettings.Read() is not { } read ||
            RuntimeControl.ApplySettings.Read() is not { } save) return;
        var (pixelsWide, _, scale) = Geometry();
        if (!double.IsFinite(scale) || scale <= 0)
        {
            stock.GetToggleButton("vulkanstory").SetValue(false);
            Api(owner).Logger.Warning("VulkanStory Options: invalid GUI scale.");
            return;
        }
        ElementBounds content = stock.GetToggleButton("graphics").Bounds.ParentBounds;
        var containers = new List<ElementBounds>();
        var bounds = content;
        for (; bounds != null && !ReferenceEquals(bounds, stock.Bounds); bounds = bounds.ParentBounds)
            containers.Add(FixedSnapshot(bounds, scale));
        if (bounds == null || containers.Count == 0)
        {
            stock.GetToggleButton("vulkanstory").SetValue(false);
            Api(owner).Logger.Warning("VulkanStory Options: stock Graphics layout bounds are unavailable.");
            return;
        }
        containers.Reverse();
        double adjustment = owner is GuiScreen screen
            ? (stock.Bounds.absOffsetX - (pixelsWide + MainSidebarWidth(screen) - stock.Bounds.OuterWidth) / 2) / scale
            : 0;
        var root = FixedSnapshot(stock.Bounds, scale);
        double height = content.InnerHeight / scale;
        if (owner is not GuiScreen)
        {
            double graphicsHeight = worldGraphicsHeight ?? 740;
            root.fixedHeight += graphicsHeight - height;
            containers[^1].fixedHeight = graphicsHeight;
            height = graphicsHeight;
        }
        stockLayout = new(root, containers.ToArray(),
            StockTabs.Select(tab => stock.GetToggleButton(tab.Key)?.Bounds.FlatCopy()).ToArray(),
            stock.GetToggleButton("vulkanstory").Bounds.FlatCopy(),
            owner is not GuiScreen && composite.TryGetTarget(out var target)
                ? (BackButtonBounds.GetValue(target) as ElementBounds)?.FlatCopy() : null,
            content.InnerWidth / scale, height,
            stock.Bounds.absOffsetX / scale, stock.Bounds.absOffsetY / scale, adjustment);
        long generation = ++editingGeneration;
        var weakState = new WeakReference<OptionsSettingsOwner>(this);
        panel = new RendererSettingsPanel(read(), json =>
            weakState.TryGetTarget(out var state) && state.EditingLive(generation)
                ? save(json) : "The Options editing session is no longer active.",
            message =>
            {
                if (weakState.TryGetTarget(out var state) && state.EditingLive(generation) && state.host.TryGetTarget(out var liveOwner))
                    state.Api(liveOwner).Logger.Notification("{0}", message);
            }, () =>
            {
                if (weakState.TryGetTarget(out var state) && state.EditingLive(generation)) state.returnTab = "graphics";
            }, editingActive: () => weakState.TryGetTarget(out var state) && state.EditingLive(generation),
            controllerOpened: () => weakState.TryGetTarget(out var state)
                ? state.ControllerOpened(generation) : "The Options owner closed.");
        scrollOffset = 0; shownErrorRevision = 0; failedGeometry = null; TryCompose(owner);
    }

    private static ElementBounds FixedSnapshot(ElementBounds bounds, double scale) =>
        bounds.FlatCopy().WithSizing(ElementSizing.Fixed)
            .WithFixedSize(bounds.InnerWidth / scale, bounds.InnerHeight / scale);
    private string? ControllerOpened(long generation)
    {
        if (!EditingLive(generation) || !host.TryGetTarget(out var owner) || owner is not GuiDialog parent ||
            !composite.TryGetTarget(out var target) || !RuntimeBootstrap.IsActive ||
            RuntimeBootstrap.Current.Session.Temporal.CurrentClient is not { } world)
            return "Controller settings require the active in-game Options dialog.";
        ControllerSettingsDialog? child = RuntimeBootstrap.Current.Session.OpenedControllerSettings(world);
        if (child == null) return "The controller settings dialog did not open.";
        var weakParent = new WeakReference<GuiDialog>(parent);
        var weakTarget = new WeakReference<GuiCompositeSettings>(target);
        var weakWorld = new WeakReference<ClientMain>(world);
        var weakChild = new WeakReference<ControllerSettingsDialog>(child);
        Action? closed = null;
        closed = () =>
        {
            if (weakChild.TryGetTarget(out var dialog)) dialog.OnClosed -= closed;
            if (!weakChild.TryGetTarget(out var actualChild) || !weakWorld.TryGetTarget(out var originalWorld) ||
                !RuntimeBootstrap.IsActive || RuntimeBootstrap.Current.Session.Stopping ||
                !ReferenceEquals(RuntimeBootstrap.Current.Session.Temporal.CurrentClient, originalWorld) ||
                !RuntimeBootstrap.Current.Session.OwnsControllerSettings(originalWorld, actualChild) ||
                !weakParent.TryGetTarget(out var originalParent) || !weakTarget.TryGetTarget(out var originalTarget)) return;
            if (originalParent.TryOpen()) InvokeGraphics(originalTarget);
        };
        child.OnClosed += closed;
        if (!parent.TryClose())
        {
            child.OnClosed -= closed;
            child.TryClose();
            parent.Focus();
            return "The parent Options dialog could not close; saved settings remain applied.";
        }
        child.Focus();
        return null;
    }
    private (int Width, int Height, double Scale) Geometry()
    {
        var size = RuntimeBootstrap.Current.Session.Window.PixelSize;
        return (size.Width, size.Height, ClientSettings.GUIScale);
    }
    private GuiComposer? Shown(object owner) => owner switch
    {
        GuiScreen screen when screen.IsOpened => screen.ElementComposer,
        GuiDialog dialog when dialog.IsOpened() => dialog.SingleComposer,
        _ => null
    };
    private bool EditingLive(long generation) => generation == editingGeneration && returnTab == null && panel != null &&
        current != null && host.TryGetTarget(out var owner) && ReferenceEquals(Shown(owner), current);
    private void Tick(object owner)
    {
        if (current == null || !ReferenceEquals(Shown(owner), current)) { Clear(); return; }
        if (returnTab != null)
        {
            return;
        }
        var geometry = Geometry();
        if (geometry == failedGeometry) return;
        if (panel?.TakeRefresh() == true || geometry != lastGeometry) TryCompose(owner);
    }
    private void TryCompose(object owner)
    {
        var geometry = Geometry();
        string key = cachePrefix + ++composition;
        var manager = Manager(owner);
        float savedOffset = scrollOffset;
        var focus = panel?.CurrentPageName == composedPage ? SettingsScrollContent.Focus.Capture(current) : null;
        float requestedOffset = panel?.CurrentPageName == composedPage ? savedOffset : 0;
        string? oldKey = null;
        try
        {
            var (pixelsWide, _, scale) = geometry;
            if (!double.IsFinite(scale) || scale <= 0) throw new InvalidOperationException("Invalid GUI scale.");
            var layout = stockLayout!;
            double width = layout.Width;
            double height = layout.Height;
            double contentWidth = width - 30;
            var root = layout.Root.FlatCopy();
            var background = layout.Containers[0].FlatCopy();
            background.ParentBounds = root;
            long generation = editingGeneration;
            GuiComposer? replacement = null;
            bool published = false;
            bool LiveComposition() => EditingLive(generation) && ReferenceEquals(current, replacement);
            replacement = manager.Create(key, root).AddShadedDialogBG(background, withTitleBar: false);
            if (owner is not GuiScreen)
                replacement.AddStaticCustomDraw(background, (context, _, bounds) =>
                {
                    double inset = GuiElement.scaled(5);
                    GuiElement.RoundRectangle(context, bounds.bgDrawX + inset, bounds.bgDrawY + inset,
                        bounds.OuterWidth - 2 * inset, GuiElement.scaled(75), GuiElement.scaled(1));
                    context.SetSourceRGBA(1, 1, 1, 0.1);
                    context.Fill();
                });
            replacement.BeginChildElements();
            var parent = background;
            for (int i = 1; i < layout.Containers.Length; i++)
            {
                var child = layout.Containers[i].FlatCopy();
                child.ParentBounds = parent;
                replacement.BeginChildElements(child);
                parent = child;
            }
            ElementBounds InHeader(ElementBounds bounds) => bounds.FlatCopy().WithParent(parent);
            for (int i = 0; i < StockTabs.Length; i++)
            {
                var (tab, label, _) = StockTabs[i];
                if (layout.Tabs[i] is { } tabBounds)
                    replacement.AddToggleButton(Lang.Get(label), CairoFont.ButtonText(),
                        on =>
                        {
                            if (!on || !LiveComposition()) return;
                            replacement.GetToggleButton(tab).SetValue(false);
                            returnTab = tab;
                        }, InHeader(tabBounds), tab);
                if (i == 0)
                    replacement.AddToggleButton("VulkanStory", CairoFont.ButtonText(),
                        _ => replacement.GetToggleButton("vulkanstory").SetValue(true),
                        InHeader(layout.VulkanStoryTab), "vulkanstory");
            }
            if (layout.BackButton is { } back)
                replacement.AddButton(Lang.Get("general-back"), () =>
                    { if (LiveComposition()) returnTab = "back"; return true; }, InHeader(back));
            double navigationY = owner is GuiScreen ? 58 : 66;
            double navigationHeight = panel!.AddPageNavigation(replacement, contentWidth, navigationY, LiveComposition, secondary: true);
            double contentTop = navigationY + navigationHeight;
            double visibleHeight = height - contentTop - 60;
            if (visibleHeight < 40)
                throw new InvalidOperationException("Resize the window or lower GUI scale to show Options navigation and content.");
            var clip = ElementBounds.Fixed(0, contentTop, contentWidth, visibleHeight);
            var body = new SettingsScrollContent(Api(owner), clip, contentWidth);
            replacement.AddVerticalScrollbar(value =>
            {
                // SetHeights/restore run before publication and must still move
                // this new body; a later callback from a replaced composer may not.
                if (published && !LiveComposition()) return;
                scrollOffset = value; body.ScrollTo(value);
            }, ElementBounds.Fixed(width - 20, contentTop, 20, visibleHeight), "vulkanstory-scroll")
                .AddInteractiveElement(body, "vulkanstory-content");
            Action initialize = panel!.AddContent(body.Content, contentWidth, out double contentHeight,
                canInteract: LiveComposition, includeFooter: false, includePages: false, twoColumns: true, hoverClip: clip,
                showSaveHint: false, viewport: body);
            body.SetHeight(contentHeight);
            panel.AddFooter(replacement, contentWidth, height - 48, LiveComposition, showSaveHint: true);
            foreach (var _ in layout.Containers) replacement.EndChildElements();
            replacement.Compose();
            root.absOffsetX = owner is GuiScreen screen
                ? (pixelsWide + MainSidebarWidth(screen) - root.OuterWidth) / 2 + layout.MainCenterAdjustment * scale
                : layout.OffsetX * scale;
            root.absOffsetY = layout.OffsetY * scale;
            initialize(); replacement.GetToggleButton("vulkanstory").SetValue(true);
            var scrollbar = replacement.GetScrollbar("vulkanstory-scroll");
            scrollbar.SetHeights((float)visibleHeight, (float)Math.Max(visibleHeight, contentHeight));
            if (panel.ErrorRevision != shownErrorRevision && panel.ErrorContentY is double errorY)
                requestedOffset = (float)errorY;
            scrollbar.CurrentYPosition = Math.Clamp(requestedOffset, 0, (float)Math.Max(0, contentHeight - visibleHeight));
            scrollbar.TriggerChanged();
            focus?.Restore(replacement, body);
            // Publish a complete replacement with fresh bounds and cache name.
            Load.Invoke(owner, [replacement]);
            if (composite.TryGetTarget(out var target)) Composer.SetValue(target, replacement);
            oldKey = cacheKey;
            current = replacement; cacheKey = key; lastGeometry = geometry; failedGeometry = null;
            composedPage = panel.CurrentPageName;
            shownErrorRevision = panel.ErrorRevision;
            published = true;
        }
        catch (Exception error)
        {
            manager.Dispose(key); scrollOffset = savedOffset; failedGeometry = geometry;
            Api(owner).Logger.Warning("VulkanStory Options: {0}", error.GetBaseException().Message);
            if (current == null)
            {
                Shown(owner)?.GetToggleButton("vulkanstory")?.SetValue(false);
                panel = null;
            }
            return;
        }
        // Cleanup is after publication; a cleanup failure must not discard the
        // new composer that the host now renders.
        if (oldKey != null) manager.Dispose(oldKey);
    }
    private void Clear()
    {
        if (panel?.EndPreview() is string error && host.TryGetTarget(out var previewOwner))
            Api(previewOwner).Logger.Warning("VulkanStory: could not restore preview settings: {0}", error);
        editingGeneration++;
        if (current != null && composite.TryGetTarget(out var target) && ReferenceEquals(Composer.GetValue(target), current))
            Composer.SetValue(target, null);
        if (host.TryGetTarget(out var owner))
        {
            if (savedShowMainMenu is { } show && owner is GuiScreen menuScreen) menuScreen.ShowMainMenu = show;
            savedShowMainMenu = null;
            // The host also disposes its displayed composer. Detach our entry
            // before removing the manager cache to prevent duplicate disposal.
            if (current != null && owner is GuiScreen screen && ReferenceEquals(screen.ElementComposer, current))
                screen.ElementComposer = null!;
            if (current != null && owner is GuiDialog dialog && ReferenceEquals(dialog.SingleComposer, current))
                dialog.Composers.Remove("single");
            if (cacheKey != null) Manager(owner).Dispose(cacheKey);
        }
        panel = null; stockLayout = null; current = null; cacheKey = null; returnTab = null;
        scrollOffset = 0; shownErrorRevision = 0; lastGeometry = null; failedGeometry = null;
        composedPage = null;
    }
    private static IEnumerable<OptionsSettingsOwner> Live()
    {
        for (int index = Known.Count - 1; index >= 0; index--)
            if (Known[index].TryGetTarget(out var state)) yield return state;
            else Known.RemoveAt(index);
    }
    internal static void RenderHost(object owner)
    {
        foreach (var state in Live())
            if (state.host.TryGetTarget(out var target) && ReferenceEquals(owner, target) && state.panel != null) state.Tick(owner);
    }
    /// <summary>Applies deferred native navigation from the owner-thread pre-input seam.</summary>
    internal static void ApplyPendingReturns()
    {
        foreach (var state in Live())
        {
            if (state.returnTab is not { } tab) continue;
            if (state.current == null || !state.host.TryGetTarget(out var owner) ||
                !ReferenceEquals(state.Shown(owner), state.current) || !state.composite.TryGetTarget(out var target))
            { state.Clear(); continue; }
            state.returnTab = null;
            if (tab == "back")
            {
                state.Clear();
                Back.Invoke(owner, null);
            }
            else InvokeTab(StockTabs.First(item => item.Key == tab).Action, target);
        }
    }
    private static void InvokeGraphics(GuiCompositeSettings target) => InvokeTab(Graphics, target);

    private static void InvokeTab(MethodInfo action, GuiCompositeSettings target)
    {
        try { action.Invoke(target, [true]); }
        catch (TargetInvocationException error) when (error.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }
    /// <summary>Releases a custom Options editor only for the exact host being closed.</summary>
    /// <param name="owner">Original dialog or screen host identity.</param>
    internal static void CloseHost(object owner)
    {
        foreach (var state in Live())
            if (state.host.TryGetTarget(out var target) && ReferenceEquals(owner, target)) state.Clear();
    }
    /// <summary>Releases all live custom Options owners while routed texture deletion can still reach the device.</summary>
    internal static void ClearAll() { foreach (var state in Live()) state.Clear(); }
    internal static string? DiagnosticPage(GuiComposer composer) =>
        Live().FirstOrDefault(state => ReferenceEquals(state.current, composer))?.panel?.CurrentPageName;
}
