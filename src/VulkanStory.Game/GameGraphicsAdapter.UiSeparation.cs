using VulkanStory.Render.Vulkan;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

// Retained VulkanClientPlatform.UiSeparation bodies and shader sources.
// Baseline 386e0d05386d0b228b439d09aeca851428f7bbf3; state belongs to this adapter.
internal sealed partial class GameGraphicsAdapter
{
    private readonly NativeFullscreenPass nativeSceneNoHudCopy = new("ui-compose", [], ["uiTex"]);
    private readonly NativeFullscreenPass nativeUiCompose = new("ui-compose", [], ["uiTex"]);
    private readonly NativeFullscreenPass nativeGeneratedUiCompose = new("ui-compose", [], ["uiTex"]);
    private int uiComposeProgram;
    private bool uiComposeFailed;
    internal bool UiScopeOpen => Stated.UiImageFramebuffer > 0 && !capturingControl;
    private readonly List<FrameBufferRef> worldDialogTargets = [];
    private readonly FrameBufferRef?[] hudCaptureTargets = new FrameBufferRef?[(int)HudCaptureKind.Count];
    private FrameBufferRef? separatedControl, controlForeground;
    private bool capturingControl;
    private int controlParentFramebuffer, controlDepthAttachment;
    private readonly List<FrameBufferRef> stockControlLayers = [];
    private int stockControlLayerCount;

    internal int NativeStockControlFramebuffer => NativeDefaultTarget;

    internal void BeginStockControlLayers((int Width, int Height) extent)
    {
        stockControlLayerCount = 0;
        if (stockControlLayers.Count > 0 && (stockControlLayers[0].Width, stockControlLayers[0].Height) != extent)
            ReleaseStockControlLayers();
    }

    internal bool CanSplitStockControlLayer => stockControlLayerCount == 0;

    internal int BindStockControlLayer((int Width, int Height) extent, int parent)
    {
        if (stockControlLayerCount == stockControlLayers.Count)
            stockControlLayers.Add(CreateOwnedTarget(extent.Width, extent.Height, withDepth: false));
        var target = stockControlLayers[stockControlLayerCount++];
        BindShelfLayer(target, parent);
        return target.ColorTextureIds[0];
    }

    internal void ReleaseStockControlLayers()
    {
        foreach (var target in stockControlLayers)
            DisposeFramebufferCore(RequireLifecycleDevice(), target, disposeTextures: true);
        stockControlLayers.Clear();
    }

    internal bool CanBeginControlCapture((int Width, int Height) extent, bool world = false, bool allowScissor = false)
    {
        // A scissored control must not move past its authored viewport.
        var viewport = Stated.Viewport;
        int parent = Stated.UiImageFramebuffer;
        return (allowScissor || !Stated.ScissorEnabled) && !capturingControl && (world ? parent != 0 : parent == 0) &&
            CurrentTargetId == NativeDefaultTarget &&
            viewport.Offset.X == 0 && viewport.Offset.Y == 0 &&
            viewport.Extent.Width == extent.Width && viewport.Extent.Height == extent.Height &&
            UiComposeProgram() > 0 && RequireDevice().NativeFramebufferDepthTexture(NativeDefaultTarget) != 0;
    }

    internal bool TryBeginControlCapture((int Width, int Height) extent, bool world = false, bool allowScissor = false)
    {
        if (!CanBeginControlCapture(extent, world, allowScissor)) return false;
        int parent = Stated.UiImageFramebuffer;
        var renderer = RequireDevice();
        int depth = renderer.NativeFramebufferDepthTexture(NativeDefaultTarget);
        if (separatedControl != null && (separatedControl.Width, separatedControl.Height) != extent)
            ReleaseControlCapture();
        separatedControl ??= CreateLayer();
        controlForeground ??= CreateLayer();
        if (controlDepthAttachment != depth)
        {
            // These layers borrow the current panel's depth, including when
            // a different dialog owns the split next frame.
            renderer.AttachTexture(separatedControl.FboId, FramebufferAttachment.DepthAttachment, depth, 0);
            renderer.AttachTexture(controlForeground.FboId, FramebufferAttachment.DepthAttachment, depth, 0);
            controlDepthAttachment = depth;
        }
        controlParentFramebuffer = parent;
        BindControlTarget(separatedControl);
        capturingControl = true;
        return true;

        FrameBufferRef CreateLayer() => CreateOwnedTarget(extent.Width, extent.Height, withDepth: false);
    }

