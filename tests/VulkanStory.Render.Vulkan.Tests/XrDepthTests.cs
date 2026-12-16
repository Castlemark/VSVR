using Silk.NET.OpenXR;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;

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
