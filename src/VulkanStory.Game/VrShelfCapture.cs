using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using ItemSlot = Vintagestory.API.Common.ItemSlot;

namespace VulkanStory.Game;

internal static class VrShelfCapture
{
    internal static bool IsGrid(GuiElement element) =>
        element.GetType() == typeof(GuiElementItemSlotGrid) ||
        element.GetType() == typeof(GuiElementItemSlotGridExcl);

    internal static bool IsEquipmentGrid(GuiElementItemSlotGridBase grid) =>
        grid.renderedSlots.Values.Any(slot => slot is Vintagestory.API.Common.ItemSlotCharacter);

    internal static bool IsChild(GuiElement element, GuiElementItemSlotGridBase grid)
    {
        for (var bounds = element.Bounds.ParentBounds; bounds != null; bounds = bounds.ParentBounds)
            if (ReferenceEquals(bounds, grid.Bounds)) return true;
        return false;
    }

    internal static void Render(Action draw, Func<GuiElementItemSlotGridBase, bool> start, Action finish) =>
        VrDrawCapture<GuiElementItemSlotGridBase>.Render(draw, start, finish);

    private static MethodInfo Draw => AccessTools.DeclaredMethod(typeof(GuiElementItemSlotGridBase),
        nameof(GuiElement.RenderInteractiveElements), [typeof(float)]);
    private static MethodInfo DrawItem => AccessTools.Method(typeof(IRenderAPI), nameof(IRenderAPI.RenderItemstackToGui),
        [typeof(ItemSlot), typeof(double), typeof(double), typeof(double), typeof(float),
            typeof(int), typeof(float), typeof(bool), typeof(bool), typeof(bool)]);
    private static MethodInfo TextureRect => AccessTools.Method(typeof(IRenderAPI), nameof(IRenderAPI.Render2DTexturePremultipliedAlpha),
        [typeof(int), typeof(float), typeof(float), typeof(float), typeof(float), typeof(float), typeof(Vec4f)]);
    private static MethodInfo TextureBounds => AccessTools.Method(typeof(IRenderAPI), nameof(IRenderAPI.Render2DTexturePremultipliedAlpha),
        [typeof(int), typeof(ElementBounds), typeof(float), typeof(Vec4f)]);

    internal static void Validate()
    {
        if (Draw?.GetMethodBody() == null || DrawItem == null || TextureRect == null || TextureBounds == null ||
            !FindGridDraws(PatchProcessor.GetOriginalInstructions(Draw), out _, out _, out _))
            throw new InvalidOperationException("Stock slot grid rendering profile changed.");
        VrShelfItemDraw.Validate();
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(Draw, prefix: new HarmonyMethod(typeof(VrShelfCapture), nameof(BeforeDraw)),
            transpiler: new HarmonyMethod(typeof(VrShelfCapture), nameof(Transpile)),
            finalizer: new HarmonyMethod(typeof(VrShelfCapture), nameof(AfterDraw)));
        VrShelfItemDraw.Install(harmony);
    }

    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        if (!FindGridDraws(body, out var item, out var crossedOut, out var quantity))
            throw new InvalidOperationException("Incoming slot decoration draw profile changed.");
        item!.opcode = crossedOut!.opcode = quantity!.opcode = OpCodes.Call;
        item.operand = AccessTools.DeclaredMethod(typeof(VrShelfCapture), nameof(DrawGridItem));
        crossedOut.operand = AccessTools.DeclaredMethod(typeof(VrShelfCapture), nameof(DrawCrossedOut));
        quantity.operand = AccessTools.DeclaredMethod(typeof(VrShelfCapture), nameof(DrawQuantity));
        return body;
    }

    // Both styles of overlay come after the one stock item call. The same
    // overloads before it draw the slot background and hover highlight.
    private static bool FindGridDraws(IEnumerable<CodeInstruction> body,
        out CodeInstruction? item, out CodeInstruction? crossedOut, out CodeInstruction? quantity)
    {
        item = crossedOut = quantity = null;
        foreach (var instruction in body)
        {
            if (instruction.Calls(DrawItem))
            {
                if (item != null) return false;
                item = instruction;
            }
            else if (item != null && instruction.Calls(TextureRect))
            {
                if (crossedOut != null || quantity != null) return false;
                crossedOut = instruction;
            }
            else if (item != null && instruction.Calls(TextureBounds))
            {
                if (crossedOut == null || quantity != null) return false;
                quantity = instruction;
            }
        }
        return quantity != null;
    }

    private static void DrawGridItem(IRenderAPI render, ItemSlot slot, double x, double y, double z, float size,
        int color, float dt, bool shading, bool rotate, bool stackSize)
    {
        var capture = VrShelfItemDraw.Capture;
        var hotbar = GameGraphicsAdapter.HotbarItemCapture;
        var previousSlot = hotbar?.HotbarDrawingSlot;
        bool previous = capture?.InsideGridItemCall == true;
        if (capture != null) capture.InsideGridItemCall = true;
        if (hotbar != null) hotbar.HotbarDrawingSlot = slot;
        try { render.RenderItemstackToGui(slot, x, y, z, size, color, dt, shading, hotbar == null && rotate, stackSize); }
        finally
        {
            if (hotbar != null) hotbar.HotbarDrawingSlot = previousSlot;
            if (capture != null) capture.InsideGridItemCall = previous;
        }
    }

    private static void DrawCrossedOut(IRenderAPI render, int texture, float x, float y, float width, float height, float z, Vec4f color)
    {
        using var scope = new VrShelfItemDraw.DecorationScope();
        render.Render2DTexturePremultipliedAlpha(texture, x, y, width, height, z, color);
    }

    private static void DrawQuantity(IRenderAPI render, int texture, ElementBounds bounds, float z, Vec4f color)
    {
        using var scope = new VrShelfItemDraw.DecorationScope();
        render.Render2DTexturePremultipliedAlpha(texture, bounds, z, color);
    }

    private static void BeforeDraw(GuiElementItemSlotGridBase __instance, out bool __state) =>
        __state = VrDrawCapture<GuiElementItemSlotGridBase>.Begin is { } begin && IsGrid(__instance) && begin(__instance);

    private static void AfterDraw(bool __state)
    {
        if (__state) VrDrawCapture<GuiElementItemSlotGridBase>.End!();
    }
}