    internal void BeginControlForeground() => BindControlTarget(controlForeground!);

    private void BindControlTarget(FrameBufferRef target)
    {
        var renderer = RequireDevice();
        renderer.ClearNativeColor(target.FboId, 0, 0, 0, 0, 0);
        SelectWorldDialogFramebuffer(target.FboId);
        Viewport(target.Width, target.Height);
    }

    internal (int Control, int Foreground) ControlImages =>
        (separatedControl!.ColorTextureIds[0], controlForeground!.ColorTextureIds[0]);

    internal void RestoreControlCapture((int Width, int Height) extent)
    {
        SelectWorldDialogFramebuffer(controlParentFramebuffer);
        capturingControl = false;
        Viewport(extent.Width, extent.Height);
    }

    internal void ReleaseControlCapture()
    {
        if (separatedControl != null)
            DisposeFramebufferCore(RequireLifecycleDevice(), separatedControl, disposeTextures: true);
        if (controlForeground != null)
            DisposeFramebufferCore(RequireLifecycleDevice(), controlForeground, disposeTextures: true);
        separatedControl = controlForeground = null;
        controlDepthAttachment = 0;
    }

    internal void BeginWorldDialogCapture(int index, (int Width, int Height) extent)
    {
        if (!UiScopeOpen) throw new InvalidOperationException("VR dialog capture requires the stock UI target.");
        if (worldDialogTargets.Count != 0 && (worldDialogTargets[0].Width, worldDialogTargets[0].Height) != extent)
            ReleaseWorldDialogCapture();
        if (index == worldDialogTargets.Count)
        {
            var (width, height) = extent;
            worldDialogTargets.Add(CreateOwnedTarget(width, height, withDepth: true));
        }
        BindWorldUiCapture(worldDialogTargets[index]);
    }

    internal enum HudCaptureKind { Hotbar, SurvivalMeters, PassiveChat, Minimap, MinimapMirror, AimInfo, AimHelp, Count }

    internal int CaptureGameplayHudArtwork((int Width, int Height) extent, GuiDialog dialog, float delta, HudCaptureKind kind,
        Action<VrMapAnnotationCapture.Icon>? mapIcon = null)
    {
        ref var target = ref hudCaptureTargets[(int)kind];
        if (!UiScopeOpen) throw new InvalidOperationException("Gameplay HUD capture requires the stock UI target.");
        if (target != null && (target.Width, target.Height) != extent) ReleaseHudTarget(ref target);
        target ??= CreateOwnedTarget(extent.Width, extent.Height, withDepth: true);
        using var timing = RequireDevice().BeginGpuSection("xr_hud_capture");
        using var state = SaveWorldUiCaptureState();
        BindWorldUiCapture(target);
        if (mapIcon == null) dialog.OnRenderGUI(delta);
        else VrMapAnnotationCapture.Render(() => dialog.OnRenderGUI(delta), mapIcon);
        return target.ColorTextureIds[0];
    }

    internal WorldUiCaptureState SaveWorldUiCaptureState() => new(this);

    internal readonly ref struct WorldUiCaptureState(GameGraphicsAdapter graphics)
    {
        private readonly int framebuffer = graphics.Stated.UiImageFramebuffer;
        private readonly Silk.NET.Vulkan.Rect2D viewport = graphics.Stated.Viewport;
        private readonly Silk.NET.Vulkan.Rect2D scissor = graphics.Stated.Scissor;
        private readonly bool scissorEnabled = graphics.Stated.ScissorEnabled;

        public void Dispose()
        {
            graphics.SelectWorldDialogFramebuffer(framebuffer);
            graphics.Stated.Viewport = viewport;
            graphics.Stated.Scissor = scissor;
            graphics.Stated.ScissorEnabled = scissorEnabled;
        }
    }

    internal void ReleaseGameplayHudCaptures()
    {
        foreach (ref var target in hudCaptureTargets.AsSpan()) ReleaseHudTarget(ref target);
    }

    private void ReleaseHudTarget(ref FrameBufferRef? target)
    {
        if (target == null) return;
        DisposeFramebufferCore(RequireLifecycleDevice(), target, disposeTextures: true);
        target = null;
    }

