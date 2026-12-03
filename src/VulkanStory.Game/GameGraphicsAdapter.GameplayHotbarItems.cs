using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    [ThreadStatic] internal static GameGraphicsAdapter? HotbarItemCapture;

    private readonly FrameBufferRef?[] hotbarStereoTargets = new FrameBufferRef?[2];
    private int hotbarStereoSource;
    private Vector2 hotbarRasterCenter;
    private Vector3 hotbarFaceCenter;
    private float hotbarMetersPerPixel;
    private bool hotbarStereoComplete;
    private bool hotbarStereoFailureReported;
    private readonly Vector3[] hotbarLocalEyes = new Vector3[2];
    private readonly float[][] hotbarProjections = [new float[16], new float[16]];
    private readonly float[] hotbarStockProjection = new float[16];
    private int hotbarProjectionProgram, hotbarProjectionLocation;
    internal ItemSlot? HotbarDrawingSlot { get; set; }
    internal ItemSlot? HotbarUnsupportedSlot { get; set; }
    internal ItemSlot? HotbarRightDrawFailureForHarness { get; set; }
    internal bool HotbarDrawFailureInjected { get; private set; }

    internal void BeginHotbarItems((int Width, int Height, int Left, int Top, int Right, int Bottom) crop,
        float width, Vector3 faceCenter, Vector3 leftEye, Vector3 rightEye, ItemSlot? unsupported)
    {
        var renderer = RequireDevice();
        for (int eye = 0; eye < 2; eye++)
        {
            var target = hotbarStereoTargets[eye] ??= CreateOwnedTarget(crop.Width, crop.Height, withDepth: true);
            renderer.ClearNativeColor(target.FboId, 0, 0, 0, 0, 0);
            renderer.ClearNativeDepth(target.FboId, 1);
        }
        hotbarRasterCenter = new((crop.Left + crop.Right) * .5f, (crop.Top + crop.Bottom) * .5f);
        hotbarFaceCenter = faceCenter;
        hotbarMetersPerPixel = width / (crop.Right - crop.Left);
        hotbarLocalEyes[0] = leftEye;
        hotbarLocalEyes[1] = rightEye;
        hotbarStereoSource = Stated.UiImageFramebuffer;
        hotbarStereoComplete = true;
        HotbarDrawFailureInjected = false;
        HotbarUnsupportedSlot = unsupported;
        HotbarItemCapture = this;
    }

    internal (int Left, int Right) EndHotbarItems()
    {
        if (hotbarStereoSource == 0) return default;
        HotbarItemCapture = null;
        HotbarUnsupportedSlot = HotbarDrawingSlot = null;
        hotbarStereoSource = 0;
        return hotbarStereoComplete
            ? (hotbarStereoTargets[0]!.ColorTextureIds[0], hotbarStereoTargets[1]!.ColorTextureIds[0]) : default;
    }

    private void ReleaseHotbarItems()
    {
        EndHotbarItems();
        for (int eye = 0; eye < 2; eye++)
        {
            if (hotbarStereoTargets[eye] is not { } target) continue;
            DisposeFramebufferCore(RequireLifecycleDevice(), target, disposeTextures: true);
            hotbarStereoTargets[eye] = null;
        }
    }

    internal bool TryBeginHotbarMesh(float[] projection, Vector3 pivot, VrShelfItemDepth? depth)
    {
        if (hotbarProjectionProgram != 0 || !MirrorsHotbarItems(CurrentTargetId) ||
            HotbarDrawingSlot == null || ReferenceEquals(HotbarDrawingSlot, HotbarUnsupportedSlot) ||
            depth is not { HalfSpan: > 0 } bounds)
            return false;
        var renderer = RequireDevice();
        int program = StatedProgram;
        if (!renderer.IsNativeGuiProgram(program)) return false;
        int location = renderer.GetUniformLocation(program, "projectionMatrix");
        if (location < 0) return false;

        var original = MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(projection.AsSpan()));
        var center = hotbarFaceCenter + new Vector3((pivot.X - hotbarRasterCenter.X) * hotbarMetersPerPixel,
            (hotbarRasterCenter.Y - pivot.Y) * hotbarMetersPerPixel, 0);
        var midpoint = -center;
        // Put the back of the stock model a little above the face. Keep its
        // stock orientation and silhouette scale in the center view.
        const float lift = .062f;
        pivot.Z = bounds.CenterZ - bounds.HalfSpan;
        for (int eye = 0; eye < 2; eye++)
        {
            if (!TryShelfProjection(original, pivot, hotbarLocalEyes[eye] - center, midpoint, Vector3.UnitZ,
                    Vector3.UnitX, hotbarMetersPerPixel, hotbarMetersPerPixel, lift, out var matrix, bounds))
                return false;
            MemoryMarshal.Write(MemoryMarshal.AsBytes(hotbarProjections[eye].AsSpan()), in matrix);
        }
        projection.AsSpan(0, 16).CopyTo(hotbarStockProjection);
        hotbarProjectionLocation = location;
        hotbarProjectionProgram = program;
        return true;
    }

    internal void EndHotbarMesh() => hotbarProjectionProgram = 0;

    private bool MirrorsHotbarItems(int target) => hotbarStereoSource != 0 && hotbarStereoComplete &&
        Stated.UiImageFramebuffer == hotbarStereoSource && Stated.IsUiImage(target);

    private void RecordHotbarStereoDraw(VulkanDevice renderer, StatedRenderState state, int target,
        int program, int mesh, int instances, int[]? starts, int[]? sizes, int groups, bool requirePipeline,
        bool allowProjection)
    {
        bool projected = allowProjection && hotbarProjectionProgram != 0 && program == hotbarProjectionProgram;
        try
        {
            // Mirror all stock hotbar artwork, with the original render/depth
            // order for selection and counts. Only a supported item's mesh draw
            // has an eye-dependent matrix. Unsupported slots draw unchanged.
            for (int eye = 0; eye < 2; eye++)
            {
                if (projected) renderer.SetUniformMatrix(program, hotbarProjectionLocation, hotbarProjections[eye]);
                bool injected = eye == 1 && projected && ReferenceEquals(HotbarDrawingSlot, HotbarRightDrawFailureForHarness);
                HotbarDrawFailureInjected |= injected;
                if (injected ||
                    !StatedDraw.Record(renderer, state, program, hotbarStereoTargets[eye]!.FboId,
                        mesh, instances, starts, sizes, groups, out _, requirePipeline: requirePipeline,
                        blendTarget: target))
                {
                    // The stock capture is already complete independently of the eye copies.
                    // Discard the pair rather than mix one projected eye with one stock eye.
                    if (!injected && !hotbarStereoFailureReported)
                    {
                        hotbarStereoFailureReported = true;
                        platform!.Logger.Warning("VulkanStory: Gameplay HUD stereo draw failed in eye {0}; using stock icons for both eyes.", eye);
                    }
                    hotbarStereoComplete = false;
                    return;
                }
                StatedDraws++;
                RuntimeStats.drawCallsCount++;
            }
        }
        finally
        {
            if (projected) renderer.SetUniformMatrix(program, hotbarProjectionLocation, hotbarStockProjection);
        }
    }

    private void ClearHotbarColor(VulkanDevice renderer, int target, int slot, ColorComponentFlags mask, float[] color,
        Rect2D? clip, bool srgb)
    {
        if (!MirrorsHotbarItems(target)) return;
        foreach (var eye in hotbarStereoTargets)
            renderer.ClearGlColor(eye!.FboId, slot, mask, color, clip, srgb);
    }

    private void ClearHotbarDepth(VulkanDevice renderer, int target, float depth, Rect2D? clip)
    {
        if (!MirrorsHotbarItems(target)) return;
        foreach (var eye in hotbarStereoTargets)
            renderer.ClearGlDepth(eye!.FboId, depth, clip);
    }
}
