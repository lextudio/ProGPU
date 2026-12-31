namespace ProGPU.Wayland;

/// <summary>Whether a process shows its windows through this backend. Every UI framework in it follows the same rule.</summary>
internal static class WaylandPlatform
{
    /// <summary>
    /// "wayland" for these windows, "x11" or "wayland-glfw" for those of GLFW. The name is older than its use by other
    /// frameworks than Windows Presentation Foundation.
    /// </summary>
    internal const string WindowingVariable = "PROGPU_WPF_LINUX_WINDOWING";

    /// <summary>"fifo" gives these windows the driver's queue of frames back, for a driver that shows them wrongly without.</summary>
    internal const string PresentVariable = "PROGPU_WPF_WAYLAND_PRESENT";

    /// <summary>Whether a surface may leave the pace of its frames to <paramref name="window"/>.</summary>
    internal static bool PacesFrames(object? window) =>
        window is WaylandWindow && !IsQueueWanted(Environment.GetEnvironmentVariable(PresentVariable));

    internal static bool IsQueueWanted(string? configured) => string.Equals(configured, "fifo", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// In every Wayland session, unless the variable says otherwise or the compositor lacks something this backend needs.
    /// </summary>
    internal static bool IsUsed() =>
        OperatingSystem.IsLinux() &&
        IsWanted(
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable(WindowingVariable)) &&
        WaylandConnection.IsUsable;

    internal static bool IsWanted(string? sessionType, string? waylandDisplay, string? configuredPreference) =>
        string.Equals(configuredPreference, "wayland", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(configuredPreference, "wayland-glfw", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(configuredPreference, "x11", StringComparison.OrdinalIgnoreCase) &&
        IsSession(sessionType, waylandDisplay);

    internal static bool IsSession(string? sessionType, string? waylandDisplay) =>
        string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrWhiteSpace(waylandDisplay);
}
