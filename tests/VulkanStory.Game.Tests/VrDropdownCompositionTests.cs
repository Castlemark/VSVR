using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrDropdownCompositionTests
{
    [Fact]
    public void DropdownCaptureCanInstallAgainstTheSupportedStockComposer()
    {
        var harmony = new Harmony("vulkanstory.tests.dropdown-capture");
        try
        {
            VrDropdownCapture.Install(harmony);
            Assert.Contains(harmony.GetPatchedMethods(), method =>
                method.DeclaringType == typeof(GuiComposer) && method.Name == nameof(GuiComposer.Compose));
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpenDropdownKeepsItsHingeAtHoverDepthAndTiltsTheListInStereo(bool flat)
    {
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Shape: flat ? VrMenuPanelShape.Flat : VrMenuPanelShape.Cylinder);
        const float hinge = .4f, listRow = .53f;
        var left = new OpenXrEyeView { Position = new(-.032f, 0, 0), Orientation = Quaternion.Identity,
            AngleLeft = -.8f, AngleRight = .8f, AngleUp = .8f, AngleDown = -.8f };
        var right = left with { Position = new(.032f, 0, 0) };
        var closed = panel.ControlPoint(.5f, listRow, VrControlDepth.Hover);
        var open = panel.ControlPoint(.5f, listRow, VrControlDepth.Hover, hinge);
        Assert.Equal(panel.ControlPoint(.5f, hinge, VrControlDepth.Hover),
            panel.ControlPoint(.5f, hinge, VrControlDepth.Hover, hinge));
        Assert.True(Project(open, left) > Project(closed, left));
        Assert.True(Project(open, right) < Project(closed, right));
        var surface = panel.SurfacePoint(.5f, listRow);
        Assert.InRange(Vector3.Distance(surface, panel.Hit(Vector3.Zero, surface)!.Value.Position), 0, .00001f);

        float Project(Vector3 point, OpenXrEyeView eye)
        {
            var clip = Vector4.Transform(new Vector4(point, 1), VulkanDevice.MenuViewProjection(eye, panel.Anchor));
            return clip.X / clip.W;
        }
    }
}
