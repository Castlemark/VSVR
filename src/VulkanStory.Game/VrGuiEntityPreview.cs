using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Vintagestory.API.Common.Entities;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal static class VrGuiEntityPreview
{
    [ThreadStatic] private static Func<float, float, GameGraphicsAdapter?>? begin;
    [ThreadStatic] private static Action? end;

    private static MethodInfo Draw => AccessTools.DeclaredMethod(typeof(InventoryItemRenderer), "RenderEntityToGui",
        [typeof(float), typeof(Entity), typeof(double), typeof(double), typeof(double), typeof(float), typeof(float), typeof(int)]);

    internal static void Render(Action draw, Func<float, float, GameGraphicsAdapter?> start, Action finish)
    {
        var previous = (begin, end);
        (begin, end) = (start, finish);
        try { draw(); }
        finally { (begin, end) = previous; }
    }

    internal static void Validate()
    {
        if (Draw?.GetMethodBody() == null ||
            AccessTools.DeclaredField(typeof(InventoryItemRenderer), "game")?.FieldType != typeof(ClientMain))
            throw new InvalidOperationException("Stock GUI entity preview profile changed.");
    }

    internal static void Install(Harmony harmony) =>
        harmony.Patch(Draw, prefix: new HarmonyMethod(typeof(VrGuiEntityPreview), nameof(BeforeDraw)),
            finalizer: new HarmonyMethod(typeof(VrGuiEntityPreview), nameof(AfterDraw)));

    private static void BeforeDraw(ClientMain ___game, double posX, double posY, double posZ, float size,
        out (GameGraphicsAdapter? Capture, bool Projected) __state)
    {
        __state = default;
        if (begin is not { } start) return;
        var modelView = MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(___game.CurrentModelViewMatrix.AsSpan()));
        var pivot = PreviewPivot(modelView, (float)posX, (float)posY, (float)posZ, size);
        if (start(pivot.X, pivot.Y) is not { } capture) return;
        __state.Capture = capture;
        __state.Projected = capture.BeginStereoItem(___game.CurrentProjectionMatrix, pivot);
    }

    // Stock entity renderers center the model at X + size with feet at
    // Y + 2 * size. Use mid-body, including any caller-applied GUI tilt.
    internal static Vector3 PreviewPivot(Matrix4x4 modelView, float x, float y, float z, float size) =>
        Vector3.Transform(new Vector3(x + size, y + size, z), modelView);

    private static void AfterDraw((GameGraphicsAdapter? Capture, bool Projected) __state)
    {
        if (__state.Capture is not { } capture) return;
        try { if (__state.Projected) capture.EndStereoItem(); }
        finally { end!(); }
    }
}
