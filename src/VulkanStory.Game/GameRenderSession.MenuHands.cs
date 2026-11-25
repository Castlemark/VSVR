using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.Client;
using VulkanStory.Contracts;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private readonly VulkanDevice.MenuSurface[] menuHandSurfaces = new VulkanDevice.MenuSurface[4];
    private int menuHandCount;
    private int leftMenuHandMesh, rightMenuHandMesh, menuHandTexture;
    private bool menuHandsUnavailable;
    private readonly (VulkanBuffer Buffer, int Width, int Height)?[] pendingHandEyes = new (VulkanBuffer, int, int)?[2];
    private string? handCapturePhase;

    private void PrepareMenuHands(GuiScreen screen)
    {
        menuHandCount = 0;
        if (menuHandsUnavailable || !GameInputBridge.AllowsMenuPointer(screen)) return;
        var xr = Device.OpenXr!;
        var (left, right) = xr.MenuGrips();
        // The recovered grip normally sits below a wide desktop-derived panel.
        // Put it over the panel for the presentation probe, without resizing the normal profile.
        if (PresentationCaptureName != null && right is { } probeGrip)
            right = new XrRuntime.XrGripPose(probeGrip.Position with { Y = -.10f }, probeGrip.Orientation);
        if (left is null && right is null && menuRay is null) return;
        try
        {
            if (leftMenuHandMesh == 0 && (left.HasValue || right.HasValue)) UploadMenuHands();
            var (origin, heading) = xr.MenuAnchor;
            Quaternion inverse = Quaternion.Inverse(heading);
            if (left is { } l) Add(l, leftMenuHandMesh);
            if (right is { } r) Add(r, rightMenuHandMesh);
            AppendMenuPointerSurfaces();

            void Add(XrRuntime.XrGripPose grip, int mesh)
            {
                var model = Matrix4x4.CreateFromQuaternion(Quaternion.Concatenate(grip.Orientation, inverse)) *
                    Matrix4x4.CreateTranslation(Vector3.Transform(grip.Position - origin, inverse));
                menuHandSurfaces[menuHandCount++] = new(mesh, menuHandTexture, model);
            }
        }
        catch (InvalidOperationException error) { DisableMenuHands(error); }
    }

    private void RenderMenuHandLayer(bool captureOnly = false)
    {
        if (menuHandCount == 0) return;
        var xr = Device.OpenXr!;
        bool overlay = xr.SupportsMenuHandOverlay;
        string? phase = xr is SimulatedXrRuntime { InjectMenuHands: true } simulated &&
            HeadlessHarnessOptions.FrameDirectory != null ? simulated.MenuGripFrame switch
            {
                12 => "both",
                18 => "left-lost",
                24 => "right-lost",
                30 => "recovered",
                _ => null,
            } : null;
        if (captureOnly && phase is null) return;
        try
        {
            var clear = overlay || captureOnly ? Vector4.Zero : new Vector4(0, 0, 0, 1);
            for (int eye = 0; eye < 2; eye++)
            {
                int slot = overlay && !captureOnly ? xr.AcquireMenuHandImage(eye) : -1;
                if (overlay && !captureOnly && slot < 0) return;
                Device.SelectOpenXrDefaultFramebuffer(eye);
                Device.DrawMenuProjection(eye, menuHandSurfaces.AsSpan(0, menuHandCount), clear);
                if (!captureOnly) Device.CopyOpenXrEye(eye, slot);
                if (phase != null)
                {
                    var (width, height) = xr.EyeExtent(eye);
                    var buffer = Device.CreateReadbackBuffer(checked((ulong)width * (ulong)height * 4));
                    pendingHandEyes[eye] = (buffer, width, height);
                    Device.CopyTextureToReadbackBuffer(Device.DefaultColorTextureId, (uint)width, (uint)height, buffer);
                }
            }
            handCapturePhase = phase;
        }
        catch (InvalidOperationException error)
        {
            if (!overlay && !captureOnly) xr.DiscardProjection();
            DisableMenuHands(error);
        }
        finally
        {
            Device.SelectOpenXrDefaultFramebuffer(0);
            if (handCapturePhase == null)
                ReleaseHandCaptures(defer: true);
        }
    }

    private void DisableMenuHands(Exception error)
    {
        menuHandCount = 0;
        menuHandsUnavailable = true;
        platform.Logger.Warning("VR Menu Hands unavailable: {0}", error.Message);
    }

    private unsafe void UploadMenuHands()
    {
        uint white = uint.MaxValue;
        menuHandTexture = Device.CreateTexture2DRaw(1, 1, 0x1908, (nint)(&white), 4, false);
        try
        {
            leftMenuHandMesh = Device.CreateMesh(MenuHandMesh.Create(left: true), staticDraw: true);
            rightMenuHandMesh = Device.CreateMesh(MenuHandMesh.Create(left: false), staticDraw: true);
        }
        catch
        {
            if (leftMenuHandMesh != 0) Device.DeleteMesh(leftMenuHandMesh);
            Device.DeleteTexture(menuHandTexture);
            throw;
        }
    }

    private void WriteMenuHandCaptures()
    {
        if (handCapturePhase is not { } phase) return;
        try
        {
            Device.FinishGlWork();
            var directory = HeadlessHarnessOptions.FrameDirectory!;
            Directory.CreateDirectory(directory);
            for (int eye = 0; eye < pendingHandEyes.Length; eye++)
            {
                if (pendingHandEyes[eye] is not { } capture) continue;
                byte[] bgra = new byte[checked(capture.Width * capture.Height * 4)];
                Marshal.Copy(capture.Buffer.Mapped, bgra, 0, bgra.Length);
                for (int i = 0; i < bgra.Length; i += 4)
                    (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
                WriteHeadlessPng(Path.Combine(directory, $"menu-hands-{phase}-eye-{eye}.png"),
                    capture.Width, capture.Height, bgra, preserveAlpha: true);
            }
        }
        finally { ReleaseHandCaptures(defer: false); }
    }

    private void ReleaseHandCaptures(bool defer)
    {
        for (int eye = 0; eye < pendingHandEyes.Length; eye++)
        {
            if (pendingHandEyes[eye] is { } capture)
            {
                if (defer) Device.DeferBufferDeletion(capture.Buffer);
                else capture.Buffer.Dispose();
            }
            pendingHandEyes[eye] = null;
        }
        handCapturePhase = null;
    }
}
