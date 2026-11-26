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
    private readonly int[] previousSlideLeft = new int[2];
    private readonly int[] slideOverlapColor = new int[2];
    private const float RowYaw = .24f;
    private bool IsRowCapture => workspaceStage is >= WorkspaceScenario.RowPair and <= WorkspaceScenario.RowResize
        or >= WorkspaceScenario.SlideSingle and <= WorkspaceScenario.CallbackOpen;

    private void SetRowHeadYaw(float yaw) => ((SimulatedXrRuntime)Device.OpenXr!).SetHeadYaw(yaw);

    private void OpenRowFixture(ClientMain world, int index, bool withButton = false, bool withDepthCases = false,
        bool withStockMotion = false)
    {
        var dialog = new RowFixture(world.api, index, withButton, withDepthCases, withStockMotion);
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

    private sealed class RowFixture(ICoreClientAPI api, int index, bool withButton, bool withDepthCases, bool withStockMotion) : GuiDialog(api)
    {
        public override string ToggleKeyCombinationCode => null!;
        internal int Clicks { get; private set; }
        internal Action? ButtonAction { get; set; }
        internal bool HoveredButton { get; private set; }
        internal GuiElement Button => SingleComposer.GetElement("gesture");
        internal int CustomClicks { get; private set; }
        internal List<bool> SwitchChanges { get; } = [];
        internal List<float> ScrollChanges { get; } = [];
        internal List<bool> ToggleChanges { get; } = [];
        internal List<string> DropdownChanges { get; } = [];

        public override void OnMouseMove(MouseEvent args)
        {
            base.OnMouseMove(args);
            if (withButton && Button.IsPositionInside(args.X, args.Y)) HoveredButton = true;
        }

        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            var (width, height, _) = rowArtwork[index];
            if (withStockMotion) (width, height) = (320, 280);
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
                composer.AddSmallButton("Test", () =>
                    { Clicks++; ButtonAction?.Invoke(); return true; }, ElementBounds.Fixed(60, 40, 80, 35),
                    key: "gesture");
            if (withDepthCases)
            {
                composer.AddSmallButton("Disabled", () => { Clicks++; return true; },
                        ElementBounds.Fixed(10, 4, 80, 28), key: "disabled")
                    .BeginClip(ElementBounds.Fixed(10, 82, 100, 18))
                    .AddSmallButton("Partial", () => { Clicks++; return true; },
                        ElementBounds.Fixed(0, 2, 80, 24), key: "partial")
                    .AddSmallButton("Clipped", () => { Clicks++; return true; },
                        ElementBounds.Fixed(0, 21, 80, 19), key: "clipped")
                    .EndClip()
                    .AddInteractiveElement(new CustomButton(capi, () => { CustomClicks++; return true; }), "custom")
                    .AddInteractiveElement(new ButtonCover(capi));
                ((GuiElementTextButton)composer.GetElement("disabled")).Enabled = false;
            }
            if (withStockMotion)
            {
                var scroll = new GuiElementScrollbar(capi, ScrollChanges.Add, ElementBounds.Fixed(245, 24, 23, 134));
                composer.AddSwitch(SwitchChanges.Add, ElementBounds.Fixed(32, 24, 54, 43), "switch", 43)
                    .AddInteractiveElement(scroll, "scroll")
                    .AddInteractiveElement(new GuiElementToggleButton(capi, null, "Select", CairoFont.WhiteSmallText(),
                        ToggleChanges.Add, ElementBounds.Fixed(32, 122, 102, 36), toggleable: true), "toggle")
                    .AddDropDown(["first", "second"], ["First option", "Second option"], 0,
                        (value, selected) => { if (selected) DropdownChanges.Add(value); },
                        ElementBounds.Fixed(32, 175, 172, 28), "dropdown");
                SingleComposer = composer.Compose();
                scroll.SetHeights(60, 300);
                ScrollChanges.Clear();
                return;
            }
            SingleComposer = composer.Compose();
        }
    }

    private sealed class ButtonCover(ICoreClientAPI api) : GuiElement(api, ElementBounds.Fixed(67, 45, 16, 16))
    {
        public override void RenderInteractiveElements(float deltaTime) =>
            api.Render.RenderRectangle((float)Bounds.renderX, (float)Bounds.renderY, 220, 16, 16,
                unchecked((int)0xff00ff00));
    }

    // A mod can decorate a stock button with an inseparable draw. Its input
    // still works, but the stock draw hook must not move only part of its face.
    private sealed class CustomButton(ICoreClientAPI api, Vintagestory.API.Common.ActionConsumable click)
        : GuiElementTextButton(api, "Custom", CairoFont.WhiteSmallText(), CairoFont.WhiteSmallText(), click,
            ElementBounds.Fixed(111, 84, 80, 30), EnumButtonStyle.Small)
    {
        public override void RenderInteractiveElements(float deltaTime)
        {
            base.RenderInteractiveElements(deltaTime);
            api.Render.RenderRectangle((float)Bounds.renderX + 6, (float)Bounds.renderY + 6, 200,
                14, 14, unchecked((int)0xffff00ff));
        }
    }

    private void CaptureRowEye(int eye, TextureCaptureData before, TextureCaptureData after)
    {
        for (int panel = 0; panel < rowArtwork.Length; panel++)
            rowPixels[eye, panel] = (after.Width, after.Height, -1, -1);
        byte[] source = before.Bytes!, result = after.Bytes!;
        if (workspaceStage == WorkspaceScenario.SlideOpen)
        {
            // Read the overlap just below the pointer marker along the rear
            // button's ray, using each eye's own calibration.
            Vector2 point = SlideEyePixel(eye, CylinderPoint(MathF.Atan2(-.029f, 1.037f), .053f / 1.037f));
            int i = 4 * ((int)point.Y * after.Width + (int)point.X);
            slideOverlapColor[eye] = result[i] > 225 && result[i + 1] < 30 && result[i + 2] < 30 ? 1 : 0;
        }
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

    private Vector2 SlideEyePixel(int eye, Vector3 world)
    {
        var view = Device.OpenXr!.MenuEye(eye);
        var (w, h) = Device.OpenXr.EyeExtent(eye);
        var local = Vector3.Transform(world - view.Position, Quaternion.Inverse(view.Orientation));
        float l = MathF.Tan(view.AngleLeft), r = MathF.Tan(view.AngleRight);
        float b = MathF.Tan(view.AngleDown), t = MathF.Tan(view.AngleUp);
        return new(w * (-local.X / local.Z - l) / (r - l), h * (-local.Y / local.Z - b) / (t - b));
    }

    private object VerifySlideEyes(WorkspaceScenario stage)
    {
        bool moving = stage == WorkspaceScenario.SlideMoving;
        bool opened = stage == WorkspaceScenario.SlideOpen;
        Require(rowFixtures[0].Clicks == (opened ? 0 : 1) && rowFixtures[1].Clicks == 0,
            $"Overlap routed the stock button click to the wrong panel during {stage}.");
        if (moving) Require(rowFixtures[0].HoveredButton, "The moving stock button did not receive hover.");
        var results = new List<object>();
        for (int eye = 0; eye < 2; eye++)
        {
            var red = rowPixels[eye, 0];
            var green = rowPixels[eye, 1];
            Require(red.Right > red.Left && green.Right > green.Left, $"Slide artwork missing in eye {eye}.");
            double x = (red.Right + red.Left) / 2.0;
            float start = SlideEyePixel(eye, new(0, 0, -1)).X;
            float destination = SlideEyePixel(eye, CylinderPoint(.15f + RowYaw, 0)).X;
            if (opened)
                Require(Math.Abs(x - start) < 14 && slideOverlapColor[eye] == 1,
                    $"Slide moved before its first sample or drew the rear panel on top in eye {eye}.");
            else if (moving)
                Require(x > start + 35 && x < destination - 35,
                    $"Panel did not pass through an intermediate position in eye {eye}: {x} vs {start}..{destination}.");
            else
            {
                var blue = rowPixels[eye, 2];
                // The new center panel can cover the survivor's right edge.
                // Compare the unobscured left edge across the interruption instead.
                float newRight = SlideEyePixel(eye, CylinderPoint(RowYaw + 175 * 2.4f / 1920 / 2, 0)).X;
                Require(Math.Abs(red.Left - previousSlideLeft[eye]) < 4 && blue.Right > blue.Left &&
                    Math.Abs(blue.Right - newRight) < 14,
                    $"Interrupted slide snapped or misplaced the new panel in eye {eye}: " +
                    $"left edge {previousSlideLeft[eye]} → {red.Left}, new right edge {blue.Right} vs {newRight}.");
            }
            previousSlideLeft[eye] = red.Left;
            results.Add(new { eye, x, start, destination, nearerArtworkOnTop = opened ? slideOverlapColor[eye] == 1 : (bool?)null });
        }
        return new { eyes = results, frontClicks = rowFixtures[0].Clicks, rearClicks = rowFixtures[1].Clicks,
            frontHovered = rowFixtures[0].HoveredButton };
    }

    private static Vector3 CylinderPoint(float arc, float height) => new(MathF.Sin(arc), height, -MathF.Cos(arc));

    private static double UnitCylinderDistance(Vector3 origin, Vector3 ray)
    {
        double a = ray.X * ray.X + ray.Z * ray.Z;
        double b = origin.X * ray.X + origin.Z * ray.Z;
        double c = origin.X * origin.X + origin.Z * origin.Z - 1;
        return (-b + Math.Sqrt(b * b - a * c)) / a;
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
                double leftDepth = UnitCylinderDistance(eyeOrigin, leftRay);
                double rightDepth = UnitCylinderDistance(eyeOrigin, rightRay);
                double left = Math.Atan2(eyeOrigin.X + leftRay.X * leftDepth, -eyeOrigin.Z - leftRay.Z * leftDepth);
                double right = Math.Atan2(eyeOrigin.X + rightRay.X * rightDepth, -eyeOrigin.Z - rightRay.Z * rightDepth);
                double nearEdge = Math.Min(leftDepth, rightDepth);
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
