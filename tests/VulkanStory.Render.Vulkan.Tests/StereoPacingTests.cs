using VulkanStory.Render.Vulkan.Vr;
using Xunit;

namespace VulkanStory.Render.Vulkan.Tests;

public sealed class StereoPacingTests
{
    [Theory]
    [InlineData(120, 60, "16.67 ms", "On target")]
    [InlineData(90, 45, "22.22 ms", "On target")]
    [InlineData(72, 36, "27.78 ms", "On target")]
    [InlineData(90, 90, "11.11 ms", "Half-rate not active")]
    [InlineData(0, 60, "16.67 ms", "Insufficient evidence")]
    public void OnlyJudgeSustainedStereoCadenceAtOneConfirmedRefresh(int hz, int fps, string interval, string verdict)
    {
        var pacing = new StereoPacing(true);
        pacing.ObserveRefresh(hz);
        pacing.Submitted(0);
        Assert.Contains("Insufficient evidence", pacing.Status);
        for (int i = 1; i <= 100; ++i)
        {
            pacing.ObserveRefresh(hz);
            pacing.Submitted(i * 1000d / fps);
        }
        Assert.Contains($"Stereo game: {fps} FPS", pacing.Status);
        Assert.Contains(interval, pacing.Status);
        Assert.Contains(verdict, pacing.Status);
        pacing.ObserveRefresh(80);
        Assert.Contains("Insufficient evidence", pacing.Status);
        Assert.DoesNotContain(interval, pacing.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RequestResultNeverSubstitutesForConfirmedRefresh(bool accepted)
    {
        var pacing = new StereoPacing(true);
        var requests = new List<float>();
        pacing.BeginSession(hz => { requests.Add(hz); return accepted; });
        Assert.Equal(new[] { 120f }, requests);
        Assert.Contains("Target: unknown", pacing.Status);
        pacing.ObserveRefresh(90);
        Assert.Contains("Target: 45 FPS", pacing.Status);
        pacing.ObserveRefresh(72);
        Assert.Contains("Target: 36 FPS", pacing.Status);
        pacing.ObserveRefresh(120);
        Assert.Contains("Target: 60 FPS", pacing.Status);
        pacing.BeginSession(null);
        Assert.Contains("Target: unknown", pacing.Status);

        var native = new StereoPacing(false);
        native.BeginSession(hz => { requests.Add(hz); return true; });
        native.ObserveRefresh(90);
        Assert.Single(requests);
        Assert.Contains("Native", native.Status);
        Assert.Contains("Target: 90 FPS", native.Status);
    }
}
