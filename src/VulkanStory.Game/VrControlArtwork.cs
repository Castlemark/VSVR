using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Cairo;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using VulkanStory.Settings;

namespace VulkanStory.Game;

// Some stock widgets bake their frame or trough into the composer. Record
// that authored draw before upload so the interactive artwork can move with it.
internal static class VrControlArtwork
{
    [ThreadStatic] internal static bool Record;
    internal readonly struct RecordingScope(bool enabled) : IDisposable
    {
        private readonly bool previous = Set(enabled);
        private static bool Set(bool enabled)
        {
            bool old = Record;
            Record = enabled;
            return old;
        }
        public void Dispose() => Record = previous;
    }
    [ThreadStatic] private static Artwork? composing;
    [ThreadStatic] private static Capture? capture;
    private static readonly ConditionalWeakTable<GuiComposer, Artwork> ArtworkByComposer = new();
    private static readonly AccessTools.FieldRef<GuiComposer, bool> Premultiplied =
        AccessTools.FieldRefAccess<GuiComposer, bool>("premultipliedAlpha");
    private static readonly AccessTools.FieldRef<GuiComposer, bool> DynamicOnly =
        AccessTools.FieldRefAccess<GuiComposer, bool>("onlyDynamicRender");
    private static readonly AccessTools.FieldRef<GuiComposer, bool> PendingRecompose =
        AccessTools.FieldRefAccess<GuiComposer, bool>("recomposeOnRender");
    private static readonly AccessTools.FieldRef<GuiComposer, Dictionary<string, GuiElement>> StaticElements =
        AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("staticElements");
    private static readonly MethodInfo UploadMethod = AccessTools.Method(typeof(IGuiAPI),
        nameof(IGuiAPI.LoadOrUpdateCairoTexture), [typeof(ImageSurface), typeof(bool), typeof(LoadedTexture).MakeByRefType()]);
    private static readonly Type[] BakedControls =
    [
        typeof(GuiElementSlider), typeof(GuiElementSwitch), typeof(GuiElementSwitchOld),
        typeof(GuiElementScrollbar), typeof(GuiElementCompactScrollbar),
        typeof(GuiElementTextInput), typeof(GuiElementNumberInput), typeof(GuiElementTextArea)
    ];

    internal static bool HasBakedArtwork(Type type) => Array.IndexOf(BakedControls, type) >= 0;

    internal static void RefreshForOptIn(GuiComposer? composer, GuiElement widget, bool gestureActive)
    {
        if (!Record || gestureActive || !VrControlCapture.Contains(composer, widget) ||
            !(HasBakedArtwork(widget.GetType()) || widget is GuiElementDropDown) ||
            !CanRecord(composer!) || PendingRecompose(composer!) ||
            ArtworkByComposer.TryGetValue(composer!, out _) ||
            VrDropdownCapture.HasOpenPopup(composer!))
            return;

        // Stock ReCompose keeps the elements and calls Compose(false), so it
        // neither changes focus nor replays a gesture. A recorded composition
        // counts even if overlap or clipping prevents usable artwork.
        composer!.ReCompose();
    }

    private static bool CanRecord(GuiComposer composer) => Premultiplied(composer) && !DynamicOnly(composer);

    private static IEnumerable<MethodInfo> BakedMethods(string name) =>
        BakedControls.Select(type => AccessTools.Method(type, name))
            .Select(method => method == null ? null! : AccessTools.DeclaredMethod(method.DeclaringType, name)).Distinct();

    internal static void Validate()
    {
        if (BakedMethods(nameof(GuiElement.ComposeElements)).Concat(BakedMethods(nameof(GuiElement.RenderInteractiveElements)))
            .Any(method => method?.GetMethodBody() == null))
            throw new InvalidOperationException("Stock control artwork profile changed.");
    }

