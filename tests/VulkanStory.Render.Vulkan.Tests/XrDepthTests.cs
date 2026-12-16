using Silk.NET.OpenXR;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;
using System.Numerics;

namespace VulkanStory.Render.Vulkan.Tests;

public sealed unsafe class XrDepthTests
{
    private readonly View[] views =
    [
        new() { Fov = new() { AngleLeft = -.9f, AngleRight = .7f, AngleDown = -.8f, AngleUp = .8f } },
        new() { Fov = new() { AngleLeft = -.7f, AngleRight = .9f, AngleDown = -.8f, AngleUp = .8f } }
    ];
    private readonly Swapchain[] chains =
        [new() { Handle = 10 }, new() { Handle = 11 }, new() { Handle = 20 }, new() { Handle = 21 }];
    private readonly (int, int)[] sizes = [(800, 600), (900, 720)];

    [Fact]
    public void ValveMovementUsesPreviousAxesWithoutTrackedEyeMotion()
    {
        var depth = new XrDepthFrame();
        Posef Frame(double x, float yaw)
        {
            depth.Movement.Record(50_000_000 + x, 0, 0,
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), 8);
            depth.Record(0, 1, .1f, 100);
            Posef delta = default;
            depth.Submit(1, true, default, 1, views, sizes, chains, _ => Result.Success, default,
                (_, info) => { delta = info->Delta; return Result.Success; });
            return delta;
        }
        float quarter = MathF.PI / 2;
        var first = Frame(0, quarter);
        Assert.Equal(1f, first.Orientation.W);
        views[0].Pose.Position.X = .5f;
        views[1].Pose.Orientation.Y = .3f;
        Assert.Equal(first, Frame(0, quarter));
        var snap = Frame(-1, MathF.PI);
        Assert.Equal(0f, snap.Position.X, 5);
        Assert.Equal(-1f, snap.Position.Z, 5);
        Assert.Equal(.707107f, snap.Orientation.Y, 5);
        Assert.Equal(.707107f, snap.Orientation.W, 5);
        var smooth = Frame(-1.125, MathF.PI + .1f);
        Assert.Equal(.125f, smooth.Position.X, 5);
        Assert.Equal(.049979f, smooth.Orientation.Y, 5);
    }

    [Fact]
    public void ValveMovementRebasesAfterTeleportMissingHistoryDiscardAndRestart()
    {
        var depth = new XrDepthFrame();
        float? Frame(double? x, uint generation = 1, bool visible = true)
        {
            if (x.HasValue) depth.Movement.Record(x.Value, 0, 0, Quaternion.Identity, 8);
            depth.Record(0, generation, .1f, 100);
            float? movement = null;
            depth.Submit(generation, visible, default, 1, views, sizes, chains, _ => Result.Success,
                default, (_, info) =>
                {
                    Assert.Equal(1f, info->Delta.Orientation.W);
                    movement = info->Delta.Position.X;
                    return Result.Success;
                });
            return movement;
        }
        Assert.Equal(0f, Frame(1));
        Assert.Equal(0f, Frame(100));
        Assert.Equal(.5f, Frame(100.5));
        Assert.Equal(0f, Frame(null));
        Assert.Equal(0f, Frame(101));
        Assert.Null(Frame(102, visible: false));
        Assert.Equal(0f, Frame(103));
        Assert.Equal(0f, Frame(104, 2));
        Assert.Equal(-1f, Frame(103, 2));
    }

    [Fact]
    public void ValveMovementPrecedesEndOnceForDepthOnly()
    {
        var depth = new XrDepthFrame();
        int calls = 0;
        Result Set(Session session, ValveDeltaInfo* info)
        {
            calls++;
            Assert.Equal(1000084000, (int)info->Type);
            Assert.True(info->Next == null && info->Flags == 0 && info->NearZ == 0 && info->FarZ == 0);
            Assert.Equal(42L, info->DisplayTime);
            Assert.True(info->AppSpace.Handle == 12 && session.Handle == 7);
            Assert.Equal(1f, info->Delta.Orientation.W);
            return Result.Success;
        }
        void Frame(bool visible, bool valid, bool supported)
        {
            calls = 0;
            if (valid) for (int eye = 0; eye < 2; eye++) depth.Record(eye, 1, .1f, 100);
            depth.Submit(1, visible, new Space { Handle = 12 }, 42, views, sizes, chains, end =>
            {
                Assert.Equal(visible && valid && supported ? 1 : 0, calls);
                Assert.Equal(calls == 1 ? Result.Success : (Result?)null, depth.ValveResult);
                if (visible)
                {
                    var projection = (CompositionLayerProjection*)end->Layers[0];
                    Assert.Equal(valid ? "Depth" : "Color", XrFramePacing.Input(projection->Views[0].Next));
                    Assert.True(projection->Space.Handle == 12 && end->DisplayTime == 42);
                    Assert.Equal(valid, projection->Views[0].Next != null);
                }
                return Result.Success;
            }, new Session { Handle = 7 }, supported ? Set : null);
        }
        Frame(true, true, true);
        Frame(false, true, true);
        Frame(true, false, true);
        Frame(true, true, false);
    }

    [Fact]
    [Trait("Category", "Vulkan")]
    public void SimulatedUnequalEyesKeepDistinctNearAndFarPlanes()
    {
        using var device = new VulkanDevice
        {
            OpenXrEnabled = true, OpenXrSimulated = true, OpenXrHalfRate = true,
            OpenXrSimulatedEyeSize = (80, 60), OpenXrSimulatedRightEyeSize = (90, 72),
            EnableStreamline = false, NativeShadersEnabled = false
        };
        Assert.True(device.Initialize(null, 80, 60, out string reason), reason);
        device.BeginOpenXrFrame();
        device.BeginFrame();
        float* planes = stackalloc float[2];
        for (int eye = 0; eye < 2; eye++)
        {
            device.SelectOpenXrDefaultFramebuffer(eye);
            planes[0] = eye == 0 ? .25f : .875f;
            planes[1] = eye == 0 ? .75f : .125f;
            int source = device.CreateTexture2D(1, 2, TextureInternalFormat.DepthComponent32,
                TexturePixelFormat.DepthComponent, (nint)planes, false);
            using var composition = device.ScopeOpenXrEye(eye, XrRuntime.Projection.World);
            device.BeginOpenXrEye(eye);
            device.ClearNativeColor(PassDeclaration.DefaultFramebuffer, 0, eye, 0, 0, 1);
            device.CaptureOpenXrWorldDepth(source, .1f, 100);
            composition.Complete();
        }
        for (int eye = 0; eye < 2; eye++)
        {
            Assert.True(device.OpenXr!.Depth.Valid(eye, device.OpenXr.SessionGeneration));
            Assert.True(device.TryFramebufferAttachment(device.SimulatedEyeFramebuffer(eye), 0x8D00,
                out int output, out _, out _));
            var capture = device.ReadTextureForParity(output)!;
            Assert.Equal(eye == 0 ? (80, 60) : (90, 72), (capture.Width, capture.Height));
            Assert.Equal(eye == 0 ? .75f : .125f, capture.Floats![0]);
            Assert.Equal(eye == 0 ? .25f : .875f, capture.Floats![^1]);
        }
        device.Present();
        Assert.True(device.OpenXr!.WorldSubmittedThisFrame);

        device.BeginOpenXrFrame();
        device.BeginFrame();
        for (int eye = 0; eye < 2; eye++)
        {
            using var composition = device.ScopeOpenXrEye(eye, XrRuntime.Projection.World);
            device.BeginOpenXrEye(eye);
            int source = device.CreateTexture2D(1, 2, TextureInternalFormat.DepthComponent32,
                TexturePixelFormat.DepthComponent, (nint)planes, false);
            device.CaptureOpenXrWorldDepth(source, .1f, 100);
            device.ClearNativeColor(PassDeclaration.DefaultFramebuffer, 0, 0, 0, 0, 1);
            composition.Complete();
            Assert.False(device.OpenXr!.Depth.Valid(eye, device.OpenXr.SessionGeneration));
        }
        device.Present();
        Assert.True(device.OpenXr!.WorldSubmittedThisFrame);
    }

    [Fact]
    public void InvalidOrMissingDepthNeverReplacesColorOrSurvivesDiscardOrRestart()
    {
        var depth = new XrDepthFrame();
        void Capture(bool visible, bool left, bool right)
        {
            depth.Submit(2, visible, default, 1, views, sizes, chains, end =>
            {
                Assert.Equal(visible ? 1u : 0u, end->LayerCount);
                if (visible)
                {
                    var layer = (CompositionLayerProjection*)end->Layers[0];
                    Assert.Equal(2u, layer->ViewCount);
                    Assert.Equal(left, layer->Views[0].Next != null);
                    Assert.Equal(right, layer->Views[1].Next != null);
                }
                return Result.Success;
            });
        }
        Capture(true, false, false);
        depth.Record(0, 2, .1f, 100);
        depth.Record(1, 2, .1f, float.NaN);
        Capture(true, true, false);
        depth.Record(0, 1, .1f, 100);
        depth.Record(1, 2, 100, 100);
        Capture(true, false, false);
        depth.Record(1, 2, .1f, 100);
        Capture(false, false, false);
        Capture(true, false, false);
        chains[2] = default;
        depth.Record(0, 2, .1f, 100);
        depth.Record(1, 2, .1f, 100);
        Capture(true, false, true);
        views[1].Fov.AngleUp = float.NaN;
        depth.Record(1, 2, .1f, 100);
        Capture(true, false, false);
    }

    [Fact]
    public void OutgoingProjectionPairsEachColorWithItsOwnDepthAndClipPlanes()
    {
        var depth = new XrDepthFrame();
        depth.Record(0, 1, .1f, 100);
        depth.Record(1, 1, .2f, 300);
        Assert.Equal(Result.Success, depth.Submit(1, true, default, 1234, views, sizes, chains, end =>
        {
            Assert.Equal(1234L, end->DisplayTime);
            Assert.Equal(1u, end->LayerCount);
            var layer = (CompositionLayerProjection*)end->Layers[0];
            Assert.Equal(2u, layer->ViewCount);
            for (int i = 0; i < 2; i++)
            {
                var color = layer->Views[i];
                Assert.Equal(views[i].Fov, color.Fov);
                Assert.Equal(chains[i].Handle, color.SubImage.Swapchain.Handle);
                Assert.True(color.Next != null);
                var info = *(CompositionLayerDepthInfoKHR*)color.Next;
                Assert.Equal(StructureType.CompositionLayerDepthInfoKhr, info.Type);
                Assert.Equal(chains[i + 2].Handle, info.SubImage.Swapchain.Handle);
                Assert.Equal(sizes[i], (info.SubImage.ImageRect.Extent.Width, info.SubImage.ImageRect.Extent.Height));
                Assert.Equal(color.SubImage.ImageRect, info.SubImage.ImageRect);
                Assert.Equal(color.SubImage.ImageArrayIndex, info.SubImage.ImageArrayIndex);
                Assert.Equal((0f, 1f), (info.MinDepth, info.MaxDepth));
                Assert.Equal(i == 0 ? (.1f, 100f) : (.2f, 300f), (info.NearZ, info.FarZ));
            }
            return Result.Success;
        }));
    }
}
