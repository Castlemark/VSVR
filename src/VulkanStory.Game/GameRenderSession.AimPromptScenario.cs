using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool AimPromptsHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_AIM_PROMPTS_HARNESS") == "1";
    private HudElementBlockAndEntityInfo? aimFixtureInfo;
    private HudElementInteractionHelp? aimFixtureHelp;
    private (bool Info, bool Help) aimFixtureVisibility;
    private (int X, int Y, int Width, int Ink)[] aimBlockReference = [];
    private (int X, int Y, int Width, int Ink)[] aimInfoReference = [];
    private readonly (int X, int Y, int Width, int Ink)[] aimHelpReference = new (int, int, int, int)[2];
    private AimFixtureEntity? aimFixtureEntity;
    private static MethodInfo AimFixtureTick(GuiDialog dialog) =>
        AccessTools.DeclaredMethod(dialog.GetType(), "Every15ms", [typeof(float)]);

    private void PrepareAimPromptFixture(ClientMain world)
    {
        var dialogs = scenarioGui!.LoadedGuis(world)!;
        aimFixtureInfo = dialogs.OfType<HudElementBlockAndEntityInfo>().Single();
        aimFixtureHelp = dialogs.OfType<HudElementInteractionHelp>().Single();
        aimFixtureVisibility = (ClientSettings.ShowBlockInfoHud, ClientSettings.ShowBlockInteractionHelp);
        aimFixtureEntity = new();
        SetAimPromptVisibility();
    }

    private void SetAimPromptVisibility()
    {
        // The normal-client harness suppresses profile writes.
        ClientSettings.ShowBlockInfoHud = crosshairStep != CrosshairStep.HeadTurn;
        ClientSettings.ShowBlockInteractionHelp = crosshairStep != CrosshairStep.FarBlock;
    }

    private void RestoreAimPromptFixture()
    {
        if (aimFixtureEntity == null) return;
        (ClientSettings.ShowBlockInfoHud, ClientSettings.ShowBlockInteractionHelp) = aimFixtureVisibility;
        aimFixtureEntity = null;
        aimFixtureInfo = null;
        aimFixtureHelp = null;
    }

    private void TickAimPromptFixture()
    {
        // The deterministic selection is installed only around the two stock
        // draws, outside the game's tick. Let both stock HUDs observe that selection.
        AimFixtureTick(aimFixtureInfo!).Invoke(aimFixtureInfo, [0f]);
        AimFixtureTick(aimFixtureHelp!).Invoke(aimFixtureHelp, [0f]);
    }

    private void SetAimPromptTarget(ClientMain world, Vec3d hit)
    {
        if (crosshairStep != CrosshairStep.NearBlock)
        {
            var pos = world.EntityPlayer.Pos;
            aimFixtureEntity!.Pos.SetPos(pos.X, pos.Y, pos.Z);
            world.EntitySelection = new()
            {
                Entity = aimFixtureEntity, Position = pos.XYZ, HitPosition = hit.SubCopy(pos.X, pos.Y, pos.Z)
            };
        }
        else
        {
            var pos = world.EntityPlayer.Pos.XYZ.AsBlockPos.Copy();
            for (int i = 0; i < 8 && world.BlockAccessor.GetBlock(pos).BlockId == 0; i++) pos.Down();
            var block = world.BlockAccessor.GetBlock(pos);
            Require(block.BlockId != 0, "No stock block below the Aim Prompts fixture.");
            world.BlockSelection = new()
            {
                Position = pos, Block = block, Face = BlockFacing.UP,
                HitPosition = hit.SubCopy(pos.X, pos.InternalY, pos.Z)
            };
        }
        TickAimPromptFixture();
    }

    private void CheckAimPromptImages()
    {
        var info = new (int X, int Y, int Width, int Ink)[2];
        var help = new (int X, int Y, int Width, int Ink)[2];
        bool showInfo = crosshairStep is CrosshairStep.NearBlock or CrosshairStep.FarBlock or CrosshairStep.NearEntity;
        bool showHelp = crosshairStep is CrosshairStep.NearEntity or CrosshairStep.HeadTurn;
        for (int eye = 0; eye < 2; eye++)
        {
            var image = crosshairEyes[eye]!;
            var (x, y, _) = ExpectedCrosshair(eye, image);
            // Text belongs to the right of the projected hit, with target info
            // above it and action hints below. The per-eye oracle is independent.
            info[eye] = AimInk(image, x + 20, y + 10, x + 460, y + 110);
            help[eye] = AimInk(image, x + 20, y - 100, x + 460, y - 10);
            if (showInfo)
                Require(info[eye].Ink > 35 && info[eye].X - x < 65, $"{crosshairStep}: missing aligned target info in eye {eye}: {info[eye]}.");
            if (showHelp)
                Require(help[eye].Ink > 35 && help[eye].X - x < 65, $"{crosshairStep}: missing aligned action hint in eye {eye}: {help[eye]}.");
            if (!showInfo && crosshairStep is CrosshairStep.HeadTurn or CrosshairStep.Miss or CrosshairStep.Hidden)
                Require(info[eye].Ink == 0, $"{crosshairStep}: target info leaked in eye {eye}.");
            if (!showHelp && crosshairStep is CrosshairStep.FarBlock or CrosshairStep.Miss or CrosshairStep.Hidden)
                Require(help[eye].Ink == 0, $"{crosshairStep}: action hints leaked in eye {eye}.");
            if (crosshairStep == CrosshairStep.NearEntity)
                Require(Math.Abs(info[eye].Width - aimBlockReference[eye].Width) > 15,
                    $"Target info did not change from block to entity in eye {eye}.");
            if (crosshairStep == CrosshairStep.HeadTurn)
                Require(Math.Abs(help[eye].Ink - aimHelpReference[eye].Ink) < aimHelpReference[eye].Ink / 3,
                    $"Changing the info toggle also changed the action hint in eye {eye}.");
        }
        if (showInfo) CheckDisparity(info);
        if (showHelp) CheckDisparity(help);
        if (crosshairStep == CrosshairStep.NearBlock) aimBlockReference = info;
        if (crosshairStep == CrosshairStep.NearEntity)
        {
            aimInfoReference = info;
            help.CopyTo(aimHelpReference, 0);
        }
        if (crosshairStep is CrosshairStep.Dialog or CrosshairStep.Pause or CrosshairStep.Settings)
            CheckAimPromptSuppressed(crosshairEyes, crosshairStep.ToString());
        workspaceChecks.Add(new { scenario = $"AimPrompts/{crosshairStep}", status = "pass", info, help });

        void CheckDisparity((int X, int Y, int Width, int Ink)[] samples)
        {
            int disparity = ExpectedCrosshair(0, crosshairEyes[0]!).X - ExpectedCrosshair(1, crosshairEyes[1]!).X;
            Require(Math.Abs(disparity) > 40 && Math.Abs(samples[0].X - samples[1].X - disparity) < 6,
                $"{crosshairStep}: prompt disparity does not match the hit.");
        }
    }

    private static (int X, int Y, int Width, int Ink) AimInk(TextureCaptureData image, int left, int bottom, int right, int top)
    {
        int first = int.MaxValue, last = -1, low = int.MaxValue, ink = 0;
        for (int y = Math.Max(0, bottom); y < Math.Min(image.Height, top); y++)
        for (int x = Math.Max(0, left); x < Math.Min(image.Width, right); x++)
            if (CrosshairInk(image, x, y, hostile: false))
            {
                first = Math.Min(first, x);
                last = Math.Max(last, x);
                low = Math.Min(low, y);
                ink++;
            }
        return ink == 0 ? default : (first, low, last - first + 1, ink);
    }

    // The test entity's action forms a distinctive silhouette, unlike unrelated
    // text drawn by the loading screen, dialogs or the front-end menu.
    private void CheckAimPromptSuppressed(TextureCaptureData?[] eyes, string where)
    {
        for (int eye = 0; eye < 2; eye++)
        {
            var image = eyes[eye]!;
            foreach (var (x, y) in new[] { ExpectedCrosshair(eye, image), ExpectedCrosshair(eye, image, CrosshairStep.NearEntity),
                         ExpectedCrosshair(eye, image, CrosshairStep.HeadTurn) }.Select(p => (p.X, p.Y)))
            {
                var help = AimInk(image, x + 20, y - 100, x + 460, y - 10);
                var info = AimInk(image, x + 20, y + 10, x + 460, y + 110);
                Require(!Matches(help, aimHelpReference[eye]), $"Stock action text leaked into {where}, eye {eye}.");
                Require(!Matches(info, aimInfoReference[eye]), $"Stock target info leaked into {where}, eye {eye}.");
            }
        }

        static bool Matches((int X, int Y, int Width, int Ink) sample, (int X, int Y, int Width, int Ink) reference) =>
            Math.Abs(sample.Width - reference.Width) <= 5 && Math.Abs(sample.Ink - reference.Ink) <= reference.Ink / 5;
    }

    private void CheckAimPromptTransition(TextureCaptureData?[] eyes, string where)
    {
        CheckAimPromptSuppressed(eyes, where);
        workspaceChecks.Add(new { scenario = $"AimPrompts/{where}", status = "pass" });
    }

    private sealed class AimFixtureEntity : Entity, ICustomInteractionHelpPositioning
    {
        internal AimFixtureEntity() => OriginSelectionBox = SelectionBox = new(-.2f, 0, -.2f, .2f, 2, .2f);
        public Vec3d GetInteractionHelpPosition() => Pos.XYZ;
        public bool TransparentCenter => true;
        public override string GetName() => "Aim fixture: striped ore creature";
        public override string GetInfoText() => "Entity details: patterned mineral hide";
        public override WorldInteraction[] GetInteractionHelp(IClientWorldAccessor world, EntitySelection selection, IClientPlayer player) =>
            [new() { MouseButton = EnumMouseButton.Right, ActionLangCode = "Aim fixture: examine mineral stripes" }];
    }
}
