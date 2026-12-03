using System.Numerics;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed class VrPanelComposer(Action<string> logError, VrPanelComposer.DrawEye draw, Action<int> copy)
{
    internal delegate void DrawEye(int eye, VrMenuPanels.Visuals visuals, Vector4? background);
    private readonly Dictionary<(string Panel, int? Eye, string Stage, string Detail), (long LastLog, int Repeats)> failures = [];

    internal VrPanelComposer(Action<string> logError, VulkanDevice device) : this(logError,
        (eye, visuals, background) =>
        {
            if (background != null) device.DrawMenuProjection(eye, [], background);
            if (!visuals.Panels.IsEmpty)
            {
                // Dialog Workspace depth starts fresh above the completed world and Gameplay HUD.
                device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1f);
                device.DrawMenuProjection(eye, visuals.Panels, null, visuals.Anchor, drawShadows: true,
                    timeMapDraw: DialogWorkspaceMapTrace.Active);
            }
            else if (visuals.Panel.Mesh != 0)
                device.DrawMenuProjection(eye, [visuals.Panel], null, visuals.Anchor, drawShadows: true);
            // World depth must not occlude the tracked controllers or ray.
            if (background == null && (!visuals.Controllers.IsEmpty || !visuals.Pointer.IsEmpty))
                device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1f);
            device.DrawMenuProjection(eye, visuals.Controllers, null, visuals.Anchor);
            device.DrawMenuProjection(eye, visuals.Pointer, null, visuals.Anchor);
        }, device.CopyOpenXrEye) { }

    internal bool TryEye(XrRuntime xr, string panel, int eye, VrMenuPanels.Visuals visuals, Vector4? background = null)
    {
        if (!xr.ShouldRender) return false;
        string stage = "draw panel and pointer";
        try
        {
            draw(eye, visuals, background);
            stage = "copy eye to OpenXR";
            copy(eye);
            if (eye == 1 && background.HasValue) xr.MarkComposedMenu();
            return true;
        }
        catch (XrCompositionException error)
        {
            return Drop(xr, panel, eye, stage, error);
        }
    }

    internal bool Drop(XrRuntime xr, string panel, int? eye, string stage, XrCompositionException error)
    {
        xr.DiscardProjection();
        xr.SuppressFrame("VR menu composition failed; stereo frame discarded.");
        var failure = (panel, eye, stage, error.Message);
        long now = Environment.TickCount64;
        bool seen = failures.TryGetValue(failure, out var previous);
        if (seen && now - previous.LastLog < 5000)
        {
            failures[failure] = (previous.LastLog, previous.Repeats + 1);
            return false;
        }
        if (!seen && failures.Count == 16)
            failures.Remove(failures.MinBy(entry => entry.Value.LastLog).Key);
        failures[failure] = (now, 0);
        var (width, height) = xr.EyeExtent(eye ?? 0);
        string location = eye is null ? "frame" : $"{(eye == 0 ? "left" : "right")} eye ({width}x{height}, {xr.ColorFormat})";
        string detail = error.Message.Replace('\r', ' ').Replace('\n', ' ').TrimEnd('.');
        string summary = previous.Repeats == 0 ? "" : $" ({previous.Repeats} identical failures suppressed)";
        logError($"[VR menu] {panel} | {location} | {stage}: {detail}. Stereo frame discarded; retrying next frame.{summary}");
        return false;
    }
}