    private void BindWorldUiCapture(FrameBufferRef target)
    {
        var renderer = RequireDevice();
        renderer.ClearNativeColor(target.FboId, 0, 0, 0, 0, 0);
        renderer.ClearNativeDepth(target.FboId, 1);
        SelectWorldDialogFramebuffer(target.FboId);
        Viewport(target.Width, target.Height);
    }

    internal void SelectWorldDialogFramebuffer(int framebuffer)
    {
        RequireDevice().RedirectDefaultFramebuffer(framebuffer);
        Stated.UiImageFramebuffer = framebuffer;
        LoadFramebuffer(EnumFrameBuffer.Default);
    }

    internal int WorldDialogImage(int index)
    {
        return worldDialogTargets[index].ColorTextureIds[0];
    }

    internal void ReleaseWorldDialogCapture(int keep = 0)
    {
        for (int i = worldDialogTargets.Count - 1; i >= keep; i--)
        {
            DisposeFramebufferCore(RequireLifecycleDevice(), worldDialogTargets[i], disposeTextures: true);
            worldDialogTargets.RemoveAt(i);
        }
    }

    private string OwnedShaderSource(string pass, string stage)
    {
        // This renderer also owns the early menu, before the mod AssetsLoaded
        // stage. Read the game's selected base-asset map, as ShaderRegistry does.
        // The same map contains selected mod overrides after their normal load.
        IAsset? replacement = OwnedShaderAsset(new AssetLocation("shaders/" + pass + "." + stage));
        if (replacement != null) return replacement.ToText();
        return EmbeddedShaderSource(pass + "." + stage) ?? throw new InvalidOperationException("Owned shader is missing: " + pass);
    }
    private int UiComposeProgram() => OwnedProgram("ui-compose", ref uiComposeProgram, ref uiComposeFailed);
    private int OwnedProgram(string pass, ref int program, ref bool failed, string prefix = "")
    {
        var renderer = RequireDevice();
        if (program > 0 || failed) return program;
        try
        {
            var includes = new HashSet<string>(StringComparer.Ordinal);
            var vertex = new ShaderStageDefinition { Type = ShaderStageType.VertexShader,
                Code = ExpandOwnedShaderIncludes(OwnedShaderSource(pass, "vsh"), includes), PrefixCode = prefix };
            var fragment = new ShaderStageDefinition { Type = ShaderStageType.FragmentShader,
                Code = ExpandOwnedShaderIncludes(OwnedShaderSource(pass, "fsh"), includes), PrefixCode = prefix };
            if (renderer.CompileShader(vertex) && renderer.CompileShader(fragment))
                program = renderer.LinkProgram(new ShaderProgramDefinition(pass, vertex, fragment, null, includes));
        }
        catch (Exception error)
        {
            failed = true;
            platform!.Logger.Error("VulkanStory: owned shader '{0}' failed: {1}", pass, error.Message);
            return 0;
        }
        if (program <= 0)
        {
            failed = true;
            platform!.Logger.Error("VulkanStory: owned shader '{0}' failed: {1}", pass, renderer.GetError());
        }
        return program;
    }
    private Vintagestory.API.Client.FrameBufferRef? UiTarget(int index)
    {
        var targets = platform!.FrameBuffers;
        return index >= 0 && targets != null && index < targets.Count &&
            targets[index] is { Disposed: false, ColorTextureIds.Length: > 0 } target ? target : null;
    }
    /// <summary>Copies the completed current scene into the HUD-free display-sized target before UI drawing.</summary>
    internal void CaptureSceneNoHud()
    {
        var renderer = RequireDevice();
        SceneNoHudCaptured = false;
        var snapshot = UiTarget(sceneNoHudIndex);
        if (snapshot == null || renderer.DefaultColorTextureId <= 0) return;
        int program = UiComposeProgram();
        if (program <= 0) return;
        int scene = renderer.DefaultColorTextureId;
        var pipeline = NativePipelineFor(nativeSceneNoHudCopy, program, snapshot.FboId);
        try
        {
            if (pipeline != null && BeginNativeBlitPass("SceneNoHud/" + SceneNoHudIndex,
                snapshot.FboId, snapshot.Width, snapshot.Height, [scene]))
                SceneNoHudCaptured = renderer.DrawNativeFullscreen(pipeline,
                    [new NativeTexture(nativeSceneNoHudCopy.Samplers[0], scene)], requirePipeline: true);
        }
        finally { renderer.EndNativePass(); }
    }
    /// <summary>Redirects UI writes to the separate premultiplied UI target after preserving the HUD-free scene; scope cleanup restores the scene target.</summary>
    internal void OpenUiScope()
    {
        var renderer = RequireDevice();
        CloseUiScope();
        var ui = UiTarget(uiTargetIndex);
        if (ui == null || UiComposeProgram() <= 0) return;
        renderer.ClearNativeColor(ui.FboId, 0, 0f, 0f, 0f, 0f);
        renderer.ClearNativeDepth(ui.FboId, 1f);
        renderer.RedirectDefaultFramebuffer(ui.FboId);
        Stated.UiImageFramebuffer = ui.FboId;
    }
    /// <summary>Closes any open UI scope and composites its premultiplied image over the real scene.</summary>
    internal void ComposeUiTarget()
    {
        var renderer = RequireDevice();
        if (!UiScopeOpen) return;
        var ui = UiTarget(uiTargetIndex);
        CloseUiScope();
        LoadFramebuffer(EnumFrameBuffer.Default);
        renderer.ClearNativeDepth(NativeDefaultTarget, 1f);
        ToggleBlend(true, EnumBlendMode.Standard);
        if (ui == null || uiComposeProgram <= 0) return;
        var display = RequireFramebufferHost().PixelSize();
        ComposeUiImage(ui.ColorTextureIds[0], display.Width, display.Height);
    }

