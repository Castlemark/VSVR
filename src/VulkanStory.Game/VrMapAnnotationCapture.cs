using System.Numerics;
using System.Runtime.InteropServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal static class VrMapAnnotationCapture
{
    internal readonly record struct Icon(int Image, Matrix4x4 RasterModel, Vector4 Color, bool PlayerArrow);
    [ThreadStatic] private static Action<Icon>? emitIcon;
    [ThreadStatic] private static Icon? waypoint;
    [ThreadStatic] private static GuiElementMap? markerMap;
    [ThreadStatic] private static bool waypointDraw;
    [ThreadStatic] private static GuiElementHoverText? tooltip;
    [ThreadStatic] private static Func<Action>? beginTooltip;
    [ThreadStatic] private static Action<Vector4>? emitTooltipBounds;
    [ThreadStatic] private static bool capturingTooltip;

    internal static void Render(Action draw, Action<Icon> icon, GuiElementHoverText? hover = null,
        Func<Action>? splitTooltip = null, Action<Vector4>? tooltipBounds = null)
    {
        (emitIcon, tooltip, beginTooltip, emitTooltipBounds) = (icon, hover, splitTooltip, tooltipBounds);
        try { draw(); }
        finally { (emitIcon, tooltip, beginTooltip, emitTooltipBounds) = (null, null, null, null); }
    }

    internal static void Install(Harmony harmony)
    {
        foreach (var type in new[] { typeof(PlayerMapLayer), typeof(WaypointMapComponent) })
            harmony.Patch(AccessTools.DeclaredMethod(type, "Render", [typeof(GuiElementMap), typeof(float)]),
                prefix: new HarmonyMethod(typeof(VrMapAnnotationCapture), nameof(BeforeMarkers)),
                finalizer: new HarmonyMethod(typeof(VrMapAnnotationCapture), nameof(AfterMarkers)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(GuiElementHoverText), nameof(GuiElement.RenderInteractiveElements)),
            prefix: new HarmonyMethod(typeof(VrMapAnnotationCapture), nameof(BeforeTooltip)),
            transpiler: new HarmonyMethod(typeof(VrMapAnnotationCapture), nameof(TooltipDraw)),
            finalizer: new HarmonyMethod(typeof(VrMapAnnotationCapture), nameof(AfterTooltip)));
    }

    private static void BeforeMarkers(object __instance, GuiElementMap __0, out bool __state)
    {
        __state = emitIcon != null;
        if (!__state) return;
        markerMap = __0;
        waypointDraw = __instance is WaypointMapComponent;
    }

    private static void AfterMarkers(bool __state, Exception? __exception)
    {
        if (!__state) return;
        var icon = waypoint;
        (markerMap, waypoint, waypointDraw) = (null, null, false);
        // The last waypoint draw is the colored icon; the other is its stock drop shadow.
        if (__exception == null && icon is { } badge) emitIcon!(badge);
    }

    private static void BeforeTooltip(GuiElementHoverText __instance, out Action? __state)
    {
        __state = ReferenceEquals(tooltip, __instance) ? beginTooltip!() : null;
        if (__state != null) capturingTooltip = true;
    }

    private static void AfterTooltip(Action? __state)
    {
        if (__state == null) return;
        capturingTooltip = false;
        __state();
    }

    private static IEnumerable<CodeInstruction> TooltipDraw(IEnumerable<CodeInstruction> instructions)
    {
        var target = AccessTools.Method(typeof(IRenderAPI), nameof(IRenderAPI.Render2DTexture),
            [typeof(int), typeof(float), typeof(float), typeof(float), typeof(float), typeof(float), typeof(Vec4f)]);
        var code = instructions.ToList();
        var draws = code.Where(instruction => instruction.Calls(target)).ToArray();
        if (draws.Length != 1) throw new InvalidOperationException("Stock map tooltip background draw changed.");
        draws[0].opcode = System.Reflection.Emit.OpCodes.Call;
        draws[0].operand = AccessTools.DeclaredMethod(typeof(VrMapAnnotationCapture), nameof(DrawTooltipBackground));
        return code;
    }

    private static void DrawTooltipBackground(IRenderAPI render, int texture, float x, float y, float width, float height,
        float z, Vec4f color)
    {
        if (capturingTooltip) emitTooltipBounds!(new(x, y, x + width, y + height));
        render.Render2DTexture(texture, x, y, width, height, z, color);
    }

    internal static bool TryRecord(GameGraphicsAdapter graphics, VulkanDevice device)
    {
        if (markerMap is not { } map) return false;
        int program = graphics.StatedProgram;
        int image = graphics.Stated.TextureAt(0);
        if (image <= 0 ||
            !device.TryReadGlUniform(program, device.GetUniformLocation(program, "modelViewMatrix"), out var m) || m.Length != 16 ||
            !device.TryReadGlUniform(program, device.GetUniformLocation(program, "rgbaIn"), out var c) || c.Length != 4 ||
            !Matrix4x4.Invert(MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(map.Api.Render.CurrentModelviewMatrix.AsSpan())),
                out var inverse))
            throw new InvalidOperationException("Could not capture the stock map icon texture or transform.");
        var model = new Matrix4x4((float)m[0], (float)m[1], 0, 0, (float)m[4], (float)m[5], 0, 0,
            0, 0, 1, 0, (float)m[12], (float)m[13], (float)m[14], 1) * inverse;
        var icon = new Icon(image, model, new((float)c[0], (float)c[1], (float)c[2], (float)c[3]), !waypointDraw);
        if (waypointDraw) waypoint = icon;
        else emitIcon!(icon);
        return true;
    }
}
