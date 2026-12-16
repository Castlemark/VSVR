using System.Numerics;
using Silk.NET.OpenXR;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;

namespace VulkanStory.Render.Vulkan.Tests;

public sealed unsafe class XrFbWarpTests
{
    [Fact]
    public void WarpCarriesAppTranslationAndTurnButRebasesOnTeleport()
    {
        var movement = new XrAppMovement();
        Posef Frame(double x, float yaw)
        {
            movement.Record(x, 0, 0, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), 8);
            var warp = XrFbWarp.Create(default, default, movement.Delta());
            movement.Finish(true);
            return ((CompositionLayerSpaceWarpInfoFB*)&warp)->AppSpaceDeltaPose;
        }

        var identity = new Posef { Orientation = new() { W = 1 } };
        Assert.Equal(identity, Frame(0, 0));
        Assert.Equal(identity, Frame(0, 0));
        var turn = Frame(.25, MathF.PI / 2);
        Assert.Equal(.25f, turn.Position.X);
        Assert.Equal(.707107f, turn.Orientation.Y, 5);
        Assert.Equal(.707107f, turn.Orientation.W, 5);
        Assert.Equal(identity, Frame(100, 0));
        Assert.Equal(-.5f, Frame(99.5, 0).Position.X);
    }

    [Fact]
    public void NativeWarpChainKeepsEachEyesMotionAndDepthEncodingTogether()
    {
        var warps = stackalloc XrFbWarp[2];
        var depths = stackalloc CompositionLayerDepthInfoKHR[2];
        var delta = new Posef { Orientation = new() { W = 1 } };
        for (int eye = 0; eye < 2; eye++)
        {
            var motion = new SwapchainSubImage
            {
                Swapchain = new() { Handle = (ulong)(30 + eye) },
                ImageArrayIndex = (uint)eye,
                ImageRect = new() { Offset = new() { X = 8 }, Extent = new() { Width = 800 + eye * 64, Height = 600 } }
            };
            var depth = motion;
            depth.Swapchain.Handle = (ulong)(20 + eye);
            depths[eye] = new CompositionLayerDepthInfoKHR
            {
                Type = StructureType.CompositionLayerDepthInfoKhr, SubImage = depth,
                MinDepth = .1f, MaxDepth = .9f, NearZ = eye == 0 ? .05f : .2f, FarZ = 500
            };
            warps[eye] = XrFbWarp.Create(motion, depths[eye], delta);
            depths[eye].Next = &warps[eye];
        }

        for (int eye = 0; eye < 2; eye++)
        {
            var fb = (CompositionLayerSpaceWarpInfoFB*)depths[eye].Next;
            Assert.Equal(StructureType.CompositionLayerSpaceWarpInfoFB, fb->Type);
            Assert.True(fb->Next == null && fb->LayerFlags == 0);
            Assert.Equal((ulong)(30 + eye), fb->MotionVectorSubImage.Swapchain.Handle);
            Assert.Equal(depths[eye].SubImage.ImageRect, fb->MotionVectorSubImage.ImageRect);
            Assert.Equal((uint)eye, fb->MotionVectorSubImage.ImageArrayIndex);
            Assert.Equal(depths[eye].SubImage, fb->DepthSubImage);
            Assert.Equal(.1f, fb->MinDepth);
            Assert.Equal(.9f, fb->MaxDepth);
            Assert.Equal(depths[eye].NearZ, fb->NearZ);
            Assert.Equal(500f, fb->FarZ);
            Assert.Equal(delta, fb->AppSpaceDeltaPose);
        }
    }
}
