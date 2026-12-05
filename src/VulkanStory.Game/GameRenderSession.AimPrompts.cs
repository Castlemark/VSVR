using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using static VulkanStory.Game.GameGraphicsAdapter.HudCaptureKind;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private VrMenuPanels.AimPrompt gameplayAimInfo, gameplayAimHelp;
    private int gameplayAimInfoMirror;
    private bool captureGameplayAimMirror;

    internal void CaptureGameplayAimPrompt(ClientMain client, GuiDialog dialog, float delta)
    {
        if (OpenXrEye != 0 || !ReferenceEquals(eyeClient, client)) return;

        bool help = dialog is HudElementInteractionHelp;
        var extent = RenderExtent;
        // Target info has no staging transform. Share its stock-position
        // capture, but let stock render it for the mirror even without stereo aim.
        if (!help && captureGameplayAimMirror)
            gameplayAimInfoMirror = Graphics.CaptureGameplayHudArtwork(extent, dialog, delta, AimInfo);

        if (!eyeCameraApplied || ReticleHarness || VrMenuPanels.DialogTakesGameplayAim(client) ||
            !GameplayAimPromptHook.IsCurrent(dialog, client) ||
            GameplayAimPoint(client, includeMiss: false) is not { } point ||
            GameplayAimPromptHook.Composer(dialog) is not { Composed: true, Enabled: true } composer) return;

        using var placement = GameplayAimPromptHook.PlaceArtwork(dialog, composer, extent, Graphics,
            AimPromptsHarness && crosshairStep == CrosshairStep.HelpCenter);
        int texture = !help && gameplayAimInfoMirror != 0
            ? gameplayAimInfoMirror : Graphics.CaptureGameplayHudArtwork(extent, dialog, delta, help ? AimHelp : AimInfo);
        if (placement is { Placed: false }) return;
        var b = composer.Bounds;
        var crop = new VrMenuPanels.PixelRect(
            Math.Clamp((int)Math.Floor(b.renderX), 0, extent.Width),
            Math.Clamp((int)Math.Floor(b.renderY), 0, extent.Height),
            Math.Clamp((int)Math.Ceiling(b.renderX + b.OuterWidth), 0, extent.Width),
            Math.Clamp((int)Math.Ceiling(b.renderY + b.OuterHeight), 0, extent.Height));
        if (!crop.HasArea) return;
        if (help) gameplayAimHelp = new(texture, point, crop, extent);
        else gameplayAimInfo = new(texture, point, crop, extent);
    }
}
