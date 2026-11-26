using System.Numerics;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;
using Image = Silk.NET.Vulkan.Image;

namespace VulkanStory.Game.Tests;

public sealed class VrPanelCompositionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InventoryShelfHasShallowStereoDepthWithoutMovingThePointer(bool flat)
    {
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1920, 1080),
            Shape: flat ? VrMenuPanelShape.Flat : VrMenuPanelShape.Cylinder);
        var left = new OpenXrEyeView { Position = new(-.032f, 0, 0), Orientation = Quaternion.Identity,
            AngleLeft = -.8f, AngleRight = .8f, AngleUp = .8f, AngleDown = -.8f };
        var right = left with { Position = new(.032f, 0, 0) };
        float? lift = null;
        foreach (float u in new[] { .45f, .5f, .55f })
        {
            var surface = panel.SurfacePoint(u, .52f);
            var shelf = panel.ControlPoint(u, .52f, VrControlDepth.Flat, onShelf: true);
            Assert.True(Disparity(shelf) > Disparity(surface));
            Assert.True(Disparity(shelf) < Disparity(panel.ControlPoint(u, .52f, VrControlDepth.Hover)));
            Assert.Equal(lift ?? Vector3.Distance(surface, shelf), Vector3.Distance(surface, shelf), 5);
            lift = Vector3.Distance(surface, shelf);
            Assert.InRange(Vector3.Distance(surface, panel.Hit(Vector3.Zero, Vector3.Normalize(surface))!.Value.Position),
                0, .00001f);
        }

        float Disparity(Vector3 point) => Project(point, left) - Project(point, right);
        float Project(Vector3 point, OpenXrEyeView eye)
        {
            var clip = Vector4.Transform(new Vector4(point, 1), VulkanDevice.MenuViewProjection(eye, panel.Anchor));
            return clip.X / clip.W;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChildHoverAndPressStayRelativeToTheInventoryShelf(bool flat)
    {
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1920, 1080),
            Shape: flat ? VrMenuPanelShape.Flat : VrMenuPanelShape.Cylinder);
        const float u = .61f, v = .48f;
        var shelf = panel.ControlPoint(u, v, VrControlDepth.Flat, onShelf: true);
        var hovered = panel.ControlPoint(u, v, VrControlDepth.Hover, onShelf: true);
        var pressed = panel.ControlPoint(u, v, VrControlDepth.Pressed, onShelf: true);
        var inward = panel.InwardNormal(panel.SurfacePoint(u, v));
        Assert.True(Vector3.Dot(hovered - pressed, inward) > 0);
        Assert.True(Vector3.Dot(pressed - shelf, inward) > 0);
        Assert.Equal(Vector3.Distance(hovered, shelf),
            Vector3.Distance(panel.ControlPoint(u, v, VrControlDepth.Hover), panel.SurfacePoint(u, v)), 5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ButtonHoverIncreasesStereoDisparityAndPressReducesIt(bool flat)
    {
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1920, 1080),
            Shape: flat ? VrMenuPanelShape.Flat : VrMenuPanelShape.Cylinder);
        var surface = panel.SurfacePoint(.5f, .5f);
        var left = new OpenXrEyeView { Position = new(-.032f, 0, 0), Orientation = Quaternion.Identity,
            AngleLeft = -.8f, AngleRight = .8f, AngleUp = .8f, AngleDown = -.8f };
        var right = left with { Position = new(.032f, 0, 0) };
        var hover = panel.ControlPoint(.5f, .5f, VrControlDepth.Hover);
        var pressed = panel.ControlPoint(.5f, .5f, VrControlDepth.Pressed);

        Assert.True(Project(hover, left) > Project(pressed, left));
        Assert.True(Project(hover, right) < Project(pressed, right));
        Assert.True(Project(pressed, left) > Project(surface, left));
        Assert.True(Project(pressed, right) < Project(surface, right));
        Assert.Equal(surface, panel.Hit(Vector3.Zero, -Vector3.UnitZ)!.Value.Position);

        float Project(Vector3 point, OpenXrEyeView eye)
        {
            var clip = Vector4.Transform(new Vector4(point, 1), VulkanDevice.MenuViewProjection(eye, panel.Anchor));
            return clip.X / clip.W;
        }
    }

    [Fact]
    public void AsymmetricEyesProjectTheSameWorkspacePointThatThePointerHits()
    {
        var workspace = new VrDialogWorkspace();
        var left = new OpenXrEyeView { Position = new(-.032f, 0, 0), Orientation = Quaternion.Identity,
            AngleLeft = MathF.Atan(-1.2f), AngleRight = MathF.Atan(.8f), AngleUp = .7f, AngleDown = -.7f };
        var right = new OpenXrEyeView { Position = new(.032f, 0, 0), Orientation = Quaternion.Identity,
            AngleLeft = MathF.Atan(-.8f), AngleRight = MathF.Atan(1.2f), AngleUp = .75f, AngleDown = -.6f };
        workspace.Capture(new VrDialogWorkspaceTests.FixtureDialog(EnumDialogType.Dialog), left, right, Quaternion.Identity);
        var panel = workspace.Geometry!.Value;
        var point = Vector3.Transform(panel.SurfacePoint(.55f, .5f), panel.PanelTransform);
        float angle = .12f; // 5% of the 2.4 m arc, at a radius of 1 m.
        var ray = new Vector3(MathF.Sin(angle), 0, -MathF.Cos(angle));
        var hit = panel.Hit(Vector3.Zero, ray);

        Assert.InRange(Vector3.Distance(point, hit!.Value.Position), 0, .00001f);
        Assert.Equal((1920, 1080), panel.Extent);
        Assert.Equal(.2f + (ray.X + .032f) / -ray.Z, Project(left).X, 5);
        Assert.Equal(-.2f + (ray.X - .032f) / -ray.Z, Project(right).X, 5);
        Assert.NotEqual(Project(left).Y, Project(right).Y);

        Vector2 Project(OpenXrEyeView eye)
        {
            var clip = Vector4.Transform(new Vector4(point, 1), VulkanDevice.MenuViewProjection(eye, panel.Anchor));
            return new(clip.X / clip.W, clip.Y / clip.W);
        }
    }

    [Theory]
    [InlineData("main menu", 0, true, false)]
    [InlineData("retained loading", 1, true, false)]
    [InlineData("escapemenu", 1, false, true)]
    public void RejectedEyeDiscardsBothEyesAndRetriesNextFrame(string panel, int failedEye, bool frontEnd, bool failOnCopy)
    {
        using var xr = new TestRuntime();
        List<string> errors = [];
        bool reject = true;
        var composer = new VrPanelComposer(errors.Add, (eye, _, _) =>
        {
            if (reject && !failOnCopy && eye == failedEye) throw new XrCompositionException("forced draw refusal");
        }, eye =>
        {
            if (reject && failOnCopy && eye == failedEye) throw new XrCompositionException("forced copy refusal");
            xr.MarkCopied(eye);
        });
        Vector4? background = frontEnd ? Vector4.One : null;

        for (int repeat = 0; repeat < 2; repeat++)
        {
            xr.BeginFrame();
            if (failedEye == 1)
            {
                Assert.True(composer.TryEye(xr, panel, 0, default, background));
                Assert.Equal(1, xr.CopiedEyes);
            }
            Assert.False(composer.TryEye(xr, panel, failedEye, default, background));
            Assert.Equal(0, xr.CopiedEyes);
            Assert.False(xr.ShouldRender);
            Assert.False(xr.MenuPanelInProjection);
            Assert.False(composer.TryEye(xr, "retained loading", 0, default, Vector4.One));
            xr.EndFrame(null, 0);
            Assert.False(xr.Submitted);
        }

        string error = Assert.Single(errors);
        Assert.Contains(panel, error);
        Assert.Contains(failedEye == 0 ? "left eye" : "right eye", error);
        Assert.Contains(failOnCopy ? "forced copy refusal" : "forced draw refusal", error);
        Assert.Contains("Stereo frame discarded; retrying next frame", error);

        reject = false;
        xr.BeginFrame();
        Assert.True(composer.TryEye(xr, panel, 0, default, background));
        Assert.True(composer.TryEye(xr, panel, 1, default, background));
        Assert.Equal(frontEnd, xr.MenuPanelInProjection);
        xr.EndFrame(null, 0);
        Assert.True(xr.Submitted);
    }

    [Fact]
    public void UnexpectedRendererFaultIsNotConvertedToMenuRetry()
    {
        using var xr = new TestRuntime();
        var composer = new VrPanelComposer(_ => throw new Exception("Unexpected menu diagnostic"),
            (_, _, _) => throw new InvalidOperationException("renderer invariant"), _ => { });
        xr.BeginFrame();
        Assert.Throws<InvalidOperationException>(() => composer.TryEye(xr, "main menu", 0, default));
    }

    private sealed class TestRuntime : XrRuntime
    {
        internal int CopiedEyes { get; private set; }
        internal bool Submitted { get; private set; }
        internal override void BeginFrame()
        {
            ShouldRender = true;
            CopiedEyes = 0;
            ClearComposedMenu();
        }
        internal override void EndFrame(FrameTimeline? submittedTimeline, ulong submittedValue)
        {
            Submitted = ShouldRender && CopiedEyes == 3;
            ShouldRender = false;
        }
        internal override (int Width, int Height) EyeExtent(int eye) => (2064, 2208);
        internal override void MarkCopied(int eye) => CopiedEyes |= 1 << eye;
        internal override void DiscardProjection() => CopiedEyes = 0;
        internal override void SuppressFrame(string? reason) => ShouldRender = false;
        internal override (Vector3 Position, Quaternion Heading) MenuAnchor => default;
        internal override OpenXrEyeView Eye(int eye) => default;
        internal override Image Image(int eye) => default;
        internal override void Attach(VulkanContext device) => throw new NotSupportedException();
        internal override void PollEvents() { }
        public override void Dispose() { }
    }
}
