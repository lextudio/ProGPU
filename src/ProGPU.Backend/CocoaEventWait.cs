using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>Lets a managed window loop sleep until AppKit has an event for the application.</summary>
internal static unsafe partial class CocoaEventWait
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";

    private static readonly nint s_send = NativeLibrary.GetExport(NativeLibrary.Load(ObjectiveCLibrary), "objc_msgSend");
    private static readonly nint s_application = CocoaRuntime.Send(CocoaRuntime.Class("NSApplication\0"u8), "sharedApplication\0"u8);
    private static readonly nint s_date = CocoaRuntime.Class("NSDate\0"u8);
    private static readonly nint s_dateFromNow = CocoaRuntime.Selector("dateWithTimeIntervalSinceNow:\0"u8);
    private static readonly nint s_nextEvent = CocoaRuntime.Selector("nextEventMatchingMask:untilDate:inMode:dequeue:\0"u8);

    private const uint Utf8Encoding = 0x08000100;

    // NSDefaultRunLoopMode, kept for the life of the process.
    private static readonly nint s_defaultMode = CreateString(0, "kCFRunLoopDefaultMode", Utf8Encoding);

    /// <summary>
    /// Waits until an event is in the application's queue or the time is over, and leaves the event there for the loop's
    /// next turn. An event that another thread posts ends the wait as well. The main run loop turns meanwhile. Main thread
    /// only.
    /// </summary>
    internal static bool Wait(TimeSpan timeout)
    {
        nint pool = CocoaRuntime.PushPool();
        try
        {
            nint until = ((delegate* unmanaged<nint, nint, double, nint>)s_send)(s_date, s_dateFromNow, timeout.TotalSeconds);
            return ((delegate* unmanaged<nint, nint, ulong, nint, nint, byte, nint>)s_send)(
                s_application, s_nextEvent, ulong.MaxValue, until, s_defaultMode, 0) != 0;
        }
        finally
        {
            CocoaRuntime.PopPool(pool);
        }
    }

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", EntryPoint = "CFStringCreateWithCString",
        StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint CreateString(nint allocator, string text, uint encoding);
}
