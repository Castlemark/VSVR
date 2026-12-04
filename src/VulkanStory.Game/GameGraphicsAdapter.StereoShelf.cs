using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using Vintagestory.Client;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private readonly List<FrameBufferRef> stereoShelfTargets = [];
    private readonly HashSet<int> reportedStereoShelfRefusals = [];
    private int stereoShelfCount, stereoShelfSource, stereoShelfTarget, stereoItemProgram, stereoProjectionLocation;
    private int stereoItemModelLocation = -1;
    private FrameBufferRef? stereoGridChrome, stereoGridItems;
    private bool stereoGridDecoration, stereoGridHasMesh, stereoGridExpandClip;
    private bool stereoShelfComplete;
    private bool stereoShelfRaised;
    private float? stereoEquipmentSurfaceDepth;
    private Rect2D? stereoShelfClip;
    private VrMenuPanelGeometry stereoShelfGeometry;
    private Vector3 stereoLeftEye, stereoRightEye;
    private readonly float[] shelfOriginalProjection = new float[16], shelfLeftProjection = new float[16],
        shelfRightProjection = new float[16];
    private readonly float[] shelfOriginalModel = new float[16], shelfTurnedModel = new float[16];

    internal readonly record struct StereoShelfImages(int RightEye, int Chrome = 0, int Items = 0);

    internal void BeginStereoShelf(FrameBufferRef source, VrMenuPanelGeometry geometry, XrRuntime xr, bool raised,
        float? equipmentDepth = null)
    {
        // A grid retains its stock color/depth draw as an atomic fallback. Keep
        // the additional full-size captures bounded, including preview targets.
        if (stereoShelfCount + (raised ? 3 : 1) > 16) return;
        var target = TakeTarget();
        stereoGridChrome = raised ? TakeTarget() : null;
        stereoGridItems = raised ? TakeTarget() : null;
        stereoGridDecoration = stereoGridHasMesh = false;
        stereoGridExpandClip = false;
        stereoShelfSource = source.FboId;
        stereoShelfTarget = target.FboId;
        stereoShelfGeometry = geometry;
        stereoShelfRaised = raised;
        stereoEquipmentSurfaceDepth = equipmentDepth;
        // The grid has not pushed its per-slot scissor yet.
        stereoShelfClip = Stated.ScissorEnabled ? Stated.Scissor : null;
        stereoLeftEye = geometry.ToLocal(xr.MenuEye(0).Position);
        stereoRightEye = geometry.ToLocal(xr.MenuEye(1).Position);
        stereoShelfComplete = true;
        VrShelfItemDraw.Capture = this;

        FrameBufferRef TakeTarget()
        {
            if (stereoShelfCount == stereoShelfTargets.Count)
                stereoShelfTargets.Add(CreateOwnedTarget(source.Width, source.Height, withDepth: true));
            var result = stereoShelfTargets[stereoShelfCount++];
            var renderer = RequireDevice();
            renderer.ClearNativeColor(result.FboId, 0, 0, 0, 0, 0);
            renderer.ClearNativeDepth(result.FboId, 1);
            return result;
        }
    }

    internal StereoShelfImages EndStereoShelf()
    {
        if (stereoShelfTarget == 0) return default;
        VrShelfItemDraw.Capture = null;
        var images = !stereoShelfComplete ? default : stereoGridChrome == null
            ? new StereoShelfImages(stereoShelfTargets[stereoShelfCount - 1].ColorTextureIds[0])
            : stereoGridHasMesh
                ? new StereoShelfImages(stereoShelfTargets[stereoShelfCount - 3].ColorTextureIds[0],
                    stereoGridChrome.ColorTextureIds[0], stereoGridItems!.ColorTextureIds[0])
                : default;
        stereoGridChrome = stereoGridItems = null;
        stereoShelfSource = stereoShelfTarget = 0;
        return images;
    }

    private void ReleaseStereoShelves()
    {
        foreach (var target in stereoShelfTargets)
            DisposeFramebufferCore(RequireLifecycleDevice(), target, disposeTextures: true);
        stereoShelfTargets.Clear();
    }

    internal bool BeginStereoItem(float[] projection, Vector3 pivot, VrShelfItemDepth? itemDepth = null,
        Matrix4x4? itemTurn = null, Matrix4x4 stockView = default)
    {
        if (stereoItemProgram != 0 || !CapturesStereoShelf(CurrentTargetId))
            return false;
        var geometry = stereoShelfGeometry;
        float u = pivot.X / geometry.Extent.Width, v = pivot.Y / geometry.Extent.Height;
        var normal = geometry.InwardNormal(geometry.SurfacePoint(u, v) + geometry.Offset);
        var tangent = Vector3.Cross(Vector3.UnitY, normal);
        var center = geometry.ControlPoint(u, v, VrControlDepth.Flat, onShelf: stereoShelfRaised) + geometry.Offset;
        float metersPerPixelX = geometry.Width / geometry.Extent.Width;
        float metersPerPixelY = geometry.Height / geometry.Extent.Height;
        float supportRadius = 0;
        if (geometry.Shape == VrMenuPanelShape.Cylinder)
        {
            supportRadius = geometry.CurveRadius - geometry.SurfaceOffset - (stereoShelfRaised ? geometry.ShelfLift : 0);
            metersPerPixelX *= supportRadius / geometry.CurveRadius;
        }
        float liftCm = (stereoShelfRaised ? postSettings?.Settings.VrItemLiftCm : postSettings?.Settings.VrPreviewLiftCm) ?? 0;
        float lift = liftCm * .01f;
        float? equipmentAdjustment = itemDepth.HasValue
            ? stereoEquipmentSurfaceDepth - geometry.ShelfFaceDepth : null;
        var original = MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(projection.AsSpan()));
        var leftEye = stereoLeftEye - center;
        var rightEye = stereoRightEye - center;
        var midpoint = (leftEye + rightEye) * .5f;
        if (!TryShelfProjection(original, pivot, leftEye, midpoint, normal, tangent,
                metersPerPixelX, metersPerPixelY, lift, out var left, itemDepth, supportRadius, equipmentAdjustment) ||
            !TryShelfProjection(original, pivot, rightEye, midpoint, normal, tangent,
                metersPerPixelX, metersPerPixelY, lift, out var right, itemDepth, supportRadius, equipmentAdjustment)) return false;

        var renderer = RequireDevice();
        int location = renderer.GetUniformLocation(StatedProgram, "projectionMatrix");
        if (location < 0) return false;
        int modelLocation = -1;
        // Only the isolated stereo draws use the turn; the stock capture keeps its original projection.
        if (itemTurn is { } turn)
        {
            modelLocation = renderer.GetUniformLocation(StatedProgram, "modelMatrix");
            if (modelLocation < 0 || !Matrix4x4.Invert(stockView, out var inverseView) ||
                !renderer.TryCopyClientMatrixUniform(StatedProgram, "modelMatrix", shelfOriginalModel)) return false;
            var model = MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(shelfOriginalModel.AsSpan()));
            // The GUI shader lights with the model matrix, before the stock view transform.
            var normalTurn = turn;
            normalTurn.Translation = Vector3.Zero;
            var turnedModel = model * stockView * normalTurn * inverseView;
            MemoryMarshal.Write(MemoryMarshal.AsBytes(shelfTurnedModel.AsSpan()), in turnedModel);
            left = turn * left;
            right = turn * right;
        }
        projection.AsSpan(0, 16).CopyTo(shelfOriginalProjection);
        MemoryMarshal.Write(MemoryMarshal.AsBytes(shelfLeftProjection.AsSpan()), in left);
        MemoryMarshal.Write(MemoryMarshal.AsBytes(shelfRightProjection.AsSpan()), in right);
        stereoItemProgram = StatedProgram;
        stereoProjectionLocation = location;
        stereoItemModelLocation = modelLocation;
        stereoGridExpandClip = stereoShelfRaised && lift + equipmentAdjustment.GetValueOrDefault() > 0;
        return true;
    }

    internal bool SeparatesGridItems => stereoGridItems != null && CapturesStereoShelf(CurrentTargetId);
    internal bool ProjectsEquipmentItems => stereoEquipmentSurfaceDepth.HasValue;
    internal bool SupportsEquipmentTurn => ShelfCaptureSeconds != 0 && RequireDevice().IsNativeGuiProgram(StatedProgram);
    internal const float EquipmentLiftScale = 2.5f;
    internal bool StereoGridDecoration { get => stereoGridDecoration; set => stereoGridDecoration = value; }
    internal bool InsideGridItemCall { get; set; }
    internal void RefuseGridItemProjection() =>
        RefuseStereoShelf(StatedProgram, "stock item projection unavailable");

    internal static bool TryShelfProjection(Matrix4x4 original, Vector3 pivot, Vector3 eye, Vector3 midpoint,
        Vector3 normal, Vector3 tangent, float metersPerPixelX, float metersPerPixelY, float lift,
        out Matrix4x4 value, VrShelfItemDepth? itemDepth = null, float supportRadius = 0,
        float? equipmentAdjustment = null)
    {
        const float minimumClearance = .15f;
        float distance = Vector3.Dot(eye, normal);
        float midpointDistance = Vector3.Dot(midpoint, normal);
        value = default;
        // The stock GUI orthographic projection supplies linear view depth.
        if (original.M14 != 0 || original.M24 != 0 || original.M34 != 0 || original.M44 != 1 ||
            original.M13 != 0 || original.M23 != 0) return false;
        float depthScale = metersPerPixelY;
        float nearest = lift;
        if (itemDepth is { } depth)
        {
            float frontZ = depth.CenterZ + depth.HalfSpan;
            if (equipmentAdjustment is { } adjustment)
            {
                pivot.Z = frontZ;
                lift = lift * EquipmentLiftScale + adjustment;
                nearest = lift;
                // Preserve volume behind the aligned front without crossing the supporting shelf.
                if (depth.HalfSpan > 0)
                    depthScale = Math.Min(depthScale, Math.Max(0, lift) / (2 * depth.HalfSpan));
            }
            else
            {
                // Ordinary inventory keeps the stock slot-origin projection and relief.
                nearest += Math.Max(0, frontZ - pivot.Z) * depthScale;
            }
        }
        if (!(distance - nearest > minimumClearance) || !(midpointDistance - nearest > minimumClearance) ||
            !(metersPerPixelX > 0) || !(metersPerPixelY > 0))
            return false;

        // Intersect eye-to-mesh rays with the local tangent plane, using a
        // toward-eye height of (viewZ - pivot.Z) * depthScale + lift.
        float depthPerPixel = depthScale / distance;
        float liftFraction = lift / distance;
        float midpointFraction = lift / midpointDistance;
        float eyeX = Vector3.Dot(eye, tangent), eyeY = eye.Y;
        // Equipment stays fixed along the slot normal as the viewer moves.
        // Other GUI objects retain their stock alignment in the center view.
        bool equipment = equipmentAdjustment.HasValue && itemDepth.HasValue;
        float pivotX = equipment ? 0 : Vector3.Dot(midpoint, tangent) * midpointFraction;
        float pivotY = equipment ? 0 : midpoint.Y * midpointFraction;
        float pivotW = 1 - liftFraction;
        Matrix4x4 parallax = Matrix4x4.Identity;
        parallax.M31 = -eyeX * depthPerPixel / metersPerPixelX;
        parallax.M32 = eyeY * depthPerPixel / metersPerPixelY;
        parallax.M34 = -depthPerPixel;
        parallax.M41 = (pivotX - eyeX * liftFraction) / metersPerPixelX;
        parallax.M42 = -(pivotY - eyeY * liftFraction) / metersPerPixelY;
        parallax.M44 = pivotW;
        if (supportRadius > 0 && lift != 0)
        {
            var eyeAtSupport = new Vector3(eyeX, eyeY, distance - supportRadius);
            var ray = new Vector3(pivotX - eyeX, pivotY - eyeY, lift - distance);
            if (!TryCylinderAnchor(supportRadius, eyeAtSupport, ray, out float t)) return false;
            var hit = eyeAtSupport + t * ray;
            float arc = supportRadius * MathF.Atan2(hit.X, -hit.Z);
            if (!float.IsFinite(arc) || !float.IsFinite(hit.Y)) return false;
            // The final image is sampled in cylinder arclength, not on the
            // tangent plane. Align the anchor with the true support ray.
            var face = new Vector3(arc / metersPerPixelX, -hit.Y / metersPerPixelY, 0);
            var plane = new Vector3(parallax.M41 / pivotW, parallax.M42 / pivotW, 0);
            if (equipment)
            {
                // Match the cylinder's local slope on the front plane too.
                // Without this, wide items at an oblique angle only align at the slot center.
                float verticalSlope = t * pivotW;
                float dt = -verticalSlope * hit.X / (hit.X * ray.X + hit.Z * ray.Z);
                var rate = ray * dt + Vector3.UnitX * verticalSlope;
                var shape = Matrix4x4.Identity;
                shape.M11 = (hit.X * rate.Z - hit.Z * rate.X) / supportRadius;
                shape.M12 = -rate.Y * metersPerPixelX / metersPerPixelY;
                shape.M22 = verticalSlope;
                if (!(shape.M11 > 0) || !float.IsFinite(shape.M11) || !float.IsFinite(shape.M12)) return false;
                parallax *= Matrix4x4.CreateTranslation(-plane) * shape * Matrix4x4.CreateTranslation(face);
            }
            else parallax *= Matrix4x4.CreateTranslation(face - plane);
        }
        value = Matrix4x4.CreateTranslation(-pivot) * parallax *
            Matrix4x4.CreateTranslation(pivot) * original;

        // Changing W alone both clips lifted models near the stock far plane
        // and can invert their depth test. Preserve the stock NDC depth and
        // its slope at the reference plane. Away from the plane the depth is
        // still monotonic wherever W is positive.
        double depthSlope = (double)original.M33 * pivotW;
        double stockPivotDepth = (double)original.M33 * pivot.Z + original.M43;
        value.M33 = (float)(stockPivotDepth * value.M34 + depthSlope);
        value.M43 = (float)(stockPivotDepth * value.M44 - depthSlope * pivot.Z);
        return true;
    }

    private static bool TryCylinderAnchor(float radius, Vector3 eye, Vector3 ray, out float t)
    {
        float a = ray.X * ray.X + ray.Z * ray.Z;
        float b = eye.X * ray.X + eye.Z * ray.Z;
        float c = eye.X * eye.X + eye.Z * eye.Z - radius * radius;
        float discriminant = b * b - a * c;
        if (!(a > 0) || !(discriminant > 0))
        {
            t = default;
            return false;
        }
        t = (-b + MathF.Sqrt(discriminant)) / a;
        return t >= 1 && float.IsFinite(t);
    }

    internal void EndStereoItem()
    {
        RequireDevice().SetUniformMatrix(stereoItemProgram, stereoProjectionLocation, shelfOriginalProjection);
        stereoItemProgram = 0;
    }

    private bool CapturesStereoShelf(int target) => stereoShelfTarget != 0 && stereoShelfComplete &&
        Stated.UiImageFramebuffer == stereoShelfSource && Stated.IsUiImage(target);

    private bool MirrorsStereoShelf(int target) => stereoGridItems == null && CapturesStereoShelf(target);

    private void RecordSeparatedShelfDraw(VulkanDevice renderer, int mesh, int instances,
        int[]? starts, int[]? sizes, int groups, bool requirePipeline)
    {
        int program = StatedProgram;
        bool item = stereoItemProgram != 0 && program == stereoItemProgram;
        if (!item && !stereoGridDecoration)
        {
            if (InsideGridItemCall) RefuseStereoShelf(program, "custom draw inside stock grid item");
            else Record(stereoGridChrome!.FboId);
            return;
        }
        bool previousClipEnabled = Stated.ScissorEnabled;
        var previousClip = Stated.Scissor;
        try
        {
            if (item && stereoGridExpandClip)
            {
                // Remove the per-slot mask only for elevated mesh rasterization.
                // Counts, crossed-out marks and the stock fallback retain it.
                Stated.ScissorEnabled = stereoShelfClip.HasValue;
                if (stereoShelfClip is { } clip) Stated.Scissor = clip;
            }
            if (item)
            {
                if (stereoItemModelLocation >= 0)
                    renderer.SetUniformMatrix(program, stereoItemModelLocation, shelfTurnedModel);
                SetShelfItemProjection(renderer, shelfLeftProjection);
            }
            if (!Record(stereoGridItems!.FboId)) return;
            if (item) SetShelfItemProjection(renderer, shelfRightProjection);
            if (Record(stereoShelfTarget) && item) stereoGridHasMesh = true;
        }
        finally
        {
            Stated.ScissorEnabled = previousClipEnabled;
            Stated.Scissor = previousClip;
            if (item)
            {
                SetShelfItemProjection(renderer, shelfOriginalProjection);
                if (stereoItemModelLocation >= 0)
                    renderer.SetUniformMatrix(program, stereoItemModelLocation, shelfOriginalModel);
            }
        }

        bool Record(int target)
        {
            if (!StatedDraw.Record(renderer, Stated, program, target, mesh, instances, starts, sizes, groups,
                    out var refusal, requirePipeline: requirePipeline, blendTarget: CurrentTargetId))
            {
                RefuseStereoShelf(program, refusal ?? "isolated draw did not record");
                return false;
            }
            StatedDraws++;
            RuntimeStats.drawCallsCount++;
            return true;
        }
    }

    private void RefuseStereoShelf(int program, string reason)
    {
        stereoShelfComplete = false;
        if (reportedStereoShelfRefusals.Add(program))
            Console.Error.WriteLine("VulkanStory: stereo shelf draw refused; showing the primary capture to both eyes: " + reason);
    }

    private void SetShelfItemProjection(VulkanDevice renderer, float[] matrix)
    {
        if (stereoItemProgram != 0 && StatedProgram == stereoItemProgram)
            renderer.SetUniformMatrix(stereoItemProgram, stereoProjectionLocation, matrix);
    }
}
