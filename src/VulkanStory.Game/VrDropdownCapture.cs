using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cairo;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

// The stock well is baked into the composer; the value, arrow and list are one
// interactive draw. Keep the original static texture and substitute a variant
// without the well only for the selected, separable dropdown.
internal sealed class VrDropdownCapture : IDisposable
{
    private static readonly ConditionalWeakTable<GuiComposer, StaticImage> Images = new();
    [ThreadStatic] private static Build? building;
    [ThreadStatic] private static VrDropdownCapture? rendering;
    [ThreadStatic] internal static GuiElementDropDown? OpenedByPointer;
    private static readonly AccessTools.FieldRef<GuiComposer, Dictionary<string, GuiElement>> StaticElements =
        AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("staticElements");
    private static readonly AccessTools.FieldRef<GuiElementListMenu, ElementBounds> VisibleListBounds =
        AccessTools.FieldRefAccess<GuiElementListMenu, ElementBounds>("visibleBounds");

    private GuiComposer? composer;
    private GuiElementDropDown? dropdown;
    private StaticImage? image;
    private Well? well;
    private LoadedTexture? withoutWell, wellTexture;
    private int stockWidth, stockHeight;
    private Func<bool>? allowed;
    private Func<bool>? begin;
    private Action? end;
    private bool used;

    internal static bool Eligible(GuiElementDropDown dropdown) =>
        dropdown.GetType() == typeof(GuiElementDropDown) &&
        dropdown.listMenu.GetType() == typeof(GuiElementListMenu) && dropdown.Enabled && dropdown.InsideClipBounds == null;

    internal static bool FitsCanvas(GuiElementDropDown dropdown, (int Width, int Height) extent)
    {
        return Fits(dropdown.Bounds, 3) &&
            (!dropdown.listMenu.IsOpened || VisibleListBounds(dropdown.listMenu) is { } popup && Fits(popup, 0));

        bool Fits(ElementBounds b, int border) => b.renderX - border >= 0 && b.renderY - border >= 0 &&
            b.renderX + b.OuterWidth + border <= extent.Width && b.renderY + b.OuterHeight + border <= extent.Height;
    }

    internal static void Install(Harmony harmony)
    {
        Patch(typeof(GuiComposer), nameof(GuiComposer.Compose), [typeof(bool)],
            nameof(BeforeCompose), nameof(AfterCompose), nameof(ReplaceUpload));
        Patch(typeof(GuiComposer), nameof(GuiComposer.Render), [typeof(float)],
            nameof(BeforeComposerDraw), nameof(AfterComposerDraw));
        Patch(typeof(GuiElementDropDown), nameof(GuiElementDropDown.ComposeElements), [typeof(Context), typeof(ImageSurface)],
            nameof(BeforeWell), nameof(AfterWell));
        Patch(typeof(GuiElementDropDown), nameof(GuiElementDropDown.RenderInteractiveElements), [typeof(float)],
            nameof(BeforeDraw), nameof(AfterDraw));
        Patch(typeof(GuiElementDropDown), nameof(GuiElementDropDown.OnMouseDown), [typeof(ICoreClientAPI), typeof(MouseEvent)],
            nameof(BeforePress), postfix: nameof(AfterPress));

        void Patch(Type type, string name, Type[] args, string prefix, string? finalizer = null,
            string? transpiler = null, string? postfix = null)
        {
            HarmonyMethod? Method(string? method) => method == null ? null : new(typeof(VrDropdownCapture), method);
            harmony.Patch(AccessTools.DeclaredMethod(type, name, args), prefix: Method(prefix), finalizer: Method(finalizer),
                transpiler: Method(transpiler), postfix: Method(postfix));
        }
    }

    internal void Render(Action draw, GuiComposer owner, GuiElementDropDown selected,
        Func<bool> canSeparate, Func<bool> start, Action finish)
    {
        if (!Images.TryGetValue(owner, out var current) || !current.Wells.TryGetValue(selected, out var face))
        {
            draw();
            return;
        }
        if (!ReferenceEquals(current, image) || !ReferenceEquals(selected, dropdown))
        {
            Dispose();
            (composer, dropdown, image, well) = (owner, selected, current, face);
        }
        var previous = rendering;
        rendering = this;
        (allowed, begin, end, used) = (canSeparate, start, finish, false);
        try { draw(); }
        finally
        {
            rendering = previous;
            (allowed, begin, end) = (null, null, null);
        }
    }

    public void Dispose()
    {
        withoutWell?.Dispose();
        wellTexture?.Dispose();
        (withoutWell, wellTexture, composer, dropdown, image, well) = (null, null, null, null, null, null);
    }

