using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.API.MathTools;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal static class VrWorldDialogHooks
{
    private static readonly MethodInfo Render = Declared<GuiManager>(nameof(GuiManager.OnRenderFrameGUI), typeof(void), typeof(float));
    private static readonly MethodInfo FinalizeFrame = Declared<GuiManager>(nameof(GuiManager.OnFinalizeFrame), typeof(void), typeof(float));
    private static readonly MethodInfo Closed = Declared<GuiManager>("OnGuiClosed", typeof(void), typeof(GuiDialog));
    private static readonly MethodInfo Open = Declared<GuiDialog>(nameof(GuiDialog.TryOpen), typeof(bool), typeof(bool));
    private static readonly MethodInfo ItemDescription = Declared<GuiElementItemstackInfo>(
        nameof(GuiElementItemstackInfo.RenderInteractiveElements), typeof(void), typeof(float));
    [ThreadStatic] private static bool renderingStereoMouseTools;
    private static readonly MethodInfo GetPosition = Declared<GuiAPI>(nameof(GuiAPI.GetDialogPosition), typeof(Vec2i), typeof(string));
    private static readonly MethodInfo SetPosition = Declared<GuiAPI>(nameof(GuiAPI.SetDialogPosition), typeof(void), typeof(string), typeof(Vec2i));
    private static readonly AccessTools.FieldRef<GuiDialog, ICoreClientAPI> DialogApi =
        AccessTools.FieldRefAccess<GuiDialog, ICoreClientAPI>("capi");
    private static readonly MethodInfo ComposerWheel = Declared<GuiComposer>(nameof(GuiComposer.OnMouseWheel), typeof(void), typeof(MouseWheelEventArgs));
    private static readonly MethodInfo ElementWheel = Declared<GuiElement>(nameof(GuiElement.OnMouseWheel),
        typeof(void), typeof(ICoreClientAPI), typeof(MouseWheelEventArgs));
    private static readonly MethodInfo ElementHit = Declared<GuiElement>(nameof(GuiElement.IsPositionInside),
        typeof(bool), typeof(int), typeof(int));
    private static readonly MethodInfo Receives = Declared<GuiDialog>(nameof(GuiDialog.ShouldReceiveMouseEvents), typeof(bool));
    private static readonly MethodInfo TitleDown = Declared<GuiElementDialogTitleBar>(
        nameof(GuiElementDialogTitleBar.OnMouseDown), typeof(void), typeof(ICoreClientAPI), typeof(MouseEvent));
    private static readonly MethodInfo TitleMove = Declared<GuiElementDialogTitleBar>(
        nameof(GuiElementDialogTitleBar.OnMouseMove), typeof(void), typeof(ICoreClientAPI), typeof(MouseEvent));
    private static readonly AccessTools.FieldRef<GuiElementDialogTitleBar, GuiComposer> TitleComposer =
        AccessTools.FieldRefAccess<GuiElementDialogTitleBar, GuiComposer>("baseComposer");
    private static readonly AccessTools.FieldRef<GuiElementDialogTitleBar, bool> TitleMoving =
        AccessTools.FieldRefAccess<GuiElementDialogTitleBar, bool>("moving");
    private static readonly (MethodInfo Target, MethodInfo StockCall, string Replacement)[] Dispatches =
    [
        (Render, Declared<GuiDialog>(nameof(GuiDialog.OnRenderGUI), typeof(void), typeof(float)), nameof(RenderDialog)),
        (FinalizeFrame, Declared<GuiDialog>(nameof(GuiDialog.OnFinalizeFrame), typeof(void), typeof(float)), nameof(FinalizeDialog)),
        (Declared<GuiManager>(nameof(GuiManager.OnMouseMove), typeof(void), typeof(MouseEvent)), Receives, nameof(ReceivesMouse)),
        (Declared<GuiManager>(nameof(GuiManager.OnMouseDown), typeof(void), typeof(MouseEvent)), Receives, nameof(ReceivesMouse)),
        (Declared<GuiManager>(nameof(GuiManager.OnMouseUp), typeof(void), typeof(MouseEvent)), Receives, nameof(ReceivesMouse))
    ];

    internal static IEnumerable<MethodInfo> ProfileTargets =>
        Dispatches.Select(binding => binding.Target).Append(Closed).Append(ComposerWheel).Append(TitleDown).Append(TitleMove);

    private static MethodInfo Declared<T>(string name, Type returns, params Type[] parameters) =>
        AccessTools.DeclaredMethod(typeof(T), name, parameters) is { IsStatic: false, ContainsGenericParameters: false } method &&
        method.ReturnType == returns && method.GetMethodBody() != null ? method :
        throw new MissingMethodException(typeof(T).FullName, name);

    internal static void Validate()
    {
        foreach (var (target, _, _) in Dispatches)
            _ = ReplaceDispatch(PatchProcessor.GetOriginalInstructions(target), target);
        _ = ScopeComposerWheel(PatchProcessor.GetOriginalInstructions(ComposerWheel));
        _ = ScopeTitleDrag(PatchProcessor.GetOriginalInstructions(TitleDown), TitleDown);
        _ = ScopeTitleDrag(PatchProcessor.GetOriginalInstructions(TitleMove), TitleMove);
        var onOpened = Declared<GuiDialog>(nameof(GuiDialog.OnGuiOpened), typeof(void));
        if (PatchProcessor.GetOriginalInstructions(Open).Count(instruction => instruction.Calls(onOpened)) != 1)
            throw new InvalidOperationException("Stock dialog opening dispatch changed.");
    }

    internal static void Install(Harmony harmony)
    {
        foreach (var (target, _, _) in Dispatches)
            harmony.Patch(target, transpiler: Hook(nameof(ReplaceDispatch)));
        harmony.Patch(Render, postfix: Hook(nameof(CaptureRequestedHud)));
        harmony.Patch(Closed, postfix: Hook(nameof(Close)));
        harmony.Patch(Open, prefix: Hook(nameof(BeginOpen)), finalizer: Hook(nameof(EndOpen)));
        harmony.Patch(GetPosition, prefix: Hook(nameof(GetCanvasPosition)));
        harmony.Patch(SetPosition, prefix: Hook(nameof(SetCanvasPosition)));
        harmony.Patch(ItemDescription, prefix: Hook(nameof(ShowItemDescription)));
        harmony.Patch(ComposerWheel, prefix: Hook(nameof(AllowComposerWheel)), transpiler: Hook(nameof(ScopeComposerWheel)));
        harmony.Patch(TitleDown, transpiler: Hook(nameof(ScopeTitleDrag)));
        harmony.Patch(TitleMove, transpiler: Hook(nameof(ScopeTitleDrag)));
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

    private static IEnumerable<CodeInstruction> ScopeTitleDrag(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        bool down = original == TitleDown;
        var field = AccessTools.DeclaredField(typeof(GuiElementDialogTitleBar), down ? "movable" : "moving");
        var body = instructions.ToList();
        var check = body.Single(instruction => instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, field));
        check.opcode = OpCodes.Call;
        check.operand = AccessTools.DeclaredMethod(typeof(VrWorldDialogHooks), down ? nameof(CanStartTitleDrag) : nameof(IsTitleDragging));
        return body;
    }

    private static bool OwnsTitlePlacement(GuiElementDialogTitleBar title) =>
        Session is { OpenXrRunning: true } session &&
        session.MenuPanels.DialogWorkspace.OwnsPlacement(TitleComposer(title));

    private static bool CanStartTitleDrag(GuiElementDialogTitleBar title) =>
        title.Movable && !OwnsTitlePlacement(title);

    private static bool IsTitleDragging(GuiElementDialogTitleBar title)
    {
        ref bool moving = ref TitleMoving(title);
        if (moving && OwnsTitlePlacement(title)) moving = false;
        return moving;
    }

    private static void BeginOpen(GuiDialog __instance, out (Size2i Size, int Width, int Height, VrDialogWorkspace? Previous)? __state)
    {
        __state = null;
        if (Session is not { OpenXrRunning: true } session || __instance.IsOpened() ||
            __instance.DialogType != EnumDialogType.Dialog || DialogApi(__instance)?.World is not ClientMain client ||
            client.Platform is not ClientPlatformWindows platform || !session.Matches(platform)) return;
        // Stock callbacks may construct a fresh composer on every open. Build it on
        // the logical canvas initially so its first capture does not look like a resize.
        __state = session.MenuPanels.DialogWorkspace.EnterCanvas(client);
    }

    private static void EndOpen(GuiDialog __instance, Exception? __exception,
        (Size2i Size, int Width, int Height, VrDialogWorkspace? Previous)? __state)
    {
        if (__state is not { } state) return;
        var workspace = VrDialogWorkspace.ActiveCanvas!;
        VrDialogWorkspace.ExitCanvas(state);
        if (__exception == null) workspace.Open(__instance);
    }

    private static bool GetCanvasPosition(string __0, ref Vec2i? __result)
    {
        if (VrDialogWorkspace.ActiveCanvas is not { } workspace) return true;
        __result = workspace.GetPosition(__0);
        return false;
    }

    private static bool SetCanvasPosition(string __0, Vec2i? __1)
    {
        if (VrDialogWorkspace.ActiveCanvas is not { } workspace) return true;
        workspace.SetPosition(__0, __1);
        return false;
    }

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

    private static void RenderDialog(GuiDialog dialog, float delta)
    {
        if (Session is { OpenXrEye: >= 0, WorldGuiClient: { } client } session && session.Graphics.UiScopeOpen)
        {
            if (dialog is HudHotbar hotbar)
                session.MenuPanels.CaptureGameplayHotbar(session.OpenXrEye, session.RenderExtent, client, hotbar, delta);
            else if (dialog is HudElementInteractionHelp or HudElementBlockAndEntityInfo)
                session.CaptureGameplayAimPrompt(client, dialog, delta);
            else if (dialog is HudDialogChat chat && chat.DialogType == EnumDialogType.HUD)
                session.MenuPanels.CapturePassiveChat(session.OpenXrEye, session.RenderExtent, client, chat, delta);
            else if (dialog is HudStatbar statbar)
            {
                if (session.OpenXrEye == 0) session.UpdateSurvivalMeterFixture(statbar);
                session.MenuPanels.CaptureGameplaySurvivalMeters(session.OpenXrEye, session.RenderExtent, statbar, delta);
            }
            else if (dialog is Vintagestory.GameContent.GuiDialogWorldMap { DialogType: EnumDialogType.HUD } minimap)
            {
                if (session.OpenXrEye == 0)
                    session.MenuPanels.ObserveGameplayMinimap(session.RenderExtent, client, minimap, delta);
            }
            else if (dialog is HudMouseTools mouseTools)
            {
                // Filter the description draw without changing the stock hover or carried item.
                bool previous = renderingStereoMouseTools;
                renderingStereoMouseTools = true;
                try { mouseTools.OnRenderGUI(delta); }
                finally { renderingStereoMouseTools = previous; }
            }
            else session.MenuPanels.DispatchWorldDialog(session.OpenXrEye, client, dialog, delta);
        }
        else dialog.OnRenderGUI(delta);
    }

    private static bool ShowItemDescription(GuiElementItemstackInfo __instance) =>
        !renderingStereoMouseTools || __instance.GetSlot()?.Inventory?.ClassName != "hotbar";

    private static void CaptureRequestedHud()
    {
        if (Session is { OpenXrEye: 0, WorldGuiClient: not null } session && session.Graphics.UiScopeOpen)
            session.CaptureRequestedGameplayMinimap();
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
