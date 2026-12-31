using System;
using Xunit;

namespace ProGPU.Wayland.Tests;

/// <summary>What the compositor and other applications send: screens, lists of files, text, and positions in it.</summary>
public sealed class WaylandDataTests
{
    [Fact]
    public void TheFirstWantedTypeThatIsOfferedCounts()
    {
        Assert.Equal("UTF8_STRING", WaylandDataDevice.ChooseType(["STRING", "UTF8_STRING"], "text/plain;charset=utf-8", "UTF8_STRING", "STRING"));
        Assert.Null(WaylandDataDevice.ChooseType(["image/png"], "text/plain"));
    }

    [Theory]
    [InlineData(1280, 900, 1, 0, 0, 1280, 900, 1280, 1.0)] // No xdg-output and no scale.
    [InlineData(2560, 1800, 2, 0, 0, 0, 0, 1280, 2.0)] // No xdg-output.
    [InlineData(2560, 1440, 2, 0, 0, 1707, 960, 1707, 1.4997)] // A fraction, which wl_output.scale rounds up.
    [InlineData(2560, 1800, 2, 2560, 0, 2560, 1800, 1280, 2.0)] // GNOME's layout in pixels.
    public void AScreenIsMeasuredLikeTheWindowsOnIt(
        int pixelWidth, int pixelHeight, int factor, int x, int y, int width, int height, int expectedWidth, double expectedScale)
    {
        WaylandMonitor info = WaylandConnection.CreateMonitorInfo(
            "S", true, (0, 0), (pixelWidth, pixelHeight), factor, (x, y, width, height));
        Assert.Equal(expectedWidth, info.Width);
        Assert.Equal(expectedScale, info.Scale);
        Assert.Equal(x == 0 ? 0 : 1280, info.X);
    }

    [Theory]
    [InlineData(1600, 0, 0, 0, 1)] // The compositor names the right one of two screens first.
    [InlineData(0, 0, 1600, 0, 0)]
    [InlineData(1600, 0, 0, 200, 1)] // None lies at the origin itself.
    [InlineData(-1600, 0, 0, 0, 1)]
    public void ThePrimaryScreenIsTheOneAtTheOrigin(int firstX, int firstY, int secondX, int secondY, int expected) =>
        Assert.Equal(expected, WaylandConnection.FindPrimary(
        [
            new WaylandMonitor("A", firstX, firstY, 1600, 1000, 2, false),
            new WaylandMonitor("B", secondX, secondY, 1600, 1000, 2, false),
        ]));
}
