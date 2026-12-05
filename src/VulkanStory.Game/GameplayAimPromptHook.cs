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
    [ThreadStatic] private static CapturePlacement? capturePlacement;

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

    internal static void Validate() => _ = FindProjection(PatchProcessor.GetOriginalInstructions(DrawHelp));

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(DrawHelp, transpiler: new HarmonyMethod(typeof(GameplayAimPromptHook), nameof(RouteProjection)));
        foreach (var update in SelectionUpdates)
            harmony.Patch(update, postfix: new HarmonyMethod(typeof(GameplayAimPromptHook), nameof(ObserveSelection)));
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

    private static IEnumerable<CodeInstruction> RouteProjection(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        var call = FindProjection(body);
        call.opcode = OpCodes.Call;
        call.operand = AccessTools.DeclaredMethod(typeof(GameplayAimPromptHook), nameof(ProjectHelp));
        return body;
    }

    private static Vec3d ProjectHelp(Vec3d point, double[] projection, double[] view, int width, int height)
    {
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
        (int Width, int Height) extent, GameGraphicsAdapter graphics, bool omitFadeOffsetForHarness)
    {
        if (dialog is not HudElementInteractionHelp help) return null;
        return capturePlacement = new(composer.Bounds, graphics,
            (extent.Width * .25 + Help(help).ActualWidth * .5,
                extent.Height * .75 - composer.Bounds.OuterHeight * .8), omitFadeOffsetForHarness);
    }

    internal sealed class CapturePlacement(ElementBounds bounds, GameGraphicsAdapter graphics,
        (double X, double Y) destination, bool omitFadeOffsetForHarness) : IDisposable
    {
        private readonly CapturePlacement? previous = capturePlacement;
        private readonly EnumDialogArea alignment = bounds.Alignment;
        private readonly (double X, double Y) offset = (bounds.fixedOffsetX, bounds.fixedOffsetY);
        private readonly (double X, double Y) position = (bounds.absFixedX, bounds.absFixedY);
        private readonly (double X, double Y) margin = (bounds.absMarginX, bounds.absMarginY);
        private (int Program, int Location) fadeBinding = (0, -1);
        internal (double X, double Y) Destination { get; } = destination;
        internal bool Placed { get; private set; }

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
