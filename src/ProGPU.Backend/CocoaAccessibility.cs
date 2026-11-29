namespace ProGPU.Backend;

/// <summary>
/// Experimental owner of the AppKit accessibility bridge. Attaching installs a
/// transparent overlay view in the window's content view and publishes the
/// source's elements as <c>NSAccessibilityElement</c> children. Calls must run on
/// the AppKit main thread. The caller keeps ownership of the native window.
/// </summary>
public static class CocoaAccessibility
{
    /// <summary>Publishes the source for one live Cocoa window. Returns false for
    /// unsupported platforms, invalid/foreign windows or non-main-thread callers.</summary>
    public static bool TryAttach(NativeWindowHandle window, ICocoaAccessibilitySource source) =>
        CocoaNativeAccessibility.TryAttach(window, source);

    /// <summary>Removes the overlay and releases retained element identity.</summary>
    public static bool Detach(NativeWindowHandle window) =>
        CocoaNativeAccessibility.Detach(window);

    /// <summary>
    /// Publishes a live change notification for one already-published element.
    /// Call on the AppKit main thread; unknown/unpublished ids are ignored.
    /// </summary>
    public static bool Notify(NativeWindowHandle window, string elementId,
        CocoaAccessibilityNotification notification) =>
        CocoaNativeAccessibility.Notify(window, elementId, notification);
}