    private static void BeforeCompose(GuiComposer __instance, bool ___premultipliedAlpha, bool ___onlyDynamicRender,
        out Build? __state)
    {
        __state = building;
        building = null;
        if (__instance.Composed) return;
        Images.Remove(__instance);
        if (___premultipliedAlpha && !___onlyDynamicRender &&
            StaticElements(__instance).Values.Any(e => e.GetType() == typeof(GuiElementDropDown)))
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
        int x = (int)Math.Floor(b.drawX) - 3, y = (int)Math.Floor(b.drawY) - 3;
        int right = (int)Math.Ceiling(b.drawX + b.InnerWidth) + 3;
        int bottom = (int)Math.Ceiling(b.drawY + b.InnerHeight) + 3;
        if (x < 0 || y < 0 || right > __1.Width || bottom > __1.Height || right <= x || bottom <= y) return;
        __state = new(__instance, x, y, right - x, bottom - y);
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

    private static IEnumerable<CodeInstruction> ReplaceUpload(IEnumerable<CodeInstruction> instructions)
    {
        var upload = AccessTools.Method(typeof(IGuiAPI), nameof(IGuiAPI.LoadOrUpdateCairoTexture));
        var code = instructions.ToList();
        var call = code.Single(instruction => instruction.Calls(upload));
        call.opcode = System.Reflection.Emit.OpCodes.Call;
        call.operand = AccessTools.DeclaredMethod(typeof(VrDropdownCapture), nameof(Upload));
        return code;
    }

    private static void Upload(IGuiAPI gui, ImageSurface surface, bool linearMag, ref LoadedTexture stock)
    {
        if (building is { } build)
        {
            // If later static art painted over the well, do not move a partial
            // control. The rectangle comes from stock bounds, never from pixels.
            var safe = build.Wells.Where(w => w.Read(surface).AsSpan().SequenceEqual(w.Composited)).ToArray();
            if (safe.Length != 0)
            {
                foreach (var w in safe) w.Composited = [];
                var pixels = surface.Data;
                Images.Add(build.Owner, new(surface.Width, surface.Height, surface.Stride, pixels,
                    safe.ToDictionary(w => w.Dropdown)));
            }
        }
        gui.LoadOrUpdateCairoTexture(surface, linearMag, ref stock);
    }

    private static void BeforeComposerDraw(GuiComposer __instance, bool ___recomposeOnRender, bool ___renderFocusHighlight,
        bool ___onlyDynamicRender, ref LoadedTexture ___staticElementsTexture, out LoadedTexture? __state)
    {
        __state = null;
        if (rendering is not { used: false } capture || !ReferenceEquals(capture.composer, __instance) ||
            ___recomposeOnRender || ___renderFocusHighlight || ___onlyDynamicRender || !__instance.Enabled || !__instance.Composed ||
            __instance.Api.Render.ScissorStack.Count != 0 || !capture.allowed!()) return;
        capture.PrepareTextures(__instance.Api);
        __state = ___staticElementsTexture;
        capture.stockWidth = Math.Max(__instance.Bounds.OuterWidthInt, __state.Width);
        capture.stockHeight = Math.Max(__instance.Bounds.OuterHeightInt, __state.Height);
        ___staticElementsTexture = capture.withoutWell!;
    }

    private static void AfterComposerDraw(ref LoadedTexture ___staticElementsTexture, LoadedTexture? __state)
    {
        if (__state != null) ___staticElementsTexture = __state;
    }

    private void PrepareTextures(ICoreClientAPI api)
    {
        if (withoutWell != null) return;
        var source = image!;
        var face = well!;
        using var without = new ImageSurface(Format.Argb32, source.Width, source.Height);
        Marshal.Copy(source.Pixels, 0, without.DataPtr, source.Pixels.Length);
        for (int row = 0; row < face.Height; row++)
            Marshal.Copy(face.Underlay, row * face.Width * 4,
                without.DataPtr + (face.Y + row) * source.Stride + face.X * 4, face.Width * 4);
        without.MarkDirty();
        using var faceSurface = new ImageSurface(Format.Argb32, face.Width, face.Height);
        Marshal.Copy(face.Face, 0, faceSurface.DataPtr, face.Face.Length);
        faceSurface.MarkDirty();
        var faceTexture = new LoadedTexture(api, api.Gui.LoadCairoTexture(faceSurface, true), face.Width, face.Height);
        try { withoutWell = new(api, api.Gui.LoadCairoTexture(without, true), source.Width, source.Height); }
        catch
        {
            faceTexture.Dispose();
            throw;
        }
        wellTexture = faceTexture;
    }

    private static void BeforeDraw(GuiElementDropDown __instance, out Action? __state)
    {
        __state = null;
        if (rendering is not { used: false, composer: { } owner } capture ||
            !ReferenceEquals(capture.dropdown, __instance) ||
            StaticTexture(owner) != capture.withoutWell || capture.withoutWell == null) return;
        capture.used = true;
        if (capture.begin!()) __state = capture.end;
        var face = capture.well!;
        var image = capture.image!;
        float sx = capture.stockWidth / (float)image.Width, sy = capture.stockHeight / (float)image.Height;
        try
        {
            owner.Api.Render.Render2DTexture(capture.wellTexture!.TextureId,
                (int)owner.Bounds.renderX + face.X * sx, (int)owner.Bounds.renderY + face.Y * sy,
                face.Width * sx, face.Height * sy, owner.zDepth, owner.Color);
        }
        catch
        {
            __state?.Invoke();
            __state = null;
            throw;
        }
    }

    private static readonly AccessTools.FieldRef<GuiComposer, LoadedTexture> StaticTexture =
        AccessTools.FieldRefAccess<GuiComposer, LoadedTexture>("staticElementsTexture");
    private static void AfterDraw(Action? __state) => __state?.Invoke();

    private static void BeforePress(GuiElementDropDown __instance, MouseEvent __1, out bool __state) =>
        __state = MenuGuiPointer.IsPrimaryDispatch(__1) && Eligible(__instance) && !__instance.listMenu.IsOpened;

    private static void AfterPress(GuiElementDropDown __instance, MouseEvent __1, bool __state)
    {
        if (__state && __1.Handled && __instance.listMenu.IsOpened) OpenedByPointer = __instance;
    }

    private sealed record Build(GuiComposer Owner)
    {
        internal List<Well> Wells { get; } = [];
    }

    private sealed record StaticImage(int Width, int Height, int Stride, byte[] Pixels,
        Dictionary<GuiElementDropDown, Well> Wells);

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
