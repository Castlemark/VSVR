using System.Numerics;
using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private readonly VrControlLift menuCellLift = new();
    private (GuiElementMainMenuCell Cell, bool Edit)? animatedMenuCell;

    private void ResetMenuCellMotion()
    {
        animatedMenuCell = null;
        menuCellLift.Reset();
    }

    private bool TryRenderMenuCell(Action draw, float delta)
    {
        if (depthSecondary is not { } owner || DepthSettings.VrControlLiftCm <= 0 ||
            menuRay?.PanelUv is not { } uv) return false;
        var extent = frontEndGeometry.Extent;
        var point = MenuGuiPointer.RasterPoint(uv, extent);
        if (VrControlCapture.TopAt(depthPrimary, point) != null ||
            VrMenuCellCapture.At(owner, point) is not { } part) return false;

        var key = (part.Cell, part.Edit);
        if (animatedMenuCell != key) menuCellLift.Reset();
        animatedMenuCell = key;
        var depth = input.PressedMenuCell == key ? VrControlDepth.Pressed : VrControlDepth.Hover;
        var half = new Vector2((part.End - part.Start) * .5f / extent.Width, (part.Bottom - part.Top) * .5f / extent.Height);
        var pivot = new Vector2((float)part.Start / extent.Width, (float)part.Top / extent.Height) + half;
        // A wide main action must not grow over the much narrower Edit action.
        var pose = new ControlPose(depth, pivot, Lift: menuCellLift.Sample(part.Cell, depth, delta), HalfSize: half,
            LiftScale: DepthSettings.VrControlLiftCm * (.01f / .052f), HoverGrowth: 0);
        var tooltip = VrMenuCellCapture.WorldTooltip(owner, part);
        int raisedTarget = 0;
        try { MenuGuiPointer.RenderWithPointer(menuRay, extent, Render); }
        finally
        {
            if (controlSeparated)
            {
                graphics.RestoreControlCapture(extent);
                controlDepth = depth;
                frontEndControlPose = pose;
                frontEndRaised = new(part.Cell, owner, null, new(frontEndGeometry, pose), part);
            }
        }
        return true;

        void Render() => VrMenuCellCapture.Render(draw, Capture, tooltip, CaptureTooltip);

        bool Capture(GuiElementMainMenuCell cell, ICoreClientAPI api, float dt)
        {
            if (!ReferenceEquals(cell, part.Cell) || controlSeparated) return false;
            var state = graphics.Stated;
            var scissor = state.Scissor;
            bool clipped = state.ScissorEnabled;
            int bottom = extent.Height - part.Bottom;
            if (part.Left < 0 || part.Right > extent.Width || bottom < 0 || part.Top < 0 ||
                clipped && (part.Left < scissor.Offset.X || part.Right > scissor.Offset.X + scissor.Extent.Width ||
                    bottom < scissor.Offset.Y || extent.Height - part.Top > scissor.Offset.Y + scissor.Extent.Height))
                return false;
            if (!graphics.TryBeginControlCapture(extent, allowScissor: true)) return false;
            controlSeparated = true;
            raisedTarget = graphics.Stated.UiImageFramebuffer;
            try
            {
                DrawSegment(part.Start, part.End);
                graphics.BeginControlForeground();
                DrawSegment(part.Edit ? part.Left : part.Split, part.Edit ? part.Split : part.Right);
            }
            finally
            {
                state.Scissor = scissor;
                state.ScissorEnabled = clipped;
            }
            return true;

            void DrawSegment(int left, int right)
            {
                state.Scissor = new Rect2D(new Offset2D(left, bottom), new Extent2D((uint)(right - left), (uint)(part.Bottom - part.Top)));
                state.ScissorEnabled = true;
                cell.OnRenderInteractiveElements(api, dt);
            }
        }

        bool CaptureTooltip(GuiElementHoverText element, float dt)
        {
            if (raisedTarget == 0) return false;
            var state = graphics.Stated;
            int previous = state.UiImageFramebuffer;
            var viewport = state.Viewport;
            // Stock draws this after the rows. Append it to the raised artwork without clearing it
            // or reapplying the row's segment scissor; stock still decides if and where it appears.
            try
            {
                graphics.SelectWorldDialogFramebuffer(raisedTarget);
                state.Viewport = viewport;
                element.RenderInteractiveElements(dt);
            }
            finally
            {
                graphics.SelectWorldDialogFramebuffer(previous);
                state.Viewport = viewport;
            }
            return true;
        }
    }
}
