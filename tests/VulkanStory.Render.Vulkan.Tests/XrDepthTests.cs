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
    private static readonly XrReprojection DepthOnly = new(true, false, false, false);
    private static readonly XrReprojection Valve = DepthOnly with { Valve = true };
    private XrProjection Projection(long time, uint generation = 1, bool visible = true) =>
        new(generation, visible, new Space { Handle = 12 }, time, views, sizes, chains);
    private Swapchain[] VectorChains() => [.. chains, new() { Handle = 30 }, new() { Handle = 31 }];

    private void SeedStereoDepth(XrDepthFrame frame, long time)
    {
        frame.Record(0, 1, .1f, 100);
        frame.Record(1, 1, .2f, 101);
        frame.Submit(Projection(time), DepthOnly, _ => Result.Success);
    }

    [Fact]
    public void NegotiationCanRetainVectorsWhenValveOrDepthIsRefused()
    {
        var all = new XrReprojection(true, true, true, true);
        var candidates = all.Candidates().ToArray();
        Assert.Equal(all, candidates[0]);
        Assert.Equal(all with { Fb = false }, candidates.First(c => !c.Fb));
        Assert.Equal(all with { Valve = false }, candidates.First(c => !c.Valve));
        Assert.Contains(new XrReprojection(false, false, false, true), candidates);
        Assert.Equal(default, candidates[^1]);
        Assert.Equal(candidates.Length, candidates.Distinct().Count());
    }

    [Fact]
    public void SubmissionStatusReflectsFailuresAndDiscardBreaksHistory()
    {
        var frame = new XrDepthFrame();
        void Record()
        {
            frame.Record(0, 1, .1f, 100);
            frame.Record(1, 1, .1f, 100);
        }
        Record();
        frame.Submit(Projection(1), Valve, _ => Result.Success, default, (_, _) => Result.ErrorRuntimeFailure);
        Assert.Equal(ReprojectionPath.Depth, frame.LastSubmission);
        Assert.True(frame.PreviousStereoDepth);
        frame.Discard();
        Assert.False(frame.PreviousStereoDepth);
        Assert.Null(frame.LastSubmission);
        Record();
        frame.Submit(Projection(2), DepthOnly, _ => Result.ErrorRuntimeFailure);
        Assert.Null(frame.LastSubmission);
        Assert.False(frame.PreviousStereoDepth);
        Record();
        frame.Submit(Projection(3), default, _ => Result.Success);
        Assert.Equal(ReprojectionPath.ColorOnly, frame.LastSubmission);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void PreferredVectorsCarryStereoDepthAndAppMovementInsteadOfValve(bool extEnabled, bool khr)
    {
        var frame = new XrDepthFrame();
        var pair = VectorChains();
        views[1].Pose.Position.X = .03f;
        long time = 42;
        SeedStereoDepth(frame, time);
        Posef Submit(double x, float yaw)
        {
            time++;
            frame.Movement.Record(x, 0, 0, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), 8);
            for (int eye = 0; eye < 2; eye++)
            {
                frame.Record(eye, 1, eye == 0 ? .1f : .2f, 100 + eye);
                frame.RecordMotion(eye);
            }
            Posef delta = default;
            int ends = 0;
            frame.Submit(Projection(time) with { Chains = pair }, new(khr, khr, extEnabled, true), end =>
            {
                ends++;
                Assert.Equal(time, end->DisplayTime);
                Assert.Equal(1u, end->LayerCount);
                var layer = (CompositionLayerProjection*)end->Layers[0];
                Assert.Equal(12UL, layer->Space.Handle);
                Assert.Equal(2u, layer->ViewCount);
                for (int i = 0; i < 2; i++)
                {
                    var view = layer->Views[i];
                    Assert.Equal(views[i].Pose, view.Pose);
                    Assert.Equal(views[i].Fov, view.Fov);
                    Assert.Equal(extEnabled ? "EXT" : "FB", XrFramePacing.Input(view.Next));
                    void Image(SwapchainSubImage image, int slot)
                    {
                        Assert.Equal(pair[slot + i].Handle, image.Swapchain.Handle);
                        Assert.Equal(0u, image.ImageArrayIndex);
                        Assert.Equal((0, 0), (image.ImageRect.Offset.X, image.ImageRect.Offset.Y));
                        Assert.Equal(sizes[i], (image.ImageRect.Extent.Width, image.ImageRect.Extent.Height));
                    }
                    Image(view.SubImage, 0);
                    var clip = i == 0 ? (0f, 1f, .1f, 100f) : (0f, 1f, .2f, 101f);
                    Posef movement;
                    CompositionLayerDepthInfoKHR* depth;
                    if (extEnabled)
                    {
                        var ext = (XrFrameSynthesis*)view.Next;
                        Assert.Equal(1000211000, (int)ext->Type);
                        Image(ext->Motion, 4);
                        Image(ext->Depth, 2);
                        Assert.Equal(clip, (ext->MinDepth, ext->MaxDepth, ext->NearZ, ext->FarZ));
                        Assert.Equal(Vector4.One, ext->Scale);
                        Assert.Equal(Vector4.Zero, ext->Offset);
                        movement = ext->Delta;
                        depth = (CompositionLayerDepthInfoKHR*)ext->Next;
                    }
                    else
                    {
                        var fb = (CompositionLayerSpaceWarpInfoFB*)view.Next;
                        Assert.Equal(StructureType.CompositionLayerSpaceWarpInfoFB, fb->Type);
                        Image(fb->MotionVectorSubImage, 4);
                        Image(fb->DepthSubImage, 2);
                        Assert.Equal(clip, (fb->MinDepth, fb->MaxDepth, fb->NearZ, fb->FarZ));
                        movement = fb->AppSpaceDeltaPose;
                        depth = (CompositionLayerDepthInfoKHR*)fb->Next;
                    }
                    Assert.Equal(khr, depth != null);
                    if (khr)
                    {
                        Assert.Equal(StructureType.CompositionLayerDepthInfoKhr, depth->Type);
                        Assert.True(depth->Next == null);
                        Image(depth->SubImage, 2);
                        Assert.Equal(clip, (depth->MinDepth, depth->MaxDepth, depth->NearZ, depth->FarZ));
                    }
                    if (i == 0) delta = movement;
                    else Assert.Equal(delta, movement);
                }
                return Result.Success;
            }, default, (_, _) => throw new InvalidOperationException());
            Assert.Equal(extEnabled ? ReprojectionPath.FrameSynthesis : ReprojectionPath.SpaceWarp, frame.LastSubmission);
            Assert.Equal(1, ends);
            return delta;
        }
        var identity = Submit(1, 0);
        Assert.Equal(new Posef { Orientation = new() { W = 1 } }, identity);
        views[0].Pose.Position.X = .25f;
        Assert.Equal(identity, Submit(1, 0));
        var turn = Submit(2, MathF.PI / 2);
        Assert.Equal(1f, turn.Position.X);
        Assert.Equal(.707107f, turn.Orientation.Y, 5);
        Assert.Equal(.049979f, Submit(2, MathF.PI / 2 + .1f).Orientation.Y, 5);
        Assert.Equal(identity, Submit(100, 0));
        Assert.Equal(.25f, Submit(100.25, 0).Position.X);
    }

    [Theory]
    [InlineData(true, 1000211000)]
    [InlineData(false, 1000171000)]
    public void ResetBeforeEyeCaptureKeepsDepthUntilTheNextCompatiblePair(bool ext, int vectorType)
    {
        var frame = new XrDepthFrame();
        var pair = VectorChains();
        const int depth = (int)StructureType.CompositionLayerDepthInfoKhr;
        void Submit(long time, bool producedMotion, int expected)
        {
            for (int eye = 0; eye < 2; eye++)
            {
                frame.Record(eye, 1, .1f, 100);
                if (producedMotion) frame.RecordMotion(eye);
            }
            int calls = 0;
            frame.Submit(Projection(time) with { Chains = pair }, new(true, true, ext, true), end =>
            {
                var layer = (CompositionLayerProjection*)end->Layers[0];
                Assert.Equal(2u, layer->ViewCount);
                for (int eye = 0; eye < 2; eye++)
                {
                    Assert.True(layer->Views[eye].Next != null);
                    Assert.Equal(expected, *(int*)layer->Views[eye].Next);
                }
                Assert.Equal(expected == depth ? 1 : 0, calls);
                return Result.Success;
            }, default, (_, _) => { calls++; return Result.Success; });
        }

        Submit(1, false, depth); // Loading panel has stereo depth, not world history.
        frame.ResetHistory();
        Submit(2, true, depth);
        Submit(3, true, vectorType);
    }

    [Fact]
    public void MissingHistoryFallsBackForBothEyesAndNeverReusesEarlierVectors()
    {
        var frame = new XrDepthFrame();
        var pair = VectorChains();
        long time = 500;
        SeedStereoDepth(frame, time);
        void Submit(bool ext, bool fb, bool rightValid, int expected)
        {
            int valve = 0;
            bool ended = false;
            frame.Movement.Record(++time, 0, 0, Quaternion.Identity, 8);
            frame.Record(0, 1, .1f, 100);
            frame.Record(1, 1, .1f, 100);
            frame.RecordMotion(0);
            if (rightValid) frame.RecordMotion(1);
            frame.Submit(Projection(time) with { Chains = pair }, new(true, true, ext, fb), end =>
            {
                Assert.False(ended);
                ended = true;
                var layer = (CompositionLayerProjection*)end->Layers[0];
                Assert.Equal(time, end->DisplayTime);
                Assert.Equal(12UL, layer->Space.Handle);
                for (int i = 0; i < 2; i++)
                {
                    Assert.True(layer->Views[i].Next != null);
                    Assert.Equal(expected, *(int*)layer->Views[i].Next);
                }
                Assert.Equal(expected == (int)StructureType.CompositionLayerDepthInfoKhr ? 1 : 0, valve);
                return Result.Success;
            }, new Session { Handle = 7 }, (session, info) =>
            {
                Assert.False(ended);
                Assert.Equal(7UL, session.Handle);
                Assert.Equal(time, info->DisplayTime);
                Assert.Equal(12UL, info->AppSpace.Handle);
                Assert.Equal(new Posef { Position = new() { X = 1 }, Orientation = new() { W = 1 } }, info->Delta);
                valve++;
                return Result.Success;
            });
            Assert.True(ended);
        }
        Submit(true, true, true, 1000211000);
        Submit(true, true, false, (int)StructureType.CompositionLayerDepthInfoKhr);
        Submit(false, true, true, 1000171000);
        Submit(false, false, true, (int)StructureType.CompositionLayerDepthInfoKhr);
        Submit(true, false, true, 1000211000);
    }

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
            depth.Submit(Projection(1), Valve, _ => Result.Success, default,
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
            depth.Submit(Projection(1, generation, visible), Valve, _ => Result.Success,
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
            depth.Submit(Projection(42, visible: visible), supported ? Valve : DepthOnly, end =>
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
    public void ScenePixelsBecomeUprightCurrentMinusPreviousNdcWithDepth()
    {
        using var device = new VulkanDevice { EnableStreamline = false, NativeShadersEnabled = false };
        Assert.True(device.Initialize(null, 80, 60, out string reason), reason);
        device.BeginFrame();
        const Silk.NET.Vulkan.Format rgba = Silk.NET.Vulkan.Format.R16G16B16A16Sfloat;
        Half* scene = stackalloc Half[16];
        new Span<Half>(scene, 16).Clear();
        scene[8] = (Half).5f;
        scene[9] = (Half)(-.5f);
        scene[11] = (Half).75f;
        int motion = device.CreateUpscaleTexture(2, 2, rgba, false, (nint)scene, 8);
        int output = device.CreateUpscaleTexture(4, 4, rgba, true);
        float* z = stackalloc float[16];
        new Span<float>(z, 16).Fill(.75f);
        int current = device.CreateUpscaleTexture(4, 4, Silk.NET.Vulkan.Format.R32Sfloat, false, (nint)z, 4);
        new Span<float>(z, 16).Fill(.5f);
        int previous = device.CreateUpscaleTexture(4, 4, Silk.NET.Vulkan.Format.R32Sfloat, false, (nint)z, 4);
        Assert.True(device.ConvertOpenXrMotion(0, motion, current, previous, 0, output));
        var pixels = device.ReadTextureForParity(output)!.Floats!;
        Assert.Equal(-.5f, pixels[0]);
        Assert.Equal(-.5f, pixels[1]);
        Assert.Equal(.25f, pixels[2]);
        Assert.Equal(0f, pixels[48]);
        device.Present();
    }

    [Fact]
    [Trait("Category", "Vulkan")]
    public void SharedPrimaryConvertsOnlyTheSelectedEyesMotion()
    {
        using var device = new VulkanDevice { EnableStreamline = false, NativeShadersEnabled = false };
        Assert.True(device.Initialize(null, 80, 60, out string reason), reason);
        device.BeginFrame();
        int primary = device.CreateFramebuffer(2, 2);
        int motion = device.CreatePrimaryAttachment(2, 2, TextureInternalFormat.Rgba16f, true);
        int depth = device.CreatePrimaryAttachment(2, 2, TextureInternalFormat.DepthComponent32, true);
        device.AttachTexture(primary, FramebufferAttachment.ColorAttachment0, motion, 0);
        device.AttachTexture(primary, FramebufferAttachment.DepthAttachment, depth, 0);
        float* z = stackalloc float[4] { .75f, .75f, .75f, .75f };
        int current = device.CreateUpscaleTexture(2, 2, Silk.NET.Vulkan.Format.R32Sfloat, false, (nint)z, 4);
        int[] outputs = new int[2];
        for (int eye = 0; eye < 2; eye++)
        {
            device.SelectPrimaryEye(primary, 0, eye);
            device.ClearNativeColor(primary, 0, eye == 0 ? .25f : -.5f, 0, 0, .75f);
            outputs[eye] = device.CreateUpscaleTexture(2, 2, Silk.NET.Vulkan.Format.R16G16B16A16Sfloat, true);
            Assert.False(device.ConvertOpenXrMotion(1 - eye, motion, current, current, 0, outputs[eye]));
            Assert.True(device.ConvertOpenXrMotion(eye, motion, current, current, 0, outputs[eye]));
        }
        Assert.Equal(-.25f, device.ReadTextureForParity(outputs[0])!.Floats![0]);
        Assert.Equal(.5f, device.ReadTextureForParity(outputs[1])!.Floats![0]);
        device.Present();
    }

    [Fact]
    [Trait("Category", "Vulkan")]
    public void SimulatedUnequalEyesKeepDistinctNearAndFarPlanes()
    {
        using var device = new VulkanDevice
        {
            OpenXrEnabled = true, OpenXrSimulated = true, OpenXrSubmitReprojectionData = true,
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
            depth.Submit(Projection(1, 2, visible), DepthOnly, end =>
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
        Assert.Equal(Result.Success, depth.Submit(Projection(1234), DepthOnly, end =>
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