    internal void ComposeUiImage(int color, int width, int height)
    {
        var renderer = RequireDevice();
        if (renderer.TryComposeOpenXrUi(color, width, height)) return;
        AttachmentBlend[] blend = [AttachmentBlend.For(true, RenderBlendMode.PremultipliedAlpha)];
        var pipeline = NativePipelineFor(nativeUiCompose, uiComposeProgram, NativeDefaultTarget, blend);
        try
        {
            bool drawn = pipeline != null && BeginNativeBlitPass("UiCompose/Default", NativeDefaultTarget,
                width, height, [color]) &&
                renderer.DrawNativeFullscreen(pipeline, [new NativeTexture(nativeUiCompose.Samplers[0], color)], requirePipeline: true);
            if (!drawn && renderer.ComposingOpenXrEye)
                throw new XrCompositionException("Could not compose the stock UI");
        }
        finally { renderer.EndNativePass(); }
    }
    /// <summary>Composites the separate UI image over one generated output target.</summary>
    /// <param name="output">Generated frame target.</param>
    /// <param name="ui">Matching separate premultiplied UI target.</param>
    /// <returns>True when native composition succeeded; false when its prerequisites/pass decline.</returns>
    internal bool ComposeGeneratedFrameUi(FrameBufferRef output, FrameBufferRef ui)
    {
        var renderer = RequireDevice();
        int program = UiComposeProgram();
        if (program <= 0) return false;
        AttachmentBlend[] blend = [AttachmentBlend.For(true, RenderBlendMode.PremultipliedAlpha)];
        var pipeline = NativePipelineFor(nativeGeneratedUiCompose, program, output.FboId, blend);
        try
        {
            return pipeline != null && BeginNativeBlitPass("UiCompose/Generated", output.FboId,
                output.Width, output.Height, [ui.ColorTextureIds[0]]) &&
                renderer.DrawNativeFullscreen(pipeline,
                    [new NativeTexture(nativeGeneratedUiCompose.Samplers[0], ui.ColorTextureIds[0])], requirePipeline: true);
        }
        finally { renderer.EndNativePass(); }
    }
    internal void ClearUiOrDefaultDepth(float depth)
    {
        var renderer = RequireDevice();
        int target = NativeDefaultTarget;
        renderer.ClearNativeDepth(target, depth);
    }
    /// <summary>Closes UI redirection after failed or aborted drawing so later operations cannot remain bound to the UI target.</summary>
    internal void AbortUiScope() { RequireDevice(); CloseUiScope(); }
    internal void ReloadUiProgram()
    {
        var renderer = RequireDevice();
        CloseUiScope();
        if (uiComposeProgram > 0) renderer.DeleteProgram(uiComposeProgram);
        uiComposeProgram = 0; uiComposeFailed = false;
        nativeSceneNoHudCopy.Pipeline = nativeUiCompose.Pipeline = nativeGeneratedUiCompose.Pipeline = null;
    }
}
