using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal static class VrShelfItemDraw
{
    [ThreadStatic] internal static GameGraphicsAdapter? Capture;

    private static MethodInfo Target => AccessTools.DeclaredMethod(typeof(InventoryItemRenderer), "RenderItemstackToGui",
        [typeof(Vintagestory.API.Common.ItemSlot), typeof(double), typeof(double), typeof(double), typeof(float),
            typeof(int), typeof(float), typeof(bool), typeof(bool), typeof(bool)]);
    private static MethodInfo Draw => AccessTools.Method(typeof(RenderAPIBase), nameof(IRenderAPI.RenderMultiTextureMesh),
        [typeof(MultiTextureMeshRef), typeof(string), typeof(int)]);
    private static MethodInfo StackCount => AccessTools.Method(typeof(ClientMain), "Render2DLoadedTexture",
        [typeof(LoadedTexture), typeof(float), typeof(float), typeof(float), typeof(Vec4f)]);
    private static FieldInfo Game => AccessTools.DeclaredField(typeof(InventoryItemRenderer), "game");
    private static FieldInfo Model => AccessTools.DeclaredField(typeof(InventoryItemRenderer), "modelMat");

    internal static void Validate()
    {
        if (Target?.GetMethodBody() == null || Draw == null || StackCount == null || Game?.FieldType != typeof(ClientMain) ||
            Model?.FieldType != typeof(Matrixf) ||
            !MatchesStockCalls(PatchProcessor.GetOriginalInstructions(Target)))
            throw new InvalidOperationException("Stock GUI item mesh draw profile changed.");
        VrShelfItemBounds.Validate();
    }

    internal static void Install(Harmony harmony)
    {
        VrShelfItemBounds.Install(harmony);
        harmony.Patch(Target, transpiler: new HarmonyMethod(typeof(VrShelfItemDraw), nameof(Transpile)));
    }

    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        if (!MatchesStockCalls(body))
            throw new InvalidOperationException("Incoming GUI item mesh draw profile changed.");
        foreach (var instruction in body)
        {
            if (instruction.Calls(Draw))
            {
                var loadOwner = new CodeInstruction(OpCodes.Ldarg_0);
                loadOwner.labels.AddRange(instruction.labels);
                instruction.labels.Clear();
                loadOwner.blocks.AddRange(instruction.blocks.Where(b => b.blockType != ExceptionBlockType.EndExceptionBlock));
                instruction.blocks.RemoveAll(b => b.blockType != ExceptionBlockType.EndExceptionBlock);
                yield return loadOwner;
                yield return new CodeInstruction(OpCodes.Ldfld, Game);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldfld, Model);
                yield return new CodeInstruction(OpCodes.Ldarg_2);
                yield return new CodeInstruction(OpCodes.Ldarg_3);
                yield return new CodeInstruction(OpCodes.Ldarg_S, (byte)4);
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.DeclaredMethod(typeof(VrShelfItemDraw), nameof(DrawStockMesh));
            }
            else if (instruction.Calls(StackCount))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.DeclaredMethod(typeof(VrShelfItemDraw), nameof(DrawStackCount));
            }
            yield return instruction;
        }
    }

    private static bool MatchesStockCalls(IEnumerable<CodeInstruction> body) =>
        body.Count(i => i.Calls(Draw)) == 1 && body.Count(i => i.Calls(StackCount)) == 1;

    private static void DrawStockMesh(IRenderAPI render, MultiTextureMeshRef mesh, string sampler, int unit,
        ClientMain game, Matrixf model, double x, double y, double z)
    {
        var capture = Capture;
        if (GameGraphicsAdapter.HotbarItemCapture is { HotbarDrawingSlot: not null } hotbar)
        {
            var view = MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(game.CurrentModelViewMatrix.AsSpan()));
            var position = Vector3.Transform(new Vector3((float)x, (float)y, (float)z), view);
            var meshView = MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(model.Values.AsSpan()));
            var bounds = VrShelfItemBounds.ViewDepth(mesh, meshView, equipment: false);
            bool stereo = hotbar.TryBeginHotbarMesh(game.CurrentProjectionMatrix, position, bounds);
            try { render.RenderMultiTextureMesh(mesh, sampler, unit); }
            finally { if (stereo) hotbar.EndHotbarMesh(); }
            return;
        }
        if (capture?.SeparatesGridItems != true)
        {
            render.RenderMultiTextureMesh(mesh, sampler, unit);
            return;
        }
        // The stock getters share one scratch array.
        var modelView = MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(game.CurrentModelViewMatrix.AsSpan()));
        var pivot = Vector3.Transform(new Vector3((float)x, (float)y, (float)z), modelView);
        // By this call stock has already left-multiplied its GUI model matrix by the view.
        var itemModelView = MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(model.Values.AsSpan()));
        bool equipment = capture.ProjectsEquipmentItems;
        var depth = VrShelfItemBounds.ViewDepth(mesh, itemModelView, equipment);
        Matrix4x4? turn = null;
        if (equipment && depth is { } stockDepth && capture.SupportsEquipmentTurn)
        {
            var rotation = EquipmentTurn(pivot with { Z = stockDepth.CenterZ }, capture.ShelfCaptureSeconds);
            if (VrShelfItemBounds.ViewDepth(mesh, itemModelView * rotation, equipment, cache: false) is { } rotatedDepth)
            {
                turn = rotation;
                depth = rotatedDepth;
            }
        }
        bool projected = capture.BeginStereoItem(game.CurrentProjectionMatrix, pivot, depth, turn, modelView);
        if (!projected) capture.RefuseGridItemProjection();
        try { render.RenderMultiTextureMesh(mesh, sampler, unit); }
        finally { if (projected) capture.EndStereoItem(); }
    }

    internal static Matrix4x4 EquipmentTurn(Vector3 center, double seconds)
    {
        const double turnSeconds = 60;
        float angle = (float)(seconds % turnSeconds * (Math.Tau / turnSeconds));
        return Matrix4x4.CreateRotationY(angle, center);
    }

    internal readonly struct DecorationScope : IDisposable
    {
        private readonly GameGraphicsAdapter? capture;
        private readonly bool previous;

        public DecorationScope()
        {
            capture = Capture;
            previous = capture?.StereoGridDecoration == true;
            if (capture != null) capture.StereoGridDecoration = true;
        }

        public void Dispose()
        {
            if (capture != null) capture.StereoGridDecoration = previous;
        }
    }

    private static void DrawStackCount(ClientMain game, LoadedTexture texture, float x, float y, float z, Vec4f color)
    {
        using var scope = new DecorationScope();
        game.Render2DLoadedTexture(texture, x, y, z, color);
    }
}
