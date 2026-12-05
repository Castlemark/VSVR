using System.Diagnostics;
using Vintagestory.API.Client;
using VulkanStory.Contracts;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private readonly List<FrameBufferRef> shelfLayers = [];
    private int shelfLayerCount;
    internal double ShelfCaptureSeconds { get; private set; }

    internal void BeginShelfLayers((int Width, int Height) extent, bool freezeEquipmentTurn)
    {
        shelfLayerCount = 0;
        stereoShelfCount = 0;
        ShelfCaptureSeconds = freezeEquipmentTurn ? 0 : (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        if (shelfLayers.Count > 0 && (shelfLayers[0].Width, shelfLayers[0].Height) != extent)
            ReleaseShelfLayers();
    }

    internal void ReleaseShelfLayers()
    {
        foreach (var target in shelfLayers)
            DisposeFramebufferCore(RequireLifecycleDevice(), target, disposeTextures: true);
        shelfLayers.Clear();
        ReleaseStereoShelves();
    }

    internal void EndShelfLayers()
    {
        // Keep the small bounded pool while shelves are active; hovering a
        // child should not allocate and retire two targets on every crossing.
        if (shelfLayerCount == 0) ReleaseShelfLayers();
        else if (stereoShelfCount == 0) ReleaseStereoShelves();
    }

    internal bool CanSplitShelfLayers => shelfLayerCount < 16;

    internal FrameBufferRef TakeShelfLayer((int Width, int Height) extent)
    {
        if (shelfLayerCount == shelfLayers.Count)
            shelfLayers.Add(CreateOwnedTarget(extent.Width, extent.Height, withDepth: false));
        return shelfLayers[shelfLayerCount++];
    }

    internal void BindShelfLayer(FrameBufferRef target, int dialogFramebuffer)
    {
        var renderer = RequireDevice();
        int depth = renderer.NativeFramebufferDepthTexture(dialogFramebuffer);
        // Stock interactive z ordering spans all the color slices.
        if (renderer.NativeFramebufferDepthTexture(target.FboId) != depth)
            renderer.AttachTexture(target.FboId, FramebufferAttachment.DepthAttachment, depth, 0);
        BindControlTarget(target);
    }

    internal void FlattenShelfLayers(int index, (int Width, int Height) extent, IEnumerable<int> images)
    {
        using var timing = RequireDevice().BeginGpuSection("xr_shelf_flatten");
        int previous = Stated.UiImageFramebuffer;
        SelectWorldDialogFramebuffer(worldDialogTargets[index].FboId);
        try
        {
            foreach (int image in images) ComposeUiImage(image, extent.Width, extent.Height);
        }
        finally { SelectWorldDialogFramebuffer(previous); }
    }
}
