using Silk.NET.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    internal bool OpenXrEnabled { get; set; }
    internal bool OpenXrHalfRate { get; set; }
    internal bool OpenXrFoveationEnabled { get; set; }
    internal bool OpenXrSimulated { get; set; }
    internal (int Width, int Height) OpenXrSimulatedEyeSize { get; set; }
    internal (int Width, int Height) OpenXrSimulatedRightEyeSize { get; set; }
    internal XrRuntime? OpenXr { get; private set; }
    internal bool SuppressOpenXrDesktopMirror => OpenXr is OpenXrRuntime { Running: true };
    internal bool OpenXrDesktopMirrorBypassedThisFrame { get; private set; }
    internal string OpenXrStatus => OpenXr is { } xr ? xr.Status + " " + xr.FrameStatus +
        (xr is OpenXrRuntime real ? "\n" + real.PacingStatus : "") : openXrRefusal ?? "OpenXR disabled.";
    private string? openXrRefusal;
    private (int Framebuffer, int Color, int Depth) openXrAlternateDefault;
    private (int Framebuffer, int Color, int Depth) openXrMenuDefault;
    private readonly (int Framebuffer, int Color, int Depth)[] openXrLoadingBackdrops = new (int, int, int)[2];
    private int openXrLoadingBackdropSlot = -1;
    private readonly Dictionary<ulong, int> openXrColorViews = [];
    private readonly (int Framebuffer, int Depth)[] openXrEyes = new (int, int)[2];
    private (int Framebuffer, int Color, int Depth) savedEyeRaster;
    private int savedEyeBinding, savedEyeRedirect;
    private int directEye = -1;
    internal bool ComposingOpenXrEye => directEye >= 0;
    internal int SimulatedEyeFramebuffer(int eye) =>
        OpenXr is SimulatedXrRuntime { ShouldRender: true } ? openXrEyes[eye].Framebuffer : 0;
    internal static readonly (byte R, byte G, byte B) OpenXrMarkerRim = (36, 67, 83);
    internal static readonly (byte R, byte G, byte B) OpenXrMarkerCore = (126, 196, 226);
    private bool openXrRightDefaultActive;

    private void PrepareOpenXr(bool headless)
    {
        if (!OpenXrEnabled) return;
        if (OpenXrSimulated)
        {
            OpenXr = SimulatedXrRuntime.Create(OpenXrSimulatedEyeSize, OpenXrSimulatedRightEyeSize);
            return;
        }
        if (headless) return;
        try { OpenXr = OpenXrRuntime.Create(OpenXrHalfRate); }
        catch (Exception error)
        {
            openXrRefusal = "OpenXR unavailable: " + error.Message;
            AddDiagnostic(openXrRefusal);
            throw new InvalidOperationException(openXrRefusal, error);
        }
    }

    private void CreateOpenXrFramebuffers(XrRuntime xr)
    {
        var left = xr.EyeExtent(0);
        bool distinct = xr.EyeExtent(1) != left;
        for (int eye = 0; eye < (distinct ? 2 : 1); eye++)
        {
            var (width, height) = xr.EyeExtent(eye);
            try
            {
                if (eye == 0) CreateDefaultFramebuffer((uint)width, (uint)height);
                else openXrAlternateDefault = AllocateDefaultFramebuffer((uint)width, (uint)height);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Cannot allocate Vulkan output for XR eye {eye} at {width}x{height}.", error);
            }
        }
    }

    internal void SelectOpenXrDefaultFramebuffer(int eye)
    {
        bool right = eye == 1 && openXrAlternateDefault.Framebuffer != 0;
        if (right == openXrRightDefaultActive) return;
        var previous = (_defaultFramebuffer, _defaultColor, _defaultDepth);
        (_defaultFramebuffer, _defaultColor, _defaultDepth) = openXrAlternateDefault;
        openXrAlternateDefault = previous;
        openXrRightDefaultActive = right;
    }

    internal (int Width, int Height) OpenXrMenuExtent { get; private set; }

    internal void BeginOpenXrFrame() => OpenXr?.BeginFrame();

    // Gameplay binds lazily at scene presentation; menus bind before their first draw.
    internal readonly ref struct EyeComposition(VulkanDevice device, int eye, XrRuntime.Projection projection)
    {
        internal void Complete()
        {
            if (device.OpenXr is not { ShouldRender: true } xr || eye != device.directEye ||
                device._defaultFramebuffer != device.openXrEyes[eye].Framebuffer || device._defaultRedirect != 0)
                throw new XrCompositionException("The eye target changed during composition");

            device.EndOpenXrEye();
            xr.CompleteEye(eye, projection);
        }

        public void Dispose()
        {
            if (device.directEye == eye) device.EndOpenXrEye();
        }
    }

    internal EyeComposition ScopeOpenXrEye(int eye, XrRuntime.Projection projection)
    {
        if (ComposingOpenXrEye) throw new XrCompositionException("Already composing an OpenXR eye");
        if (projection == XrRuntime.Projection.Menu) BeginOpenXrEye(eye);
        return new(this, eye, projection);
    }

    internal void BeginOpenXrEye(int eye)
    {
        RequireFrameLifetime();
        if (OpenXr is not { ShouldRender: true } xr || ComposingOpenXrEye)
            throw new XrCompositionException("No ready OpenXR eye");
        Image image = xr.Image(eye);
        var (width, height) = xr.EyeExtent(eye);
        _targets.EndPass(Commands);
        _targets.EndRendering(Commands);
        if (!openXrColorViews.TryGetValue(image.Handle, out int color))
        {
            var usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit;
            if (xr is SimulatedXrRuntime) usage |= ImageUsageFlags.TransferSrcBit | ImageUsageFlags.SampledBit;
            // Match the old encoded-byte blending while the compositor still sees sRGB.
            color = _textures.BorrowColorAttachment(image, (uint)width, (uint)height, xr.TransferFormat, usage);
            openXrColorViews.Add(image.Handle, color);
        }
        ref var target = ref openXrEyes[eye];
        if (target.Framebuffer == 0)
        {
            int depth = _textures.Create((uint)width, (uint)height, Format.D32Sfloat);
            target = (_targets.Create((uint)width, (uint)height), depth);
            _targets.Attach(target.Framebuffer, -1, depth);
        }
        _targets.Attach(target.Framebuffer, 0, color);
        // Discard the old contents, ordering against simulated reuse or an
        // incomplete world pair replaced by the retained loading panel.
        _textures.Get(color)!.Sync.Reset(PipelineStageFlags2.AllCommandsBit);
        savedEyeRaster = (_defaultFramebuffer, _defaultColor, _defaultDepth);
        savedEyeBinding = BoundFramebufferId;
        savedEyeRedirect = _defaultRedirect;
        _defaultRedirect = 0;
        (_defaultFramebuffer, _defaultColor, _defaultDepth) = (target.Framebuffer, color, target.Depth);
        directEye = eye;
    }

    private void EndOpenXrEye()
    {
        try
        {
            var color = _textures.Get(_defaultColor)!;
            _targets.EndPass(Commands);
            _targets.EndRendering(Commands);
            _targets.FlushPendingClears(Commands, color);
            _textures.TransitionTexture(Commands, color, ImageLayout.ColorAttachmentOptimal);
        }
        finally
        {
            (_defaultFramebuffer, _defaultColor, _defaultDepth) = savedEyeRaster;
            _defaultRedirect = savedEyeRedirect;
            directEye = -1;
            _targets.Bind(Commands, savedEyeBinding);
        }
    }

    // Keep the eye raster intact when drawing a diagnostic projection or a flat desktop mirror.
    internal void SelectOpenXrCompositionScratch(int? eye)
    {
        _targets.EndPass(Commands);
        int slot = openXrLoadingBackdropSlot;
        if (eye is { } index)
        {
            var xr = OpenXr!;
            var size = xr.EyeExtent(index);
            slot = index == 1 && size != xr.EyeExtent(0) ? 1 : 0;
            // Eye extents are fixed for the runtime. Keep one target per distinct
            // extent instead of retiring and reallocating on every eye switch.
            if (openXrLoadingBackdrops[slot].Framebuffer == 0)
                openXrLoadingBackdrops[slot] = AllocateDefaultFramebuffer((uint)size.Width, (uint)size.Height);
        }
        ref var scratch = ref openXrLoadingBackdrops[slot];
        (_defaultFramebuffer, _defaultColor, _defaultDepth, scratch) =
            (scratch.Framebuffer, scratch.Color, scratch.Depth, (_defaultFramebuffer, _defaultColor, _defaultDepth));
        openXrLoadingBackdropSlot = eye.HasValue ? slot : -1;
    }

    internal void SelectOpenXrMenuFramebuffer((int Width, int Height)? extent)
    {
        _targets.EndPass(Commands);
        if (extent is { } size && size != OpenXrMenuExtent)
        {
            var previous = openXrMenuDefault;
            openXrMenuDefault = AllocateDefaultFramebuffer((uint)size.Width, (uint)size.Height);
            OpenXrMenuExtent = size;
            if (previous.Framebuffer != 0)
            {
                _targets.Delete(previous.Framebuffer);
                ReleaseTexture(previous.Color);
                ReleaseTexture(previous.Depth);
            }
        }
        (_defaultFramebuffer, _defaultColor, _defaultDepth, openXrMenuDefault) =
            (openXrMenuDefault.Framebuffer, openXrMenuDefault.Color, openXrMenuDefault.Depth,
                (_defaultFramebuffer, _defaultColor, _defaultDepth));
    }

}
