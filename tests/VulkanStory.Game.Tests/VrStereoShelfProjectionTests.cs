using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;
using VulkanStory.Game;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrStereoShelfProjectionTests
{
    [Fact]
    public void StockGridAndItemCallsSupportSeparatingMeshesFromDecorations()
    {
        VrShelfCapture.Validate();
    }

    [Fact]
    public void StockCharacterComposesEquipmentSlotsThroughTheCapturedStockGrid()
    {
        var compose = PatchProcessor.GetOriginalInstructions(
            AccessTools.DeclaredMethod(typeof(GuiDialogCharacter), "ComposeCharacterTab"));
        var expectedKeys = new[] { "armorSlotsHead", "armorSlotsBody", "armorSlotsLegs", "leftSlots", "rightSlots" };
        var gridCalls = compose.Select((instruction, index) => (instruction, index))
            .Where(entry => entry.instruction.operand is MethodInfo { Name: "AddItemSlotGrid" })
            .ToArray();
        Assert.Equal(expectedKeys, gridCalls.Select(entry => (string)compose[entry.index - 1].operand));
        var factory = Assert.Single(gridCalls.Select(entry => (MethodInfo)entry.instruction.operand).Distinct());
        Assert.Contains(PatchProcessor.GetOriginalInstructions(factory), instruction =>
            instruction.opcode == OpCodes.Newobj && instruction.operand is ConstructorInfo ctor &&
            ctor.DeclaringType == typeof(GuiElementItemSlotGrid));
        var slotFactory = PatchProcessor.GetOriginalInstructions(
            AccessTools.DeclaredMethod(typeof(InventoryCharacter), "NewSlot"));
        Assert.Contains(slotFactory, instruction => instruction.opcode == OpCodes.Newobj &&
            instruction.operand is ConstructorInfo ctor && ctor.DeclaringType == typeof(ItemSlotCharacter));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(.02f)]
    [InlineData(.04f)]
    [InlineData(.10f)]
    public void BothEyeRaysMeetAtTheRequestedLift(float lift)
    {
        var pivot = new Vector3(320, 240, -19600);
        var original = Matrix4x4.CreateOrthographicOffCenter(0, 800, 600, 0, .4f, 20001);
        var left = new Vector3(.18f, .08f, .93f);
        var right = new Vector3(.244f, .075f, .97f);
        var midpoint = (left + right) * .5f;
        const float metersPerPixel = .001f;

        var leftHit = Project(left);
        var rightHit = Project(right);
        var originalHit = Ndc(pivot, original);
        // The virtual center eye sees the unshifted slot anchor. For the real
        // eyes, intersect the rays at the configured height and check that all
        // three agree on the same point in front of the slot face.
        Assert.InRange(Vector3.Distance(originalHit, Project(midpoint)), 0f, .00002f);
        var expected = new Vector2(midpoint.X, midpoint.Y) * (lift / midpoint.Z);
        Assert.InRange(Vector2.Distance(expected, AtLift(left, leftHit)), 0f, .00001f);
        Assert.InRange(Vector2.Distance(expected, AtLift(right, rightHit)), 0f, .00001f);
        Assert.InRange(MathF.Abs(originalHit.Z - leftHit.Z), 0f, .00002f);
        Assert.InRange(MathF.Abs(originalHit.Z - rightHit.Z), 0f, .00002f);

        Vector2 AtLift(Vector3 eye, Vector3 hit)
        {
            var faceHit = new Vector2((hit.X - originalHit.X) * 400, (hit.Y - originalHit.Y) * 300) * metersPerPixel;
            return Vector2.Lerp(faceHit, new Vector2(eye.X, eye.Y), lift / eye.Z);
        }

        Vector3 Project(Vector3 eye)
        {
            Assert.True(GameGraphicsAdapter.TryShelfProjection(original, pivot, eye, midpoint, Vector3.UnitZ,
                Vector3.UnitX, metersPerPixel, metersPerPixel, lift, out var matrix));
            var nearer = Ndc(pivot + new Vector3(0, 0, 8), matrix);
            Assert.True(nearer.Z < Ndc(pivot, matrix).Z);
            return Ndc(pivot, matrix);
        }
    }

    [Fact]
    public void TiltedPreviewCentersOnItsRenderedMesh()
    {
        var modelView = Matrix4x4.CreateRotationX(-14 * MathF.PI / 180) *
            Matrix4x4.CreateTranslation(0, 0, -19849);
        const float size = 135;
        var meshCenter = Vector3.Transform(new Vector3(200 + size, 450 + size, 250), modelView);
        var pivot = VrGuiEntityPreview.PreviewPivot(modelView, 200, 450, 250, size);
        Assert.Equal(meshCenter, pivot);
        Assert.True(pivot.Z < 250 + modelView.M43 - 100);
    }

    [Theory]
    [InlineData(-8f)]
    [InlineData(12f)]
    public void StockTransformedDepthAddsToTheSharedSlotLift(float meshDepth)
    {
        var pivot = new Vector3(320, 240, -19600);
        var vertex = pivot + new Vector3(5, 0, meshDepth);
        var original = Matrix4x4.CreateOrthographicOffCenter(0, 800, 600, 0, .4f, 20001);
        const float metersPerPixel = .001f, lift = .02f;
        var left = new Vector3(-.032f, 0, 1);
        var right = new Vector3(.032f, 0, 1);
        Assert.True(GameGraphicsAdapter.TryShelfProjection(original, pivot, left, (left + right) / 2,
            Vector3.UnitZ, Vector3.UnitX, metersPerPixel, metersPerPixel, lift, out var l));
        Assert.True(GameGraphicsAdapter.TryShelfProjection(original, pivot, right, (left + right) / 2,
            Vector3.UnitZ, Vector3.UnitX, metersPerPixel, metersPerPixel, lift, out var r));
        float differenceMeters = (Ndc(vertex, l).X - Ndc(vertex, r).X) * 400 * metersPerPixel;
        float combinedLift = differenceMeters / (differenceMeters + right.X - left.X);
        Assert.InRange(MathF.Abs(combinedLift - (lift + meshDepth * metersPerPixel)), 0, .00001f);
    }

    [Fact]
    public void ObliqueCylinderRaysConvergeAtTheConfiguredItemLift()
    {
        var pivot = new Vector3(320, 240, -19600);
        var original = Matrix4x4.CreateOrthographicOffCenter(0, 800, 600, 0, .4f, 20001);
        var left = new Vector3(.488f, .08f, .24f);
        var right = new Vector3(.552f, .09f, .24f);
        var midpoint = (left + right) * .5f;
        const float metersPerPixel = .001f, lift = .065f, radius = .94f;
        var expected = midpoint * (lift / midpoint.Z);
        var anchor = Ndc(pivot, original);

        CheckEye(left);
        CheckEye(right);

        void CheckEye(Vector3 eye)
        {
            Assert.True(GameGraphicsAdapter.TryShelfProjection(original, pivot, eye, midpoint, Vector3.UnitZ,
                Vector3.UnitX, metersPerPixel, metersPerPixel, lift, out var matrix, supportRadius: radius));
            var hit = Ndc(pivot, matrix);
            float angle = (hit.X - anchor.X) * 400 * metersPerPixel / radius;
            var surfacePoint = new Vector3(radius * MathF.Sin(angle), (hit.Y - anchor.Y) * 300 * metersPerPixel,
                radius * (1 - MathF.Cos(angle)));
            var atHeight = Vector3.Lerp(surfacePoint, eye, (lift - surfacePoint.Z) / (eye.Z - surfacePoint.Z));
            Assert.InRange(Vector3.Distance(atHeight, expected), 0, .00001f);
        }
    }

    [Fact]
    public void EquipmentFrontStaysAnchoredAcrossItsWidthWhenTheViewerLeans()
    {
        var pivot = new Vector3(320, 240, -19600);
        var original = Matrix4x4.CreateOrthographicOffCenter(0, 800, 600, 0, .4f, 20001);
        var left = new Vector3(.488f, .08f, .26f);
        var right = new Vector3(.552f, .09f, .26f);
        const float metersPerPixel = .001f, lift = .02f, adjustment = .045f, radius = .94f;
        const float frontDistance = .095f;
        var expectedAnchor = Vector3.UnitZ * frontDistance;
        var originalAnchor = Ndc(pivot, original);
        var depth = new VrShelfItemDepth(pivot.Z + 17, 15);

        foreach (var motion in new[] { Vector3.Zero, new Vector3(-.25f, -.06f, .12f) })
        {
            var midpoint = (left + right) * .5f + motion;
            CheckEye(left + motion, midpoint);
            CheckEye(right + motion, midpoint);
        }

        void CheckEye(Vector3 eye, Vector3 midpoint)
        {
            Assert.True(GameGraphicsAdapter.TryShelfProjection(original, pivot, eye, midpoint, Vector3.UnitZ,
                Vector3.UnitX, metersPerPixel, metersPerPixel, lift, out var matrix, depth, radius, adjustment));
            foreach (float dx in new[] { -25f, 0f, 25f })
            {
                var vertex = new Vector3(pivot.X + dx, pivot.Y - 8, depth.CenterZ + depth.HalfSpan);
                var hit = Ndc(vertex, matrix);
                float angle = (hit.X - originalAnchor.X) * 400 * metersPerPixel / radius;
                var support = new Vector3(radius * MathF.Sin(angle), (hit.Y - originalAnchor.Y) * 300 * metersPerPixel,
                    radius * (1 - MathF.Cos(angle)));
                var atFront = Vector3.Lerp(support, eye, (frontDistance - support.Z) / (eye.Z - support.Z));
                var expected = expectedAnchor + new Vector3(dx * metersPerPixel, .008f, 0);
                Assert.InRange(Vector3.Distance(atFront, expected), 0, .0015f);
            }
        }
    }

    [Fact]
    public void EquipmentQuarterTurnKeepsItsPivotAndUpdatesTheFrontFromIndexedGeometry()
    {
        var center = new Vector3(320, 240, -18559);
        var turn = VrShelfItemDraw.EquipmentTurn(center, 15);
        var mesh = new MeshData(false)
        {
            xyz = [-2, 0, -7, 6, 0, 7, 1, 3, 0],
            Indices = [0, 1, 2],
            VerticesCount = 3,
            IndicesCount = 3,
        };
        var bounds = Assert.IsType<VrShelfItemBounds>(VrShelfItemBounds.FromMesh(mesh));
        Assert.InRange(Vector3.Distance(Vector3.Transform(center, turn), center), 0, .003f);
        Assert.InRange(Vector3.Distance(Vector3.Transform(center + Vector3.UnitX, turn), center - Vector3.UnitZ), 0, .003f);
        Assert.True(bounds.TryViewDepth(Matrix4x4.CreateTranslation(center) * turn, out var rotated, cache: false));
        Assert.InRange(rotated.CenterZ + rotated.HalfSpan - center.Z, 1.997f, 2.003f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObliqueLiftKeepsVisibleMeshVerticesInsideTheStockDepthRange(bool item)
    {
        var pivot = new Vector3(320, 240, -19600);
        // The stock GUI uses OpenGL's [-1, 1] clip depth.
        var original = Matrix4x4.CreateOrthographicOffCenter(0, 800, 600, 0, .4f, 20001);
        original.M33 *= 2;
        original.M43 = 2 * original.M43 - 1;
        var eye = new Vector3(.55f, .08f, .31f);
        VrShelfItemDepth? depth = item ? new(pivot.Z, 22) : null;
        Assert.True(GameGraphicsAdapter.TryShelfProjection(original, pivot, eye, eye, Vector3.UnitZ,
            Vector3.UnitX, .001f, .001f, item ? .05f : .06f, out var matrix, depth));

        var rear = Ndc(pivot - Vector3.UnitZ * 22, matrix);
        var front = Ndc(pivot + Vector3.UnitZ * 22, matrix);
        Assert.InRange(rear.Z, -1, 1);
        Assert.InRange(front.Z, -1, rear.Z);
        Assert.InRange(MathF.Abs(Ndc(pivot, original).Z - Ndc(pivot, matrix).Z), 0, .00002f);
    }

    [Fact]
    public void EquipmentFrontsShareDepthAcrossDifferentSupportsAndInventoryKeepsRelief()
    {
        var pivot = new Vector3(320, 240, -19600);
        var original = Matrix4x4.CreateOrthographicOffCenter(0, 800, 600, 0, .4f, 20001);
        const float metersPerPixel = .001f, lift = .02f;
        const float commonShelf = .026f, baseline = .064f;

        CheckMesh(24, 28, commonShelf, .050f);
        CheckMesh(24, 28, -.008f, .056f);
        CheckMesh(-18, 5, -.008f, .010f);

        void CheckMesh(float offset, float halfSpan, float support, float expectedRelief)
        {
            // Local X becomes view Z after the stock GUI rotation, translation and scale.
            var modelView = Matrix4x4.CreateScale(halfSpan) * Matrix4x4.CreateRotationY(-MathF.PI / 2) *
                Matrix4x4.CreateTranslation(pivot + new Vector3(0, 0, offset));
            var mesh = new MeshData(false)
            {
                xyz = [-1, -1, -1, 1, 1, 1, 1, -1, 0, 1000, 1000, 1000],
                Indices = [0, 1, 2],
                VerticesCount = 4,
                IndicesCount = 3,
            };
            // Unreferenced geometry must not stretch the stereo depth range.
            var bounds = Assert.IsType<VrShelfItemBounds>(VrShelfItemBounds.FromMesh(mesh));
            Assert.True(bounds.TryViewDepth(modelView, out var depth));
            var rear = Vector3.Transform(new Vector3(-1, -1, -1), modelView);
            var front = Vector3.Transform(new Vector3(1, 1, 1), modelView);
            var equipment = Project(commonShelf - support);
            var inventory = Project(null);
            float frontEquipment = AbsoluteDepth(front, equipment);
            float rearEquipment = AbsoluteDepth(rear, equipment);
            Assert.InRange(MathF.Abs(frontEquipment - (commonShelf + .050f)), 0, .00003f);
            Assert.InRange(MathF.Abs(frontEquipment - rearEquipment - expectedRelief), 0, .00003f);
            Assert.InRange(MathF.Abs(AbsoluteDepth(front, inventory) - AbsoluteDepth(rear, inventory) -
                halfSpan * .002f), 0, .00003f);
            Assert.InRange(MathF.Abs(AbsoluteDepth(front, inventory) -
                (support + lift + (front.Z - pivot.Z) * metersPerPixel)), 0, .00003f);
            Assert.True(Ndc(front, equipment.Left).Z < Ndc(rear, equipment.Left).Z);

            (Matrix4x4 Left, Matrix4x4 Right) Project(float? adjustment)
            {
                var midpoint = new Vector3(0, 0, 1 - support);
                Assert.True(GameGraphicsAdapter.TryShelfProjection(original, pivot, midpoint - Vector3.UnitX * (baseline / 2),
                    midpoint, Vector3.UnitZ, Vector3.UnitX, metersPerPixel, metersPerPixel, lift, out var left, depth,
                    equipmentAdjustment: adjustment));
                Assert.True(GameGraphicsAdapter.TryShelfProjection(original, pivot, midpoint + Vector3.UnitX * (baseline / 2),
                    midpoint, Vector3.UnitZ, Vector3.UnitX, metersPerPixel, metersPerPixel, lift, out var right, depth,
                    equipmentAdjustment: adjustment));
                return (left, right);
            }

            float AbsoluteDepth(Vector3 vertex, (Matrix4x4 Left, Matrix4x4 Right) projections)
            {
                float disparity = (Ndc(vertex, projections.Left).X - Ndc(vertex, projections.Right).X) * 400 * metersPerPixel;
                return support + (1 - support) * disparity / (disparity + baseline);
            }
        }
    }

    [Fact]
    public void RotatedAsymmetricItemLiftUsesTheIndexedMeshDepthMidpoint()
    {
        var mesh = new MeshData(false)
        {
            xyz = [0, 0, 0, 2, 0, 0, 0, 0, 2, 1000, 1000, 1000],
            Indices = [0, 1, 2],
            VerticesCount = 4,
            IndicesCount = 3,
        };
        var modelView = Matrix4x4.CreateRotationY(-MathF.PI / 4) * Matrix4x4.CreateTranslation(0, 0, -19600);
        var bounds = Assert.IsType<VrShelfItemBounds>(VrShelfItemBounds.FromMesh(mesh));
        Assert.True(bounds.TryViewDepth(modelView, out var depth));

        // X and Z contribute in the same direction. The projected box includes
        // a (2, 0, 2) corner that is not part of this stock draw.
        var halfSpan = MathF.Sqrt(.5f);
        Assert.InRange(MathF.Abs(depth.CenterZ - (-19600 + halfSpan)), 0, .003f);
        Assert.InRange(MathF.Abs(depth.HalfSpan - halfSpan), 0, .00001f);
    }

    [Fact]
    public void ProjectionRefusesLiftTooCloseToTheEye()
    {
        var eye = new Vector3(0, 0, .2f);
        Assert.False(GameGraphicsAdapter.TryShelfProjection(Matrix4x4.Identity, Vector3.Zero, eye, eye,
            Vector3.UnitZ, Vector3.UnitX, .001f, .001f, .10f, out _));
        Assert.False(GameGraphicsAdapter.TryShelfProjection(Matrix4x4.Identity, Vector3.Zero, eye, eye,
            Vector3.UnitZ, Vector3.UnitX, .001f, .001f, .045f, out _, new VrShelfItemDepth(0, 20)));
    }

    private static Vector3 Ndc(Vector3 point, Matrix4x4 projection)
    {
        var clip = Vector4.Transform(new Vector4(point, 1), projection);
        return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
    }
}
