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
    [ThreadStatic] private static Vec3d? captureProjection;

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

    private static Vec3d ProjectHelp(Vec3d point, double[] projection, double[] view, int width, int height) =>
        captureProjection ?? MatrixToolsd.Project(point, projection, view, width, height);

    internal static GuiComposer? Composer(GuiDialog dialog) => dialog is HudElementInteractionHelp help
        ? Help(help).Composer : dialog.Composers["blockinfohud"];

    internal static IDisposable? PlaceArtwork(GuiDialog dialog, GuiComposer composer, (int Width, int Height) extent)
    {
        if (dialog is not HudElementInteractionHelp help) return null;
        // Stock positions this artwork above a block/entity on the desktop.
        // Keep its draw and visibility logic, but park its pixels away from the
        // stock screen-center fade while we capture them for stereo placement.
        var scope = new CapturePlacement(composer.Bounds);
        captureProjection = new(extent.Width * .25 + Help(help).ActualWidth * .5,
            extent.Height * .75 - composer.Bounds.OuterHeight * .8, 1);
        return scope;
    }

    private sealed class CapturePlacement(ElementBounds bounds) : IDisposable
    {
        private readonly Vec3d? previous = captureProjection;
        private readonly EnumDialogArea alignment = bounds.Alignment;
        private readonly (double X, double Y) offset = (bounds.fixedOffsetX, bounds.fixedOffsetY);
        private readonly (double X, double Y) position = (bounds.absFixedX, bounds.absFixedY);
        private readonly (double X, double Y) margin = (bounds.absMarginX, bounds.absMarginY);

        public void Dispose()
        {
            captureProjection = previous;
            bounds.Alignment = alignment;
            (bounds.fixedOffsetX, bounds.fixedOffsetY) = offset;
            (bounds.absFixedX, bounds.absFixedY) = position;
            (bounds.absMarginX, bounds.absMarginY) = margin;
        }
    }
}
