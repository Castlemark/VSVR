using System.Numerics;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    internal sealed record EquipmentEyeProbe(EquipmentEyeSlot[] Slots);
    internal sealed record EquipmentEyeSlot(string Slot, string Item, EquipmentRect Rect, byte[] Expected, byte[] Omitted, byte[]? Duplicate);

    internal EquipmentEyeProbe CaptureEquipmentEyeReferences(int eye, Visuals visuals, EquipmentPoseProbe probe)
    {
        var (width, height) = Xr.EyeExtent(eye);
        var anchor = visuals.Anchor;
        var panels = visuals.Panels.ToArray();
        var controllers = visuals.Controllers.ToArray();
        var pointer = visuals.Pointer.ToArray();
        var vp = VulkanDevice.MenuViewProjection(Xr.MenuEye(eye), anchor);
        int[] indices = probe.Slots.Select(slot => Array.FindIndex(panels, panel => panel.Texture == slot.Left)).ToArray();
        if (indices.Any(index => index < 0))
            throw new InvalidOperationException("Equipment surface missing before eye composition.");
        var rects = probe.Slots.Select((slot, i) => ProjectRect(slot, panels[indices[i]])).ToArray();
        int x = rects.Min(r => r.X), y = rects.Min(r => r.Y);
        var copyRect = new EquipmentRect(x, y, rects.Max(r => r.Right) - x, rects.Max(r => r.Top) - y);
        int snapshot = Device.CopyTextureRegion(Device.DefaultColorTextureId, x, height - copyRect.Top, copyRect.Width, copyRect.Height);
        try
        {
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                var reference = (VulkanDevice.MenuSurface[])panels.Clone();
                for (int i = 0; i < indices.Length; i++)
                {
                    var slot = probe.Slots[i];
                    // Force the known capture ID rather than relying on the production per-eye selector.
                    reference[indices[i]] = panels[indices[i]] with { Texture = eye == 0 ? slot.Left : slot.Right, RightEyeTexture = 0 };
                }
                Draw(reference);
                var expected = rects.Select(Read).ToArray();
                var comparisons = new EquipmentEyeSlot[indices.Length];
                for (int i = 0; i < indices.Length; i++)
                {
                    int index = indices[i];
                    Draw([.. reference.AsSpan(0, index), .. reference.AsSpan(index + 1)]);
                    byte[] omitted = Read(rects[i]);
                    byte[]? duplicate = null;
                    if (eye == 1)
                    {
                        var correct = reference[index];
                        reference[index] = correct with { Texture = probe.Slots[i].Left };
                        Draw(reference);
                        duplicate = Read(rects[i]);
                        reference[index] = correct;
                    }
                    var slot = probe.Slots[i];
                    comparisons[i] = new(slot.Slot, slot.Item, rects[i], expected[i], omitted, duplicate);
                }
                return new(comparisons);
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }
        }
        finally { Device.DeleteTexture(snapshot); }

        void Draw(ReadOnlySpan<VulkanDevice.MenuSurface> surfaces)
        {
            Device.BlitTextureRectangle(snapshot, 0, 0, Device.DefaultColorTextureId, 0, 0,
                new(0, copyRect.Height, copyRect.Width, 0), new(x, y, copyRect.Right, copyRect.Top),
                copyRect.Width, copyRect.Height, width, height, null, linear: false);
            Device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1f);
            Device.DrawMenuProjection(eye, surfaces, null, anchor, drawShadows: true);
            if (controllers.Length != 0 || pointer.Length != 0)
                Device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1f);
            Device.DrawMenuProjection(eye, controllers, null, anchor);
            Device.DrawMenuProjection(eye, pointer, null, anchor);
        }

        byte[] Read(EquipmentRect r) => ReadEquipmentEye(r);

        EquipmentRect ProjectRect(EquipmentSlotProbe slot, VulkanDevice.MenuSurface surface)
        {
            var support = slot.Support;
            var matrix = (surface.Model ?? Matrix4x4.Identity) * vp;
            Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
            for (int row = 0; row <= 2; row++)
            for (int column = 0; column <= 4; column++)
            {
                float u = (slot.Raster.X + slot.Raster.Width * column / 4f) / support.Extent.Width;
                float v = 1 - (slot.Raster.Y + slot.Raster.Height * row / 2f) / support.Extent.Height;
                var point = support.ControlPoint(u, v, VrControlDepth.Flat, onShelf: true);
                var clip = Vector4.Transform(new Vector4(point, 1), matrix);
                if (clip.W <= 0) throw new InvalidOperationException("Equipment probe projects behind its eye.");
                var pixel = new Vector2((clip.X / clip.W + 1) * width / 2, (clip.Y / clip.W + 1) * height / 2);
                min = Vector2.Min(min, pixel);
                max = Vector2.Max(max, pixel);
            }
            int left = Math.Clamp((int)MathF.Floor(min.X) - 8, 0, width - 1);
            int bottom = Math.Clamp((int)MathF.Floor(min.Y) - 8, 0, height - 1);
            int right = Math.Clamp((int)MathF.Ceiling(max.X) + 8, left + 1, width);
            int top = Math.Clamp((int)MathF.Ceiling(max.Y) + 8, bottom + 1, height);
            return new(left, bottom, right - left, top - bottom);
        }
    }

    internal sealed record EquipmentComposedEvidence(int eye, object slots, bool pass);

    internal EquipmentComposedEvidence VerifyEquipmentComposedEye(int eye, EquipmentEyeProbe probe)
    {
        var checks = probe.Slots.Select(slot =>
        {
            byte[] actual = ReadEquipmentEye(slot.Rect);
            var omitted = Compare(actual, slot.Expected, slot.Omitted);
            var duplicate = slot.Duplicate == null ? null : Compare(actual, slot.Expected, slot.Duplicate);
            return new { slot.Slot, slot.Item, omitted, duplicate };
        }).ToArray();
        return new(eye, checks, checks.All(check => check.omitted.Pass && (eye == 0 || check.duplicate?.Pass == true)));
    }

    private byte[] ReadEquipmentEye(EquipmentRect r) =>
        Device.ReadTextureForParity(Device.DefaultColorTextureId, r.X, r.Y, r.Width, r.Height)?.Bytes
        ?? throw new InvalidOperationException("Could not read the composited equipment eye.");

    private sealed record EquipmentCompositionCheck(int Distinguishing, int Correct)
    {
        public bool Pass => Distinguishing >= 24 && Correct * 100 >= Distinguishing * 95;
    }

    private static EquipmentCompositionCheck Compare(byte[] actual, byte[] expected, byte[] negative)
    {
        int distinguishing = 0, correct = 0;
        for (int i = 0; i < actual.Length; i += 4)
        {
            if (Distance(expected, negative, i) < 6) continue;
            distinguishing++;
            int error = Distance(actual, expected, i);
            if (error <= 3 && error + 3 <= Distance(actual, negative, i)) correct++;
        }
        return new(distinguishing, correct);

        static int Distance(byte[] a, byte[] b, int i) =>
            Math.Max(Math.Abs(a[i] - b[i]), Math.Max(Math.Abs(a[i + 1] - b[i + 1]), Math.Abs(a[i + 2] - b[i + 2])));
    }
}
