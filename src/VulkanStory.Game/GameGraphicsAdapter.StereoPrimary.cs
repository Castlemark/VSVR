using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using Silk.NET.Vulkan;
using Vintagestory.Client.NoObf;
using Vintagestory.Client;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private const int DirectPrimary = -2;
    private readonly Queue<(int Mesh, int Program)> background = new();
    private long primarySerial;
    private enum PrimaryStage { Replay, Background, Terrain, Right, RightBodies, Rejected }
    private PrimaryStage primaryStage;
    private bool primaryReplay;
    internal bool PairedTerrainComplete => primaryStage == PrimaryStage.Terrain && RequireDevice().PrimaryPasses == primarySerial;
    internal bool ConsumedStereoTerrain => primaryStage == PrimaryStage.RightBodies && rightLiquidSelected;
    private int remainingPrimaryPools;

    private void ResetPrimaryPair(VulkanDevice renderer)
    {
        background.Clear();
        primaryStage = PrimaryStage.Replay;
        remainingPrimaryPools = 0;
        pendingTerrain.Clear();
        pendingEntities.Clear();
        scheduledBodies.Clear();
        renderer.ReserveEntityPrefix = false;
    }

    private bool CanRecordPrimaryPool(VulkanDevice renderer) =>
        primaryStage is (PrimaryStage.Background or PrimaryStage.Terrain) && background.Count > 0 &&
        renderer.PrimaryPasses == primarySerial && renderer.CanPairPrimary(chunkTarget);

    private TerrainEntry RecordPrimaryPool(GameRenderSession session, VulkanDevice renderer, TerrainEntry entry)
    {
        primaryStage = PrimaryStage.Terrain;
        if (++remainingPrimaryPools == 1 && session.CanPairEntityDepth) BeginStockBodies(session);
        int count = renderer.NativeTargetFormats(chunkTarget, chunkSlots)!.ColorFormats.Length;
        return entry with { Slots = chunkSlots, Cull = chunkCull, Blend = ChunkBlend(count) };
    }

    private void ConsumePrimaryPool(VulkanDevice renderer, TerrainEntry entry, int? program, bool normalCull)
    {
        if (primaryStage != PrimaryStage.Right || background.Count != 0 || renderer.PrimaryPasses != primarySerial ||
            entry.Slots != chunkSlots || entry.Cull != chunkCull || entry.Blend is not { } blend ||
            !blend.AsSpan().SequenceEqual(ChunkBlend(blend.Length)) || !rightLiquidSelected ||
            program != entry.Program || !ReferenceEquals(currentFramebuffer, platform!.FrameBuffers[0]) ||
            !chunkDepthWrite || !chunkDepthTest || !normalCull)
        {
            RejectPrimaryPair("terrain dispatch");
            return;
        }
        if (--remainingPrimaryPools != 0) return;
        primaryStage = PrimaryStage.RightBodies;
        if (xrWorkspaceCount == 1 && pendingEntities.Count != 0) renderer.StartRightPrefix();
        ReportOpaque("direct stereo primary: both eyes consumed stock terrain");
    }

    private bool BeginRightBody(VulkanDevice renderer)
    {
        if (primaryStage != PrimaryStage.RightBodies || renderer.PrimaryPasses != primarySerial) return false;
        // Any unused prefix slots must now remain empty, including for later eye-local draws.
        renderer.ReserveEntityPrefix = false;
        return true;
    }

    private bool BeginPrimaryClear(int target)
    {
        var renderer = RequireDevice();
        if (opaqueSession == null || !stockTerrain || primaryReplay) return false;
        if (renderer.TerrainEyeIndex == 1)
        {
            if (primaryStage == PrimaryStage.Replay || primaryStage == PrimaryStage.Background) return false;
            if (primaryStage != PrimaryStage.Terrain || target != platform!.FrameBuffers[0].FboId || Stated.ScissorEnabled)
            {
                RejectPrimaryPair("right clear changed");
                return false;
            }
            primaryStage = PrimaryStage.Right;
            renderer.PublishSplitPrimary(1);
            renderer.ReserveEntityPrefix = false;
            primarySerial = renderer.PrimaryPasses;
            return true;
        }
        if (primaryStage == PrimaryStage.Terrain)
        {
            RejectPrimaryPair("repeated primary clear");
            return false;
        }
        background.Clear();
        primaryStage = PrimaryStage.Replay;
        if (!renderer.CanPairPrimary(target) || Stated.ScissorEnabled || !Stated.DepthWrite) return false;
        int colors = FrameState.Ssao ? 4 : 2;
        if ((Stated.DrawBuffers(target) & ((1u << colors) - 1)) != (1u << colors) - 1) return false;
        for (int i = 0; i < colors; i++)
            if ((uint)Stated.SlotColorMask(i) != 15) return false;
        renderer.ClearBothPrimaryLayers = xrWorkspaceCount == 1;
        if (xrWorkspaceCount == 2)
        {
            renderer.ClearSplitPrimary(FrameState.MotionAttachment);
            primarySerial = renderer.PrimaryPasses;
            primaryStage = PrimaryStage.Background;
        }
        return false;
    }

    private void EndPrimaryClear()
    {
        var renderer = RequireDevice();
        if (!renderer.ClearBothPrimaryLayers) return;
        renderer.ClearBothPrimaryLayers = false;
        primarySerial = renderer.PrimaryPasses;
        primaryStage = PrimaryStage.Background;
    }

    private void RejectPrimaryPair(string reason)
    {
        primaryReplay = true;
        primaryStage = PrimaryStage.Rejected;
        ReportOpaque("direct primary order changed; withholding pair and using ordered replay: " + reason);
    }

    private bool ConsumeBackground(int mesh, int program)
    {
        if (primaryStage != PrimaryStage.Right) return false;
        if (!background.TryDequeue(out var draw) || draw != (mesh, program) ||
            RequireDevice().PrimaryPasses != primarySerial)
        {
            RejectPrimaryPair("background dispatch");
            return false;
        }
        return true;
    }

    private bool PairBackground(NativePassDescription pass, NativePipeline pipeline, int mesh,
        ReadOnlySpan<NativeTexture> textures, ReadOnlySpan<int> reads, bool follow)
    {
        var renderer = RequireDevice();
        if (primaryStage != PrimaryStage.Background || renderer.TerrainEyeIndex != 0) return false;
        if (!rightLiquidReady || !renderer.LiquidDepthReady || renderer.PrimaryPasses != primarySerial ||
            opaqueSession?.PrepareRightEntityView() != true ||
            !renderer.DrawStereoBackground(pass, pipeline, mesh, textures, reads, opaqueSession.RightWorld, follow))
        {
            primaryStage = PrimaryStage.Replay;
            return false;
        }
        renderer.PublishSplitPrimary(0);
        background.Enqueue((mesh, pipeline.ProgramId));
        RuntimeStats.drawCallsCount++;
        return true;
    }
}
