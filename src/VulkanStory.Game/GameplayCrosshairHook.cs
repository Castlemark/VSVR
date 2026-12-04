using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal static class GameplayCrosshairHook
{
    private static readonly MethodInfo DrawAim = AccessTools.DeclaredMethod(typeof(SystemRenderAim), "DrawAim", [typeof(ClientMain)]);
    private static readonly MethodInfo DrawTexture = AccessTools.DeclaredMethod(typeof(ClientMain), nameof(ClientMain.Render2DTexture),
        [typeof(int), typeof(float), typeof(float), typeof(float), typeof(float), typeof(float), typeof(Vec4f)]);

    internal static void Validate() => _ = FindDraw(PatchProcessor.GetOriginalInstructions(DrawAim));

    internal static void Install(Harmony harmony) =>
        harmony.Patch(DrawAim, transpiler: new HarmonyMethod(typeof(GameplayCrosshairHook), nameof(RouteDraw)));

    private static CodeInstruction FindDraw(IEnumerable<CodeInstruction> body) =>
        body.SingleOrDefault(instruction => instruction.Calls(DrawTexture)) ??
        throw new InvalidOperationException("The stock reticle texture draw changed.");

    private static IEnumerable<CodeInstruction> RouteDraw(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        var draw = FindDraw(body);
        draw.opcode = OpCodes.Call;
        draw.operand = AccessTools.DeclaredMethod(typeof(GameplayCrosshairHook), nameof(Draw));
        return body;
    }

    private static void Draw(ClientMain client, int texture, float x, float y, float width, float height, float z, Vec4f? color)
    {
        // Keep the stock renderer's visibility gates and neutral/hostile artwork.
        // In desktop mode call the exact stock draw, without touching its inputs.
        if (OpenXrFramePolicy.TryEyeSession(out var session))
            session.CaptureGameplayCrosshair(client, texture, width, height);
        else
            client.Render2DTexture(texture, x, y, width, height, z, color);
    }
}
