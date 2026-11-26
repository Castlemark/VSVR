using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal enum VrControlDepth { Flat, Hover, Pressed, Focused }

internal readonly record struct VrMenuPanelGeometry(
    (Vector3 Position, Quaternion Heading) Anchor, (int Width, int Height) Extent, Vector3 Offset = default,
    VrMenuPanelShape Shape = VrMenuPanelShape.Cylinder, float Width = VrMenuPanelGeometry.ArcWidth,
    float? ExplicitHeight = null, float CurveRadius = VrMenuPanelGeometry.Radius,
    (double Left, double Top, double Right, double Bottom)? RasterHitBounds = null)
{
    internal const float Radius = XrRuntime.MenuPanelRadius;
    internal const float ArcWidth = XrRuntime.MenuPanelArcWidth;
    internal float Height => ExplicitHeight ?? Width * Extent.Height / Extent.Width;
    internal Matrix4x4 PanelTransform => Matrix4x4.CreateTranslation(Offset);
    internal Matrix4x4 TransformFrom(VrMenuPanelGeometry source) =>
        Matrix4x4.CreateFromQuaternion(source.Anchor.Heading) *
        Matrix4x4.CreateTranslation(source.Anchor.Position - Anchor.Position) *
        Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(Anchor.Heading));
    internal Vector3 SurfacePoint(float u, float v)
    {
        float x = (u - .5f) * Width, y = (.5f - v) * Height;
        if (Shape == VrMenuPanelShape.Flat) return new(x, y, -Radius);
        float angle = x / CurveRadius;
        return new(MathF.Sin(angle) * CurveRadius, y, -MathF.Cos(angle) * CurveRadius);
    }

    internal Vector3 ControlPoint(float u, float v, VrControlDepth depth, float? dropdownHinge = null,
        bool onShelf = false)
    {
        var point = SurfacePoint(u, v);
        float meters = depth switch
        {
            VrControlDepth.Hover => .026f, VrControlDepth.Pressed => .008f,
            VrControlDepth.Focused => .035f, _ => 0
        };
        if (onShelf) meters += .014f;
        // The entire dropdown and popup share one shallow pitch about the top of the face.
        if (dropdownHinge is { } hinge)
            meters += (v - hinge) * Height * .075f;
        return point + InwardNormal(point + Offset) * meters;
    }

    internal Matrix4x4 SliderTransform(Vector2 pivot, float tilt)
    {
        var point = ControlPoint(pivot.X, pivot.Y, VrControlDepth.Hover);
        // A rightward drag lifts the right edge toward the viewer, around the
        // lifted track's center. Neither the hit surface nor the cursor moves.
        return Matrix4x4.CreateTranslation(-point) * Matrix4x4.CreateRotationY(-tilt) *
            Matrix4x4.CreateTranslation(point);
    }

    internal Vector3 InwardNormal(Vector3 point)
    {
        point -= Offset;
        return Shape == VrMenuPanelShape.Flat ? Vector3.UnitZ : Vector3.Normalize(new(-point.X, 0, -point.Z));
    }

    internal Vector3 ToLocal(Vector3 position) => Vector3.Transform(position - Anchor.Position, Quaternion.Inverse(Anchor.Heading));
    internal Vector3 AimDirection(Quaternion orientation) =>
        Vector3.Transform(-Vector3.UnitZ, Quaternion.Concatenate(orientation, Quaternion.Inverse(Anchor.Heading)));

    internal (Vector3 Position, Vector2 Uv)? Hit(Vector3 origin, Vector3 direction)
    {
        origin -= Offset;
        if (Shape == VrMenuPanelShape.Flat)
        {
            if (direction.Z >= -1e-6f) return null;
            float t = (-Radius - origin.Z) / direction.Z;
            if (t <= 0) return null;
            Vector3 flat = origin + direction * t;
            return BoundedHit(flat, .5f + flat.X / Width);
        }

        float a = direction.X * direction.X + direction.Z * direction.Z;
        if (a < 1e-6f) return null;
        float b = origin.X * direction.X + origin.Z * direction.Z;
        float c = origin.X * origin.X + origin.Z * origin.Z - CurveRadius * CurveRadius;
        float discriminant = b * b - a * c;
        if (discriminant <= 0) return null;
        float distance = (-b + MathF.Sqrt(discriminant)) / a;
        if (distance <= 0) return null;
        Vector3 point = origin + direction * distance;
        return BoundedHit(point, .5f + MathF.Atan2(point.X, -point.Z) * CurveRadius / Width);
    }

    private (Vector3 Position, Vector2 Uv)? BoundedHit(Vector3 point, float u)
    {
        float v = .5f - point.Y / Height;
        if (!(u is >= 0 and <= 1 && v is >= 0 and <= 1)) return null;
        if (RasterHitBounds is { } bounds)
        {
            double x = u * Extent.Width, y = v * Extent.Height;
            if (x < bounds.Left || x > bounds.Right || y < bounds.Top || y > bounds.Bottom) return null;
        }
        return (point + Offset, new(u, v));
    }
}