    internal static void Install(Harmony harmony)
    {
        Patch<GuiComposer>(nameof(GuiComposer.Compose), nameof(BeforeCompose), nameof(AfterCompose), nameof(InterceptUpload));
        Patch<GuiComposer>(nameof(GuiComposer.Render), nameof(BeforeComposerDraw), nameof(AfterComposerDraw));
        Patch<GuiComposer>(nameof(GuiComposer.Dispose), nameof(DisposeArtwork));
        foreach (var method in BakedMethods(nameof(GuiElement.ComposeElements)))
            harmony.Patch(method, prefix: Hook(nameof(BeforeTrack)), finalizer: Hook(nameof(AfterTrack)));
        foreach (var method in BakedMethods(nameof(GuiElement.RenderInteractiveElements)).Append(
            AccessTools.DeclaredMethod(typeof(GuiElementDropDown), nameof(GuiElement.RenderInteractiveElements))))
            harmony.Patch(method, prefix: Hook(nameof(BeforeControlDraw)), finalizer: Hook(nameof(AfterControlDraw)));
        Patch<GuiElementSlider>(nameof(GuiElementSlider.OnMouseDownOnElement), postfix: nameof(ObservePress));

        void Patch<T>(string target, string? prefix = null, string? finalizer = null, string? transpiler = null,
            string? postfix = null) => harmony.Patch(AccessTools.DeclaredMethod(typeof(T), target),
                prefix: Hook(prefix), finalizer: Hook(finalizer), transpiler: Hook(transpiler), postfix: Hook(postfix));
        static HarmonyMethod? Hook(string? name) => name == null ? null : new(typeof(VrControlArtwork), name);
    }

    internal static bool CanSeparate(GuiComposer composer, GuiElement element) =>
        ArtworkByComposer.TryGetValue(composer, out var artwork) && artwork.Tracks.ContainsKey(element);

    internal static void Render(Action draw, GuiComposer composer, GuiElement element, Func<bool> begin, Action end,
        SettingsScrollContent? viewport = null)
    {
        var old = capture;
        capture = new(composer, element, viewport, begin, end);
        try { draw(); }
        finally { capture = old; }
    }

    private static void BeforeCompose(GuiComposer __instance, out Artwork? __state)
    {
        __state = composing;
        composing = null;
        if (__instance.Composed) return;
        DisposeArtwork(__instance);
        if (Record && CanRecord(__instance) && StaticElements(__instance).Values.Any(e =>
                HasBakedArtwork(e.GetType()) || VrDropdownCapture.HasStockArtwork(e.GetType())))
            composing = ArtworkByComposer.GetOrCreateValue(__instance);
    }

    private static void AfterCompose(Artwork? __state) => composing = __state;

    private static void DisposeArtwork(GuiComposer __instance)
    {
        if (ArtworkByComposer.TryGetValue(__instance, out var artwork))
        {
            artwork.Dispose();
            ArtworkByComposer.Remove(__instance);
        }
    }

    [ThreadStatic] private static GuiElement? composingTrack;

    private static void BeforeTrack(GuiElement __instance, ref Context __0, ImageSurface __1, out TrackDraw? __state)
    {
        __state = null;
        if (composing == null || composingTrack != null || !HasBakedArtwork(__instance.GetType()) ||
            __instance.InsideClipBounds != null)
            return;
        var b = __instance.Bounds;
        // Include the stock embossed edge and its antialiased fringe.
        var bounds = ArtworkRegion(b.drawX, b.drawY,
            __instance is GuiElementSlider ? b.InnerWidth : b.OuterWidth,
            __instance is GuiElementSlider ? b.InnerHeight : b.OuterHeight,
            __1.Width, __1.Height, fringe: 4);
        if (bounds is not { } region) return;
        var layer = new ImageSurface(Format.Argb32, region.Width, region.Height);
        var current = new Context(layer) { Antialias = __0.Antialias };
        current.Translate(-region.X, -region.Y);
        __state = new(composing, __instance, __0, __1, layer, current, region, region.Read(__1));
        composingTrack = __instance;
        __0 = current;
    }

    internal static Region? ArtworkRegion(double drawX, double drawY, double width, double height,
        int surfaceWidth, int surfaceHeight, int fringe)
    {
        int x = (int)Math.Floor(drawX), y = (int)Math.Floor(drawY);
        int right = (int)Math.Ceiling(drawX + width), bottom = (int)Math.Ceiling(drawY + height);
        // Cairo already clips at the composer's surface edge. Trim only the
        // fringe (and subpixel rounding of the canvas), not an incomplete face.
        if (x < 0 || y < 0 || (int)(drawX + width) > surfaceWidth || (int)(drawY + height) > surfaceHeight ||
            right <= x || bottom <= y) return null;
        x = Math.Max(0, x - fringe);
        y = Math.Max(0, y - fringe);
        right = Math.Min(surfaceWidth, right + fringe);
        bottom = Math.Min(surfaceHeight, bottom + fringe);
        return right > x && bottom > y ? new(x, y, right - x, bottom - y) : null;
    }

