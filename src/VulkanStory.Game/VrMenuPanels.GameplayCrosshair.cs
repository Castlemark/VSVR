using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private int gameplayCrosshairQuad;

    internal static bool DialogTakesGameplayAim(ClientMain client) =>
        PauseHidesGameplayHud(client) || client.api.OpenedGuis.OfType<GuiDialog>().Any(VrDialogWorkspace.Includes);

    internal bool TryDrawGameplayCrosshairEye(int eye, int texture, Vector3 point, Vector2 pixels, float near, float far)
    {
        var view = Xr.Eye(eye);
        var local = Vector3.Transform(point - view.Position, Quaternion.Inverse(view.Orientation));
        float distance = -local.Z;
        if (!(distance >= near && distance <= far)) return true;
        var (width, height) = Xr.EyeExtent(eye);
        // Keep the stock artwork's pixel footprint without flattening its depth:
        // the eye-facing quad is centered on the unmodified world anchor.
        float scaleX = distance * (MathF.Tan(view.AngleRight) - MathF.Tan(view.AngleLeft)) * pixels.X / width;
        float scaleY = distance * (MathF.Tan(view.AngleUp) - MathF.Tan(view.AngleDown)) * pixels.Y / height;
        var pose = Matrix4x4.CreateScale(scaleX, scaleY, 1) * Matrix4x4.CreateFromQuaternion(view.Orientation) *
            Matrix4x4.CreateTranslation(point);

        try
        {
            if (gameplayCrosshairQuad == 0)
            {
                var quad = new VrReliefMesh();
                quad.Face(Vector2.Zero, Vector2.One, uv => new(uv.X - .5f, .5f - uv.Y, 0), byte.MaxValue);
                gameplayCrosshairQuad = Device.CreateMesh(quad.Build(), staticDraw: true);
            }
            // This is a HUD cue at stereo hit depth, not a decal offset into the world.
            // Blend like the stock GUI without comparing against its own hit surface.
            Device.DrawMenuProjection(eye,
                [new VulkanDevice.MenuSurface(gameplayCrosshairQuad, texture, pose, Premultiplied: true, StraightAlphaTint: Vector4.One)],
                null, (Vector3.Zero, Quaternion.Identity), clip: (near, far));
            return true;
        }
        catch (XrCompositionException error)
        {
            return composer.Drop(Xr, "Gameplay crosshair", eye, "compose reticle", error);
        }
    }
}
