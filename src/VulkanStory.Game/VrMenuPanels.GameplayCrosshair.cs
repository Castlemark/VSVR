using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private int gameplayCrosshairQuad;
    private int preparedAimPrompts;

    internal static bool DialogTakesGameplayAim(ClientMain client) =>
        PauseHidesGameplayHud(client) || client.api.OpenedGuis.OfType<GuiDialog>().Any(VrDialogWorkspace.Includes);

    internal readonly record struct GameplayAimVisuals((int Texture, Vector3 Point, Vector2 Pixels)? Crosshair,
        AimPrompt Info, AimPrompt Help, float Near, float Far, Quaternion BodyBasis);

    internal bool TryDrawGameplayAimEye(int eye, GameplayAimVisuals aim)
    {
        var (crosshair, info, help, near, far, bodyBasis) = aim;
        if (crosshair == null && info.Texture == 0 && help.Texture == 0) return true;
        int first = 1;

        try
        {
            if (crosshair is { } reticle)
            {
                var view = Xr.Eye(eye);
                float distance = -Vector3.Transform(reticle.Point - view.Position, Quaternion.Inverse(view.Orientation)).Z;
                if (distance >= near && distance <= far)
                {
                    var scale = distance * PixelScale(view, Xr.EyeExtent(eye)) * reticle.Pixels;
                    var pose = Matrix4x4.CreateScale(scale.X, scale.Y, 1) *
                        Matrix4x4.CreateFromQuaternion(view.Orientation) * Matrix4x4.CreateTranslation(reticle.Point);
                    if (gameplayCrosshairQuad == 0) gameplayCrosshairQuad = CreateAimQuad(Vector2.Zero, Vector2.One);
                    aimSurfaces[--first] = new(gameplayCrosshairQuad, reticle.Texture, pose,
                        Premultiplied: true, StraightAlphaTint: Vector4.One);
                }
            }
            if (preparedAimPrompts == 0 && (info.Texture != 0 || help.Texture != 0))
                PreparePrompts(info, help, bodyBasis);
            int count = 1 + preparedAimPrompts - first;
            if (count != 0)
                Device.DrawMenuProjection(eye, aimSurfaces.AsSpan(first, count), null,
                    (Vector3.Zero, Quaternion.Identity), clip: (near, far));
            return true;
        }
        catch (XrCompositionException error)
        {
            return composer.Drop(Xr, "Gameplay aim", eye, "compose reticle and prompts", error);
        }
    }

    private void PreparePrompts(AimPrompt info, AimPrompt help, Quaternion bodyBasis)
    {
        var left = Xr.Eye(0);
        var right = Xr.Eye(1);
        var center = (left.Position + right.Position) * .5f;
        var pixelScale = (PixelScale(left, Xr.EyeExtent(0)) + PixelScale(right, Xr.EyeExtent(1))) * .5f;
        var body = Matrix4x4.CreateFromQuaternion(bodyBasis);
        var block = info.Texture != 0 ? info : help;
        var blockAnchor = block.Point;
        var blockOrientation = body;
        var blockUnits = Vector2.Zero;
        float halfHeight = 0;
        if (block.IsBlock)
        {
            const float blockGap = 4, promptGap = 12;
            float infoHeight = PromptHeight(info), helpHeight = PromptHeight(help);
            halfHeight = (infoHeight + helpHeight + (infoHeight > 0 && helpHeight > 0 ? promptGap : 0)) * .5f;
            var up = Vector3.TransformNormal(Vector3.UnitY, body);
            blockUnits = Vector3.Distance(blockAnchor, center) * pixelScale;
            blockOrientation = BlockPromptOrientation(center - blockAnchor, up, body);
            var artworkUp = Vector3.TransformNormal(Vector3.UnitY, blockOrientation);
            // Keep the stack centered and its lowest edge clear of the block.
            blockAnchor += up * ((blockGap + halfHeight * MathF.Abs(Vector3.Dot(artworkUp, up))) * blockUnits.Y);
        }

        AppendPrompt(info, aimInfoQuad, above: true);
        AppendPrompt(help, aimHelpQuad, above: false);

        void AppendPrompt(AimPrompt prompt, AimQuad quad, bool above)
        {
            if (prompt.Texture == 0) return;
            var size = new Vector2(prompt.Crop.Right - prompt.Crop.Left, PromptHeight(prompt));
            var (anchor, orientation, units) = prompt.IsBlock
                ? (blockAnchor, blockOrientation, blockUnits)
                : (prompt.Point, body, Vector3.Distance(prompt.Point, center) * pixelScale);
            var offset = prompt.IsBlock
                ? new Vector2(0, (halfHeight - size.Y * .5f) * (above ? 1 : -1)) * units
                : new Vector2(24 + size.X * .5f, 36 + (above ? 1 : -1) * (12 + size.Y * .5f)) * units;
            var scale = units * size;
            var pose = Matrix4x4.CreateScale(scale.X, scale.Y, 1) * Matrix4x4.CreateTranslation(offset.X, offset.Y, 0) *
                orientation * Matrix4x4.CreateTranslation(anchor);
            aimSurfaces[++preparedAimPrompts] = new(PromptQuad(prompt, quad), prompt.Texture, pose, Premultiplied: true);
        }
    }

    private static Vector2 PixelScale(OpenXrEyeView view, (int Width, int Height) extent) =>
        new((MathF.Tan(view.AngleRight) - MathF.Tan(view.AngleLeft)) / extent.Width,
            (MathF.Tan(view.AngleUp) - MathF.Tan(view.AngleDown)) / extent.Height);

    private static int PromptHeight(AimPrompt prompt) => prompt.Texture != 0 ? prompt.Crop.Bottom - prompt.Crop.Top : 0;

    private static Matrix4x4 BlockPromptOrientation(Vector3 toHead, Vector3 up, Matrix4x4 body)
    {
        float height = Vector3.Dot(toHead, up);
        var horizontal = toHead - height * up;
        float distance = horizontal.Length();
        float elevation = MathF.Abs(MathF.Atan2(height, distance));
        const float uprightLimit = 35f * (MathF.PI / 180f);
        const float flatStart = 60f * (MathF.PI / 180f);
        float tilt = elevation <= uprightLimit ? 0 : elevation < flatStart ? MathF.PI / 4 : MathF.PI / 2;
        var facing = distance > .0001f ? Matrix4x4.CreateWorld(Vector3.Zero, -horizontal / distance, up) : body;
        return Matrix4x4.CreateRotationX(-MathF.CopySign(tilt, height)) * facing;
    }
}
