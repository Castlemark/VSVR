using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool CharacterEquipmentHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_CHARACTER_EQUIPMENT_HARNESS") == "1";
    private object? equipmentEvidence;
    private EquipmentPoseResult? centeredEquipmentEvidence;
    private VrMenuPanels.EquipmentPoseProbe? equipmentProbe;
    private readonly VrMenuPanels.EquipmentComposedEvidence?[] equipmentComposedEyes = new VrMenuPanels.EquipmentComposedEvidence?[2];
    private readonly string?[] equipmentEyeErrors = new string?[2];
    private Exception? equipmentEvidenceError;
    private ulong equipmentEvidenceFrame;
    private const float EquipmentObliqueYaw = .22f;
    private const float EquipmentObliqueOffset = .24f;
    private sealed record EquipmentPoseResult(string pose, ulong frameId, bool pass, object? source,
        VrMenuPanels.EquipmentComposedEvidence?[] composedEyes, string? sourceFailure, string?[] eyeErrors);

    private object? ObserveCharacterEquipment()
    {
        bool current = equipmentEvidenceFrame == Device.LatencyFrameId;
        if ((!current || equipmentEvidence == null && equipmentEvidenceError == null) && workspaceStageFrames < 15) return null;
        if (centeredEquipmentEvidence == null)
        {
            centeredEquipmentEvidence = PoseEvidence("centered");
            equipmentEvidence = null;
            workspaceStageFrames = 0;
            ((SimulatedXrRuntime)Device.OpenXr!).SetHeadPose(new(EquipmentObliqueOffset, 0, 0), EquipmentObliqueYaw);
            return null;
        }
        var oblique = PoseEvidence("oblique");
        var detail = new { kind = "equipment-stereo", centered = centeredEquipmentEvidence,
            obliqueYaw = EquipmentObliqueYaw, obliqueOffset = EquipmentObliqueOffset, oblique };
        if (!centeredEquipmentEvidence.pass || !oblique.pass)
        {
            workspaceChecks.Add(new { scenario = WorkspaceScenario.Character.ToString(), status = "fail", detail });
            throw new InvalidOperationException("Character Equipment did not pass both rendered poses; see the Character check for source and composed-eye evidence.");
        }
        return detail;

        EquipmentPoseResult PoseEvidence(string pose)
        {
            if (!current) return new(pose, Device.LatencyFrameId, false, null, [], "No current equipment evidence.", []);
            return new(pose, equipmentEvidenceFrame,
                equipmentProbe is { SourcePassed: true } && equipmentComposedEyes.All(eye => eye is { pass: true }),
                equipmentEvidence, equipmentComposedEyes.ToArray(), equipmentProbe?.SourceFailure ??
                    equipmentEvidenceError?.ToString() ?? (equipmentEvidence == null ? "No stock equipment raster." : null),
                equipmentEyeErrors.ToArray());
        }
    }

    private void RecordCharacterEquipment(VrMenuPanels.Visuals visuals)
    {
        if (!CharacterEquipmentHarness || workspaceStage != WorkspaceScenario.Character || !workspaceStageStarted ||
            MenuPanels.EquipmentFixtureForHarness is not { } fixture)
            return;
        equipmentEvidenceFrame = Device.LatencyFrameId;
        equipmentEvidence = null;
        equipmentEvidenceError = null;
        equipmentProbe = null;
        Array.Clear(equipmentComposedEyes);
        Array.Clear(equipmentEyeErrors);
        try
        {
            equipmentProbe = MenuPanels.MeasureCharacterEquipment(visuals, fixture);
            equipmentEvidence = equipmentProbe?.Source;
        }
        catch (Exception error) { equipmentEvidenceError = error; }
    }

    private VrMenuPanels.EquipmentEyeProbe? CaptureEquipmentEyeReferences(int eye, VrMenuPanels.Visuals visuals)
    {
        if (equipmentEvidenceFrame != Device.LatencyFrameId || equipmentProbe == null || equipmentEvidenceError != null)
            return null;
        try { return MenuPanels.CaptureEquipmentEyeReferences(eye, visuals, equipmentProbe); }
        catch (Exception error) { equipmentEyeErrors[eye] = error.ToString(); return null; }
    }

    private void VerifyEquipmentComposedEye(int eye, VrMenuPanels.EquipmentEyeProbe? probe)
    {
        if (probe == null || equipmentEvidenceError != null) return;
        try { equipmentComposedEyes[eye] = MenuPanels.VerifyEquipmentComposedEye(eye, probe); }
        catch (Exception error) { equipmentEyeErrors[eye] = error.ToString(); }
    }
}

internal sealed class DialogWorkspaceEquipmentFixture(GuiDialog dialog, IWorldAccessor world)
{
    private static readonly (string Key, int Id, string Code)[] Gear =
    [
        ("armorSlotsHead", 12, "armor-head-plate-tinbronze"),
        ("armorSlotsBody", 13, "armor-body-lamellar-copper"),
        ("rightSlots", 5, "clothes-hand-heavy-leather-gloves")
    ];

