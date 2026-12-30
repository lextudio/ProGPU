using LeXtudio.UI.Hosting;

namespace ProGPU.Wayland;

/// <summary>A screen. Its place and size are logical units, those of the windows; <paramref name="Scale"/> leads to pixels.</summary>
internal readonly record struct WaylandMonitor(
    string Name, int X, int Y, int Width, int Height, double Scale, bool IsPrimary);

/// <summary>
/// The colors a window asks for in its title bar, as 0xAARRGGBB. The alpha does not count: a title bar is opaque. Null
/// leaves the choice to the backend.
/// </summary>
internal readonly record struct WaylandTitleBarColors(uint? Background, uint? Foreground)
{
    /// <summary>Whether dark text is easier to read on this color than light text.</summary>
    internal static bool IsLight(uint color) =>
        0.299 * ((color >> 16) & 0xff) + 0.587 * ((color >> 8) & 0xff) + 0.114 * (color & 0xff) >= 140;
}

internal enum WaylandTouchKind { Down, Move, Up, Cancel }

/// <summary>One finger, in surface coordinates. The number is the compositor's for as long as the finger touches.</summary>
internal readonly record struct WaylandTouch(WaylandTouchKind Kind, int Id, double X, double Y);

/// <summary>A step of a drag over a window, in surface coordinates.</summary>
internal sealed class WaylandDropEventArgs(DropStep step, ClipboardData data, DropEffects allowed, double x, double y) : EventArgs
{
    internal DropStep Step { get; } = step;

    internal ClipboardData Data { get; } = data;

    internal DropEffects Allowed { get; } = allowed;

    internal double X { get; } = x;

    internal double Y { get; } = y;

    /// <summary>The answer of the window.</summary>
    internal DropEffects Effect { get; set; }
}