    private static void AfterTrack(TrackDraw? __state, Exception? __exception)
    {
        if (__state is not { } s) return;
        composingTrack = null;
        using (s.Context)
        using (s.Layer)
        {
            if (__exception != null) return;
            s.Original.Save();
            try
            {
                s.Original.SetSourceSurface(s.Layer, s.Region.X, s.Region.Y);
                s.Original.Paint();
            }
            finally { s.Original.Restore(); }
            s.Layer.Flush();
            s.Artwork.Tracks[s.Element] = new(s.Region, s.Before, s.Region.Read(s.Static), s.Layer.Data);
        }
    }

    private static IEnumerable<CodeInstruction> InterceptUpload(IEnumerable<CodeInstruction> code)
    {
        int matches = 0;
        foreach (var instruction in code)
        {
            if (instruction.Calls(UploadMethod))
            {
                matches++;
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.DeclaredMethod(typeof(VrControlArtwork), nameof(Upload));
            }
            yield return instruction;
        }
        if (matches != 1) throw new InvalidOperationException("Stock composer static texture upload changed.");
    }

    private static void Upload(IGuiAPI api, ImageSurface surface, bool linearMag, ref LoadedTexture texture)
    {
        if (composing is { } artwork)
        {
            // A later static element might cover the track. Only remove it if
            // the authored footprint is still unchanged in the finished image.
            foreach (var (slider, track) in artwork.Tracks.ToArray())
                if (!track.After.AsSpan().SequenceEqual(track.Region.Read(surface)))
                    artwork.Tracks.Remove(slider);
            VrDropdownCapture.RecordStaticArtwork(surface, (widget, x, y, width, height, before, layer) =>
                artwork.Tracks.Add(widget, new(new(x, y, width, height), before, [], layer)));
            // Removing multiple overlapping underlays is not equivalent to
            // removing each from the original image independently.
            var tracks = artwork.Tracks.ToArray();
            foreach (var (element, track) in tracks)
                if (tracks.Any(other => !ReferenceEquals(other.Key, element) && track.Region.Overlaps(other.Value.Region)))
                    artwork.Tracks.Remove(element);
            if (artwork.Tracks.Count != 0)
            {
                surface.Flush();
                artwork.Static = surface.Data;
                artwork.Width = surface.Width;
                artwork.Height = surface.Height;
            }
        }
        api.LoadOrUpdateCairoTexture(surface, linearMag, ref texture);
    }

    private static void BeforeComposerDraw(GuiComposer __instance, bool ___recomposeOnRender, bool ___renderFocusHighlight,
        ref LoadedTexture ___staticElementsTexture, out LoadedTexture? __state)
    {
        __state = null;
        if (capture is not { } c || ___recomposeOnRender || !__instance.Enabled || !__instance.Composed ||
            !ReferenceEquals(c.Owner, __instance) || !ArtworkByComposer.TryGetValue(__instance, out var artwork) ||
            !artwork.Tracks.TryGetValue(c.Element, out var track) ||
            (__instance.Api.Render.ScissorStack.Count != 0 && !VrControlCapture.AllowsSettingsScissor(c.Viewport, c.Element)) ||
            (c.Element is GuiElementDropDown && ___renderFocusHighlight)) return;
        artwork.Prepare(__instance.Api, c.Element, track);
        __state = ___staticElementsTexture;
        ___staticElementsTexture = artwork.Base!;
        float sx = Math.Max(__instance.Bounds.OuterWidthInt, __state.Width) / (float)artwork.Width;
        float sy = Math.Max(__instance.Bounds.OuterHeightInt, __state.Height) / (float)artwork.Height;
        c.Pending = (artwork.Textures[c.Element], track.Region, sx, sy);
    }

    private static void AfterComposerDraw(GuiComposer __instance, ref LoadedTexture ___staticElementsTexture, LoadedTexture? __state)
    {
        if (__state == null) return;
        ___staticElementsTexture = __state;
        if (capture is { } c && ReferenceEquals(c.Owner, __instance)) c.Pending = null;
    }

