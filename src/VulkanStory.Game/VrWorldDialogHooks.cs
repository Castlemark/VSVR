using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal static class VrWorldDialogHooks
{
    private static readonly MethodInfo Render = Declared<GuiManager>(nameof(GuiManager.OnRenderFrameGUI), typeof(void), typeof(float));
    private static readonly MethodInfo FinalizeFrame = Declared<GuiManager>(nameof(GuiManager.OnFinalizeFrame), typeof(void), typeof(float));
    private static readonly MethodInfo Closed = Declared<GuiManager>("OnGuiClosed", typeof(void), typeof(GuiDialog));
    private static readonly MethodInfo ComposerWheel = Declared<GuiComposer>(nameof(GuiComposer.OnMouseWheel), typeof(void), typeof(MouseWheelEventArgs));
    private static readonly MethodInfo ElementWheel = Declared<GuiElement>(nameof(GuiElement.OnMouseWheel),
        typeof(void), typeof(ICoreClientAPI), typeof(MouseWheelEventArgs));
    private static readonly MethodInfo ElementHit = Declared<GuiElement>(nameof(GuiElement.IsPositionInside),
        typeof(bool), typeof(int), typeof(int));
    private static readonly MethodInfo Receives = Declared<GuiDialog>(nameof(GuiDialog.ShouldReceiveMouseEvents), typeof(bool));
    private static readonly (MethodInfo Target, MethodInfo StockCall, string Replacement)[] Dispatches =
    [
        (Render, Declared<GuiDialog>(nameof(GuiDialog.OnRenderGUI), typeof(void), typeof(float)), nameof(RenderDialog)),
        (FinalizeFrame, Declared<GuiDialog>(nameof(GuiDialog.OnFinalizeFrame), typeof(void), typeof(float)), nameof(FinalizeDialog)),
        (Declared<GuiManager>(nameof(GuiManager.OnMouseMove), typeof(void), typeof(MouseEvent)), Receives, nameof(ReceivesMouse)),
        (Declared<GuiManager>(nameof(GuiManager.OnMouseDown), typeof(void), typeof(MouseEvent)), Receives, nameof(ReceivesMouse)),
        (Declared<GuiManager>(nameof(GuiManager.OnMouseUp), typeof(void), typeof(MouseEvent)), Receives, nameof(ReceivesMouse))
    ];

    internal static IEnumerable<MethodInfo> ProfileTargets =>
        Dispatches.Select(binding => binding.Target).Append(Closed).Append(ComposerWheel);

    private static MethodInfo Declared<T>(string name, Type returns, params Type[] parameters) =>
        AccessTools.DeclaredMethod(typeof(T), name, parameters) is { IsStatic: false, ContainsGenericParameters: false } method &&
        method.ReturnType == returns && method.GetMethodBody() != null ? method :
        throw new MissingMethodException(typeof(T).FullName, name);

    internal static void Validate()
    {
        foreach (var (target, _, _) in Dispatches)
            _ = ReplaceDispatch(PatchProcessor.GetOriginalInstructions(target), target);
        _ = ScopeComposerWheel(PatchProcessor.GetOriginalInstructions(ComposerWheel));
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
        var replacement = AccessTools.Method(typeof(VrWorldDialogHooks), binding.Replacement);
        var body = instructions.ToList();
        var dispatch = body.SingleOrDefault(instruction => instruction.Calls(binding.StockCall)) ??
            throw new InvalidOperationException($"Missing stock GUI dispatch: {original.Name} → {binding.StockCall.Name}.");
        dispatch.opcode = OpCodes.Call;
        dispatch.operand = replacement;
        return body;
    }

    private static GameRenderSession? Session => MenuSettingsConsumerPatches.Routed ? RuntimeBootstrap.Current.Session : null;

    private static IEnumerable<CodeInstruction> ScopeComposerWheel(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        int[] calls = Enumerable.Range(0, body.Count).Where(i => body[i].Calls(ElementWheel)).ToArray();
        if (calls.Length != 2 || calls[0] < 6 || !body[calls[0] - 6].Calls(ElementHit) ||
            body[calls[0] - 5].opcode != OpCodes.Brfalse_S ||
            calls[1] < 5 || body[calls[1] - 5].opcode != OpCodes.Ldloca_S ||
            body[calls[1] - 4].operand is not MethodInfo { Name: "get_Current" } current ||
            current.ReturnType != typeof(GuiElement) ||
            !calls.All(i => body[i].opcode == OpCodes.Callvirt))
            throw new InvalidOperationException("Stock composer wheel hit and fallback dispatch changed.");
        var fallback = body[calls[1]];
        fallback.opcode = OpCodes.Call;
        fallback.operand = AccessTools.Method(typeof(MenuGuiPointer), nameof(MenuGuiPointer.WheelFallback));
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
        if (Session is { OpenXrEye: >= 0, WorldGuiClient: { } client } session)
            session.MenuPanels.FinalizeWorldDialog(client, dialog, delta);
        else dialog.OnFinalizeFrame(delta);
    }

    private static bool ReceivesMouse(GuiDialog dialog) => MenuGuiPointer.ReceivesWorldMouse(dialog);

    private static void Close(GuiDialog __0) => Session?.CloseVrDialog(__0);
}
