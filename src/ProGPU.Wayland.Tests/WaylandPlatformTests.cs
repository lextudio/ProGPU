using Xunit;

namespace ProGPU.Wayland.Tests;

public sealed class WaylandPlatformTests
{
    [Theory]
    [InlineData("wayland", "wayland-0", null, true)]
    [InlineData("wayland", "wayland-0", "x11", false)]
    [InlineData("wayland", "wayland-0", "wayland-glfw", false)]
    [InlineData("x11", null, null, false)]
    [InlineData("x11", null, "Wayland", true)]
    public void AWaylandSessionGetsTheseWindowsUnlessTheVariableSaysOtherwise(
        string? session, string? display, string? preference, bool expected) =>
        Assert.Equal(expected, WaylandPlatform.IsWanted(session, display, preference));

    [Theory]
    [InlineData(2, 2)]
    [InlineData(1.2501, 1.25)]
    [InlineData(1.0004, 1)]
    public void AScaleIsOneTheCompositorCanName(double scale, double expected) =>
        Assert.Equal(expected, WaylandConnection.ToFractionalScale(scale));

    [Theory]
    [InlineData(null, false)]
    [InlineData("mailbox", false)]
    [InlineData("FIFO", true)]
    public void TheQueueOfFramesComesBackOnRequest(string? configured, bool expected) =>
        Assert.Equal(expected, WaylandPlatform.IsQueueWanted(configured));
}