    private static void BeforeControlDraw(GuiElement __instance, ICoreClientAPI ___api, out bool __state)
    {
        __state = false;
        // Number inputs also call the hooked base text-input draw.
        if (capture is not { Pending: { } track } c || !ReferenceEquals(c.Element, __instance)) return;
        c.Pending = null;
        __state = !VrControlCapture.IsDisabled(__instance) && c.Begin();
        try
        {
            // Also restore the flat track if framebuffer or scissor eligibility
            // changes between the static and interactive portions of this draw.
            var (texture, r, sx, sy) = track;
            var owner = c.Owner;
            if (__instance is GuiElementDropDown)
                ___api.Render.Render2DTexture(texture.TextureId,
                    (int)owner.Bounds.renderX + r.X * sx, (int)owner.Bounds.renderY + r.Y * sy,
                    r.Width * sx, r.Height * sy, owner.zDepth, owner.Color);
            else
                ___api.Render.Render2DTexturePremultipliedAlpha(texture.TextureId,
                    (int)owner.Bounds.renderX + r.X, (int)owner.Bounds.renderY + r.Y, r.Width, r.Height);
        }
        catch
        {
            if (__state) c.End();
            __state = false;
            throw;
        }
    }

    private static void AfterControlDraw(bool __state)
    {
        if (__state) capture!.End();
    }

    private static void ObservePress(GuiElementSlider __instance, MouseEvent __1, bool ___mouseDownOnSlider) =>
        Input.MenuGuiPointer.ObserveControlPress(__instance, __instance.Enabled && ___mouseDownOnSlider, __1);

    private sealed class Capture(GuiComposer owner, GuiElement element, SettingsScrollContent? viewport, Func<bool> begin, Action end)
    {
        internal GuiComposer Owner { get; } = owner;
        internal GuiElement Element { get; } = element;
        internal SettingsScrollContent? Viewport { get; } = viewport;
        internal Func<bool> Begin { get; } = begin;
        internal Action End { get; } = end;
        internal (LoadedTexture Texture, Region Region, float ScaleX, float ScaleY)? Pending;
    }

    internal readonly record struct Region(int X, int Y, int Width, int Height)
    {
        internal bool Overlaps(Region other) => X < other.X + other.Width && other.X < X + Width &&
            Y < other.Y + other.Height && other.Y < Y + Height;

        internal unsafe byte[] Read(ImageSurface surface)
        {
            surface.Flush();
            var result = new byte[Width * Height * 4];
            for (int row = 0; row < Height; row++)
                new ReadOnlySpan<byte>((void*)(surface.DataPtr + (Y + row) * surface.Stride + X * 4), Width * 4)
                    .CopyTo(result.AsSpan(row * Width * 4));
            return result;
        }

        internal void Restore(byte[] source, byte[] destination, int stride)
        {
            for (int row = 0; row < Height; row++)
                source.AsSpan(row * Width * 4, Width * 4).CopyTo(destination.AsSpan((Y + row) * stride + X * 4));
        }
    }

    private sealed record Track(Region Region, byte[] Before, byte[] After, byte[] Layer);
    private sealed record TrackDraw(Artwork Artwork, GuiElement Element, Context Original, ImageSurface Static,
        ImageSurface Layer, Context Context, Region Region, byte[] Before);

    private sealed class Artwork : IDisposable
    {
        internal readonly Dictionary<GuiElement, Track> Tracks = new(ReferenceEqualityComparer.Instance);
        internal byte[] Static = [];
        internal int Width, Height;
        internal LoadedTexture? Base;
        internal readonly Dictionary<GuiElement, LoadedTexture> Textures = new(ReferenceEqualityComparer.Instance);
        private GuiElement? selection;

        internal unsafe void Prepare(ICoreClientAPI api, GuiElement selected, Track track)
        {
            if (ReferenceEquals(selection, selected)) return;
            var alternate = (byte[])Static.Clone();
            track.Region.Restore(track.Before, alternate, Width * 4);
            if (!Textures.ContainsKey(selected))
                Textures.Add(selected, UploadPixels(null, track.Layer, track.Region.Width, track.Region.Height));
            Base = UploadPixels(Base, alternate, Width, Height);
            selection = selected;

            LoadedTexture UploadPixels(LoadedTexture? current, byte[] pixels, int width, int height)
            {
                var texture = current ?? new LoadedTexture(api);
                fixed (byte* pointer = pixels)
                {
                    using var surface = new ImageSurface((nint)pointer, Format.Argb32, width, height, width * 4);
                    api.Gui.LoadOrUpdateCairoTexture(surface, true, ref texture);
                }
                return texture;
            }
        }

        public void Dispose()
        {
            Base?.Dispose();
            foreach (var texture in Textures.Values) texture.Dispose();
        }
    }
}
