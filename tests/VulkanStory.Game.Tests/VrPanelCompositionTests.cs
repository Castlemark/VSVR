using System.Numerics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.GameContent;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;
using Image = Silk.NET.Vulkan.Image;

namespace VulkanStory.Game.Tests;

public sealed class VrPanelCompositionTests
{
    [Fact]
    [Trait("Category", "Vulkan")]
    public void SimulatedPanelsReplaceOnlyCoveredWorldDepthAcrossStereoTransitions()
    {
        using var device = new VulkanDevice
        {
            OpenXrEnabled = true, OpenXrSimulated = true, OpenXrSubmitReprojectionData = true,
            OpenXrSimulatedEyeSize = (80, 60), OpenXrSimulatedRightEyeSize = (90, 72),
            EnableStreamline = false, NativeShadersEnabled = false
        };
        Assert.True(device.Initialize(null, 80, 60, out string reason), reason);
        var composer = new VrPanelComposer(message => throw new Exception(message), device);
        var xr = device.OpenXr!;
        int mesh = 0, texture = 0, transparent = 0, additive = 0;
        foreach (string stage in new[] { "Menu", "Loading", "HUD", "Dialog", "Pause", "Unmatched", "Overlay",
                     "Fading", "Hidden", "Shadow", "Additive", "World" })
        {
            device.BeginOpenXrFrame();
            device.BeginFrame();
            if (mesh == 0)
            {
                mesh = device.CreateMesh(new VulkanStory.Contracts.MeshUploadData
                {
                    VerticesCount = 4, IndicesCount = 6, Indices = [0, 1, 2, 2, 3, 0],
                    xyz = [-.5f,-.5f,-1, .5f,-.5f,-1, .5f,.5f,-1, -.5f,.5f,-1],
                    Uv = [0,0, 1,0, 1,1, 0,1], Rgba = Enumerable.Repeat((byte)255, 16).ToArray()
                }, true);
                texture = device.CreateTexture2D(1, 1, VulkanStory.Contracts.TextureInternalFormat.Rgba8,
                    VulkanStory.Contracts.TexturePixelFormat.Rgba, 0, false);
                int paint = device.CreateFramebuffer(1, 1);
                device.AttachTexture(paint, VulkanStory.Contracts.FramebufferAttachment.ColorAttachment0, texture, 0);
                device.ClearNativeColor(paint, 0, 1, 1, 1, 1);
                transparent = device.CreateTexture2D(1, 1, VulkanStory.Contracts.TextureInternalFormat.Rgba8,
                    VulkanStory.Contracts.TexturePixelFormat.Rgba, 0, false);
                int empty = device.CreateFramebuffer(1, 1);
                device.AttachTexture(empty, VulkanStory.Contracts.FramebufferAttachment.ColorAttachment0, transparent, 0);
                device.ClearNativeColor(empty, 0, 0, 0, 0, 0);
                additive = device.CreateTexture2D(1, 1, VulkanStory.Contracts.TextureInternalFormat.Rgba8,
                    VulkanStory.Contracts.TexturePixelFormat.Rgba, 0, false);
                int glow = device.CreateFramebuffer(1, 1);
                device.AttachTexture(glow, VulkanStory.Contracts.FramebufferAttachment.ColorAttachment0, additive, 0);
                device.ClearNativeColor(glow, 0, 1, 0, 0, 0);
            }
            bool menu = stage is "Menu" or "Loading";
            for (int eye = 0; eye < 2; eye++)
            {
                device.SelectOpenXrDefaultFramebuffer(eye);
                using var composition = device.ScopeOpenXrEye(eye, menu ? XrRuntime.Projection.Menu : XrRuntime.Projection.World);
                const int target = VulkanStory.Render.Vulkan.Graph.PassDeclaration.DefaultFramebuffer;
                float world = eye == 0 ? .995f : .998f;
                var panel = new VulkanDevice.MenuSurface(mesh, texture, Premultiplied: true, PanelDepth: true);
                if (menu)
                {
                    Assert.True(composer.TryEye(xr, stage, eye, new(xr.MenuAnchor, panel, [], []),
                        stage == "Loading" ? Vector4.UnitW : Vector4.One));
                }
                else
                {
                    device.BeginOpenXrEye(eye);
                    device.ClearNativeColor(target, 0, 0, 0, 0, 1);
                    int source = device.CreateTexture2D(1, 1, VulkanStory.Contracts.TextureInternalFormat.DepthComponent32,
                        VulkanStory.Contracts.TexturePixelFormat.DepthComponent, 0, false);
                    int scene = device.CreateFramebuffer(1, 1);
                    device.AttachTexture(scene, VulkanStory.Contracts.FramebufferAttachment.DepthAttachment, source, 0);
                    device.ClearNativeDepth(scene, world);
                    device.CaptureOpenXrWorldDepth(source, .1f, 100);
                    device.ClearNativeDepth(target, 1);
                    var (width, height) = xr.EyeExtent(eye);
                    int artwork = stage switch { "Overlay" => texture, "Additive" => additive, _ => transparent };
                    Assert.True(device.TryComposeOpenXrUi(artwork, width, height));
                    if (stage == "Shadow")
                    {
                        var shadow = new VulkanDevice.MenuShadow(mesh, null, new Vector4(.5f, .5f, .5f, .5f), .5f, 1);
                        device.DrawMenuProjection(eye, [panel with { Texture = transparent, Shadow = shadow }],
                            null, drawShadows: true);
                    }
                    else if (stage is not ("World" or "Additive"))
                    {
                        device.ClearNativeDepth(target, 1);
                        float opacity = stage switch { "Hidden" => 0, "Fading" => .5f, _ => 1 };
                        device.DrawMenuProjection(eye, [panel with { Model = Matrix4x4.CreateTranslation(0, 0, -1),
                            Opacity = opacity }], null);
                    }
                    if (stage is "Dialog" or "Pause")
                        Assert.True(composer.TryEye(xr, stage, eye, new(xr.MenuAnchor, default, [], [], [panel])));
                    if (stage == "Unmatched" && eye == 0) device.ClearNativeColor(target, 0, 1, 0, 0, 1);
                }
                composition.Complete();
                bool valid = stage != "Unmatched" || eye != 0;
                Assert.Equal(valid, xr.Depth.Valid(eye, xr.SessionGeneration));
                if (!valid) continue;
                Assert.True(device.TryFramebufferAttachment(device.SimulatedEyeFramebuffer(eye), 0x8D00,
                    out int depth, out _, out _));
                var image = device.ReadTextureForParity(depth)!;
                Assert.Equal(menu || stage is "Overlay" or "Additive" ? 1 : world, image.Floats![0], 5);
                float expected = stage switch
                {
                    "Menu" or "Loading" => .950297f, "HUD" or "Unmatched" or "Overlay" or "Fading" => .950951f,
                    "Dialog" or "Pause" => .900901f, "Additive" => 1, _ => world
                };
                Assert.Equal(expected, image.Floats![(image.Height / 2) * image.Width + image.Width / 2], 5);
            }
            device.Present();
            Assert.Equal(!menu, xr.WorldSubmittedThisFrame);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(.012f, true)]
    [InlineData(.035f, true)]
    public void PanelThicknessExtendsBehindTheExistingFaceAndKeepsItsPointerPlane(float thickness, bool walled)
    {
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Shape: VrMenuPanelShape.Flat);
        var mesh = VrPanelRelief.Empty.Mesh(panel, VrControlDepth.Flat, false, thickness,
            new(.1f, .2f, .7f, .8f));
        float front = panel.SurfacePoint(.4f, .5f).Z;
        var z = Assert.IsType<float[]>(mesh.xyz).Where((_, i) => i % 3 == 2).ToArray();
        Assert.Equal(front - thickness, z.Min(), 5);
        Assert.Equal(front, z.Max(), 5);
        Assert.Equal(front, panel.Hit(new(panel.SurfacePoint(.4f, .5f).X, 0, 0), -Vector3.UnitZ)!.Value.Position.Z, 5);
        Assert.Equal(walled, z.Distinct().Count() > 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StockDialogSlabSamplesThePaintedFrameInsteadOfTheLayoutEnvelope(bool map)
    {
        var dialog = new VrDialogWorkspaceTests.FixtureDialog(EnumDialogType.Dialog);
        var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
        composer.Composed = composer.Enabled = true;
        var canvas = Bounds(map ? 222.5 : 22.5, 803.25, map ? 729.25 : 929.25, 823.5, ElementBounds.Empty);
        canvas.IsDrawingSurface = true;
        AccessTools.Field(typeof(GuiComposer), "bounds").SetValue(composer, canvas);
        var background = (GuiElementDialogBackground)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementDialogBackground));
        background.Bounds = Bounds(0, 0, map ? 722 : 929.25, 823.5, canvas);
        AccessTools.Field(typeof(GuiComposer), "staticElements").SetValue(composer,
            new Dictionary<string, GuiElement> { ["background"] = background });
        var tabs = (GuiElement)RuntimeHelpers.GetUninitializedObject(
            map ? typeof(GuiElementVerticalTabs) : typeof(GuiElementHorizontalTabs));
        tabs.Bounds = map ? Bounds(-200, 45, 200, 545, background.Bounds)
            : Bounds(5, -24, 350, 25, canvas);
        AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder")
            .SetValue(composer, new List<GuiElement> { tabs });
        dialog.Composers["dialog"] = composer;

        var extent = (Width: 4320, Height: 2430);
        var relief = Assert.IsType<VrPanelRelief>(VrPanelRelief.Capture(null, dialog.Composers.Values, extent,
            raise: 0, recess: 0, titleThickness: true));
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), extent,
            Shape: VrMenuPanelShape.Flat, Relief: relief);
        var layout = VrDialogWorkspace.PanelBounds(dialog)!.Value;
        Assert.Equal(22.5, layout.Left);
        Assert.Equal(951.75, layout.Right);
        Assert.Equal(map ? 803.25 : 779.25, layout.Top);
        var mesh = relief.Mesh(panel, VrControlDepth.Flat, false, .01f);
        var xyz = Assert.IsType<float[]>(mesh.xyz);
        var uv = Assert.IsType<float[]>(mesh.Uv);
        var rgba = Assert.IsType<byte[]>(mesh.Rgba);
        var walls = Enumerable.Range(0, mesh.VerticesCount).Where(i => rgba[i * 4] < 255).ToArray();
        Assert.NotEmpty(walls);
        Assert.Contains(walls, i => AtEdge(i, map ? 222 : 22));
        Assert.Contains(walls, i => AtEdge(i, map ? 944 : 951));
        Assert.All(walls, i => Assert.InRange((1 - uv[i * 2 + 1]) * extent.Height, 804.999f, 1623.501f));

        bool AtEdge(int i, int x) =>
            MathF.Abs(xyz[i * 3] - panel.SurfacePoint(x / (float)extent.Width, 0).X) < .00001f;

        static ElementBounds Bounds(double x, double y, double w, double h, ElementBounds parent) => new()
        {
            ParentBounds = parent, absFixedX = x, absFixedY = y, absInnerWidth = w, absInnerHeight = h,
        };
    }

    [Theory]
    [InlineData(920.75, 1080)]
    [InlineData(1760.75, 1920)]
    public void MapAndProspectingBothProduceWallsFromThePaintedComposerRasters(double prospectingX, int prospectingRight)
    {
        var map = Composer(100.75, 800.75, 710.75);
        var prospecting = Composer(prospectingX, 160.75, 100.75);
        var extent = (Width: 1920, Height: 1080);
        const float raise = .026f, thickness = .05f;
        var relief = Assert.IsType<VrPanelRelief>(VrPanelRelief.Capture(null, [map, prospecting], extent,
            raise, recess: 0, titleThickness: true));
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), extent, Relief: relief);
        var mesh = relief.Mesh(panel, VrControlDepth.Flat, false, thickness);
        var xyz = Assert.IsType<float[]>(mesh.xyz);
        var rgba = Assert.IsType<byte[]>(mesh.Rgba);
        var uv = Assert.IsType<float[]>(mesh.Uv);
        var indices = Assert.IsType<int[]>(mesh.Indices);
        CheckSide(prospectingRight, 0, raise, 115);
        CheckSide(prospectingRight, -thickness, 0, 160);
        CheckSide(900, -thickness, 0, 340);

        prospecting.Enabled = false;
        var closed = Assert.IsType<VrPanelRelief>(VrPanelRelief.Capture(relief, [map, prospecting], extent,
            raise, recess: 0, titleThickness: true));
        Assert.NotSame(relief, closed);
        Assert.Equal(0, closed.DepthAt((prospectingRight - 50f) / extent.Width, 115f / extent.Height));

        void CheckSide(int right, float from, float to, float y)
        {
            // Probe the visible fragment, not just the presence of side vertices. At an oblique eye
            // position the face sample falls outside the stock raster, while the side samples inside.
            Vector3 point = panel.ControlPoint(right / (float)extent.Width, y / extent.Height,
                VrControlDepth.Flat, reliefDepth: (from + to) / 2);
            Vector3 eye = new(point.X + .8f, point.Y, 0);
            Vector3 ray = Vector3.Normalize(point - eye);
            float depth = float.PositiveInfinity, alpha = 0;
            bool wall = false;
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                Vector3 edge1 = Position(b) - Position(a), edge2 = Position(c) - Position(a);
                Vector3 p = Vector3.Cross(ray, edge2);
                float determinant = Vector3.Dot(edge1, p);
                if (MathF.Abs(determinant) < .00000001f) continue;
                Vector3 delta = eye - Position(a), q = Vector3.Cross(delta, edge1);
                float s = Vector3.Dot(delta, p) / determinant, t = Vector3.Dot(ray, q) / determinant;
                float distance = Vector3.Dot(edge2, q) / determinant;
                if (s < 0 || t < 0 || s + t > 1 || distance <= 0 || distance > depth) continue;
                Vector2 sample = Texel(a) * (1 - s - t) + Texel(b) * s + Texel(c) * t;
                float coverage = Math.Max(Alpha(sample, 100, 900, 810),
                    Alpha(sample, (int)prospectingX, prospectingRight, 200));
                if (coverage == 0) continue; // Premultiplied menu projection discards before writing depth.
                (depth, alpha, wall) = (distance, coverage, rgba[a * 4] < 255);
            }
            Assert.True(wall, $"No visible wall at raster ({right}, {y}) with depth interval [{from}, {to}].");
            Assert.Equal(1, alpha);
            Assert.Equal(Vector3.Distance(eye, point), depth, 4);

            Vector3 Position(int i) => new(xyz[i * 3], xyz[i * 3 + 1], xyz[i * 3 + 2]);
            Vector2 Texel(int i) => new(uv[i * 2] * extent.Width, (1 - uv[i * 2 + 1]) * extent.Height);
            static float Alpha(Vector2 sample, int left, int right, int bottom) =>
                Math.Clamp(Math.Min(sample.X - left, right - sample.X) + .5f, 0, 1) *
                Math.Clamp(Math.Min(sample.Y - 100, bottom - sample.Y) + .5f, 0, 1);
        }

        static GuiComposer Composer(double x, double width, double height)
        {
            var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
            composer.Composed = composer.Enabled = true;
            var canvas = Bounds(x, 100.75, width, height, ElementBounds.Empty);
            canvas.IsDrawingSurface = true;
            AccessTools.Field(typeof(GuiComposer), "bounds").SetValue(composer, canvas);
            var background = (GuiElementDialogBackground)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementDialogBackground));
            background.Bounds = Bounds(0, 0, width, height, canvas);
            var title = (GuiElementDialogTitleBar)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementDialogTitleBar));
            title.Bounds = Bounds(0, 0, width, 31, canvas);
            AccessTools.Field(typeof(GuiComposer), "staticElements").SetValue(composer,
                new Dictionary<string, GuiElement> { ["background"] = background });
            AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder")
                .SetValue(composer, new List<GuiElement> { title });
            return composer;
        }

        static ElementBounds Bounds(double x, double y, double w, double h, ElementBounds parent) => new()
        {
            ParentBounds = parent, absFixedX = x, absFixedY = y, absInnerWidth = w, absInnerHeight = h,
        };
    }

    [Fact]
    public void MapReliefAddsViewportGeometryEvenWithPanelDepthAtZero()
    {
        var map = (GuiElementMap)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementMap));
        map.Bounds = new ElementBounds
        {
            ParentBounds = ElementBounds.Empty, absFixedX = 120, absFixedY = 150,
            absInnerWidth = 400, absInnerHeight = 300,
        };
        var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
        composer.Composed = composer.Enabled = true;
        AccessTools.Field(typeof(GuiComposer), "staticElements").SetValue(composer, new Dictionary<string, GuiElement>());
        AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder")
            .SetValue(composer, new List<GuiElement> { map });
        Assert.Null(VrPanelRelief.Capture(null, [composer], (800, 600), 0, 0));
        var relief = Assert.IsType<VrPanelRelief>(VrPanelRelief.Capture(null, [composer], (800, 600), 0, 0, mapHeight: true));
        Assert.Equal(new Vector4(.15f, .25f, .65f, .75f), relief.MapRect!.Value);
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (800, 600),
            Shape: VrMenuPanelShape.Flat, Relief: relief);
        var mesh = relief.Mesh(panel, VrControlDepth.Flat, false);
        Assert.True(mesh.VerticesCount > 1000);
        var rgba = Assert.IsType<byte[]>(mesh.Rgba);
        Assert.All(Enumerable.Range(0, mesh.VerticesCount), i => Assert.Equal((byte)0, rgba[i * 4 + 3]));
    }

    [Theory]
    [InlineData(.026f)]
    [InlineData(0f)]
    public void StockDialogTitleBarLiftsWhileBordersAndBodyStayFlat(float raise)
    {
        var title = (GuiElementDialogTitleBar)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementDialogTitleBar));
        title.Bounds = Bounds(100, 70, 600, 30);
        var background = (GuiElementDialogBackground)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementDialogBackground));
        background.Bounds = Bounds(100, 100, 600, 300);
        background.Shade = true;
        background.Alpha = .75f;
        AccessTools.Field(typeof(GuiElementDialogBackground), "strokeWidth").SetValue(background, 6d);
        var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
        composer.Composed = composer.Enabled = true;
        var canvas = Bounds(0, 0, 800, 600);
        canvas.IsDrawingSurface = true;
        title.Bounds.ParentBounds = background.Bounds.ParentBounds = canvas;
        AccessTools.Field(typeof(GuiComposer), "bounds").SetValue(composer, canvas);
        AccessTools.Field(typeof(GuiComposer), "staticElements").SetValue(composer,
            new Dictionary<string, GuiElement> { ["background"] = background });
        AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder").SetValue(composer,
            new List<GuiElement> { title });

        var relief = Assert.IsType<VrPanelRelief>(VrPanelRelief.Capture(null, [composer], (800, 600),
            raise, recess: 0, titleThickness: true));
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (800, 600),
            Shape: VrMenuPanelShape.Flat, Relief: relief);
        var mesh = relief.Mesh(panel, VrControlDepth.Flat, false, .01f);
        var positions = Assert.IsType<float[]>(mesh.xyz);
        var uvData = Assert.IsType<float[]>(mesh.Uv);
        var rgba = Assert.IsType<byte[]>(mesh.Rgba);
        var indices = Assert.IsType<int[]>(mesh.Indices);
        var titleTop = panel.SurfacePoint(.5f, 70f / 600);
        Assert.Contains(Enumerable.Range(0, mesh.VerticesCount), i =>
            rgba[i * 4] < 255 &&
            Math.Abs((1 - uvData[i * 2 + 1]) * 600 - 72f) < .001f &&
            Math.Abs(positions[i * 3 + 2] - titleTop.Z + .01f) < .00001f);

        Assert.DoesNotContain(Enumerable.Range(0, indices.Length / 3), triangle =>
        {
            var vertices = indices.AsSpan(triangle * 3, 3).ToArray();
            return vertices.All(i => rgba[i * 4] < 255 &&
                    Math.Abs(positions[i * 3 + 1] - panel.SurfacePoint(.5f, 100f / 600).Y) < .00001f) &&
                vertices.Any(i => positions[i * 3 + 2] < titleTop.Z - .005f);
        });

        Check(680, 85, raise); // Title and close icon area.
        Check(400, 101, 0);
        Check(101, 220, 0);
        Check(699, 220, 0);
        Check(400, 398, 0);
        Check(400, 220, 0);

        void Check(float x, float y, float expected)
        {
            var uv = new Vector2(x / 800, y / 600);
            var flat = panel.SurfacePoint(uv.X, uv.Y);
            var hit = panel.Hit(new(flat.X, flat.Y, 0), -Vector3.UnitZ)!.Value;
            Assert.Equal(expected, hit.Position.Z - flat.Z, 5);
            Assert.InRange(Vector2.Distance(uv, hit.Uv), 0, .00001f);
        }

        static ElementBounds Bounds(int x, int y, int width, int height) => new()
        {
            ParentBounds = ElementBounds.Empty, absFixedX = x, absFixedY = y,
            absInnerWidth = width, absInnerHeight = height,
        };
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ReliefSideWallsDoNotBecomePointerTargets(bool flat, bool raised)
    {
        var layout = new VrPanelRelief([new(new(.5f, .25f, .75f, .75f), raised)]);
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Shape: flat ? VrMenuPanelShape.Flat : VrMenuPanelShape.Cylinder, Relief: layout);
        layout.Mesh(panel, VrControlDepth.Flat, false);
        var middleOfGap = panel.SurfacePoint(.5f, .5f) + (raised ? .013f : -.013f) * Vector3.UnitZ;
        var direction = Vector3.Normalize(new Vector3(raised ? 1 : -1, 0, -2));
        Assert.Null(panel.Hit(middleOfGap - direction, direction));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReliefWallsConnectDistinctFacesWithoutChangingTheirOpacity(bool raised)
    {
        var layout = new VrPanelRelief([new(new(.25f, .25f, .75f, .75f), raised)]);
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Shape: VrMenuPanelShape.Flat, Relief: layout);
        var mesh = layout.Mesh(panel, VrControlDepth.Flat, false);
        var uv = Assert.IsType<float[]>(mesh.Uv);
        var rgba = Assert.IsType<byte[]>(mesh.Rgba);
        var xyz = Assert.IsType<float[]>(mesh.xyz);
        var indices = Assert.IsType<int[]>(mesh.Indices);
        float baseZ = panel.SurfacePoint(0, 0).Z;
        float reliefZ = baseZ + (raised ? .026f : -.026f);

        bool hasWall = Enumerable.Range(0, indices.Length / 3).Any(i =>
            xyz[indices[i * 3] * 3 + 2] != xyz[indices[i * 3 + 1] * 3 + 2] ||
            xyz[indices[i * 3] * 3 + 2] != xyz[indices[i * 3 + 2] * 3 + 2]);
        Assert.True(hasWall, "The relief boundary should have a wall connecting both depths.");
        var edge = Enumerable.Range(0, mesh.VerticesCount)
            .Where(i => uv[i * 2] == .25f && uv[i * 2 + 1] == .75f).ToArray();
        Assert.Contains(edge, i => xyz[i * 3 + 2] == baseZ && rgba[i * 4 + 3] == 0);
        Assert.Contains(edge, i => MathF.Abs(xyz[i * 3 + 2] - reliefZ) < .00001f && rgba[i * 4 + 3] == 255);
        float[] faceDepths = Enumerable.Range(0, indices.Length / 3).Select(i =>
            indices.AsSpan(i * 3, 3).ToArray().Select(vertex => xyz[vertex * 3 + 2]).ToArray())
            .Where(triangle => triangle.All(z => z == triangle[0])).Select(triangle => triangle[0]).ToArray();
        Assert.Equal(faceDepths.Order(), faceDepths);
    }

    [Fact]
    public void RaisedRegionsCloseAtTheEdgeOfACurvedCanvasWithoutPanelThickness()
    {
        var relief = new VrPanelRelief([new(new(.8f, .25f, 1, .75f), true)]);
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900), Relief: relief);
        var mesh = relief.Mesh(panel, VrControlDepth.Flat, false);
        var xyz = Assert.IsType<float[]>(mesh.xyz);
        var rgba = Assert.IsType<byte[]>(mesh.Rgba);
        var lip = panel.SurfacePoint(1, .25f);
        var foot = lip + panel.InwardNormal(lip) * relief.Raise;
        Assert.Contains(Enumerable.Range(0, mesh.VerticesCount), i => rgba[i * 4] < 255 &&
            Vector3.Distance(lip, new(xyz[i * 3], xyz[i * 3 + 1], xyz[i * 3 + 2])) < .00001f);
        Assert.Contains(Enumerable.Range(0, mesh.VerticesCount), i => rgba[i * 4] < 255 &&
            Vector3.Distance(foot, new(xyz[i * 3], xyz[i * 3 + 1], xyz[i * 3 + 2])) < .00001f);
    }

    [Fact]
    public void ObliqueRayHitsTheDrawnFaceOfATiltedSliderOnACurvedWell()
    {
        var geometry = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Relief: new([new(new(.6f, .3f, .9f, .7f), false)]));
        var center = new Vector2(.76f, .5f);
        var pose = new VrMenuPanels.ControlPose(VrControlDepth.Hover, center, Yaw: .22f,
            Lift: .05f, HalfSize: new(.10f, .08f));
        var face = new VrMenuPanels.ControlFace(geometry, pose);
        var mesh = VrReliefMesh.Control(geometry, pose.Depth, false, pose.Pivot, pose.HalfSize);
        var xyz = Assert.IsType<float[]>(mesh.xyz);
        var uv = Assert.IsType<float[]>(mesh.Uv);
        var indices = Assert.IsType<int[]>(mesh.Indices);
        int first = Array.FindIndex(indices, i => uv[i * 2] > .8f && uv[i * 2] < .81f &&
            uv[i * 2 + 1] == 0);
        Assert.True(first >= 0);
        int i0 = first / 3 * 3;
        var a = indices[i0];
        var b = indices[i0 + 1];
        var c = indices[i0 + 2];
        var expectedUv = RasterUv(a) * .25f + RasterUv(b) * .25f + RasterUv(c) * .5f;
        var model = face.Model(geometry.PanelTransform);
        var point = Vector3.Transform(Position(a) * .25f + Position(b) * .25f + Position(c) * .5f, model);
        var origin = new Vector3(-.2f, .3f, .1f);
        var direction = Vector3.Normalize(point - origin);
        var hit = VrMenuPanels.HitControlFace(face, model, origin, direction, 1000, 1450, _ => true)!.Value;
        Assert.InRange(Vector3.Distance(point, hit.Position), 0, .00001f);
        Assert.InRange(Vector2.Distance(expectedUv, hit.Uv), 0, .00001f);
        Assert.Null(VrMenuPanels.HitControlFace(face, model, origin, direction, 1000, 1450, _ => false));

        Vector3 Position(int i) => new(xyz[i * 3], xyz[i * 3 + 1], xyz[i * 3 + 2]);
        Vector2 RasterUv(int i) => new(uv[i * 2], 1 - uv[i * 2 + 1]);
    }

    [Fact]
    public void ControlWallFollowsTheStepUnderAControlThatOverhangsPanelRelief()
    {
        var relief = new VrPanelRelief([new(new(.25f, .25f, .47f, .75f), true)]);
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Shape: VrMenuPanelShape.Flat, Relief: relief);
        var mesh = VrReliefMesh.Control(panel, VrControlDepth.Hover, false, new(.5f, .5f), new(.125f, .0625f));
        var xyz = Assert.IsType<float[]>(mesh.xyz);
        var rgba = Assert.IsType<byte[]>(mesh.Rgba);
        var indices = Assert.IsType<int[]>(mesh.Indices);
        var edgeStep = panel.SurfacePoint(.47f, .4375f);
        Assert.Contains(Enumerable.Range(0, indices.Length / 3), i =>
        {
            var triangle = indices.AsSpan(i * 3, 3).ToArray();
            return triangle.All(AtStep) &&
                triangle.Where(v => rgba[v * 4 + 3] == 0)
                    .Select(v => MathF.Round(xyz[v * 3 + 2] - edgeStep.Z, 5)).Order().SequenceEqual([0f, .026f]);
        });

        bool AtStep(int i) =>
            MathF.Abs(xyz[i * 3] - edgeStep.X) < .00001f && MathF.Abs(xyz[i * 3 + 1] - edgeStep.Y) < .00001f;
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, .026f)]
    [InlineData(true, -.026f)]
    public void ControlWallsKeepTheirFootingWhileTheFaceLiftsAndTilts(bool flat, float supportDepth)
    {
        var support = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Shape: flat ? VrMenuPanelShape.Flat : VrMenuPanelShape.Cylinder, SurfaceOffset: supportDepth);
        var center = new Vector2(.5f, .5f);
        var half = new Vector2(.125f, .0625f);
        // The UV at this corner lies on a cylinder strip boundary.
        var corner = center - half;
        var pose = new VrMenuPanels.ControlPose(VrControlDepth.Hover, center, Yaw: .13f, Lift: .052f,
            HoverGrowth: 0);
        var mesh = VrReliefMesh.Control(support, pose.Depth, false, center, half);
        var xyz = Assert.IsType<float[]>(mesh.xyz);
        var rgba = Assert.IsType<byte[]>(mesh.Rgba);
        var uv = Assert.IsType<float[]>(mesh.Uv);
        var indices = Assert.IsType<int[]>(mesh.Indices);
        var edgeU = corner.X;
        var edgeV = 1 - corner.Y - .5f / support.Extent.Height;
        var cornerWall = Enumerable.Range(0, mesh.VerticesCount)
            .Where(i => rgba[i * 4] < 255 &&
                MathF.Abs(uv[i * 2] - edgeU) < .00001f && MathF.Abs(uv[i * 2 + 1] - edgeV) < .00001f)
            .ToArray();
        int foot = Assert.Single(cornerWall, i => rgba[i * 4 + 3] == 0);
        int lip = Assert.Single(cornerWall, i => rgba[i * 4 + 3] == 255);
        Assert.Contains(Enumerable.Range(0, indices.Length / 3), i =>
            indices.AsSpan(i * 3, 3).Contains(foot) && indices.AsSpan(i * 3, 3).Contains(lip));
        Vector3 background = support.SurfacePoint(corner.X, corner.Y);
        var normal = support.InwardNormal(background);
        Assert.InRange(Vector3.Distance(Position(foot), background + normal * supportDepth), 0, .00001f);
        var hover = Vector3.Transform(Position(lip), pose.Transform(support));
        var lowered = Vector3.Transform(Position(lip), (pose with { Lift = .016f }).Transform(support));
        Assert.Equal(.036f, Vector3.Distance(hover, lowered), 5);
        var level = Vector3.Transform(Position(lip), (pose with { Yaw = 0 }).Transform(support));
        Assert.True(MathF.Abs(hover.Z - level.Z) > .005f);

        Vector3 Position(int i) => new(xyz[i * 3], xyz[i * 3 + 1], xyz[i * 3 + 2]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RestingReliefProjectsAndPicksTheSameChildPixels(bool flat, bool raised)
    {
        var plain = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Shape: flat ? VrMenuPanelShape.Flat : VrMenuPanelShape.Cylinder);
        var layout = new VrPanelRelief([new(new(.25f, .25f, .75f, .65f), raised)]);
        var panel = plain with { Relief = layout };
        var mesh = layout.Mesh(panel, VrControlDepth.Flat, false);
        var start = new Vector3(.13f, -.06f, .09f);
        const float u = .25f, v = .25f;
        var flatPoint = plain.SurfacePoint(u, v);
        var normal = plain.InwardNormal(flatPoint);
        float expectedDepth = raised ? .026f : -.026f;
        Vector3 expected = flatPoint + expectedDepth * normal;
        var xyz = Assert.IsType<float[]>(mesh.xyz);
        Assert.Contains(Enumerable.Range(0, mesh.VerticesCount), i =>
            Vector3.Distance(expected, new(xyz[i * 3], xyz[i * 3 + 1], xyz[i * 3 + 2])) < .00001f);

        var child = new Vector2(.42f, .39f);
        var flatChild = plain.SurfacePoint(child.X, child.Y);
        var childPoint = flatChild + expectedDepth * plain.InwardNormal(flatChild);
        var direction = Vector3.Normalize(childPoint - start);
        var hit = panel.Hit(start, direction)!.Value;
        Assert.InRange(Vector2.Distance(child, hit.Uv), 0, .00001f);
        Assert.InRange(Vector3.Distance(childPoint, hit.Position), 0, .00001f);
        Assert.True(Vector2.Distance(child, plain.Hit(start, direction)!.Value.Uv) > .0001f);
    }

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
        foreach (float u in new[] { .45f, .5f, .55f })
        {
            var surface = panel.SurfacePoint(u, .52f);
            var shelf = panel.ControlPoint(u, .52f, VrControlDepth.Flat, onShelf: true);
            Assert.True(Disparity(shelf) > Disparity(surface));
            Assert.True(Disparity(shelf) < Disparity(panel.ControlPoint(u, .52f, VrControlDepth.Hover)));
            Assert.Equal(.026f, Vector3.Distance(surface, shelf), 5);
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
    [InlineData("main menu", 0, true)]
    [InlineData("retained loading", 1, true)]
    [InlineData("escapemenu", 1, false)]
    public void RejectedEyeDiscardsBothEyesAndRetriesNextFrame(string panel, int failedEye, bool frontEnd)
    {
        using var xr = new TestRuntime();
        List<string> errors = [];
        bool reject = true;
        var composer = new VrPanelComposer(errors.Add, (eye, _, _) =>
        {
            if (reject && eye == failedEye) throw new XrCompositionException("forced draw refusal");
        });
        Vector4? background = frontEnd ? Vector4.One : null;
        var projection = frontEnd ? XrRuntime.Projection.Menu : XrRuntime.Projection.World;

        for (int repeat = 0; repeat < 2; repeat++)
        {
            xr.BeginFrame();
            if (failedEye == 1)
            {
                Assert.True(composer.TryEye(xr, panel, 0, default, background));
                xr.CompleteEye(0, projection);
            }
            Assert.False(composer.TryEye(xr, panel, failedEye, default, background));
            Assert.False(xr.ShouldRender);
            Assert.False(composer.TryEye(xr, "retained loading", 0, default, Vector4.One));
            xr.EndFrame(null, 0);
            Assert.False(xr.Submitted);
        }

        string error = Assert.Single(errors);
        Assert.Contains(panel, error);
        Assert.Contains(failedEye == 0 ? "left eye" : "right eye", error);
        Assert.Contains("forced draw refusal", error);
        Assert.Contains("Stereo frame discarded; retrying next frame", error);

        reject = false;
        xr.BeginFrame();
        Assert.True(composer.TryEye(xr, panel, 0, default, background));
        xr.CompleteEye(0, projection);
        Assert.True(composer.TryEye(xr, panel, 1, default, background));
        Assert.Equal(XrRuntime.Projection.None, xr.ReadyProjection);
        xr.CompleteEye(1, projection);
        Assert.Equal(projection, xr.ReadyProjection);
        xr.EndFrame(null, 0);
        Assert.True(xr.Submitted);
    }

    [Fact]
    public void RetainedMenuRequiresTwoNewEyesAfterPartialWorld()
    {
        using var xr = new TestRuntime();
        xr.BeginFrame();
        xr.CompleteEye(0, XrRuntime.Projection.World);
        xr.CompleteEye(1, XrRuntime.Projection.Menu);
        Assert.Equal(XrRuntime.Projection.None, xr.ReadyProjection);
        xr.DiscardProjection();
        xr.CompleteEye(0, XrRuntime.Projection.Menu);
        Assert.Equal(XrRuntime.Projection.None, xr.ReadyProjection);
        xr.CompleteEye(1, XrRuntime.Projection.Menu);
        Assert.Equal(XrRuntime.Projection.Menu, xr.ReadyProjection);
    }

    [Fact]
    public void UnexpectedRendererFaultIsNotConvertedToMenuRetry()
    {
        using var xr = new TestRuntime();
        var composer = new VrPanelComposer(_ => throw new Exception("Unexpected menu diagnostic"),
            (_, _, _) => throw new InvalidOperationException("renderer invariant"));
        xr.BeginFrame();
        Assert.Throws<InvalidOperationException>(() => composer.TryEye(xr, "main menu", 0, default));
    }

    private sealed class TestRuntime : XrRuntime
    {
        internal bool Submitted { get; private set; }
        internal override void BeginFrame()
        {
            ShouldRender = true;
            DiscardProjection();
        }
        internal override void EndFrame(FrameTimeline? submittedTimeline, ulong submittedValue)
        {
            Submitted = ReadyProjection != Projection.None;
            ShouldRender = false;
        }
        internal override (int Width, int Height) EyeExtent(int eye) => (2064, 2208);
        internal override void SuppressFrame(string? reason) => ShouldRender = false;
        internal override (Vector3 Position, Quaternion Heading) MenuAnchor => default;
        internal override OpenXrEyeView Eye(int eye) => default;
        internal override Image Image(int eye) => default;
        internal override void Attach(VulkanContext device) => throw new NotSupportedException();
        internal override void PollEvents() { }
        public override void Dispose() { }
    }
}
