using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using static VulkanStory.Game.GameGraphicsAdapter.HudCaptureKind;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private VrMenuPanels.AimPrompt gameplayAimInfo, gameplayAimHelp;
    private (bool IsBlock, Vector3? Point)? gameplayPromptTarget;
    private int gameplayAimInfoMirror;
    internal bool CaptureGameplayHudMirror { get; private set; }

    internal void CaptureGameplayAimPrompt(ClientMain client, GuiDialog dialog, float delta)
    {
        if (OpenXrEye != 0 || !ReferenceEquals(eyeClient, client)) return;

        bool help = dialog is HudElementInteractionHelp;
        var extent = RenderExtent;
        // Target info has no staging transform. Share its stock-position
        // capture, but let stock render it for the mirror even without stereo aim.
        if (!help && CaptureGameplayHudMirror)
            gameplayAimInfoMirror = Graphics.CaptureGameplayHudArtwork(extent, dialog, delta, AimInfo);

        if (!eyeCameraApplied || ReticleHarness || VrMenuPanels.DialogTakesGameplayAim(client) ||
            !GameplayAimPromptHook.IsCurrent(dialog, client) ||
            GameplayAimPromptHook.Composer(dialog) is not { Composed: true, Enabled: true } composer) return;

        var (block, target) = gameplayPromptTarget ??= ResolvePromptTarget(client);
        if (target is not { } point) return;
        using var placement = GameplayAimPromptHook.PlaceArtwork(dialog, composer, extent, Graphics,
            AimPromptsHarness && crosshairStep == CrosshairStep.HelpCenter, block);
        int texture = !help && gameplayAimInfoMirror != 0
            ? gameplayAimInfoMirror : Graphics.CaptureGameplayHudArtwork(extent, dialog, delta, help ? AimHelp : AimInfo);
        if (placement is { Placed: false }) return;
        var b = composer.Bounds;
        var crop = new VrMenuPanels.PixelRect(
            Math.Clamp((int)Math.Floor(b.renderX), 0, extent.Width),
            Math.Clamp((int)Math.Floor(b.renderY), 0, extent.Height),
            Math.Clamp((int)Math.Ceiling(b.renderX + (placement?.BlockArtworkWidth is > 0 and var painted
                ? Math.Min(b.OuterWidth, painted + 4) : b.OuterWidth)), 0, extent.Width),
            Math.Clamp((int)Math.Ceiling(b.renderY + b.OuterHeight), 0, extent.Height));
        if (!crop.HasArea) return;
        if (help) gameplayAimHelp = new(texture, point, crop, extent, block);
        else gameplayAimInfo = new(texture, point, crop, extent, block);
    }

    private (bool IsBlock, Vector3? Point) ResolvePromptTarget(ClientMain client)
    {
        bool block = client.EntitySelection == null && client.BlockSelection != null;
        return (block, block ? GameplayPointInTrackingSpace(BlockPromptWorldPoint(client))
            : GameplayAimPoint(client, includeMiss: false));
    }

    private static Vec3d? BlockPromptWorldPoint(ClientMain client)
    {
        if (client.BlockSelection is not { Position: { } cell } selection) return null;

        if (selection.DidOffset && selection.Face is { } face) cell = cell.Copy().Add(face.Opposite);
        var accessor = client.BlockAccessor;
        var boxes = accessor.GetBlock(cell).GetSelectionBoxes(accessor, cell);
        if (boxes is not { Length: > 0 }) return new(cell.X + .5, cell.InternalY + 1.0, cell.Z + .5);
        // Use the whole shape so moving between sub-boxes does not move the prompts.
        float minX = boxes[0].X1, maxX = boxes[0].X2, top = boxes[0].Y2;
        float minZ = boxes[0].Z1, maxZ = boxes[0].Z2;
        foreach (var box in boxes.AsSpan(1))
        {
            minX = MathF.Min(minX, box.X1);
            maxX = MathF.Max(maxX, box.X2);
            top = MathF.Max(top, box.Y2);
            minZ = MathF.Min(minZ, box.Z1);
            maxZ = MathF.Max(maxZ, box.Z2);
        }
        return new(cell.X + (minX + maxX) * .5, cell.InternalY + (double)top, cell.Z + (minZ + maxZ) * .5);
    }
}
