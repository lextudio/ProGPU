namespace ProGPU.Backend;

/// <summary>
/// One display, in the desktop coordinates windows use: the origin is the primary display's top left, and Y goes down.
/// </summary>
/// <param name="Id">The platform's display identifier (<c>CGDirectDisplayID</c> on macOS).</param>
/// <param name="Scale">Device pixels per desktop coordinate unit.</param>
public readonly record struct NativeDesktopScreenInfo(
    uint Id,
    string? Name,
    NativeWindowPoint Position,
    NativeWindowSize Size,
    NativeWindowPoint WorkAreaPosition,
    NativeWindowSize WorkAreaSize,
    double Scale,
    bool IsPrimary);

/// <summary>Reads the screen the platform considers current for a new window, in desktop coordinates.</summary>
public static class NativeDesktopScreen
{
    /// <summary>
    /// The center of the screen a newly opened, owner-less window belongs on, in the same desktop
    /// coordinate space as <see cref="NativeDesktopPointer.TryGetPosition"/> and the monitor bounds.
    /// macOS answers with <c>NSScreen.mainScreen</c> (the screen with keyboard focus, else the menu
    /// bar screen), which is where its apps open new windows; Windows and X11 return false so their
    /// own placement rules (the pointer's monitor) stay in force.
    /// </summary>
    public static bool TryGetFocusedScreenCenter(
        NativeWindowKind platformKind,
        out NativeWindowPoint position)
    {
        position = default;
        try
        {
            if (OperatingSystem.IsMacOS() && platformKind == NativeWindowKind.Cocoa)
                return CocoaNativeDesktopPointer.TryGetFocusedScreenCenter(out position);
            return false;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (BadImageFormatException) { return false; }
    }

    /// <summary>
    /// The displays, the primary one first, where the platform has an answer of its own that the windowing library
    /// does not give. macOS answers with <c>NSScreen.screens</c>: GLFW leaves out the displays that are asleep, which
    /// behind a locked screen is all of them. Everything else returns false, and its windowing library stays the source.
    /// </summary>
    public static bool TryGetScreens(
        NativeWindowKind platformKind,
        out IReadOnlyList<NativeDesktopScreenInfo> screens)
    {
        screens = [];
        try
        {
            return OperatingSystem.IsMacOS() && platformKind == NativeWindowKind.Cocoa &&
                CocoaNativeDesktopPointer.TryGetScreens(out screens);
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (BadImageFormatException) { return false; }
    }
}
