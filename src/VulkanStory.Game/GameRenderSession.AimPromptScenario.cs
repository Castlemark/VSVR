using System.Numerics;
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
    private Action<float>? tickAimFixtureInfo;
    private Action<float>? tickAimFixtureHelp;
    private (bool Info, bool Help) aimFixtureVisibility;
    private readonly HashSet<int>[] aimBlockGlyphs = new HashSet<int>[2];
    private readonly HashSet<int>[] aimInfoGlyphs = new HashSet<int>[2];
    private readonly HashSet<int>[] aimHelpGlyphs = new HashSet<int>[2];
    private readonly HashSet<int>[] aimAlternateHelpGlyphs = new HashSet<int>[2];
    private readonly (int X, int Y, int Width, int Ink)[] aimHelpReference = new (int, int, int, int)[2];
    private AimFixtureEntity? aimFixtureEntity;
    private AimFixtureEntity? aimAlternateEntity;
    private Vector3 aimBlockTop, aimBlockHit;
    private readonly (int X, int Y, int Width, int Ink)[] aimBlockReference = new (int, int, int, int)[2];
    private bool AimMirrorProbe => AimPromptsHarness && crosshairStep == CrosshairStep.MirrorTargetInfo &&
        crosshairWorld != null && !headlessDone;
    private static Action<float> BindAimFixtureTick(GuiDialog dialog) =>
        AccessTools.DeclaredMethod(dialog.GetType(), "Every15ms", [typeof(float)]).CreateDelegate<Action<float>>(dialog);

    private void PrepareAimPromptFixture(ClientMain world)
    {
        var dialogs = scenarioGui!.LoadedGuis(world)!;
        tickAimFixtureInfo = BindAimFixtureTick(dialogs.OfType<HudElementBlockAndEntityInfo>().Single());
        tickAimFixtureHelp = BindAimFixtureTick(dialogs.OfType<HudElementInteractionHelp>().Single());
        aimFixtureVisibility = (ClientSettings.ShowBlockInfoHud, ClientSettings.ShowBlockInteractionHelp);
        aimFixtureEntity = new();
        aimAlternateEntity = new("Lift");
        SetAimPromptVisibility();
    }

    private void SetAimPromptVisibility()
    {
        // The normal-client harness suppresses profile writes.
        ClientSettings.ShowBlockInfoHud = crosshairStep != CrosshairStep.HeadTurn;
        ClientSettings.ShowBlockInteractionHelp = crosshairStep is not (CrosshairStep.NearBlock or CrosshairStep.OffsetBlock or CrosshairStep.FarBlock);
    }

    private void RestoreAimPromptFixture()
    {
        if (aimFixtureEntity == null) return;
        (ClientSettings.ShowBlockInfoHud, ClientSettings.ShowBlockInteractionHelp) = aimFixtureVisibility;
        aimFixtureEntity = null;
        aimAlternateEntity = null;
        tickAimFixtureInfo = null;
        tickAimFixtureHelp = null;
    }

    private void TickAimPromptFixture()
    {
        // The deterministic selection is installed only around the two stock
        // draws, outside the game's tick. Let both stock HUDs observe that selection.
        tickAimFixtureInfo!(0f);
        tickAimFixtureHelp!(0f);
    }

    private void SetAimPromptTarget(ClientMain world, Vec3d hit)
    {
        if (crosshairStep is not (CrosshairStep.NearBlock or CrosshairStep.OffsetBlock))
        {
            var pos = world.EntityPlayer.Pos;
            var entity = (crosshairStep == CrosshairStep.HeadTurn ? aimAlternateEntity : aimFixtureEntity)!;
            entity.Pos.SetPos(pos.X, pos.Y, pos.Z);
            // These are the stock hint's independent artwork anchors, not the
            // gameplay hit that supplies the stereo placement.
            entity.HelpPosition = crosshairStep switch
            {
                CrosshairStep.HelpBehind => new(2 * centreEyeX - hit.X, centreEyeY, 2 * centreEyeZ - hit.Z),
                CrosshairStep.HelpCenter => CenterHelpAnchor(world.api.Render),
                _ => hit.AddCopy(0, .35, 0)
            };
            world.EntitySelection = new()
            {
                Entity = entity, Position = pos.XYZ, HitPosition = hit.SubCopy(pos.X, pos.Y, pos.Z)
            };
        }
        else
        {
            SelectAimFixtureBlock(world);
        }
        TickAimPromptFixture();
    }

    private void SelectAimFixtureBlock(ClientMain world)
    {
        var forward = Vector3.Transform(-Vector3.UnitZ, eyeToGameRotation);
        var accessor = world.BlockAccessor;
        var feet = world.EntityPlayer.Pos.XYZ;
        foreach (double distance in new[] { 2.5, 3.5, 4.5, 5.5, 6.5 })
        for (int dy = 1; dy >= -3; dy--)
        {
            var cell = feet.AddCopy(distance * forward.X, dy, distance * forward.Z).AsBlockPos;
            var block = accessor.GetBlock(cell);
            var boxes = block.GetSelectionBoxes(accessor, cell);
            // A stock full cube supplies a known world-space anchor without sharing
            // the prompt's selection-box aggregation or moving/editing the world.
            if (block.BlockId == 0 || boxes is not { Length: 1 } ||
                boxes[0] is not { X1: 0, X2: 1, Y2: 1, Z1: 0, Z2: 1 }) continue;
            Vec3d top = new(cell.X + .5, cell.InternalY + 1.0, cell.Z + .5);
            Vec3d hit = top.AddCopy(crosshairStep == CrosshairStep.OffsetBlock ? .27 : -.27, 0, -.22);
            var topTracking = GameplayPointInTrackingSpace(top)!.Value;
            var hitTracking = GameplayPointInTrackingSpace(hit)!.Value;
            if (Enumerable.Range(0, 2).Any(eye =>
            {
                var point = ProjectHudScenarioPoint(eye, topTracking);
                var reticle = ProjectHudScenarioPoint(eye, hitTracking);
                return point.X is < .23f or > .77f || point.Y is < .14f or > .72f ||
                    reticle.X is < .10f or > .90f || reticle.Y is < .10f or > .85f;
            })) continue;
            aimBlockTop = topTracking;
            aimBlockHit = hitTracking;
            var selection = CrosshairBlockSelection(cell, hit);
            selection.Block = block;
            world.BlockSelection = selection;
            return;
        }
        throw new InvalidOperationException("No visible full stock block in front of the Aim Prompts fixture.");
    }

    private static Vec3d CenterHelpAnchor(IRenderAPI render)
    {
        var transform = Mat4d.Mul(new double[16], render.PerspectiveProjectionMat, render.PerspectiveViewMat);
        var inverse = Mat4d.Invert(new double[16], transform);
        var point = Mat4d.MulWithVec4(inverse, [0, 0, .5, 1]);
        return new(point[0] / point[3], point[1] / point[3], point[2] / point[3]);
    }

    private void CheckAimPromptImages()
    {
        if (crosshairStep == CrosshairStep.MirrorTargetInfo)
        {
            var mirror = Device.ReadTextureForParity(openXrMirrorTexture)
                ?? throw new InvalidOperationException("No composed simulated desktop mirror for target information.");
            var ink = ReadStockLabel(mirror);
            Require(ink.Ink > 35, $"Stock target information disappeared from the mirror: {ink}.");
            var stereoStockInk = crosshairEyes.Select(image => ReadStockLabel(image!).Ink).ToArray();
            Require(stereoStockInk.All(count => count == 0), "The flat stock label leaked into a composed eye.");
            workspaceChecks.Add(new { scenario = "AimPrompts/MirrorTargetInfo", status = "pass",
                mirrorInk = ink.Ink, stereoStockInk });
            return;

            static (int X, int Y, int Width, int Ink) ReadStockLabel(TextureCaptureData image) =>
                AimInk(image, image.Width * 2 / 5, image.Height * 4 / 5, image.Width * 3 / 5, image.Height);
        }
        var info = new (int X, int Y, int Width, int Ink)[2];
        var help = new (int X, int Y, int Width, int Ink)[2];
        double[]? targetChange = crosshairStep is CrosshairStep.NearEntity or CrosshairStep.HeadTurn ? new double[2] : null;
        bool showInfo = IsNearCrosshairEntity ||
            crosshairStep is CrosshairStep.NearBlock or CrosshairStep.OffsetBlock or CrosshairStep.FarBlock;
        bool showHelp = crosshairStep is CrosshairStep.NearEntity or CrosshairStep.HeadTurn;
        bool blockTarget = crosshairStep is CrosshairStep.NearBlock or CrosshairStep.OffsetBlock;
        var blockCenters = new Vector2[2];
        for (int eye = 0; eye < 2; eye++)
        {
            var image = crosshairEyes[eye]!;
            var (x, y, _) = ExpectedCrosshair(eye, image);
            var center = blockTarget ? ProjectHudScenarioPoint(eye, aimBlockTop) * new Vector2(image.Width, image.Height) : default;
            blockCenters[eye] = center;
            int infoTop = blockTarget ? (int)center.Y + 220 : y + 155, helpTop = y + 34;
            info[eye] = blockTarget
                ? AimInk(image, (int)center.X - 260, (int)center.Y + 6, (int)center.X + 260, infoTop)
                : AimInk(image, x + 20, y + 43, x + 460, infoTop);
            help[eye] = AimInk(image, x + 20, y - 72, x + 460, helpTop);
            if (showInfo)
                Require(info[eye].Ink > 35 && (blockTarget
                    ? Math.Abs(info[eye].X + info[eye].Width * .5f - center.X) < 45 && info[eye].Y - center.Y < 75
                    : info[eye].X - x < 65),
                    $"{crosshairStep}: missing aligned target info in eye {eye}: {info[eye]}.");
            if (showHelp)
                Require(help[eye].Ink > 35 && help[eye].X - x < 65, $"{crosshairStep}: missing aligned action hint in eye {eye}: {help[eye]}.");
            if (!showInfo && crosshairStep is CrosshairStep.HeadTurn or CrosshairStep.Miss or CrosshairStep.Hidden)
                Require(info[eye].Ink == 0, $"{crosshairStep}: target info leaked in eye {eye}.");
            if (!showHelp && crosshairStep is CrosshairStep.FarBlock or CrosshairStep.HelpBehind or CrosshairStep.Miss or CrosshairStep.Hidden)
                Require(help[eye].Ink == 0, $"{crosshairStep}: action hints leaked in eye {eye}.");
            if (crosshairStep == CrosshairStep.HelpCenter)
                Require(help[eye].Ink > 35 && help[eye].X - x < 65 && help[eye].Ink < aimHelpReference[eye].Ink / 2,
                    $"Expected a visible, aligned and faded action hint in eye {eye}: {help[eye]}.");
            if (crosshairStep == CrosshairStep.NearBlock)
            {
                aimBlockGlyphs[eye] = AimGlyphs(image, info[eye], infoTop);
                aimBlockReference[eye] = info[eye];
            }
            if (crosshairStep == CrosshairStep.OffsetBlock)
            {
                var reference = aimBlockReference[eye];
                Require(Math.Abs(info[eye].X - reference.X) < 4 && Math.Abs(info[eye].Y - reference.Y) < 4,
                    $"Offset selection or changed hit position moved the block label in eye {eye}.");
            }
            if (crosshairStep == CrosshairStep.NearEntity)
            {
                var entityGlyphs = AimGlyphs(image, info[eye], infoTop);
                var blockGlyphs = aimBlockGlyphs[eye];
                targetChange![eye] = GlyphDifference(entityGlyphs, blockGlyphs);
                Require(targetChange[eye] > .2,
                    $"Target info did not change from block to entity in eye {eye}.");
                aimInfoGlyphs[eye] = entityGlyphs;
                aimHelpGlyphs[eye] = AimGlyphs(image, help[eye], helpTop);
            }
            if (crosshairStep == CrosshairStep.HeadTurn)
            {
                aimAlternateHelpGlyphs[eye] = AimGlyphs(image, help[eye], helpTop);
                targetChange![eye] = GlyphDifference(aimAlternateHelpGlyphs[eye], aimHelpGlyphs[eye]);
                Require(targetChange[eye] > .2,
                    $"Switching targets retained the previous action hint in eye {eye}.");
            }
        }
        if (blockTarget)
        {
            float expected = blockCenters[0].X - blockCenters[1].X;
            float observed = info[0].X + info[0].Width * .5f - info[1].X - info[1].Width * .5f;
            Require(Math.Abs(expected) > 15 && Math.Abs(observed - expected) < 14,
                $"{crosshairStep}: block label did not retain block-top stereo depth ({observed:F1} vs {expected:F1}).");
        }
        else if (showInfo) CheckDisparity(info);
        if (showHelp || crosshairStep == CrosshairStep.HelpCenter) CheckDisparity(help);
        if (crosshairStep == CrosshairStep.NearEntity)
            help.CopyTo(aimHelpReference, 0);

        var suppression = crosshairStep is CrosshairStep.Dialog or CrosshairStep.Pause or CrosshairStep.Settings
            ? CheckAimPromptSuppressed(crosshairEyes, crosshairStep.ToString()) : null;
        workspaceChecks.Add(new { scenario = $"AimPrompts/{crosshairStep}", status = "pass", glyphEvidenceVersion = 4,
            info = info.Select(s => new { s.X, s.Y, s.Width, s.Ink }).ToArray(),
            help = help.Select(s => new { s.X, s.Y, s.Width, s.Ink }).ToArray(),
            targetChange = targetChange?.Select((glyphDifference, eye) => new { eye, glyphDifference }).ToArray(),
            suppression });

        void CheckDisparity((int X, int Y, int Width, int Ink)[] samples)
        {
            int disparity = ExpectedCrosshair(0, crosshairEyes[0]!).X - ExpectedCrosshair(1, crosshairEyes[1]!).X;
            Require(Math.Abs(disparity) > 40 && Math.Abs(samples[0].X - samples[1].X - disparity) < 6,
                $"{crosshairStep}: prompt disparity does not match the hit.");
        }
    }

    private static HashSet<int> AimGlyphs(TextureCaptureData image, (int X, int Y, int Width, int Ink) ink, int top)
    {
        var glyphs = new HashSet<int>();
        for (int y = ink.Y; y < Math.Min(top, image.Height); y++)
        for (int x = ink.X; x < ink.X + ink.Width; x++)
            if (CrosshairInk(image, x, y, hostile: false))
                glyphs.Add((y - ink.Y) * image.Width + x - ink.X);
        return glyphs;
    }

    private static double GlyphDifference(HashSet<int> sample, HashSet<int> reference)
    {
        int common = sample.Count(reference.Contains);
        return (sample.Count + reference.Count - 2 * common) / (double)Math.Max(1, Math.Max(sample.Count, reference.Count));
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
    private sealed record AimSuppressionSample(int eye, bool infoAbsent, bool helpAbsent, bool alternateHelpAbsent);

    private static bool ContainsAimGlyphs(TextureCaptureData image, HashSet<int> reference,
        int left, int bottom, int right, int top)
    {
        Require(reference.Count > 0, "Aim Prompts suppression has no visible reference glyphs.");
        var offsets = reference.Select(index => (X: index % image.Width, Y: index / image.Width)).ToArray();
        int lastX = Math.Min(right, image.Width) - 1 - offsets.Max(p => p.X);
        int lastY = Math.Min(top, image.Height) - 1 - offsets.Max(p => p.Y);
        int allowedMissing = offsets.Length / 5;
        // Check reference pixels at each placement; unrelated ink cannot dilute the match.
        for (int y = Math.Max(0, bottom); y <= lastY; y++)
        for (int x = Math.Max(0, left); x <= lastX; x++)
        {
            int missing = 0;
            foreach (var (dx, dy) in offsets)
                if (!CrosshairInk(image, x + dx, y + dy, hostile: false) && ++missing > allowedMissing)
                    break;
            if (missing <= allowedMissing) return true;
        }
        return false;
    }

    private AimSuppressionSample[] CheckAimPromptSuppressed(TextureCaptureData?[] eyes, string where)
    {
        var samples = new AimSuppressionSample[2];
        for (int eye = 0; eye < 2; eye++)
        {
            var image = eyes[eye]!;
            bool infoAbsent = true, helpAbsent = true, alternateHelpAbsent = true;
            foreach (var (x, y) in new[] { ExpectedCrosshair(eye, image), ExpectedCrosshair(eye, image, CrosshairStep.NearEntity),
                         ExpectedCrosshair(eye, image, CrosshairStep.HeadTurn) }.Select(p => (p.X, p.Y)))
            {
                helpAbsent &= !ContainsAimGlyphs(image, aimHelpGlyphs[eye], x + 20, y - 72, x + 460, y + 34);
                alternateHelpAbsent &= !ContainsAimGlyphs(image, aimAlternateHelpGlyphs[eye], x + 20, y - 72, x + 460, y + 34);
                infoAbsent &= !ContainsAimGlyphs(image, aimInfoGlyphs[eye], x + 20, y + 43, x + 460, y + 155);
            }
            Require(helpAbsent && alternateHelpAbsent, $"Stock action text leaked into {where}, eye {eye}.");
            Require(infoAbsent, $"Stock target info leaked into {where}, eye {eye}.");
            samples[eye] = new(eye, infoAbsent, helpAbsent, alternateHelpAbsent);
        }
        return samples;
    }

    private void CheckAimPromptTransition(TextureCaptureData?[] eyes, string where)
    {
        var suppression = CheckAimPromptSuppressed(eyes, where);
        workspaceChecks.Add(new { scenario = $"AimPrompts/{where}", status = "pass", glyphEvidenceVersion = 4, suppression });
    }

    private sealed class AimFixtureEntity : Entity, ICustomInteractionHelpPositioning
    {
        private readonly string action;
        internal AimFixtureEntity(string action = "Aim fixture: examine mineral stripes")
        {
            this.action = action;
            OriginSelectionBox = SelectionBox = new(-.2f, 0, -.2f, .2f, 2, .2f);
        }
        internal Vec3d HelpPosition = new();
        public Vec3d GetInteractionHelpPosition() => HelpPosition;
        public bool TransparentCenter => true;
        public override string GetName() => "Aim fixture: striped ore creature";
        public override string GetInfoText() => "Entity details: patterned mineral hide";
        public override WorldInteraction[] GetInteractionHelp(IClientWorldAccessor world, EntitySelection selection, IClientPlayer player) =>
            [new() { MouseButton = EnumMouseButton.Right, ActionLangCode = action }];
    }
}
