using System.Reflection;
using System.Runtime.InteropServices;
using Cairo;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Settings;

namespace VulkanStory.Game;

// The stock well is baked into the composer; the value, arrow and list are one
// interactive draw. Record the well separately for the shared stock artwork capture.
internal static class VrDropdownCapture
{
    [ThreadStatic] private static Build? building;
    private static readonly AccessTools.FieldRef<GuiComposer, Dictionary<string, GuiElement>> StaticElements =
        AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("staticElements");
    internal static bool HasArtwork(GuiComposer composer, GuiElementDropDown element) =>
        VrControlArtwork.CanSeparate(composer, element);

    internal static bool HasOpenPopup(GuiComposer composer) =>
        VrControlCapture.ControlElements(composer).Any(IsOpenPopup);

    internal static bool HasOpenPopup(IEnumerable<GuiComposer?> sections) =>
        sections.Any(section => section is { Enabled: true, Composed: true } && HasOpenPopup(section));

    private static bool IsOpenPopup(GuiElement element) =>
        element is GuiElementDropDown { listMenu.IsOpened: true } or GuiElementListMenu { IsOpened: true };

    internal static bool CanSelect(GuiElementDropDown selected, IEnumerable<GuiComposer?> sections,
        (int Width, int Height) extent) =>
        Eligible(selected) && !selected.listMenu.IsOpened && FitsCanvas(selected, extent) && !HasOpenPopup(sections);

    // The renderer's sealed dropdown changes keyboard/wheel behavior only.
    // It inherits the stock face, composition and mouse press unchanged.
    internal static bool HasStockArtwork(Type type) =>
        type == typeof(GuiElementDropDown) || type == typeof(RendererChoiceDropDown);

    internal static bool Eligible(GuiElementDropDown dropdown) =>
        HasStockArtwork(dropdown.GetType()) &&
        dropdown.listMenu.GetType() == typeof(GuiElementListMenu) && dropdown.Enabled && dropdown.InsideClipBounds == null;

    internal static bool FitsCanvas(GuiElementDropDown dropdown, (int Width, int Height) extent)
    {
        var b = dropdown.Bounds;
        const int border = 3;
        return b.renderX - border >= 0 && b.renderY - border >= 0 &&
            b.renderX + b.OuterWidth + border <= extent.Width && b.renderY + b.OuterHeight + border <= extent.Height;
    }

    internal static void Install(Harmony harmony)
    {
        Patch(typeof(GuiComposer), nameof(GuiComposer.Compose), [typeof(bool)],
            nameof(BeforeCompose), nameof(AfterCompose));
        Patch(typeof(GuiElementDropDown), nameof(GuiElementDropDown.ComposeElements), [typeof(Context), typeof(ImageSurface)],
            nameof(BeforeWell), nameof(AfterWell));

        void Patch(Type type, string name, Type[] args, string prefix, string finalizer)
        {
            harmony.Patch(AccessTools.DeclaredMethod(type, name, args),
                prefix: new(typeof(VrDropdownCapture), prefix), finalizer: new(typeof(VrDropdownCapture), finalizer));
        }
    }

    private static void BeforeCompose(GuiComposer __instance, bool ___premultipliedAlpha, bool ___onlyDynamicRender,
        out Build? __state)
    {
        __state = building;
        building = null;
        if (__instance.Composed) return;
        if (VrControlArtwork.Record && ___premultipliedAlpha && !___onlyDynamicRender &&
            StaticElements(__instance).Values.Any(e => HasStockArtwork(e.GetType())))
            building = new(__instance);
    }

    private static void AfterCompose(Build? __state) => building = __state;

    private static void BeforeWell(GuiElementDropDown __instance, Context __0, ImageSurface __1, out Well? __state)
    {
        __state = null;
        if (building == null || __0.Operator != Operator.Over || !Eligible(__instance) ||
            !StaticElements(building.Owner).ContainsValue(__instance)) return;
        var b = __instance.Bounds;
        b.CalcWorldBounds();
        // Include antialiasing and the stock emboss around the authored well.
        if (VrControlArtwork.ArtworkRegion(b.drawX, b.drawY, b.InnerWidth, b.InnerHeight,
                __1.Width, __1.Height, fringe: 3) is not { } region) return;
        __state = new(__instance, region.X, region.Y, region.Width, region.Height);
        __state.Underlay = __state.Read(__1);
        __0.PushGroup();
    }

    private static void AfterWell(Context __0, ImageSurface __1, Well? __state, Exception? __exception)
    {
        if (__state == null) return;
        using var pattern = __0.PopGroup();
        if (__exception != null) return;
        __0.Save();
        try
        {
            __0.SetSource(pattern);
            __0.Paint();
        }
        finally { __0.Restore(); }
        __state.Composited = __state.Read(__1);
        using var face = new ImageSurface(Format.Argb32, __state.Width, __state.Height);
        using var ctx = new Context(face);
        ctx.Translate(-__state.X, -__state.Y);
        ctx.SetSource(pattern);
        ctx.Paint();
        __state.Face = __state.Read(face, atOrigin: true);
        building!.Wells.Add(__state);
    }

    internal static void RecordStaticArtwork(ImageSurface surface,
        Action<GuiElementDropDown, int, int, int, int, byte[], byte[]> record)
    {
        if (building is { } build)
        {
            // If later static art painted over the well, do not move a partial
            // control. The rectangle comes from stock bounds, never from pixels.
            var safe = build.Wells.Where(w => w.Read(surface).AsSpan().SequenceEqual(w.Composited)).ToArray();
            foreach (var w in safe) record(w.Dropdown, w.X, w.Y, w.Width, w.Height, w.Underlay, w.Face);
        }
    }

    private sealed class Build(GuiComposer owner)
    {
        internal GuiComposer Owner { get; } = owner;
        internal List<Well> Wells { get; } = [];
    }

    private sealed record Well(GuiElementDropDown Dropdown, int X, int Y, int Width, int Height)
    {
        internal byte[] Underlay = [], Composited = [], Face = [];

        internal byte[] Read(ImageSurface surface, bool atOrigin = false)
        {
            surface.Flush();
            var pixels = new byte[Width * Height * 4];
            int offset = atOrigin ? 0 : Y * surface.Stride + X * 4;
            for (int row = 0; row < Height; row++)
                Marshal.Copy(surface.DataPtr + offset + row * surface.Stride, pixels, row * Width * 4, Width * 4);
            return pixels;
        }
    }
}
