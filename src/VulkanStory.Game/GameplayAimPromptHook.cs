using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal static class GameplayAimPromptHook
{
    private static readonly MethodInfo DrawHelp = AccessTools.DeclaredMethod(typeof(HudElementInteractionHelp),
        nameof(GuiDialog.OnRenderGUI), [typeof(float)]);
    private static readonly MethodInfo Project = AccessTools.DeclaredMethod(typeof(MatrixToolsd), nameof(MatrixToolsd.Project),
        [typeof(Vec3d), typeof(double[]), typeof(double[]), typeof(int), typeof(int)]);
    private static readonly MethodInfo[] SelectionUpdates = [SelectionUpdate(typeof(HudElementInteractionHelp)),
        SelectionUpdate(typeof(HudElementBlockAndEntityInfo))];
    private static readonly AccessTools.FieldRef<HudElementInteractionHelp, DrawWorldInteractionUtil> Help =
        AccessTools.FieldRefAccess<HudElementInteractionHelp, DrawWorldInteractionUtil>("wiUtil");
    private static readonly AccessTools.FieldRef<GuiDialog, ICoreClientAPI> DialogApi =
        AccessTools.FieldRefAccess<GuiDialog, ICoreClientAPI>("capi");
    private static readonly ConditionalWeakTable<GuiDialog, ObservedSelection> Selections = new();
    private static readonly ConditionalWeakTable<DrawWorldInteractionUtil, HelpArtwork> Artwork = new();
    [ThreadStatic] private static CapturePlacement? capturePlacement;

    private sealed class HelpArtwork
    {
        internal double Width;
    }

    private sealed class ObservedSelection
    {
        internal AimSelection Target;
    }

    private readonly record struct AimSelection(Entity? Entity, int X, int Y, int Z, int Face, int Box)
    {
        internal static AimSelection Read(ClientMain client) =>
            client.EntitySelection is { Entity: { } entity } e ? new(entity, 0, 0, 0, 0, e.SelectionBoxIndex) :
            client.BlockSelection is { Position: { } p } b
                ? new(null, p.X, p.InternalY, p.Z, b.DidOffset ? (b.Face?.Index ?? -1) + 1 : 0, b.SelectionBoxIndex)
                : default;
    }

    private static MethodInfo SelectionUpdate(Type type) =>
        AccessTools.DeclaredMethod(type, "Every15ms", [typeof(float)]) ??
        throw new MissingMethodException(type.FullName, "Every15ms");

    internal static void Validate()
    {
        var body = PatchProcessor.GetOriginalInstructions(DrawHelp).ToList();
        _ = FindProjection(body);
        _ = FindEnableFade(body);
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(DrawHelp, transpiler: new HarmonyMethod(typeof(GameplayAimPromptHook), nameof(RouteProjection)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(DrawWorldInteractionUtil), nameof(DrawWorldInteractionUtil.ComposeBlockWorldInteractionHelp)),
            prefix: new HarmonyMethod(typeof(GameplayAimPromptHook), nameof(ResetArtworkWidth)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(DrawWorldInteractionUtil), nameof(DrawWorldInteractionUtil.drawHelp)),
            postfix: new HarmonyMethod(typeof(GameplayAimPromptHook), nameof(MeasureArtworkWidth)));
        foreach (var update in SelectionUpdates)
            harmony.Patch(update, postfix: new HarmonyMethod(typeof(GameplayAimPromptHook), nameof(ObserveSelection)));
    }

    private static void ResetArtworkWidth(DrawWorldInteractionUtil __instance)
    {
        if (Artwork.TryGetValue(__instance, out var art)) art.Width = 0;
    }

    private static void MeasureArtworkWidth(DrawWorldInteractionUtil __instance)
    {
        var art = Artwork.GetValue(__instance, static _ => new());
        art.Width = Math.Max(art.Width, __instance.ActualWidth);
    }

    private static void ObserveSelection(GuiDialog __instance)
    {
        if (OpenXrFramePolicy.IsRunning && __instance.IsOpened() && DialogApi(__instance).World is ClientMain client)
            Selections.GetValue(__instance, static _ => new()).Target = AimSelection.Read(client);
    }

    // Stock refreshes the composers on its own tick; never pair yesterday's
    // artwork with a new hit that arrived between that tick and GUI dispatch.
    internal static bool IsCurrent(GuiDialog dialog, ClientMain client) =>
        Selections.TryGetValue(dialog, out var observed) && observed.Target == AimSelection.Read(client);

    private static CodeInstruction FindProjection(IEnumerable<CodeInstruction> body) =>
        body.SingleOrDefault(instruction => instruction.Calls(Project)) ??
        throw new InvalidOperationException("The stock action hint projection changed.");

    private static CodeInstruction FindEnableFade(List<CodeInstruction> body) =>
        Enumerable.Range(0, body.Count - 1)
            .Where(i => body[i].opcode == OpCodes.Ldstr && Equals(body[i].operand, "transparentCenter") &&
                body[i + 1].opcode == OpCodes.Ldc_I4_1)
            .Select(i => body[i + 1]).Single();

    private static IEnumerable<CodeInstruction> RouteProjection(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        var call = FindProjection(body);
        call.opcode = OpCodes.Call;
        call.operand = AccessTools.DeclaredMethod(typeof(GameplayAimPromptHook), nameof(ProjectHelp));
        var fade = FindEnableFade(body);
        fade.opcode = OpCodes.Call;
        fade.operand = AccessTools.DeclaredMethod(typeof(GameplayAimPromptHook), nameof(EnableCenterFade));
        return body;
    }

    private static int EnableCenterFade() => capturePlacement is { IsBlock: true } ? 0 : 1;

    private static Vec3d ProjectHelp(Vec3d point, double[] projection, double[] view, int width, int height)
    {
        if (capturePlacement is { IsBlock: true } block)
        {
            block.MarkPlaced();
            return new(block.Destination.X, block.Destination.Y, 0);
        }
        var stock = MatrixToolsd.Project(point, projection, view, width, height);
        if (capturePlacement is not { } placement || stock.Z < 0) return stock;
        if (width < 2 || height < 2 || !double.IsFinite(stock.X) || !double.IsFinite(stock.Y) ||
            !double.IsFinite(stock.Z)) return new(0, 0, -1);

        var destination = placement.Destination;
        // Keep the stock depth gate and evaluate the stock fade where the
        // artwork would have been drawn, not at its staging location.
        return placement.TryOffsetFade((float)((stock.X - destination.X) / (width / 2)),
            (float)((stock.Y - destination.Y) / (height / 2)))
            ? new(destination.X, destination.Y, stock.Z) : stock;
    }

    internal static GuiComposer? Composer(GuiDialog dialog) => dialog is HudElementInteractionHelp help
        ? Help(help).Composer : dialog.Composers["blockinfohud"];

    internal static CapturePlacement? PlaceArtwork(GuiDialog dialog, GuiComposer composer,
        (int Width, int Height) extent, GameGraphicsAdapter graphics, bool omitFadeOffsetForHarness, bool blockTarget)
    {
        if (dialog is not HudElementInteractionHelp help) return null;
        var artwork = Help(help);
        // The stock composer reserves a wide canvas per row; only the widest painted row defines the center.
        double? blockArtworkWidth = blockTarget
            ? Artwork.TryGetValue(artwork, out var measured) && measured.Width > 0 ? measured.Width : artwork.ActualWidth
            : null;
        return capturePlacement = new(composer.Bounds, graphics,
            (extent.Width * .25 + artwork.ActualWidth * .5,
                extent.Height * .75 - composer.Bounds.OuterHeight * .8), omitFadeOffsetForHarness, blockTarget, blockArtworkWidth);
    }

    internal sealed class CapturePlacement(ElementBounds bounds, GameGraphicsAdapter graphics,
        (double X, double Y) destination, bool omitFadeOffsetForHarness, bool isBlock, double? blockArtworkWidth) : IDisposable
    {
        private readonly CapturePlacement? previous = capturePlacement;
        private readonly EnumDialogArea alignment = bounds.Alignment;
        private readonly (double X, double Y) offset = (bounds.fixedOffsetX, bounds.fixedOffsetY);
        private readonly (double X, double Y) position = (bounds.absFixedX, bounds.absFixedY);
        private readonly (double X, double Y) margin = (bounds.absMarginX, bounds.absMarginY);
        private (int Program, int Location) fadeBinding = (0, -1);
        internal (double X, double Y) Destination { get; } = destination;
        internal bool IsBlock { get; } = isBlock;
        internal double? BlockArtworkWidth { get; } = blockArtworkWidth;
        internal bool Placed { get; private set; }
        internal void MarkPlaced() => Placed = true;

        internal bool TryOffsetFade(float x, float y)
        {
            if (!omitFadeOffsetForHarness) fadeBinding = graphics.SetAimPromptFadeOffset(x, y);
            Placed = true;
            return fadeBinding.Location >= 0;
        }

        public void Dispose()
        {
            capturePlacement = previous;
            bounds.Alignment = alignment;
            (bounds.fixedOffsetX, bounds.fixedOffsetY) = offset;
            (bounds.absFixedX, bounds.absFixedY) = position;
            (bounds.absMarginX, bounds.absMarginY) = margin;
            graphics.ResetAimPromptFadeOffset(fadeBinding);
        }
    }
}
