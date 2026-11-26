using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly (int Width, int Height, int Color)[] rowArtwork =
        [(200, 125, 1), (300, 225, 2), (175, 300, 4), (350, 175, 3)];
    private readonly List<RowFixture> rowFixtures = [];
    private readonly (int Left, int Top, int Right, int Bottom)[,] rowPixels = new (int, int, int, int)[2, 4];
    private const float RowYaw = .24f;
    private bool IsRowCapture => workspaceStage is >= WorkspaceScenario.RowPair and <= WorkspaceScenario.RowResize;

    private void SetRowHeadYaw(float yaw) => ((SimulatedXrRuntime)Device.OpenXr!).SetHeadYaw(yaw);

    private void OpenRowFixture(ClientMain world, int index, bool withButton = false)
    {
        var dialog = new RowFixture(world.api, index, withButton);
        rowFixtures.Add(dialog);
        world.RegisterDialog(dialog);
        Require(dialog.TryOpen(), $"Row fixture {index} did not open.");
    }

    private void ClearRowFixtures(ClientMain world)
    {
        foreach (var dialog in rowFixtures)
        {
            if (dialog.IsOpened()) dialog.TryClose();
            world.UnregisterDialog(dialog);
            dialog.Dispose();
        }
        rowFixtures.Clear();
    }

    private sealed class RowFixture(ICoreClientAPI api, int index, bool withButton) : GuiDialog(api)
    {
        public override string ToggleKeyCombinationCode => null!;
        internal int Clicks { get; private set; }
        internal GuiElement Button => SingleComposer.GetElement("gesture");

        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            var (width, height, _) = rowArtwork[index];
            ComposeArtwork(width, height);
        }

        internal void ComposeArtwork(int width, int height)
        {
            int color = rowArtwork[index].Color;
            SingleComposer?.Dispose();
            var composer = capi.Gui.CreateCompo($"dialog-row-fixture-{index}", ElementBounds.Fixed(245, 180, width, height))
                .AddStaticCustomDraw(ElementBounds.Fixed(0, 0, width, height), (context, _, bounds) =>
                {
                    context.SetSourceRGB(color & 1, (color >> 1) & 1, (color >> 2) & 1);
                    context.Rectangle(0, 0, bounds.InnerWidth, bounds.InnerHeight);
                    context.Fill();
                });
            if (withButton)
                composer.AddSmallButton("Test", () => { Clicks++; return true; }, ElementBounds.Fixed(60, 40, 80, 35),
                    key: "gesture");
            SingleComposer = composer.Compose();
        }
    }

    private void CaptureRowEye(int eye, TextureCaptureData before, TextureCaptureData after)
    {
        for (int panel = 0; panel < rowArtwork.Length; panel++)
            rowPixels[eye, panel] = (after.Width, after.Height, -1, -1);
        byte[] source = before.Bytes!, result = after.Bytes!;
        for (int y = 0; y < after.Height; y += 2)
        for (int x = 0; x < after.Width; x += 2)
        {
            int i = 4 * (y * after.Width + x);
            int red = result[i], green = result[i + 1], blue = result[i + 2];
            if (Math.Abs(source[i] - red) + Math.Abs(source[i + 1] - green) + Math.Abs(source[i + 2] - blue) < 40 ||
                red is > 30 and < 225 || green is > 30 and < 225 || blue is > 30 and < 225) continue;
            int color = (red >= 225 ? 1 : 0) | (green >= 225 ? 2 : 0) | (blue >= 225 ? 4 : 0);
            for (int panel = 0; panel < rowArtwork.Length; panel++)
            {
                if (rowArtwork[panel].Color != color) continue;
                var b = rowPixels[eye, panel];
                rowPixels[eye, panel] = (Math.Min(b.Left, x), Math.Min(b.Top, y), Math.Max(b.Right, x), Math.Max(b.Bottom, y));
                break;
            }
        }
    }

    private object VerifyRowEyes(int[] order, float anchorYaw = 0, bool resized = false, bool wideEnd = false)
    {
        const double tolerance = .005; // Two-pixel sampling and texture filtering.
        var results = new List<object>();
        double scale = 2.4 * RuntimeEnv.GUIScale / MenuPanels.DialogWorkspace.Extent.Width;
        for (int eye = 0; eye < 2; eye++)
        {
            var view = Device.OpenXr!.MenuEye(eye);
            var (w, h) = Device.OpenXr.EyeExtent(eye);
            double l = Math.Tan(view.AngleLeft), r = Math.Tan(view.AngleRight);
            double b = Math.Tan(view.AngleDown), t = Math.Tan(view.AngleUp);
            var toRow = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -anchorYaw);
            Vector3 eyeOrigin = Vector3.Transform(view.Position, toRow);
            Vector3 Direction(int pixel) => Vector3.Transform(new Vector3((float)(l + (r - l) * pixel / w), 0, -1),
                Quaternion.Concatenate(view.Orientation, toRow));
            double Distance(Vector3 direction) => (-1 - eyeOrigin.Z) / direction.Z;
            double Y(int pixel, double distance) => eyeOrigin.Y + (b + (t - b) * pixel / h) * distance;
            var edges = order.Select(panel =>
            {
                var p = rowPixels[eye, panel];
                Require(p.Left > 0 && p.Right < w - 2 && p.Top > 0 && p.Bottom < h - 2 &&
                    p.Right > p.Left && p.Bottom > p.Top, $"Row fixture {panel} missing or clipped in eye {eye}: {p}.");
                var (width, height, _) = rowArtwork[panel];
                if (resized && panel == 2) width = 275;
                if (wideEnd) width = 700;
                var leftRay = Direction(p.Left);
                var rightRay = Direction(p.Right);
                double left = eyeOrigin.X + leftRay.X * Distance(leftRay);
                double right = eyeOrigin.X + rightRay.X * Distance(rightRay);
                double nearEdge = Math.Min(Distance(leftRay), Distance(rightRay));
                double top = Y(p.Bottom, nearEdge), bottom = Y(p.Top, nearEdge);
                Require(Math.Abs(right - left - width * scale) < tolerance &&
                    Math.Abs(top - bottom - height * scale) < tolerance && Math.Abs((top + bottom) / 2) < tolerance,
                    $"Fixture {panel} eye {eye} changed size or vertical midpoint: ({left}, {right}, {top}, {bottom}).");
                return new { panel, left, right, top, bottom };
            }).ToArray();
            for (int i = 1; i < edges.Length; i++)
                Require(Math.Abs(edges[i].left - edges[i - 1].right - .05) < tolerance,
                    $"Incorrect order or gap in eye {eye} between fixtures {edges[i - 1].panel} and {edges[i].panel}.");
            int middle = edges.Length / 2;
            double center = edges.Length % 2 == 0 ? (edges[middle - 1].right + edges[middle].left) / 2
                : (edges[middle].left + edges[middle].right) / 2;
            // The outer edges are beyond a single straight-ahead view. Looking
            // toward each end should reveal the same full-size, anchored row.
            double expectedCenter = wideEnd ? (order[0] == 1
                ? -.075 - (350 + 350) * scale
                : .075 + (175 + 350) * scale) : 0;
            Require(Math.Abs(center - expectedCenter) < tolerance,
                $"Row center in eye {eye} was {center} m, expected {expectedCenter} m.");
            results.Add(new { eye, edges, center, anchorYaw });
        }
        return results;
    }
}
