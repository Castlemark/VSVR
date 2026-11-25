using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal static class VrWorldDialogHooks
{
    private static readonly MethodInfo Render = AccessTools.Method(typeof(GuiManager), nameof(GuiManager.OnRenderFrameGUI));
    private static readonly MethodInfo FinalizeFrame = AccessTools.Method(typeof(GuiManager), nameof(GuiManager.OnFinalizeFrame));
    private static readonly MethodInfo Closed = AccessTools.Method(typeof(GuiManager), "OnGuiClosed");
    private static readonly MethodInfo ComposerWheel = AccessTools.Method(typeof(GuiComposer), nameof(GuiComposer.OnMouseWheel));
    private static readonly (MethodInfo Target, string StockCall, string Replacement)[] Dispatches =
    [
        (Render, nameof(GuiDialog.OnRenderGUI), nameof(RenderDialog)),
        (FinalizeFrame, nameof(GuiDialog.OnFinalizeFrame), nameof(FinalizeDialog)),
        (AccessTools.Method(typeof(GuiManager), nameof(GuiManager.OnMouseMove)), nameof(GuiDialog.ShouldReceiveMouseEvents), nameof(ReceivesMouse)),
        (AccessTools.Method(typeof(GuiManager), nameof(GuiManager.OnMouseDown)), nameof(GuiDialog.ShouldReceiveMouseEvents), nameof(ReceivesMouse)),
        (AccessTools.Method(typeof(GuiManager), nameof(GuiManager.OnMouseUp)), nameof(GuiDialog.ShouldReceiveMouseEvents), nameof(ReceivesMouse))
    ];

    internal static void Validate()
    {
        foreach (var (target, _, _) in Dispatches)
            _ = ReplaceDispatch(PatchProcessor.GetOriginalInstructions(target), target);
        _ = ScopeComposerWheel(PatchProcessor.GetOriginalInstructions(ComposerWheel));
        if (Closed?.GetMethodBody() == null) throw new InvalidOperationException("Stock GUI close dispatch changed.");
    }

    internal static void Install(Harmony harmony)
    {
        foreach (var (target, _, _) in Dispatches)
            harmony.Patch(target, prefix: target == Render ? Hook(nameof(Begin)) : null,
                transpiler: Hook(nameof(ReplaceDispatch)));
        harmony.Patch(Closed, postfix: Hook(nameof(Close)));
        harmony.Patch(ComposerWheel, prefix: Hook(nameof(AllowComposerWheel)), transpiler: Hook(nameof(ScopeComposerWheel)));
    }

    private static HarmonyMethod Hook(string name) => new(typeof(VrWorldDialogHooks), name);

    private static IEnumerable<CodeInstruction> ReplaceDispatch(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var binding = Dispatches.Single(entry => entry.Target == original);
        var call = AccessTools.Method(typeof(GuiDialog), binding.StockCall);
        var replacement = AccessTools.Method(typeof(VrWorldDialogHooks), binding.Replacement);
        var body = instructions.ToList();
        var dispatch = body.SingleOrDefault(instruction => instruction.Calls(call)) ??
            throw new InvalidOperationException($"Missing stock GUI dispatch: {original.Name} → {binding.StockCall}.");
        dispatch.opcode = OpCodes.Call;
        dispatch.operand = replacement;
        return body;
    }

    private static GameRenderSession? Session => MenuSettingsConsumerPatches.Routed ? RuntimeBootstrap.Current.Session : null;

    private static IEnumerable<CodeInstruction> ScopeComposerWheel(IEnumerable<CodeInstruction> instructions)
    {
        var call = AccessTools.Method(typeof(GuiElement), nameof(GuiElement.OnMouseWheel));
        var body = instructions.ToList();
        var dispatches = body.Where(instruction => instruction.Calls(call)).ToArray();
        if (dispatches.Length != 2) throw new InvalidOperationException("Stock composer wheel dispatch changed.");
        dispatches[1].opcode = OpCodes.Call;
        dispatches[1].operand = AccessTools.Method(typeof(MenuGuiPointer), nameof(MenuGuiPointer.WheelFallback));
        return body;
    }

    private static bool AllowComposerWheel(GuiComposer __instance, MouseWheelEventArgs __0) =>
        MenuGuiPointer.AllowComposerWheel(__instance, __0);

    private static void Begin(GuiManager __instance, float __0)
    {
        if (Session is { OpenXrEye: 0 } session && session.Graphics.UiScopeOpen)
            session.MenuPanels.UpdateWorldPointer(__instance, __0);
    }

    private static void RenderDialog(GuiDialog dialog, float delta)
    {
        if (Session is { OpenXrEye: >= 0, WorldGuiClient: { } client } session && session.Graphics.UiScopeOpen)
            session.MenuPanels.DispatchWorldDialog(session.OpenXrEye, client, dialog, delta);
        else dialog.OnRenderGUI(delta);
    }

    private static void FinalizeDialog(GuiDialog dialog, float delta)
    {
        if (Session is { OpenXrEye: >= 0, WorldGuiClient: { } client } session && session.MenuPanels.IsWorldDialog(dialog))
            VrDialogWorkspace.WithCanvas(client, () => dialog.OnFinalizeFrame(delta));
        else dialog.OnFinalizeFrame(delta);
    }

    private static bool ReceivesMouse(GuiDialog dialog) => MenuGuiPointer.ReceivesWorldMouse(dialog);

    private static void Close(GuiDialog __0) => Session?.CloseVrDialog(__0);
}
