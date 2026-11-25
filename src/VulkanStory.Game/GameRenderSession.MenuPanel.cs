using System.Numerics;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly Vector4 MenuSkyBlue = new(169f / 255f, 215f / 255f, 242f / 255f, 1f);
    private int curvedMenuMesh;
    private float curvedMenuAspect;

    private void RenderMenuPanel(int panelTexture, bool retainDesktopRaster = false)
    {
        var xr = Device.OpenXr!;
        try
        {
            var panel = new VulkanDevice.MenuSurface(GetCurvedMenuMesh(xr.ScreenPanelAspect), panelTexture, Opaque: true);
            ReadOnlySpan<VulkanDevice.MenuSurface> panelSurface = [panel];
            Span<VulkanDevice.MenuSurface> pointerSurfaces = stackalloc VulkanDevice.MenuSurface[2];
            int pointerCount = retainDesktopRaster ? 0 : BuildMenuPointerSurfaces(pointerSurfaces);
            var controllerSurfaces = retainDesktopRaster || !menuControllerModelsVisible
                ? ReadOnlySpan<VulkanDevice.MenuSurface>.Empty : BuildMenuControllerSurfaces();
            for (int eye = 0; eye < 2; eye++)
            {
                if (retainDesktopRaster) Device.SelectOpenXrLoadingBackdrop(eye);
                else Device.SelectOpenXrDefaultFramebuffer(eye);
                try
                {
                    Device.DrawMenuProjection(eye, [], retainDesktopRaster ? new Vector4(0, 0, 0, 1) : MenuSkyBlue);
                    Device.DrawMenuProjection(eye, panelSurface, null);
                    Device.DrawMenuProjection(eye, controllerSurfaces, null);
                    Device.DrawMenuProjection(eye, pointerSurfaces[..pointerCount], null);
                    Device.CopyOpenXrEye(eye);
                }
                finally
                {
                    if (retainDesktopRaster) Device.SelectOpenXrLoadingBackdrop(null);
                }
            }
            xr.MarkComposedMenu();
        }
        catch (InvalidOperationException error)
        {
            xr.DiscardProjection();
            platform.Logger.Warning("VR stereo menu unavailable; retaining the cylinder panel: {0}", error.Message);
        }
        finally { Device.SelectOpenXrDefaultFramebuffer(0); }
    }

    private int GetCurvedMenuMesh(float aspect)
    {
        if (curvedMenuMesh != 0 && curvedMenuAspect == aspect) return curvedMenuMesh;
        const int strips = 96;
        const int vertices = (strips + 1) * 2;
        var xyz = new float[vertices * 3];
        var uv = new float[vertices * 2];
        var rgba = new byte[vertices * 4];
        var indices = new int[strips * 6];
        Array.Fill(rgba, byte.MaxValue);
        float halfHeight = XrRuntime.MenuPanelArcWidth / (2 * aspect);
        for (int strip = 0; strip <= strips; strip++)
        {
            float u = strip / (float)strips;
            float angle = (u - .5f) * XrRuntime.MenuPanelArcWidth / XrRuntime.MenuPanelRadius;
            float x = MathF.Sin(angle) * XrRuntime.MenuPanelRadius;
            float z = -MathF.Cos(angle) * XrRuntime.MenuPanelRadius;
            int bottom = strip * 2, top = bottom + 1;
            xyz[bottom * 3] = xyz[top * 3] = x;
            xyz[bottom * 3 + 1] = -halfHeight;
            xyz[top * 3 + 1] = halfHeight;
            xyz[bottom * 3 + 2] = xyz[top * 3 + 2] = z;
            uv[bottom * 2] = uv[top * 2] = u;
            uv[top * 2 + 1] = 1;
            if (strip == strips) continue;
            int i = strip * 6;
            indices[i] = bottom;
            indices[i + 1] = bottom + 2;
            indices[i + 2] = top;
            indices[i + 3] = bottom + 2;
            indices[i + 4] = top + 2;
            indices[i + 5] = top;
        }
        int next = Device.CreateMesh(new MeshUploadData
        {
            VerticesCount = vertices, IndicesCount = indices.Length, xyz = xyz, Uv = uv, Rgba = rgba, Indices = indices,
        }, staticDraw: true);
        if (curvedMenuMesh != 0) Device.DeleteMesh(curvedMenuMesh);
        curvedMenuAspect = aspect;
        return curvedMenuMesh = next;
    }

}
