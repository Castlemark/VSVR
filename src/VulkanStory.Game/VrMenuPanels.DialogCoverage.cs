using System.Numerics;
using Vintagestory.API.Client;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private readonly record struct CoverageRequest(GuiComposer Section, (int Width, int Height) Extent,
        (double X, double Y, double Width, double Height) Bounds, int X, int Y);
    private readonly record struct PendingCoverage(GuiDialog Dialog, CoverageRequest Request,
        VulkanDevice.AlphaProbe Probe, uint Frame);
    private readonly Dictionary<GuiDialog, CoverageRequest> coverageRequests = new(ReferenceEqualityComparer.Instance);
    private readonly List<PendingCoverage> coverageProbes = [];
    private uint coverageFrame;

    private void BeginDialogCoverageFrame()
    {
        coverageFrame++;
        coverageRequests.Clear();
        coverageProbes.RemoveAll(Expired);
    }

    private bool Expired(PendingCoverage pending) => coverageFrame - pending.Frame > 3 || !workspace.Contains(pending.Dialog);

    private void ResetDialogCoverage()
    {
        coverageRequests.Clear();
        coverageProbes.Clear();
    }

    private bool? ProbeDialogCoverage(GuiDialog dialog, GuiComposer section, Vector2 uv)
    {
        var (x, y) = MenuGuiPointer.RasterPoint(uv, workspace.Extent);
        var request = new CoverageRequest(section, workspace.Extent, Bounds(section), x, y);
        coverageRequests[dialog] = request;
        for (int i = coverageProbes.Count - 1; i >= 0; i--)
        {
            var sample = coverageProbes[i];
            if (ReferenceEquals(sample.Dialog, dialog) && ReferenceEquals(sample.Request.Section, section) &&
                sample.Request.Extent == request.Extent && sample.Request.Bounds == request.Bounds &&
                Device.TryReadAlphaProbe(sample.Probe, x, y) is { } covered)
                return covered;
        }
        return null;
    }

    private void RecordDialogCoverage()
    {
        foreach (var (dialog, request) in coverageRequests)
        {
            if (!capturedDialogs.TryGetValue(dialog, out int index) ||
                request.Section is not { Composed: true, Enabled: true } ||
                !dialog.Composers.Values.Contains(request.Section) || request.Bounds != Bounds(request.Section) ||
                request.Extent != workspace.Extent) continue;
            if (Device.RecordAlphaProbe(graphics.WorldDialogImage(index), request.X, request.Y) is { } probe)
                coverageProbes.Add(new(dialog, request, probe, coverageFrame));
        }
    }

    private static (double, double, double, double) Bounds(GuiComposer section) =>
        (section.Bounds.absX, section.Bounds.absY, section.Bounds.OuterWidth, section.Bounds.OuterHeight);
}
