using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal readonly record struct VrShelfItemDepth(float CenterZ, float HalfSpan);

internal sealed class VrShelfItemBounds(Vector3[] vertices)
{
    private static readonly ConditionalWeakTable<MultiTextureMeshRef, VrShelfItemBounds> Bounds = new();
    private sealed record DepthRange(Vector3 Axis, float Center, float HalfSpan);
    private DepthRange? latestDepthRange;
    private static readonly MethodInfo Upload = AccessTools.DeclaredMethod(typeof(RenderAPIBase),
        nameof(IRenderAPI.UploadMultiTextureMesh), [typeof(MeshData)]);
    private static readonly (MethodInfo Method, int Calls)[] Producers =
    [
        (Producer("TesselateBlocks_Pre", []), 1),
        (Producer("TesselateBlocksForInventory", [typeof(IList<Block>), typeof(int), typeof(int)]), 1),
        (Producer("FinishInventoryMeshes", [typeof(MeshData[]), typeof(int)]), 1),
        (Producer("TesselateItems_Pre", [typeof(IList<Item>)]), 1),
        (Producer("TesselateItems", [typeof(IList<Item>), typeof(int), typeof(int)]), 2),
    ];

    private static MethodInfo Producer(string name, Type[] args) =>
        AccessTools.DeclaredMethod(typeof(ShapeTesselatorManager), name, args);

    internal static void Validate()
    {
        foreach (var (method, calls) in Producers)
            if (Upload == null || method?.GetMethodBody() == null ||
                PatchProcessor.GetOriginalInstructions(method).Count(i => i.Calls(Upload)) != calls)
                throw new InvalidOperationException("Stock inventory model upload profile changed.");
    }

    internal static void Install(Harmony harmony)
    {
        foreach (var (method, _) in Producers)
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(VrShelfItemBounds), nameof(Transpile)));
    }

    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var body = instructions.ToList();
        if (body.Count(i => i.Calls(Upload)) != Producers.Single(p => p.Method == original).Calls)
            throw new InvalidOperationException("Incoming inventory model upload profile changed.");
        foreach (var instruction in body)
        {
            if (instruction.Calls(Upload))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.DeclaredMethod(typeof(VrShelfItemBounds), nameof(UploadWithBounds));
            }
        }
        return body;
    }

    private static MultiTextureMeshRef UploadWithBounds(RenderAPIBase render, MeshData data)
    {
        var bounds = RuntimeBootstrap.CapturesVrGuiMeshBounds ? FromMesh(data) : null;
        var mesh = render.UploadMultiTextureMesh(data);
        if (bounds != null) Bounds.Add(mesh, bounds);
        return mesh;
    }

    internal static VrShelfItemBounds? FromMesh(MeshData data)
    {
        // Stock multipart uploads split these indexed faces by texture.
        if (data.XyzOffset != 0 || data.IndicesOffset != 0 || data.xyz is not { } xyz ||
            data.Indices is not { } indices || data.IndicesCount <= 0 ||
            data.IndicesCount > indices.Length || data.VerticesCount <= 0 || data.VerticesCount > xyz.Length / 3)
            return null;
        var points = new HashSet<Vector3>();
        foreach (int index in indices.AsSpan(0, data.IndicesCount))
        {
            if ((uint)index >= (uint)data.VerticesCount) return null;
            int i = index * 3;
            var p = new Vector3(xyz[i], xyz[i + 1], xyz[i + 2]);
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) return null;
            points.Add(p);
        }
        return new([.. points]);
    }

    internal static VrShelfItemDepth? ViewDepth(MultiTextureMeshRef mesh, Matrix4x4 modelView) =>
        Bounds.TryGetValue(mesh, out var bounds) && bounds.TryViewDepth(modelView, out var depth) ? depth : null;

    internal bool TryViewDepth(Matrix4x4 modelView, out VrShelfItemDepth depth)
    {
        var z = new Vector3(modelView.M13, modelView.M23, modelView.M33);
        var range = latestDepthRange;
        if (range == null || range.Axis != z)
        {
            // Rotated box corners can extend beyond the drawn faces and
            // skew the apparent center. Translation is the only term that
            // changes between equally oriented/scaled slots.
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            foreach (var vertex in vertices)
            {
                float d = Vector3.Dot(vertex, z);
                min = Math.Min(min, d);
                max = Math.Max(max, d);
            }
            range = new(z, (min + max) * .5f, (max - min) * .5f);
            latestDepthRange = range;
        }
        depth = new(range.Center + modelView.M43, range.HalfSpan);
        return float.IsFinite(depth.CenterZ) && float.IsFinite(depth.HalfSpan);
    }
}