    internal readonly record struct Target(string Key, string Code, GuiElementItemSlotGridBase Grid, int Index, ItemSlot Slot, Item Item);
    internal GuiDialog Dialog => dialog;
    internal Target[]? Targets { get; private set; }

    internal IDisposable? OverrideSlots(GuiDialog candidate)
    {
        if (!ReferenceEquals(candidate, dialog)) return null;
        Targets = null;
        if (dialog.Composers["playercharacter"] is not { Composed: true } composer) return null;
        var targets = new Target[Gear.Length];
        for (int i = 0; i < targets.Length; i++)
        {
            var (key, id, code) = Gear[i];
            if (composer.GetElement(key) is not GuiElementItemSlotGridBase grid ||
                !grid.renderedSlots.TryGetValue(id, out var itemSlot) || itemSlot is not ItemSlotCharacter slot) return null;
            int index = Enumerable.Range(0, grid.renderedSlots.Count).Single(slotIndex => grid.renderedSlots.GetKeyAtIndex(slotIndex) == id);
            var item = world.GetItem(new AssetLocation("game", code))
                ?? throw new InvalidOperationException($"Missing stock item game:{code}.");
            targets[i] = new(key, code, grid, index, slot, item);
        }
        Targets = targets;
        return new Scope(targets);
    }

    // Override only the client-side stock slots during this dialog's synchronous GUI capture.
    // No dirty notification, inventory packet, player equipment callback, or server mutation.
    private sealed class Scope : IDisposable
    {
        private readonly (ItemSlot Slot, ItemStack? Original)[] saved;

        internal Scope(Target[] targets)
        {
            saved = targets.SelectMany(target => target.Grid.renderedSlots.Values)
                .Select(slot => (slot, slot.Itemstack)).ToArray();
            try
            {
                foreach (var (slot, _) in saved) slot.Itemstack = null;
                foreach (var target in targets) target.Slot.Itemstack = new(target.Item);
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            foreach (var (slot, original) in saved) slot.Itemstack = original;
        }
    }
}

internal sealed partial class VrMenuPanels
{
    internal DialogWorkspaceEquipmentFixture? EquipmentFixtureForHarness { get; set; }

