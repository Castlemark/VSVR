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

    internal readonly record struct GameplayAimVisuals((int Texture, Vector3 Point, Vector2 Pixels)? Crosshair,
        AimPrompt Info, AimPrompt Help, float Near, float Far);

    internal bool TryDrawGameplayAimEye(int eye, GameplayAimVisuals aim)
    {
        var (crosshair, info, help, near, far) = aim;
        if (crosshair == null && info.Texture == 0 && help.Texture == 0) return true;
        var view = Xr.Eye(eye);
        var orientation = Matrix4x4.CreateFromQuaternion(view.Orientation);
        var inverse = Quaternion.Inverse(view.Orientation);
        var (width, height) = Xr.EyeExtent(eye);
        float unitX = (MathF.Tan(view.AngleRight) - MathF.Tan(view.AngleLeft)) / width;
        float unitY = (MathF.Tan(view.AngleUp) - MathF.Tan(view.AngleDown)) / height;
        int count = 0;

        try
        {
            if (crosshair is { } reticle && Pose(reticle.Point, reticle.Pixels, Vector2.Zero) is { } reticlePose)
            {
                if (gameplayCrosshairQuad == 0) gameplayCrosshairQuad = CreateAimQuad(Vector2.Zero, Vector2.One);
                aimSurfaces[count++] = new(gameplayCrosshairQuad, reticle.Texture, reticlePose,
                    Premultiplied: true, StraightAlphaTint: Vector4.One);
            }
            AppendPrompt(info, aimInfoQuad, above: true);
            AppendPrompt(help, aimHelpQuad, above: false);
            if (count != 0)
                Device.DrawMenuProjection(eye, aimSurfaces.AsSpan(0, count), null,
                    (Vector3.Zero, Quaternion.Identity), clip: (near, far));
            return true;
        }
        catch (XrCompositionException error)
        {
            return composer.Drop(Xr, "Gameplay aim", eye, "compose reticle and prompts", error);
        }

        Matrix4x4? Pose(Vector3 point, Vector2 pixels, Vector2 offset)
        {
            float distance = -Vector3.Transform(point - view.Position, inverse).Z;
            if (!(distance >= near && distance <= far)) return null;
            // Offsets are in the same eye-facing plane as the hit. No depth
            // nudge or viewport clamp: the frustum clips the artwork as drawn.
            float x = distance * unitX, y = distance * unitY;
            return Matrix4x4.CreateScale(x * pixels.X, y * pixels.Y, 1) *
                Matrix4x4.CreateTranslation(x * offset.X, y * offset.Y, 0) *
                orientation * Matrix4x4.CreateTranslation(point);
        }

        void AppendPrompt(AimPrompt prompt, AimQuad quad, bool above)
        {
            if (prompt.Texture == 0) return;
            var size = new Vector2(prompt.Crop.Right - prompt.Crop.Left, prompt.Crop.Bottom - prompt.Crop.Top);
            var offset = new Vector2(24 + size.X * .5f, (above ? 1 : -1) * (12 + size.Y * .5f));
            if (Pose(prompt.Point, size, offset) is { } pose)
                aimSurfaces[count++] = new(PromptQuad(prompt, quad), prompt.Texture, pose, Premultiplied: true);
        }
    }
}
