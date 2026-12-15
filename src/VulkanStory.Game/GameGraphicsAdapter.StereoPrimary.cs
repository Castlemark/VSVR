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
    private bool primaryReady, pairedTerrain, rightPrimary, primaryInvalid, primaryReplay;
    internal bool PairedTerrainComplete => pairedTerrain && !primaryInvalid && RequireDevice().PrimaryPasses == primarySerial;
    private readonly Queue<(uint Slots, CullModeFlags Cull, AttachmentBlend[] Blend)> pairedPools = new();

    private void ResetPrimaryPair()
    {
        background.Clear();
        primaryReady = pairedTerrain = rightPrimary = primaryInvalid = false;
        pairedPools.Clear();
    }

    private bool BeginPrimaryClear(int target)
    {
        var renderer = RequireDevice();
        if (opaqueSession == null || !stockTerrain || primaryReplay) return false;
        if (renderer.TerrainEyeIndex == 1)
        {
            if (!pairedTerrain) return false;
            if (rightPrimary || target != platform!.FrameBuffers[0].FboId || Stated.ScissorEnabled)
            {
                RejectPrimaryPair("right clear changed");
                return false;
            }
            rightPrimary = true;
            renderer.ReserveEntityPrefix = false;
            primarySerial = renderer.PrimaryPasses;
            return true;
        }
        if (pairedTerrain) RejectPrimaryPair("repeated primary clear");
        background.Clear();
        primaryReady = false;
        if (!renderer.CanPairPrimary(target) || Stated.ScissorEnabled || !Stated.DepthWrite) return false;
        int colors = FrameState.Ssao ? 4 : 2;
        if ((Stated.DrawBuffers(target) & ((1u << colors) - 1)) != (1u << colors) - 1) return false;
        for (int i = 0; i < colors; i++)
            if ((uint)Stated.SlotColorMask(i) != 15) return false;
        renderer.ClearBothPrimaryLayers = true;
        return false;
    }

    private void EndPrimaryClear()
    {
        var renderer = RequireDevice();
        if (!renderer.ClearBothPrimaryLayers) return;
        renderer.ClearBothPrimaryLayers = false;
        primarySerial = renderer.PrimaryPasses;
        primaryReady = true;
    }

    private void RejectPrimaryPair(string reason)
    {
        primaryReplay = primaryInvalid = true;
        primaryReady = false;
        ReportOpaque("direct primary order changed; withholding pair and using ordered replay: " + reason);
    }

    private bool ConsumeBackground(int mesh, int program)
    {
        if (!rightPrimary || pairedPools.Count == 0) return false;
        if (!background.TryDequeue(out var draw) || draw != (mesh, program) ||
            RequireDevice().PrimaryPasses != primarySerial)
        {
            RejectPrimaryPair("background dispatch");
            return false;
        }
        return true;
    }

    private void PairBackground(NativePassDescription pass, NativePipeline pipeline, int mesh,
        ReadOnlySpan<NativeTexture> textures, ReadOnlySpan<int> reads, bool sky, bool follow)
    {
        var renderer = RequireDevice();
        if (!primaryReady || pairedTerrain || renderer.TerrainEyeIndex != 0) return;
        if (renderer.PrimaryPasses != primarySerial + 1 || opaqueSession?.PrepareRightEntityView() != true ||
            !renderer.DrawRightBackground(pass, pipeline, mesh, textures, reads, opaqueSession.RightWorld, sky, follow))
        {
            primaryReady = false;
            return;
        }
        primarySerial = renderer.PrimaryPasses;
        background.Enqueue((mesh, pipeline.ProgramId));
        RuntimeStats.drawCallsCount++;
    }
}
