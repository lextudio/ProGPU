using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace CocoaAccessibilitySpike;

/// <summary>
/// Spike harness: hosts a real AppKit window with a synthetic accessibility tree
/// published through <see cref="CocoaAccessibility"/>, then queries it with the
/// AXUIElement client API from a background thread and asserts roles, values,
/// frames and an AXPress round-trip. Runs in-process so no TCC accessibility
/// grant is required for the client.
/// </summary>
internal static unsafe partial class Program
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string AppServices =
        "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string CoreFoundation =
        "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string HIServices =
        "/System/Library/Frameworks/ApplicationServices.framework/Frameworks/HIServices.framework/HIServices";
    private static int s_liveNotifications;
    private static int s_announcementNotifications;
    private const uint Utf8 = 0x08000100;
    private const nuint StyleTitled = 1, StyleClosable = 2, StyleResizable = 8;

    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("macOS only");
            return 2;
        }

        // AppKit is not linked into a plain console process; load it before objc_getClass.
        NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _);

        nint application = Send(Class("NSApplication\0"u8), "sharedApplication\0"u8);
        if (application == 0)
        {
            Console.Error.WriteLine("NSApplication unavailable");
            return 3;
        }
        SendVoidInteger(application, "setActivationPolicy:\0"u8, 0);
        SendVoid(application, "finishLaunching\0"u8);

        nint window = CreateWindow();
        if (window == 0)
        {
            Console.Error.WriteLine("window creation failed");
            return 4;
        }

        if (args.Contains("--glfw")) return RunGlfw();

        var source = new SpikeSource();
        var handle = new NativeWindowHandle(NativeWindowKind.Cocoa, window, 0, "NSWindow");
        if (!CocoaAccessibility.TryAttach(handle, source))
        {
            Console.Error.WriteLine("TryAttach failed");
            return 5;
        }

        var checker = new Thread(() => Check(source, "ProGPU AX spike")) { IsBackground = true, Name = "AX client" };
        checker.Start();

        SendVoidArgument(window, "makeKeyAndOrderFront:\0"u8, 0);
        SendVoidInteger(application, "activateIgnoringOtherApps:\0"u8, 1);
        while (true)
        {
            PumpOnce(application);
            RaiseLiveIfPressed(source, handle);
            Thread.Sleep(2);
        }
    }

    private sealed class SpikeSource : ICocoaAccessibilitySource
    {
        internal volatile bool Pressed;
        internal volatile bool LiveRaised;
        internal volatile bool Expanded;
        private long _revision;

        public long Revision => Interlocked.Read(ref _revision);

        public IReadOnlyList<CocoaAccessibilityNode> CreateNodes() =>
        [
            new("button", null, CocoaAccessibilityRole.Button, "Press me", null,
                new CocoaAccessibilityFrame(20, 20, 120, 32)),
            new("name", null, CocoaAccessibilityRole.TextField, "Name", "hello",
                new CocoaAccessibilityFrame(20, 70, 200, 28)),
            new("details", null, CocoaAccessibilityRole.Group, "Details", null,
                new CocoaAccessibilityFrame(20, 110, 320, 90)),
            new("status", "details", CocoaAccessibilityRole.StaticText, "Status",
                Pressed ? "pressed" : "idle", new CocoaAccessibilityFrame(30, 130, 240, 20)),
            new("password", null, CocoaAccessibilityRole.TextField, "Password", "secret",
                new CocoaAccessibilityFrame(20, 210, 200, 28), IsSecure: true),
            new("expander", null, CocoaAccessibilityRole.DisclosureTriangle, "More", null,
                new CocoaAccessibilityFrame(20, 250, 200, 40), IsExpanded: Expanded),
        ];

        public bool TrySetExpanded(string id, bool expanded)
        {
            if (id != "expander") return false;
            Expanded = expanded;
            Interlocked.Increment(ref _revision);
            return true;
        }

        public bool PerformPress(string id)
        {
            Console.Error.WriteLine($"[server] AXPress id={id}");
            if (id != "button") return false;
            Pressed = true;
            Interlocked.Increment(ref _revision);
            return true;
        }
    }

    private static int RunGlfw()
    {
        var options = WindowOptions.Default with
        {
            Title = "ProGPU AX spike (GLFW)",
            Size = new Vector2D<int>(460, 320),
            API = GraphicsAPI.None,
            IsVisible = true,
        };
        using IWindow window = Window.Create(options);
        window.Initialize();
        nint nsWindow = window.Native?.Cocoa ?? 0;
        if (nsWindow == 0)
        {
            Console.Error.WriteLine("GLFW window has no Cocoa handle");
            return 6;
        }

        var source = new SpikeSource();
        var handle = new NativeWindowHandle(NativeWindowKind.Cocoa, nsWindow, 0, "NSWindow");
        if (!CocoaAccessibility.TryAttach(handle, source))
        {
            Console.Error.WriteLine("TryAttach failed on the GLFW window");
            return 7;
        }

        var checker = new Thread(() => Check(source, "ProGPU AX spike (GLFW)"))
        {
            IsBackground = true,
            Name = "AX client",
        };
        checker.Start();

        SendVoidArgument(nsWindow, "makeKeyAndOrderFront:\0"u8, 0);
        while (true)
        {
            window.DoEvents();
            RaiseLiveIfPressed(source, handle);
            Thread.Sleep(2);
        }
    }

    private static nint BooleanConstant(string name)
    {
        nint library = NativeLibrary.Load(CoreFoundation);
        return Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));
    }

    private static void Check(SpikeSource source, string expectedTitle)
    {
        var failures = new List<string>();
        Thread.Sleep(2000);

        nint app = AXUIElementCreateApplication(Environment.ProcessId);
        nint windows = CopyAttribute(app, "AXWindows");
        int windowCount = windows != 0 ? (int)CFArrayGetCount(windows) : 0;
        Console.Error.WriteLine($"[client] windows={windowCount}");
        if (windowCount == 0)
        {
            Fail(failures, "no AX windows");
            Finish(failures);
            return;
        }

        nint window = CFArrayGetValueAtIndex(windows, 0);
        string? title = AttributeString(window, "AXTitle");
        Console.Error.WriteLine($"[client] window title='{title}'");
        Console.Error.WriteLine("[client] tree:");
        Dump(window, 0);
        if (title != expectedTitle) Fail(failures, $"window title '{title}'");

        nint button = Find(window, "AXButton", "Press me", 0);
        nint field = Find(window, "AXTextField", "Name", 0);
        nint group = Find(window, "AXGroup", "Details", 0);
        nint status = group != 0 ? Find(group, "AXStaticText", null, 0) : 0;

        if (button == 0) Fail(failures, "button element missing");
        if (field == 0) Fail(failures, "text field element missing");
        if (group == 0) Fail(failures, "group element missing");
        if (status == 0) Fail(failures, "nested static text missing");

        if (field != 0)
        {
            string? value = AttributeString(field, "AXValue");
            if (value != "hello") Fail(failures, $"field value '{value}'");
        }

        if (status != 0)
        {
            string? value = AttributeString(status, "AXValue");
            if (value != "idle") Fail(failures, $"status before press '{value}'");
        }

        nint expander = Find(window, "AXDisclosureTriangle", "More", 0);
        if (expander == 0)
        {
            Fail(failures, "expander element missing");
        }
        else
        {
            if (AXUIElementIsAttributeSettable(expander, CreateCFString("AXExpanded"), out byte settable) != 0 ||
                settable == 0)
                Fail(failures, "expander AXExpanded is not settable");
            if (AXUIElementSetAttributeValue(expander, CreateCFString("AXExpanded"),
                    BooleanConstant("kCFBooleanTrue")) != 0)
                Fail(failures, "expander AXExpanded write failed");
            Wait(() => source.Expanded && AttributeAttributeIsTrue(expander, "AXExpanded"),
                failures, "expander did not expand after AXExpanded write");
            if (AXUIElementSetAttributeValue(expander, CreateCFString("AXExpanded"),
                    BooleanConstant("kCFBooleanFalse")) != 0)
                Fail(failures, "expander AXExpanded collapse failed");
            Wait(() => !source.Expanded && !AttributeAttributeIsTrue(expander, "AXExpanded"),
                failures, "expander did not collapse after AXExpanded write");
            Console.Error.WriteLine("[client] expander AXExpanded write verified");
        }

        nint password = Find(window, "AXTextField", "Password", 0);
        if (password == 0)
        {
            Fail(failures, "secure field missing");
        }
        else
        {
            string? secureValue = AttributeString(password, "AXValue");
            Console.Error.WriteLine($"[client] secure value='{secureValue}'");
            if (!string.IsNullOrEmpty(secureValue)) Fail(failures, "secure value leaked");
            long? characters = IntegerAttribute(password, "AXNumberOfCharacters");
            if (characters != 0) Fail(failures, $"secure characters {characters}");
            if (TryGetRange(password, "AXSelectedTextRange", out var secureRange) &&
                (secureRange._location != 0 || secureRange._length != 0))
                Fail(failures, $"secure range {secureRange._location},{secureRange._length}");

            int settable = AXUIElementIsAttributeSettable(password, CreateCFString("AXValue"), out byte isSettable);
            Console.Error.WriteLine($"[client] secure settable result={settable} value={isSettable}");
            if (settable != 0 || isSettable != 0) Fail(failures, "secure AXValue reported settable");

            nint attempted = CreateCFString("x");
            int writeError = AXUIElementSetAttributeValue(password, CreateCFString("AXValue"), attempted);
            CFRelease(attempted);
            Console.Error.WriteLine($"[client] secure write result={writeError}");
            if (!string.IsNullOrEmpty(AttributeString(password, "AXValue")))
                Fail(failures, "secure value changed after write");
        }

        if (button != 0)
        {
            string[] actions = CopyActions(button);
            Console.Error.WriteLine($"[client] button actions={string.Join(',', actions)}");
            if (!actions.Contains("AXPress")) Fail(failures, "button does not advertise AXPress");

            if (TryGetPosition(button, out var position) && TryGetSize(button, out var size))
            {
                Console.Error.WriteLine($"[client] button frame=({position.X:F1},{position.Y:F1},{size.Width:F1},{size.Height:F1})");
                if (Math.Abs(size.Width - 120) > 0.5 || Math.Abs(size.Height - 32) > 0.5)
                    Fail(failures, $"button size {size.Width}x{size.Height}");
                if (TryGetPosition(window, out var windowPosition) && TryGetSize(window, out var windowSize))
                {
                    if (position.X < windowPosition.X - 1 || position.Y < windowPosition.Y - 1 ||
                        position.X + size.Width > windowPosition.X + windowSize.Width + 1 ||
                        position.Y + size.Height > windowPosition.Y + windowSize.Height + 1)
                        Fail(failures, "button frame outside window frame");
                }
            }
            else
            {
                Fail(failures, "button frame unavailable");
            }

            RegisterObservers(status, app);
            nint press = CreateCFString("AXPress");
            int error = AXUIElementPerformAction(button, press);
            CFRelease(press);
            Console.Error.WriteLine($"[client] AXPress result={error}");
            if (error != 0) Fail(failures, $"AXPress error {error}");
            Thread.Sleep(300);
            if (!source.Pressed) Fail(failures, "server never observed AXPress");
            string? after = status != 0 ? AttributeString(status, "AXValue") : null;
            if (after != "pressed") Fail(failures, $"status after press '{after}'");
            Wait(() => Volatile.Read(ref s_liveNotifications) > 0, failures,
                "AXLiveRegionChanged notification never arrived");
            // AppKit does not deliver AXAnnouncementRequested to AX observers; it is
            // consumed by the system/VoiceOver. Reported, not asserted.
            Console.Error.WriteLine(
                $"[client] live={Volatile.Read(ref s_liveNotifications)} " +
                $"announcements(observer-visible)={Volatile.Read(ref s_announcementNotifications)}");
        }

        Finish(failures);
    }

    private static void RaiseLiveIfPressed(SpikeSource source, NativeWindowHandle handle)
    {
        if (!source.Pressed || source.LiveRaised) return;
        source.LiveRaised = true;
        CocoaAccessibility.Notify(handle, "status", CocoaAccessibilityNotification.LiveRegionChanged);
    }

    private static void PumpOnce(nint application)
    {
        nint date = SendDouble(Class("NSDate\0"u8), Selector("dateWithTimeIntervalSinceNow:\0"u8), 0.005);
        nint mode = CreateNSString("kCFRunLoopDefaultMode");
        nint nativeEvent = SendMaskDateModeBool(application,
            Selector("nextEventMatchingMask:untilDate:inMode:dequeue:\0"u8),
            ulong.MaxValue, date, mode, 1);
        if (nativeEvent != 0) SendVoidArgument(application, "sendEvent:\0"u8, nativeEvent);
    }

    private static bool AttributeAttributeIsTrue(nint element, string name)
    {
        nint value = CopyAttribute(element, name);
        if (value == 0) return false;
        bool result = CFBooleanGetValue(value) != 0;
        CFRelease(value);
        return result;
    }

    private static void Wait(Func<bool> condition, List<string> failures, string message)
    {
        for (int i = 0; i < 150; i++)
        {
            if (condition()) return;
            PumpObserverRunLoop();
            Thread.Sleep(20);
        }
        Fail(failures, message);
    }

    private static void RegisterObservers(nint liveElement, nint appElement)
    {
        if (AXObserverCreateWithInfoCallback(Environment.ProcessId,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, nint, void>)&ObserverWithInfoCallback,
                out nint observer) != 0 || observer == 0)
            return;
        if (liveElement != 0 &&
            AXObserverAddNotification(observer, liveElement, CreateCFString("AXLiveRegionChanged"), 0) != 0)
            Console.Error.WriteLine("[client] AXLiveRegionChanged observer failed");
        if (appElement != 0 &&
            AXObserverAddNotification(observer, appElement, CreateCFString("AXAnnouncementRequested"), 0) != 0)
            Console.Error.WriteLine("[client] AXAnnouncementRequested observer failed");
        nint source = AXObserverGetRunLoopSource(observer);
        CFRunLoopAddSource(CFRunLoopGetCurrent(), source, CreateCFString("kCFRunLoopDefaultMode"));
        PumpObserverRunLoop();
    }

    private static void PumpObserverRunLoop()
    {
        nint mode = CreateCFString("kCFRunLoopDefaultMode");
        CFRunLoopRunInMode(mode, 0.005, 1);
        CFRelease(mode);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ObserverWithInfoCallback(nint observer, nint element, nint notification,
        nint info, nint refcon)
    {
        string? name = StringFromCF(notification);
        if (name == "AXLiveRegionChanged") Interlocked.Increment(ref s_liveNotifications);
        else if (name == "AXAnnouncementRequested") Interlocked.Increment(ref s_announcementNotifications);
    }

    private static long? IntegerAttribute(nint element, string name)
    {
        nint value = CopyAttribute(element, name);
        if (value == 0) return null;
        bool ok = CFNumberGetValue(value, 4, out long result) != 0;
        CFRelease(value);
        return ok ? result : null;
    }

    private static bool TryGetRange(nint element, string name, out CFRange range)
    {
        nint value = CopyAttribute(element, name);
        if (value == 0) { range = default; return false; }
        bool ok = AXValueGetRange(value, 4, out range) != 0;
        CFRelease(value);
        return ok;
    }

    private static void Finish(List<string> failures)
    {
        if (failures.Count == 0)
        {
            Console.Error.WriteLine("[client] PASS");
            Environment.Exit(0);
        }
        foreach (string failure in failures) Console.Error.WriteLine($"[client] FAIL: {failure}");
        Environment.Exit(1);
    }

    private static void Fail(List<string> failures, string message) => failures.Add(message);

    private static void Dump(nint element, int depth)
    {
        string? role = AttributeString(element, "AXRole");
        string? title = AttributeString(element, "AXTitle");
        string? value = AttributeString(element, "AXValue");
        string? description = AttributeString(element, "AXDescription");
        string? identifier = AttributeString(element, "AXIdentifier");
        Console.Error.WriteLine(
            $"{new string(' ', depth * 2)}role={role ?? "-"} title={title ?? "-"} value={value ?? "-"} " +
            $"desc={description ?? "-"} id={identifier ?? "-"}");
        if (depth >= 6) return;
        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return;
        long count = CFArrayGetCount(children);
        for (long i = 0; i < count; i++) Dump(CFArrayGetValueAtIndex(children, i), depth + 1);
        CFRelease(children);
    }

    private static nint Find(nint element, string role, string? titleOrLabel, int depth)
    {
        string? actualRole = AttributeString(element, "AXRole");
        if (actualRole == role)
        {
            if (titleOrLabel == null) return element;
            string? title = AttributeString(element, "AXTitle");
            string? label = AttributeString(element, "AXDescription");
            string? identifier = AttributeString(element, "AXIdentifier");
            if (title == titleOrLabel || label == titleOrLabel || identifier == titleOrLabel)
                return CFRetain(element);
        }
        if (depth >= 8) return 0;
        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return 0;
        long count = CFArrayGetCount(children);
        nint found = 0;
        for (long i = 0; i < count; i++)
        {
            found = Find(CFArrayGetValueAtIndex(children, i), role, titleOrLabel, depth + 1);
            if (found != 0) break;
        }
        if (found != 0) found = CFRetain(found);
        CFRelease(children);
        return found;
    }

    private static string[] CopyActions(nint element)
    {
        if (AXUIElementCopyActionNames(element, out nint names) != 0 || names == 0) return [];
        long count = CFArrayGetCount(names);
        var result = new string[count];
        for (long i = 0; i < count; i++) result[i] = StringFromCF(CFArrayGetValueAtIndex(names, i)) ?? string.Empty;
        CFRelease(names);
        return result;
    }

    private static string? AttributeString(nint element, string name)
    {
        nint value = CopyAttribute(element, name);
        if (value == 0) return null;
        string? result = StringFromCF(value);
        CFRelease(value);
        return result;
    }

    private static nint CopyAttribute(nint element, string name)
    {
        nint attribute = CreateCFString(name);
        int error = AXUIElementCopyAttributeValue(element, attribute, out nint value);
        CFRelease(attribute);
        return error == 0 ? value : 0;
    }

    private static string? StringFromCF(nint value)
    {
        if (value == 0 || CFGetTypeID(value) != CFStringGetTypeID()) return null;
        var buffer = new byte[1024];
        fixed (byte* pointer = buffer)
            return CFStringGetCString(value, pointer, buffer.Length, Utf8) != 0
                ? Marshal.PtrToStringUTF8((nint)pointer)
                : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CFRange { internal long _location, _length; }

    private static bool TryGetPosition(nint element, out CGPoint point)
    {
        nint value = CopyAttribute(element, "AXPosition");
        if (value == 0) { point = default; return false; }
        bool ok = AXValueGetPoint(value, 1, out point) != 0;
        CFRelease(value);
        return ok;
    }

    private static bool TryGetSize(nint element, out CGSize size)
    {
        nint value = CopyAttribute(element, "AXSize");
        if (value == 0) { size = default; return false; }
        bool ok = AXValueGetSize(value, 2, out size) != 0;
        CFRelease(value);
        return ok;
    }

    private static nint CreateCFString(string value)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* pointer = utf8) return CFStringCreateWithCString(0, pointer, Utf8);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NSRect
    {
        internal double X, Y, Width, Height;
        internal NSRect(double x, double y, double width, double height)
        { X = x; Y = y; Width = width; Height = height; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint { internal double X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGSize { internal double Width, Height; }

    private static nint CreateWindow()
    {
        nint alloc = Send(Class("NSWindow\0"u8), "alloc\0"u8);
        if (alloc == 0) return 0;
        var rect = new NSRect(200, 200, 460, 320);
        nint window = SendWindowInit(alloc,
            Selector("initWithContentRect:styleMask:backing:defer:\0"u8),
            rect, StyleTitled | StyleClosable | StyleResizable, 2, 0);
        if (window == 0) return 0;
        nint title = CreateNSString("ProGPU AX spike");
        SendVoidArgument(window, "setTitle:\0"u8, title);
        return window;
    }

    private static nint CreateNSString(string value)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* pointer = utf8)
            return SendString(Class("NSString\0"u8), Selector("stringWithUTF8String:\0"u8), pointer);
    }

    private static nint Class(ReadOnlySpan<byte> name)
    { fixed (byte* pointer = name) return objc_getClass(pointer); }
    private static nint Selector(ReadOnlySpan<byte> name)
    { fixed (byte* pointer = name) return sel_registerName(pointer); }
    private static nint Send(nint receiver, ReadOnlySpan<byte> selector) => MessageObject(receiver, Selector(selector));
    private static void SendVoid(nint receiver, ReadOnlySpan<byte> selector) => MessageVoid(receiver, Selector(selector));
    private static void SendVoidInteger(nint receiver, ReadOnlySpan<byte> selector, nint value) =>
        MessageVoidInteger(receiver, Selector(selector), value);
    private static void SendVoidArgument(nint receiver, ReadOnlySpan<byte> selector, nint value) =>
        MessageVoidArgument(receiver, Selector(selector), value);

    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint objc_getClass(byte* name);
    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint sel_registerName(byte* name);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageObject(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoid(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoidInteger(nint receiver, nint selector, nint value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoidArgument(nint receiver, nint selector, nint value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendWindowInit(nint receiver, nint selector, NSRect rect,
        nuint styleMask, nuint backingStore, byte defer);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendString(nint receiver, nint selector, byte* value);

    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint AXUIElementCreateApplication(int pid);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementCopyAttributeValue(nint element, nint attribute, out nint value);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementPerformAction(nint element, nint action);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementCopyActionNames(nint element, out nint names);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementSetAttributeValue(nint element, nint attribute, nint value);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementIsAttributeSettable(nint element, nint attribute, out byte settable);
    [LibraryImport(HIServices, EntryPoint = "AXObserverCreateWithInfoCallback")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXObserverCreateWithInfoCallback(int pid, nint callback, out nint observer);
    [LibraryImport(HIServices, EntryPoint = "AXObserverAddNotification")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXObserverAddNotification(nint observer, nint element, nint notification, nint refcon);
    [LibraryImport(HIServices, EntryPoint = "AXObserverGetRunLoopSource")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint AXObserverGetRunLoopSource(nint observer);
    [LibraryImport(AppServices, EntryPoint = "AXValueGetValue")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte AXValueGetPoint(nint value, int type, out CGPoint point);
    [LibraryImport(AppServices, EntryPoint = "AXValueGetValue")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte AXValueGetSize(nint value, int type, out CGSize size);
    [LibraryImport(AppServices, EntryPoint = "AXValueGetValue")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte AXValueGetRange(nint value, int type, out CFRange range);

    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CFStringCreateWithCString(nint allocator, byte* value, uint encoding);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial long CFArrayGetCount(nint array);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CFArrayGetValueAtIndex(nint array, long index);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CFGetTypeID(nint value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CFStringGetTypeID();
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte CFStringGetCString(nint value, byte* buffer, long bufferSize, uint encoding);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte CFNumberGetValue(nint number, int type, out long value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte CFBooleanGetValue(nint value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CFRunLoopGetCurrent();
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void CFRunLoopAddSource(nint runLoop, nint source, nint mode);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CFRunLoopRunInMode(nint mode, double seconds, int returnAfterSourceHandled);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendDouble(nint receiver, nint selector, double value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendMaskDateModeBool(nint receiver, nint selector,
        ulong mask, nint date, nint mode, byte dequeue);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CFRetain(nint value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void CFRelease(nint value);
}
