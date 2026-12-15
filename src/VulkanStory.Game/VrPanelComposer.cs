using System.Numerics;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed class VrPanelComposer(Action<string> logError, VrPanelComposer.DrawEye draw, Action<int> finish)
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
        }, device.FinishOpenXrEye) { }

    internal interface IWorldEyeObserver
    {
        void BeforeHud(int eye);
        void ObserveHotbar(int eye, bool drawn);
        void BeforeAim(int eye);
        void BeforeDialog(int eye, VrMenuPanels.Visuals visuals);
        void AfterDialog(int eye, VrMenuPanels.Visuals visuals);
        void AfterEye(int eye);
    }

    internal enum WorldEyeResult { Composed, HudFailed, DialogFailed }

    internal WorldEyeResult ComposeWorldEye(VulkanDevice device, XrRuntime xr, int eye,
        VrMenuPanels.PreparedHud minimap, VrMenuPanels.PreparedHud hotbar, VrMenuPanels.PreparedHud chat,
        VrMenuPanels panels, VrMenuPanels.GameplayAimVisuals aim, VrMenuPanels.Visuals dialog, bool hasDialog,
        IWorldEyeObserver? observer)
    {
        observer?.BeforeHud(eye);
        if (!TryDrawHudLayer(device, xr, eye, minimap, "compose minimap")) return WorldEyeResult.HudFailed;
        observer?.ObserveHotbar(eye, drawn: false);
        if (!TryDrawHudLayer(device, xr, eye, hotbar, "compose hotbar")) return WorldEyeResult.HudFailed;
        observer?.ObserveHotbar(eye, drawn: true);
        if (!TryDrawHudLayer(device, xr, eye, chat, "compose passive chat")) return WorldEyeResult.HudFailed;
        observer?.BeforeAim(eye);
        if (!panels.TryDrawGameplayAimEye(eye, aim)) return WorldEyeResult.HudFailed;

        if (hasDialog)
        {
            observer?.BeforeDialog(eye, dialog);
            if (!TryEye(xr, VrMenuPanels.WorldPanelName, eye, dialog)) return WorldEyeResult.DialogFailed;
            observer?.AfterDialog(eye, dialog);
        }
        else if (!TryFinishEye(xr, "Gameplay HUD", eye)) return WorldEyeResult.HudFailed;

        observer?.AfterEye(eye);
        return WorldEyeResult.Composed;
    }

    private bool TryDrawHudLayer(VulkanDevice device, XrRuntime xr, int eye, VrMenuPanels.PreparedHud hud, string stage)
    {
        if (hud.Surfaces.IsEmpty) return true;
        try
        {
            device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1);
            device.DrawMenuProjection(eye, hud.Surfaces, null, hud.Anchor);
            return true;
        }
        catch (XrCompositionException error) { return Drop(xr, "Gameplay HUD", eye, stage, error); }
    }

    internal bool TryEye(XrRuntime xr, string panel, int eye, VrMenuPanels.Visuals visuals, Vector4? background = null)
    {
        if (!xr.ShouldRender) return false;
        try { draw(eye, visuals, background); }
        catch (XrCompositionException error) { return Drop(xr, panel, eye, "draw panel and pointer", error); }
        if (!TryFinishEye(xr, panel, eye)) return false;
        if (eye == 1 && background.HasValue) xr.MarkComposedMenu();
        return true;
    }

    private bool TryFinishEye(XrRuntime xr, string panel, int eye)
    {
        try
        {
            finish(eye);
            return true;
        }
        catch (XrCompositionException error)
        {
            return Drop(xr, panel, eye, "finish OpenXR eye", error);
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