    internal EquipmentPoseProbe? MeasureCharacterEquipment(Visuals visuals, DialogWorkspaceEquipmentFixture fixture)
    {
        if (fixture.Targets is not { } targets || workspace.GeometryFor(fixture.Dialog) is not { } geometry ||
            !dialogShelfLayers.TryGetValue(fixture.Dialog, out var draw)) return null;
        geometry = ResolveDialogRelief(fixture.Dialog, geometry);
        var shelves = fixture.Dialog.Composers.Values.Where(section => section is { Enabled: true, Composed: true })
            .SelectMany(VrControlCapture.InteractiveElements).OfType<GuiElementItemSlotGridBase>()
            .Where(grid => VrShelfCapture.IsEquipmentGrid(grid) && grid.InsideClipBounds == null && grid.SlotBounds is { Length: > 0 })
            .Select(Support).ToArray();
        if (shelves.Length == 0) throw new InvalidOperationException("No stock equipment supports were resolved.");
        float commonDepth = shelves.Max(shelf => shelf.ShelfFaceDepth);
        float lift = DepthSettings.VrItemLiftCm * .01f;
        if (lift < .015f)
            throw new InvalidOperationException("Character Equipment needs at least 1.5 cm configured item lift to distinguish lift from a mono shelf.");
        lift *= GameGraphicsAdapter.EquipmentLiftScale;
        float expected = commonDepth + lift;
        var checks = new List<EquipmentSlotEvidence>();
        var probes = new List<EquipmentSlotProbe>();
        var negative = new List<EquipmentSlotEvidence>();
        foreach (var (key, code, grid, index, _, _) in targets)
        {
            var layer = draw.Layers.Find(layer => layer.Widget == null && ReferenceEquals(layer.Grid, grid));
            int leftTexture = layer.Stereo.Items, rightTexture = layer.Stereo.RightEye;
            if (leftTexture == 0 || rightTexture == 0 || leftTexture == rightTexture ||
                !ContainsStereoSurface(visuals, leftTexture, rightTexture))
                throw new InvalidOperationException($"{key}: expected a distinct item capture submitted for each eye.");

            var slot = grid.SlotBounds[index];
            // Only our stock item occupied this grid during the capture; no chrome or animated preview is included.
            const int pad = 32;
            int x = Math.Max(0, (int)slot.renderX - pad);
            int y = Math.Max(0, geometry.Extent.Height - (int)Math.Ceiling(slot.renderY + slot.OuterHeight) - pad);
            int right = Math.Min(geometry.Extent.Width, (int)Math.Ceiling(slot.renderX + slot.OuterWidth) + pad);
            int top = Math.Min(geometry.Extent.Height, geometry.Extent.Height - (int)slot.renderY + pad);
            var left = Read(leftTexture);
            var rightEye = Read(rightTexture);
            if (left.Bytes!.AsSpan().SequenceEqual(rightEye.Bytes!))
                throw new InvalidOperationException($"{key}: the rendered item pixels were identical in both eye rasters.");
            var support = Support(grid);
            var stereo = new EquipmentRasterStereo(left, rightEye, x, y, support,
                support.ToLocal(Xr.MenuEye(0).Position), support.ToLocal(Xr.MenuEye(1).Position));
            var measurement = stereo.Measure(expected);
            checks.Add(new(key, code, support.ShelfFaceDepth, measurement));
            probes.Add(new(key, code, leftTexture, rightTexture, support, new(x, y, right - x, top - y)));
            // Shift one already-rendered item in the right raster only, leaving the other two intact.
            // This preserves real pixel neighborhoods but forces otherwise well-formed unequal disparity.
            negative.Add(new(key, code, support.ShelfFaceDepth, negative.Count == 0 ? stereo.MeasureUnequalControl() : measurement));

            TextureCaptureData Read(int texture) =>
                Device.ReadTextureForParity(texture, x, y, right - x, top - y) is { Bytes: not null } image
                    ? image : throw new InvalidOperationException($"{key}: failed reading the rendered equipment raster.");
        }
        float commonTolerance = checks.Max(check => check.Raster.CalibrationError) + .003f;
        const float slotSpread = .014f;
        const float minVisibleRelief = .005f;
        bool precisionSufficient = checks.All(check => check.Raster.CalibrationValid) && commonTolerance <= lift * .45f;
        // The near-to-far span combines the uncertainty of two depth estimates.
        bool visibleVolume = checks.Where(check => check.Slot is "armorSlotsBody" or "rightSlots").All(check =>
            check.Raster.Near - check.Raster.Far >= Math.Max(minVisibleRelief, 2 * check.Raster.CalibrationError));
        bool unequalControlRejected = negative.All(check => HasSamples(check) && check.Raster.Near > check.SupportDepth + commonTolerance) &&
            !SharedSlotDepth(negative);
        bool pass = precisionSufficient && unequalControlRejected && visibleVolume && checks.All(check =>
            check.Raster.MonoControlRejected &&
            HasSamples(check) &&
            Math.Min(check.Raster.LeftPixels, check.Raster.RightPixels) >=
                .8f * Math.Max(check.Raster.LeftPixels, check.Raster.RightPixels) &&
            check.Raster.Far >= check.SupportDepth - commonTolerance &&
            Math.Abs(check.Raster.Near - expected) <= commonTolerance &&
            check.Raster.Near > check.SupportDepth + commonTolerance) &&
            SharedSlotDepth(checks);
        var detail = new { expectedDepth = expected, lift, commonTolerance, precisionSufficient, visibleVolume, slots = checks,
            monoControlRejected = checks.All(check => check.Raster.MonoControlRejected), unequalControlRejected,
            unequalControl = negative };
        string? failure = pass ? null : !precisionSufficient ? "Inconclusive raster precision." :
            !visibleVolume ? "Rendered equipment silhouettes lacked measurable volume." :
            "Stock Character equipment raster did not match a common front depth or failed its negative control.";
        return new(detail, probes.ToArray(), pass, failure);

        static bool HasSamples(EquipmentSlotEvidence check) => check.Raster.LeftPixels >= 64 &&
            check.Raster.RightPixels >= 64 && check.Raster.LowUCount >= 32 && check.Raster.HighUCount >= 32 &&
            check.Raster.LowUMatchFraction >= .4f && check.Raster.HighUMatchFraction >= .4f;

        bool SharedSlotDepth(List<EquipmentSlotEvidence> samples) =>
            samples.Max(check => check.Raster.Near) - samples.Min(check => check.Raster.Near) <= slotSpread;

        VrMenuPanelGeometry Support(GuiElementItemSlotGridBase grid)
        {
            var bounds = grid.SlotBounds;
            float x = (float)((bounds.Min(slot => slot.renderX) + bounds.Max(slot => slot.renderX + slot.OuterWidth)) / 2);
            float y = (float)((bounds.Min(slot => slot.renderY) + bounds.Max(slot => slot.renderY + slot.OuterHeight)) / 2);
            return geometry.ForControl(new(x / geometry.Extent.Width, y / geometry.Extent.Height));
        }
    }

    private static bool ContainsStereoSurface(Visuals visuals, int left, int right)
    {
        foreach (var surface in visuals.Panels)
            if (surface.TextureForEye(0) == left && surface.TextureForEye(1) == right && !surface.PanelDepth)
                return true;
        return false;
    }

    private sealed record EquipmentSlotEvidence(string Slot, string Item, float SupportDepth, EquipmentRasterStereo.Evidence Raster);
    internal sealed record EquipmentPoseProbe(object Source, EquipmentSlotProbe[] Slots, bool SourcePassed, string? SourceFailure);
    internal sealed record EquipmentSlotProbe(string Slot, string Item, int Left, int Right, VrMenuPanelGeometry Support, EquipmentRect Raster);
    internal readonly record struct EquipmentRect(int X, int Y, int Width, int Height)
    {
        internal int Right => X + Width;
        internal int Top => Y + Height;
    }
}
