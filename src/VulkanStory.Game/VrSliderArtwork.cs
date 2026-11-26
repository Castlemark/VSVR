using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Cairo;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace VulkanStory.Game;

// Stock sliders bake the trough into the composer's static texture. Record
// its authored footprint at composition, not by recognizing pixels at render.
internal static class VrSliderArtwork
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
    private static readonly MethodInfo UploadMethod = AccessTools.Method(typeof(IGuiAPI),
        nameof(IGuiAPI.LoadOrUpdateCairoTexture), [typeof(ImageSurface), typeof(bool), typeof(LoadedTexture).MakeByRefType()]);

    internal static void Install(Harmony harmony)
    {
        Patch<GuiComposer>(nameof(GuiComposer.Compose), nameof(BeforeCompose), nameof(AfterCompose), nameof(InterceptUpload));
        Patch<GuiComposer>(nameof(GuiComposer.Render), nameof(BeforeComposerDraw), nameof(AfterComposerDraw));
        Patch<GuiComposer>(nameof(GuiComposer.Dispose), nameof(DisposeArtwork));
        Patch<GuiElementSlider>(nameof(GuiElementSlider.ComposeElements), nameof(BeforeTrack), nameof(AfterTrack));
        Patch<GuiElementSlider>(nameof(GuiElementSlider.RenderInteractiveElements), nameof(BeforeSliderDraw), nameof(AfterSliderDraw));
        Patch<GuiElementSlider>(nameof(GuiElementSlider.OnMouseDownOnElement), postfix: nameof(ObservePress));

        void Patch<T>(string target, string? prefix = null, string? finalizer = null, string? transpiler = null,
            string? postfix = null) => harmony.Patch(AccessTools.DeclaredMethod(typeof(T), target),
                prefix: Hook(prefix), finalizer: Hook(finalizer), transpiler: Hook(transpiler), postfix: Hook(postfix));
        static HarmonyMethod? Hook(string? name) => name == null ? null : new(typeof(VrSliderArtwork), name);
    }

    internal static bool CanSeparate(GuiComposer composer, GuiElementSlider slider) =>
        ArtworkByComposer.TryGetValue(composer, out var artwork) && artwork.Tracks.ContainsKey(slider);

    internal static void Render(Action draw, GuiComposer composer, GuiElementSlider slider, Func<bool> begin, Action end)
    {
        var old = capture;
        capture = new(composer, slider, begin, end);
        try { draw(); }
        finally { capture = old; }
    }

    private static void BeforeCompose(GuiComposer __instance, bool ___premultipliedAlpha, bool ___onlyDynamicRender,
        out Artwork? __state)
    {
        __state = composing;
        composing = null;
        if (__instance.Composed) return;
        DisposeArtwork(__instance);
        if (Record && ___premultipliedAlpha && !___onlyDynamicRender)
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

    private static void BeforeTrack(GuiElementSlider __instance, ref Context __0, ImageSurface __1, out TrackDraw? __state)
    {
        __state = null;
        if (composing == null || __instance.GetType() != typeof(GuiElementSlider) || __instance.InsideClipBounds != null)
            return;
        var b = __instance.Bounds;
        // The stock one-pixel embossed edge is antialiased; include its fringe.
        int x = (int)Math.Floor(b.drawX) - 4, y = (int)Math.Floor(b.drawY) - 4;
        int w = (int)Math.Ceiling(b.drawX + b.InnerWidth) + 4 - x;
        int h = (int)Math.Ceiling(b.drawY + b.InnerHeight) + 4 - y;
        if (w <= 8 || h <= 8 || x < 0 || y < 0 || x + w > __1.Width || y + h > __1.Height) return;
        var region = new Region(x, y, w, h);
        var layer = new ImageSurface(Format.Argb32, w, h);
        var current = new Context(layer) { Antialias = __0.Antialias };
        current.Translate(-x, -y);
        __state = new(composing, __instance, __0, __1, layer, current, region, region.Read(__1));
        __0 = current;
    }

    private static void AfterTrack(TrackDraw? __state, Exception? __exception)
    {
        if (__state is not { } s) return;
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
            s.Artwork.Tracks[s.Slider] = new(s.Region, s.Before, s.Region.Read(s.Static), s.Layer.Data);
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
                instruction.operand = AccessTools.DeclaredMethod(typeof(VrSliderArtwork), nameof(Upload));
            }
            yield return instruction;
        }
        if (matches != 1) throw new InvalidOperationException("Stock composer static texture upload changed.");
    }

    private static void Upload(IGuiAPI api, ImageSurface surface, bool linearMag, ref LoadedTexture texture)
    {
        if (composing is { } artwork && artwork.Tracks.Count != 0)
        {
            // A later static element might cover the track. Only remove it if
            // the authored footprint is still unchanged in the finished image.
            foreach (var (slider, track) in artwork.Tracks.ToArray())
                if (!track.After.AsSpan().SequenceEqual(track.Region.Read(surface)))
                    artwork.Tracks.Remove(slider);
            if (artwork.Tracks.Count != 0)
            {
                surface.Flush();
                artwork.Static = surface.Data;
                artwork.Width = surface.Width;
                artwork.Height = surface.Height;
            }
        }
        // Both readers see the finished composer surface before the single stock upload.
        VrDropdownCapture.RecordStaticArtwork(surface);
        api.LoadOrUpdateCairoTexture(surface, linearMag, ref texture);
    }

    private static void BeforeComposerDraw(GuiComposer __instance, bool ___recomposeOnRender,
        ref LoadedTexture ___staticElementsTexture, out LoadedTexture? __state)
    {
        __state = null;
        if (capture is not { } c || !ReferenceEquals(c.Composer, __instance) || ___recomposeOnRender ||
            !ArtworkByComposer.TryGetValue(__instance, out var artwork) ||
            !artwork.Tracks.TryGetValue(c.Slider, out var track)) return;
        artwork.Prepare(__instance.Api, c.Slider, track);
        __state = ___staticElementsTexture;
        ___staticElementsTexture = artwork.Base!;
        c.Track = (artwork.Track!, track.Region);
    }

    private static void AfterComposerDraw(ref LoadedTexture ___staticElementsTexture, LoadedTexture? __state)
    {
        if (__state == null) return;
        ___staticElementsTexture = __state;
        if (capture is { } c) c.Track = null;
    }

    private static void BeforeSliderDraw(GuiElementSlider __instance, ICoreClientAPI ___api, out bool __state)
    {
        __state = false;
        if (capture is not { Track: { } track } c || !ReferenceEquals(c.Slider, __instance)) return;
        __state = c.Begin();
        try
        {
            // Also restore the flat track if framebuffer or scissor eligibility
            // changes between the static and interactive portions of this draw.
            var (texture, r) = track;
            ___api.Render.Render2DTexturePremultipliedAlpha(texture.TextureId,
                (int)c.Composer.Bounds.renderX + r.X, (int)c.Composer.Bounds.renderY + r.Y, r.Width, r.Height);
        }
        catch
        {
            if (__state) c.End();
            __state = false;
            throw;
        }
    }

    private static void AfterSliderDraw(bool __state)
    {
        if (__state) capture!.End();
    }

    private static void ObservePress(GuiElementSlider __instance, MouseEvent __1, bool ___mouseDownOnSlider) =>
        Input.MenuGuiPointer.ObserveWorldSliderPress(__instance, __1, ___mouseDownOnSlider);

    private sealed class Capture(GuiComposer composer, GuiElementSlider slider, Func<bool> begin, Action end)
    {
        internal GuiComposer Composer { get; } = composer;
        internal GuiElementSlider Slider { get; } = slider;
        internal Func<bool> Begin { get; } = begin;
        internal Action End { get; } = end;
        internal (LoadedTexture Texture, Region Region)? Track;
    }

    private readonly record struct Region(int X, int Y, int Width, int Height)
    {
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
    private sealed record TrackDraw(Artwork Artwork, GuiElementSlider Slider, Context Original, ImageSurface Static,
        ImageSurface Layer, Context Context, Region Region, byte[] Before);

    private sealed class Artwork : IDisposable
    {
        internal readonly Dictionary<GuiElementSlider, Track> Tracks = new(ReferenceEqualityComparer.Instance);
        internal byte[] Static = [];
        internal int Width, Height;
        internal LoadedTexture? Base, Track;
        private GuiElementSlider? selected;

        internal unsafe void Prepare(ICoreClientAPI api, GuiElementSlider slider, Track track)
        {
            if (ReferenceEquals(selected, slider)) return;
            var alternate = (byte[])Static.Clone();
            track.Region.Restore(track.Before, alternate, Width * 4);
            Base = UploadPixels(Base, alternate, Width, Height);
            Track = UploadPixels(Track, track.Layer, track.Region.Width, track.Region.Height);
            selected = slider;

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
            Track?.Dispose();
        }
    }
}
