using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>
/// Experimental AppKit accessibility bridge: publishes a managed element list as
/// an <c>NSAccessibilityElement</c> tree owned by a transparent overlay view.
/// Proven in a standalone AppKit probe before this port:
/// the tree is visible to AX clients, roles/labels/frames resolve, and AXPress
/// round-trips. Element objects are retained for stable identity.
/// </summary>
internal static unsafe partial class CocoaNativeAccessibility
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const nuint ViewWidthSizable = (nuint)2;
    private const nuint ViewHeightSizable = (nuint)16;

    private static readonly bool s_trace = Environment.GetEnvironmentVariable("PROGPU_AX_TRACE") == "1";
    private static void Trace(string message)
    {
        if (s_trace) Console.Error.WriteLine($"[ax] {message}");
    }

    private static nint s_viewClass;
    private static nint s_elementClass;
    private static readonly Dictionary<nint, Registration> s_registrations = new();
    private static readonly Dictionary<nint, nint> s_windowOverlays = new();
    private static readonly Dictionary<nint, ElementBinding> s_bindings = new();

    internal sealed class Registration(nint window, nint overlay, ICocoaAccessibilitySource source)
    {
        internal nint Window { get; } = window;
        internal nint Overlay { get; } = overlay;
        internal ICocoaAccessibilitySource Source { get; } = source;
        internal Dictionary<string, nint> Elements { get; } = new(StringComparer.Ordinal);
        internal long Revision { get; set; } = -1;
        internal long BuiltAtMilliseconds;
        internal bool SnapshotValid;
        internal Dictionary<string, CocoaAccessibilityNode> Nodes { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, List<string>> Children { get; } = new(StringComparer.Ordinal);
        internal bool ClientEnumerated;
    }

    private readonly record struct ElementBinding(Registration Registration, string NodeId);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CocoaRange(nuint Location, nuint Length);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ObjcSuper(nint Receiver, nint SuperClass);

    internal static bool TryAttach(NativeWindowHandle window, ICocoaAccessibilitySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!IsEligible(window, pthread_main_np() != 0)) return false;

        if (s_windowOverlays.ContainsKey(window.Handle)) Detach(window);

        nint applicationClass = Class("NSApplication\0"u8);
        if (applicationClass == 0) return false;
        nint application = Send(applicationClass, "sharedApplication\0"u8);
        if (application == 0 || !IsApplicationWindow(application, window.Handle)) return false;

        nint contentView = Send(window.Handle, "contentView\0"u8);
        if (contentView == 0) return false;

        if (!EnsureClasses()) return false;

        CocoaMenuRect bounds = ReadRectangle(contentView, "bounds\0"u8);
        nint overlay = SendRect(Send(s_viewClass, "alloc\0"u8), Selector("initWithFrame:\0"u8), bounds);
        if (overlay == 0) return false;
        MessageVoidUnsigned(overlay, Selector("setAutoresizingMask:\0"u8), ViewWidthSizable | ViewHeightSizable);
        MessageVoidObject(contentView, Selector("addSubview:\0"u8), overlay);

        var registration = new Registration(window.Handle, overlay, source);
        s_registrations[overlay] = registration;
        s_windowOverlays[window.Handle] = overlay;
        return true;
    }

    internal static bool IsEligible(NativeWindowHandle window, bool isMainThread) =>
        OperatingSystem.IsMacOS() && window.Kind == NativeWindowKind.Cocoa && window.IsValid &&
        RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.X64 &&
        isMainThread;

    internal static bool Notify(NativeWindowHandle window, string elementId,
        CocoaAccessibilityNotification notification)
    {
        if (!OperatingSystem.IsMacOS() || window.Kind != NativeWindowKind.Cocoa || !window.IsValid ||
            pthread_main_np() == 0 || string.IsNullOrEmpty(elementId))
            return false;

        if (!s_windowOverlays.TryGetValue(window.Handle, out nint overlay) ||
            !s_registrations.TryGetValue(overlay, out var registration))
            return false;

        // No accessibility client has touched this tree yet: posting would only
        // materialise elements nobody observes, and the forced snapshot rebuild
        // below would walk the whole tree on every key press. An explicit flag is
        // used because Elements is also empty after a refresh that legitimately
        // publishes no nodes (cleared list) and the same client must keep
        // receiving later notifications. Announcements stay unconditional because
        // they read the post-change node text.
        if (!ShouldPostNotification(registration.ClientEnumerated, notification))
            return false;

        // Announcements must read the post-change snapshot, not a cached one.
        Refresh(registration, force: true);
        bool hasNode = registration.Nodes.TryGetValue(elementId, out var node);
        bool hasElement = registration.Elements.TryGetValue(elementId, out nint element);
        if (!hasElement)
        {
            // Materialize the node so a live-region notification is not dropped just
            // because no AX client has enumerated this element yet.
            if (!hasNode) return false;
            element = EnsureElement(registration, node);
            if (element == 0) return false;
        }

        nint name = CreateString(NotificationName(notification));
        if (name == 0) return false;
        if (notification == CocoaAccessibilityNotification.LayoutChanged && hasNode)
        {
            PostLayoutChanged(registration, node, element, name);
        }
        else
        {
            PostAccessibilityNotification(element, name);
        }
        if (notification == CocoaAccessibilityNotification.LiveRegionChanged && hasNode)
        {
            PostAnnouncement(registration, node);
        }
        Trace($"notify {elementId} {NotificationName(notification)}");
        return true;
    }

    internal static bool ShouldPostNotification(
        bool clientEnumerated, CocoaAccessibilityNotification notification) =>
        clientEnumerated || notification == CocoaAccessibilityNotification.LiveRegionChanged;

    private static void PostLayoutChanged(
        Registration registration, CocoaAccessibilityNode node, nint element, nint name)
    {
        IReadOnlyList<string> changedIds = LayoutChangedElementIds(registration, node.Id);
        nint changed = CreateEmptyArray();
        foreach (string id in changedIds)
        {
            if (!registration.Nodes.TryGetValue(id, out var changedNode)) continue;
            nint changedElement = EnsureElement(registration, changedNode);
            if (changedElement != 0)
                MessageVoidObject(changed, Selector("addObject:\0"u8), changedElement);
        }

        nint dictionary = Send(Class("NSMutableDictionary\0"u8), "dictionary\0"u8);
        if (dictionary == 0)
        {
            PostAccessibilityNotification(element, name);
            return;
        }

        nint key = CreateString("AXUIElementsKey");
        if (key != 0)
            MessageVoidObjectObject(dictionary, Selector("setObject:forKey:\0"u8), changed, key);
        PostAccessibilityNotificationWithUserInfo(element, name, dictionary);
    }

    /// <summary>
    /// Elements that changed for an AXLayoutChanged notification: the published children of the
    /// target, or the target when it has no children (Avalonia's changed-set shape).
    /// </summary>
    internal static IReadOnlyList<string> LayoutChangedElementIds(
        Registration registration, string id) =>
        registration.Children.TryGetValue(id, out var children) && children.Count > 0
            ? children
            : [id];

    private static void PostAnnouncement(Registration registration, CocoaAccessibilityNode node)
    {
        if (node.LiveSetting <= 0) return;
        nint text = CreateOptionalString(node.Value ?? node.Label ?? string.Empty);
        if (text == 0) return;
        nint dictionary = Send(Class("NSMutableDictionary\0"u8), "dictionary\0"u8);
        if (dictionary == 0) return;
        // NSAccessibilityPriorityLevel: Low=10, Medium=50, High=90.
        int priorityValue = node.LiveSetting switch { 1 => 50, 2 => 90, _ => 10 };
        nint priority = SendInt(Class("NSNumber\0"u8), Selector("numberWithInt:\0"u8), priorityValue);
        MessageVoidObjectObject(dictionary, Selector("setObject:forKey:\0"u8), text,
            CreateString("AXAnnouncement"));
        MessageVoidObjectObject(dictionary, Selector("setObject:forKey:\0"u8), priority,
            CreateString("AXPriority"));
        nint application = Send(Class("NSApplication\0"u8), "sharedApplication\0"u8);
        if (application == 0) return;
        PostAccessibilityNotificationWithUserInfo(application,
            CreateString("AXAnnouncementRequested"), dictionary);
    }

    internal static nint EnsureElementForTest(
        Registration registration, CocoaAccessibilityNode node) => EnsureElement(registration, node);

    internal static nint TitleUIElementForTest(nint element) => TitleUIElementCore(element);

    internal static bool AttributeNamesContainForTest(nint element, string name)
    {
        nint names = AttributeNamesCore(element);
        if (names == 0) return false;
        nint value = CreateString(name);
        return value != 0 &&
            MessageBoolArgument(names, Selector("containsObject:\0"u8), value) != 0;
    }

    internal static bool HasResolvedTitleUIElement(
        Registration registration, in CocoaAccessibilityNode node)
    {
        if (!HasTitleUIElement(node) ||
            !registration.Nodes.TryGetValue(node.LabelledBy!, out var label)) return false;

        // AppKit derives the inverse title relation; a cycle would be an endless graph.
        string? current = label.LabelledBy;
        int depth = 0;
        while (!string.IsNullOrEmpty(current) && depth++ < 16)
        {
            if (string.Equals(current, node.Id, StringComparison.Ordinal)) return false;
            if (!registration.Nodes.TryGetValue(current, out var next)) return true;
            current = next.LabelledBy;
        }
        return string.IsNullOrEmpty(current);
    }

    internal static bool HasTitleUIElement(in CocoaAccessibilityNode node) =>
        !string.IsNullOrEmpty(node.LabelledBy) &&
        !string.Equals(node.LabelledBy, node.Id, StringComparison.Ordinal);

    internal static string RoleStringForTest(CocoaAccessibilityRole role) => RoleString(role);

    internal static string NotificationNameForTest(CocoaAccessibilityNotification notification) =>
        NotificationName(notification);

    private static string NotificationName(CocoaAccessibilityNotification notification) => notification switch
    {
        CocoaAccessibilityNotification.ValueChanged => "AXValueChanged",
        CocoaAccessibilityNotification.FocusedElementChanged => "AXFocusedUIElementChanged",
        CocoaAccessibilityNotification.SelectedChildrenChanged => "AXSelectedChildrenChanged",
        CocoaAccessibilityNotification.LayoutChanged => "AXLayoutChanged",
        CocoaAccessibilityNotification.RowExpanded => "AXRowExpanded",
        CocoaAccessibilityNotification.RowCollapsed => "AXRowCollapsed",
        CocoaAccessibilityNotification.LiveRegionChanged => "AXLiveRegionChanged",
        CocoaAccessibilityNotification.TitleChanged => "AXTitleChanged",
        _ => "AXLayoutChanged",
    };

    internal static bool Detach(NativeWindowHandle window)
    {
        if (!OperatingSystem.IsMacOS() || window.Kind != NativeWindowKind.Cocoa || !window.IsValid ||
            pthread_main_np() == 0)
            return false;

        if (!s_windowOverlays.Remove(window.Handle, out nint overlay) ||
            !s_registrations.Remove(overlay, out var registration))
            return false;

        foreach (nint element in registration.Elements.Values)
        {
            s_bindings.Remove(element);
            Release(element);
        }
        registration.Elements.Clear();

        // A nonzero handle can outlive its NSWindow. Only touch AppKit while the
        // window is still in NSApplication's list; otherwise clear our own state
        // (elements/overlay) without messaging a destroyed view.
        if (IsLiveApplicationWindow(window.Handle))
        {
            MessageVoid(registration.Overlay, Selector("removeFromSuperview\0"u8));
        }
        Release(registration.Overlay);
        return true;
    }

    private static bool EnsureClasses()
    {
        if (s_viewClass == 0)
        {
            nint parent = Class("NSView\0"u8);
            if (parent == 0) return false;
            nint type;
            fixed (byte* name = "ProGPUAccessibilityViewV1\0"u8)
                type = AllocateClassPair(parent, name, 0);
            if (type == 0) return false;
            if (!AddBoolMethod(type, "isAccessibilityElement\0"u8, &ViewIsAccessibilityElement) ||
                !AddBoolMethod(type, "isOpaque\0"u8, &ViewIsOpaque) ||
                !AddObjectMethod(type, "accessibilityRole\0"u8, &ViewAccessibilityRole) ||
                !AddObjectMethod(type, "accessibilityChildren\0"u8, &ViewAccessibilityChildren) ||
                !AddHitTestMethod(type, "hitTest:\0"u8, &ViewHitTest) ||
                !AddHitTestMethod(type, "accessibilityHitTest:\0"u8, &ViewAccessibilityHitTest))
            {
                DisposeClassPair(type);
                return false;
            }
            RegisterClassPair(type);
            s_viewClass = type;
        }

        if (s_elementClass == 0)
        {
            nint parent = Class("NSAccessibilityElement\0"u8);
            if (parent == 0) return false;
            nint type;
            fixed (byte* name = "ProGPUAccessibilityElementV1\0"u8)
                type = AllocateClassPair(parent, name, 0);
            if (type == 0) return false;
            if (!AddBoolMethod(type, "accessibilityPerformPress\0"u8, &ElementPerformPress) ||
                !AddBoolMethod(type, "accessibilityPerformShowMenu\0"u8, &ElementPerformShowMenu) ||
                !AddBoolMethod(type, "accessibilityPerformIncrement\0"u8, &ElementPerformIncrement) ||
                !AddBoolMethod(type, "accessibilityPerformDecrement\0"u8, &ElementPerformDecrement) ||
                !AddBoolArgumentMethod(type, "isAccessibilitySelectorAllowed:\0"u8, &ElementIsSelectorAllowed) ||
                !AddVoidObjectMethod(type, "accessibilityPerformAction:\0"u8, &ElementPerformAction) ||
                !AddBoolMethod(type, "accessibilityEnabled\0"u8, &ElementAccessibilityEnabled) ||
                !AddObjectMethod(type, "accessibilityRole\0"u8, &ElementAccessibilityRole) ||
                !AddObjectMethod(type, "accessibilityLabel\0"u8, &ElementAccessibilityLabel) ||
                !AddObjectMethod(type, "accessibilityTitle\0"u8, &ElementAccessibilityTitle) ||
                !AddObjectMethod(type, "accessibilityTitleUIElement\0"u8, &ElementAccessibilityTitleUIElement) ||
                !AddObjectMethod(type, "accessibilityValue\0"u8, &ElementAccessibilityValue) ||
                !AddObjectMethod(type, "accessibilityIdentifier\0"u8, &ElementAccessibilityIdentifier) ||
                !AddObjectMethod(type, "accessibilitySubrole\0"u8, &ElementAccessibilitySubrole) ||
                !AddObjectMethod(type, "accessibilityHelp\0"u8, &ElementAccessibilityHelp) ||
                !AddObjectArgumentMethod(type, "accessibilityAttributeValue:\0"u8, &ElementAccessibilityAttributeValue) ||
                !AddObjectMethod(type, "accessibilityAttributeNames\0"u8, &ElementAccessibilityAttributeNames) ||
                !AddObjectMethod(type, "accessibilityActionNames\0"u8, &ElementActionNames) ||
                !AddObjectMethod(type, "accessibilityChildren\0"u8, &ElementAccessibilityChildren) ||
                !AddBoolMethod(type, "accessibilityFocused\0"u8, &ElementAccessibilityFocused) ||
                !AddBoolMethod(type, "isAccessibilityFocused\0"u8, &ElementIsAccessibilityFocused) ||
                !AddBoolMethod(type, "isAccessibilityEnabled\0"u8, &ElementIsAccessibilityEnabled) ||
                !AddBoolMethod(type, "isAccessibilitySelected\0"u8, &ElementIsAccessibilitySelected) ||
                !AddBoolMethod(type, "isAccessibilityExpanded\0"u8, &ElementIsAccessibilityExpanded) ||
                !AddBoolSetterMethod(type, "setAccessibilityExpanded:\0"u8, &ElementSetAccessibilityExpanded) ||
                !AddBoolSetterMethod(type, "setAccessibilitySelected:\0"u8, &ElementSetAccessibilitySelected) ||
                !AddObjectMethod(type, "accessibilitySelectedChildren\0"u8, &ElementAccessibilitySelectedChildren) ||
                !AddObjectMethod(type, "accessibilityRows\0"u8, &ElementAccessibilityRows) ||
                !AddObjectMethod(type, "accessibilitySelectedRows\0"u8, &ElementAccessibilitySelectedRows) ||
                !AddIntegerMethod(type, "accessibilityIndex\0"u8, &ElementAccessibilityIndex) ||
                !AddIntegerMethod(type, "accessibilityDisclosureLevel\0"u8, &ElementAccessibilityDisclosureLevel) ||
                !AddObjectMethod(type, "accessibilityCells\0"u8, &ElementAccessibilityCells) ||
                !AddBoolSetterMethod(type, "setAccessibilityFocused:\0"u8, &ElementSetAccessibilityFocused) ||
                !AddVoidObjectMethod(type, "setAccessibilityValue:\0"u8, &ElementSetAccessibilityValue) ||
                !AddVoidValueAttributeMethod(type, "accessibilitySetValue:forAttribute:\0"u8, &ElementSetValueForAttribute) ||
                !AddIsAttributeSettableMethod(type, "accessibilityIsAttributeSettable:\0"u8, &ElementIsAttributeSettable) ||
                !AddIntegerMethod(type, "accessibilityNumberOfCharacters\0"u8, &ElementAccessibilityNumberOfCharacters) ||
                !AddRangeMethod(type, "accessibilitySelectedTextRange\0"u8, &ElementAccessibilitySelectedTextRange) ||
                !AddStringForRangeMethod(type, "accessibilityStringForRange:\0"u8, &ElementAccessibilityStringForRange))
            {
                DisposeClassPair(type);
                return false;
            }
            RegisterClassPair(type);
            s_elementClass = type;
        }

        return s_viewClass != 0 && s_elementClass != 0;
    }

    private static bool AddBoolMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, byte> callback)
    {
        ReadOnlySpan<byte> encoding = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "B@:\0"u8 : "c@:\0"u8;
        fixed (byte* signature = encoding)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddObjectMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, nint> callback)
    {
        fixed (byte* signature = "@@:\0"u8)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddObjectArgumentMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, nint, nint> callback)
    {
        fixed (byte* signature = "@@:@\0"u8)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddBoolArgumentMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, nint, byte> callback)
    {
        ReadOnlySpan<byte> encoding = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "B@::\0"u8 : "c@::\0"u8;
        fixed (byte* signature = encoding)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddBoolSetterMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, byte, byte> callback)
    {
        ReadOnlySpan<byte> encoding = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "v@:B\0"u8 : "v@:c\0"u8;
        fixed (byte* signature = encoding)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddIsAttributeSettableMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, nint, byte> callback)
    {
        ReadOnlySpan<byte> encoding = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "B@:@\0"u8 : "c@:@\0"u8;
        fixed (byte* signature = encoding)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddVoidValueAttributeMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, nint, nint, void> callback)
    {
        fixed (byte* signature = "v@:@@\0"u8)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddVoidObjectMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, nint, void> callback)
    {
        fixed (byte* signature = "v@:@\0"u8)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddIntegerMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, nint> callback)
    {
        fixed (byte* signature = "q@:\0"u8)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddRangeMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, CocoaRange> callback)
    {
        fixed (byte* signature = "{_NSRange=QQ}@:\0"u8)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddStringForRangeMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, CocoaRange, nint> callback)
    {
        fixed (byte* signature = "@@:{_NSRange=QQ}\0"u8)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    private static bool AddHitTestMethod(nint type, ReadOnlySpan<byte> name,
        delegate* unmanaged[Cdecl]<nint, nint, CocoaMenuPoint, nint> callback)
    {
        fixed (byte* signature = "@@:{CGPoint=dd}\0"u8)
            return AddMethod(type, Selector(name), (nint)callback, signature) != 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ViewIsAccessibilityElement(nint receiver, nint selector) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ViewIsOpaque(nint receiver, nint selector) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ViewAccessibilityRole(nint receiver, nint selector)
    {
        try { return CreateString("AXGroup"); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ViewHitTest(nint receiver, nint selector, CocoaMenuPoint point) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ViewAccessibilityChildren(nint receiver, nint selector)
    {
        try
        {
            Trace("view.children enter");
            if (!s_registrations.TryGetValue(receiver, out var registration)) return 0;
            Refresh(registration, propertyRead: false);
            nint result = BuildChildArray(registration, parentId: null, parentElement: receiver);
            Trace("view.children exit");
            return result;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ViewAccessibilityHitTest(nint receiver, nint selector, CocoaMenuPoint point)
    {
        try
        {
            if (!s_registrations.TryGetValue(receiver, out var registration)) return 0;
            registration.ClientEnumerated = true;
            Refresh(registration, propertyRead: false);
            nint best = 0;
            double bestArea = double.MaxValue;
            foreach (var node in registration.Nodes.Values)
            {
                CocoaMenuRect frame = ToScreen(registration, node.Frame);
                if (!Contains(frame, point.X, point.Y)) continue;
                double area = frame.Width * frame.Height;
                if (area >= bestArea) continue;
                bestArea = area;
                best = EnsureElement(registration, node);
            }
            return best;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityAttributeNames(nint receiver, nint selector) =>
        AttributeNamesCore(receiver);

    private static nint AttributeNamesCore(nint receiver)
    {
        try
        {
            // AppKit's default attribute list omits BOOL getters added at runtime, so
            // clients never see AXFocused/AXEnabled. Append them to the role's list.
            var super = new ObjcSuper(receiver, ClassGetSuperclass(ObjectGetClass(receiver)));
            nint baseNames = MessageSuperObject(ref super, Selector("accessibilityAttributeNames\0"u8));
            nint names = Send(baseNames, "mutableCopy\0"u8);
            if (names == 0) return baseNames;
            AppendAttributeName(names, "AXFocused");
            AppendAttributeName(names, "AXEnabled");
            AppendAttributeName(names, "AXSelected");
            if (LookupNode(receiver) is { } expandNode && CocoaAccessibilityPolicy.IsExpandable(expandNode))
                AppendAttributeName(names, "AXExpanded");
            AppendAttributeName(names, "AXARIALive");
            if (LookupNode(receiver) is { } structureNode)
            {
                foreach (string structureName in CocoaAccessibilityPolicy.StructureAttributeNames(structureNode))
                    AppendAttributeName(names, structureName);
            }
            if (LookupNode(receiver) is { } titleNode &&
                s_bindings.TryGetValue(receiver, out var titleBinding) &&
                HasResolvedTitleUIElement(titleBinding.Registration, titleNode))
                AppendAttributeName(names, "AXTitleUIElement");
            _ = Send(names, "autorelease\0"u8);
            return names;
        }
        catch { return 0; }
    }

    private static void AppendAttributeName(nint names, string attribute)
    {
        nint value = CreateString(attribute);
        if (value == 0) return;
        if (MessageBoolArgument(names, Selector("containsObject:\0"u8), value) == 0)
            MessageVoidObject(names, Selector("addObject:\0"u8), value);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementAccessibilityEnabled(nint receiver, nint selector) =>
        EnabledCore(receiver);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityRole(nint receiver, nint selector)
    {
        try { return CreateString(LookupNode(receiver) is { } node ? RoleString(node.Role) : "AXGroup"); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityLabel(nint receiver, nint selector)
    {
        try { return CreateOptionalString(LookupNode(receiver)?.Label); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityTitle(nint receiver, nint selector)
    {
        try
        {
            var node = LookupNode(receiver);
            if (node is not { } value) return 0;
            return value.Role is CocoaAccessibilityRole.Button or CocoaAccessibilityRole.TextField
                or CocoaAccessibilityRole.CheckBox or CocoaAccessibilityRole.RadioButton
                or CocoaAccessibilityRole.ComboBox or CocoaAccessibilityRole.PopUpButton
                or CocoaAccessibilityRole.Slider
                ? CreateOptionalString(value.Label)
                : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityValue(nint receiver, nint selector)
    {
        try
        {
            if (LookupNode(receiver) is not { } node) return 0;
            if (CocoaAccessibilityPolicy.IsHeading(node))
                return SendInt(Class("NSNumber\0"u8), Selector("numberWithInt:\0"u8), node.HeadingLevel);
            return CreateOptionalString(CocoaAccessibilityPolicy.ValueString(node));
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityAttributeValue(nint receiver, nint selector, nint attribute)
    {
        try
        {
            if (attribute == 0) return 0;
            string? attributeName = StringFromNative(attribute);
            if (string.Equals(attributeName, "AXExpanded", StringComparison.Ordinal))
            {
                if (LookupNode(receiver) is not { } expandNode) return 0;
                return CocoaAccessibilityPolicy.ExpandedValue(expandNode) is { } expanded
                    ? SendBool(Class("NSNumber\0"u8), Selector("numberWithBool:\0"u8), expanded ? (byte)1 : (byte)0)
                    : 0;
            }
            if (string.Equals(attributeName, "AXTitleUIElement", StringComparison.Ordinal))
                return TitleUIElementCore(receiver);
            if (string.Equals(attributeName, "AXRows", StringComparison.Ordinal))
                return BuildChildElements(receiver, selectedOnly: false, rowsOnly: true);
            if (string.Equals(attributeName, "AXSelectedRows", StringComparison.Ordinal))
                return BuildChildElements(receiver, selectedOnly: true, rowsOnly: true);
            if (string.Equals(attributeName, "AXIndex", StringComparison.Ordinal) ||
                string.Equals(attributeName, "AXDisclosureLevel", StringComparison.Ordinal))
            {
                if (!s_bindings.TryGetValue(receiver, out var indexBinding)) return 0;
                Refresh(indexBinding.Registration, propertyRead: false);
                int number = attributeName == "AXIndex"
                    ? CocoaAccessibilityPolicy.RowIndex(indexBinding.NodeId,
                        indexBinding.Registration.Nodes, indexBinding.Registration.Children)
                    : CocoaAccessibilityPolicy.DisclosureLevel(indexBinding.NodeId, indexBinding.Registration.Nodes);
                return number < 0 ? 0 : SendInt(Class("NSNumber\0"u8), Selector("numberWithInt:\0"u8), number);
            }
            if (string.Equals(attributeName, "AXDisclosing", StringComparison.Ordinal))
            {
                if (LookupNode(receiver) is not { Role: CocoaAccessibilityRole.TreeItem } disclosingNode) return 0;
                return CocoaAccessibilityPolicy.ExpandedValue(disclosingNode) is { } disclosing
                    ? SendBool(Class("NSNumber\0"u8), Selector("numberWithBool:\0"u8), disclosing ? (byte)1 : (byte)0)
                    : 0;
            }
            if (string.Equals(attributeName, "AXARIALive", StringComparison.Ordinal))
            {
                if (LookupNode(receiver) is not { } node) return 0;
                return node.LiveSetting switch
                {
                    1 => CreateString("polite"),
                    2 => CreateString("assertive"),
                    _ => 0,
                };
            }
            var super = new ObjcSuper(receiver, ClassGetSuperclass(ObjectGetClass(receiver)));
            return MessageSuperObjectArgument(ref super, selector, attribute);
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityHelp(nint receiver, nint selector)
    {
        try { return CreateOptionalString(LookupNode(receiver)?.HelpText); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityTitleUIElement(nint receiver, nint selector) =>
        TitleUIElementCore(receiver);

    private static nint TitleUIElementCore(nint receiver)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            Refresh(binding.Registration);
            if (!binding.Registration.Nodes.TryGetValue(binding.NodeId, out var node) ||
                !HasResolvedTitleUIElement(binding.Registration, node)) return 0;
            return binding.Registration.Nodes.TryGetValue(node.LabelledBy!, out var label)
                ? EnsureElement(binding.Registration, label)
                : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityIdentifier(nint receiver, nint selector)
    {
        try
        {
            return s_bindings.TryGetValue(receiver, out var binding) ? CreateString(binding.NodeId) : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilitySubrole(nint receiver, nint selector)
    {
        try
        {
            if (LookupNode(receiver) is not { } node) return 0;
            return CocoaAccessibilityPolicy.SubroleString(node) is { } subrole ? CreateString(subrole) : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementPerformIncrement(nint receiver, nint selector) =>
        IncrementCore(receiver);

    private static byte IncrementCore(nint receiver)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            if (LookupNode(receiver) is not { } node || !CocoaAccessibilityPolicy.IsRangeRole(node))
                return 0;
            bool applied = binding.Registration.Source.TryIncrement(binding.NodeId);
            Trace($"increment {binding.NodeId} applied={applied}");
            return applied ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementPerformDecrement(nint receiver, nint selector) =>
        DecrementCore(receiver);

    private static byte DecrementCore(nint receiver)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            if (LookupNode(receiver) is not { } node || !CocoaAccessibilityPolicy.IsRangeRole(node))
                return 0;
            bool applied = binding.Registration.Source.TryDecrement(binding.NodeId);
            Trace($"decrement {binding.NodeId} applied={applied}");
            return applied ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ElementPerformAction(nint receiver, nint selector, nint action)
    {
        try
        {
            if (action == 0 || !s_bindings.TryGetValue(receiver, out _)) return;
            string? name = StringFromNative(action);
            if (LookupNode(receiver) is not { } node ||
                !CocoaAccessibilityPolicy.CanPerformAction(node, name)) return;
            switch (name)
            {
                case "AXPress":
                case "AXShowMenu":
                    _ = PressCore(receiver);
                    break;
                case "AXIncrement":
                    _ = IncrementCore(receiver);
                    break;
                case "AXDecrement":
                    _ = DecrementCore(receiver);
                    break;
                case "AXScrollToVisible":
                    _ = BringIntoViewCore(receiver);
                    break;
            }
        }
        catch
        {
            // Never unwind a managed exception through AppKit.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementPerformShowMenu(nint receiver, nint selector)
    {
        try
        {
            if (LookupNode(receiver) is not { } node ||
                !CocoaAccessibilityPolicy.IsShowMenu(node)) return 0;
            return PressCore(receiver);
        }
        catch
        {
            return 0;
        }
    }

    private static byte BringIntoViewCore(nint receiver)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            return binding.Registration.Source.TryBringIntoView(binding.NodeId) ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementIsSelectorAllowed(nint receiver, nint selector, nint candidate)
    {
        try
        {
            if (LookupNode(receiver) is not { } node) return 0;
            if (candidate == Selector("accessibilityPerformIncrement\0"u8) ||
                candidate == Selector("accessibilityPerformDecrement\0"u8))
                return CocoaAccessibilityPolicy.IsRangeRole(node) ? (byte)1 : (byte)0;
            if (candidate == Selector("accessibilityPerformPress\0"u8))
                return CocoaAccessibilityPolicy.IsPressable(node) ? (byte)1 : (byte)0;
            if (candidate == Selector("accessibilityPerformShowMenu\0"u8))
                return CocoaAccessibilityPolicy.IsShowMenu(node) ? (byte)1 : (byte)0;
            // AXScrollToVisible remains available on every published element.
            if (candidate == Selector("accessibilityPerformAction:\0"u8))
                return 1;
            if (candidate == Selector("setAccessibilityFocused:\0"u8))
                return node.IsFocusable ? (byte)1 : (byte)0;
            if (candidate == Selector("setAccessibilityValue:\0"u8))
                return CocoaAccessibilityPolicy.IsValueSettable(node) ? (byte)1 : (byte)0;
            if (candidate == Selector("setAccessibilityExpanded:\0"u8))
                return CocoaAccessibilityPolicy.IsExpandable(node) ? (byte)1 : (byte)0;
            if (candidate == Selector("accessibilityTitleUIElement\0"u8))
                return s_bindings.TryGetValue(receiver, out var titleBinding) &&
                       HasResolvedTitleUIElement(titleBinding.Registration, node)
                    ? (byte)1
                    : (byte)0;
            var super = new ObjcSuper(receiver, ClassGetSuperclass(ObjectGetClass(receiver)));
            return MessageSuperBoolArgument(ref super, selector, candidate);
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementIsAccessibilityExpanded(nint receiver, nint selector)
    {
        try
        {
            return LookupNode(receiver) is { } node &&
                CocoaAccessibilityPolicy.IsExpandable(node) &&
                node.IsExpanded == true
                ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementSetAccessibilityExpanded(nint receiver, nint selector, byte value)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            if (LookupNode(receiver) is not { } node ||
                !CocoaAccessibilityPolicy.IsExpandable(node)) return 0;
            return binding.Registration.Source.TrySetExpanded(binding.NodeId, value != 0)
                ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementIsAccessibilitySelected(nint receiver, nint selector) =>
        SelectedCore(receiver);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementSetAccessibilitySelected(nint receiver, nint selector, byte value)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            bool applied = binding.Registration.Source.TrySetSelected(binding.NodeId, value != 0);
            Trace($"select {binding.NodeId}={value != 0} applied={applied}");
            return applied ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    private static byte SelectedCore(nint receiver)
    {
        try { return LookupNode(receiver) is { IsSelected: true } ? (byte)1 : (byte)0; }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilitySelectedChildren(nint receiver, nint selector) =>
        BuildChildElements(receiver, selectedOnly: true);

    // Rows are the row-role children only; header buttons and other chrome are not rows.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityRows(nint receiver, nint selector) =>
        BuildChildElements(receiver, selectedOnly: false, rowsOnly: true);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilitySelectedRows(nint receiver, nint selector) =>
        BuildChildElements(receiver, selectedOnly: true, rowsOnly: true);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityIndex(nint receiver, nint selector)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            Refresh(binding.Registration, propertyRead: false);
            int index = CocoaAccessibilityPolicy.RowIndex(binding.NodeId,
                binding.Registration.Nodes, binding.Registration.Children);
            // NSNotFound when the row's siblings are unavailable, never a bogus index 0.
            return index < 0 ? nint.MaxValue : index;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityDisclosureLevel(nint receiver, nint selector)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            Refresh(binding.Registration, propertyRead: false);
            return CocoaAccessibilityPolicy.DisclosureLevel(binding.NodeId, binding.Registration.Nodes);
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityCells(nint receiver, nint selector) =>
        BuildChildElements(receiver, selectedOnly: false);

    private static nint BuildChildElements(nint receiver, bool selectedOnly, bool rowsOnly = false)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return CreateEmptyArray();
            Refresh(binding.Registration, propertyRead: false);
            return BuildChildArray(binding.Registration, binding.NodeId, receiver, selectedOnly, rowsOnly);
        }
        catch { return CreateEmptyArray(); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementIsAccessibilityFocused(nint receiver, nint selector) =>
        FocusedCore(receiver);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementIsAccessibilityEnabled(nint receiver, nint selector) =>
        EnabledCore(receiver);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementAccessibilityFocused(nint receiver, nint selector) =>
        FocusedCore(receiver);

    private static byte FocusedCore(nint receiver)
    {
        try { return LookupNode(receiver) is { IsFocused: true } ? (byte)1 : (byte)0; }
        catch { return 0; }
    }

    private static byte EnabledCore(nint receiver)
    {
        try { return LookupNode(receiver) is { Enabled: true } ? (byte)1 : (byte)0; }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementSetAccessibilityFocused(nint receiver, nint selector, byte value)
    {
        try
        {
            if (value == 0 || !s_bindings.TryGetValue(receiver, out var binding)) return 0;
            return binding.Registration.Source.TryRequestFocus(binding.NodeId) ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ElementSetAccessibilityValue(nint receiver, nint selector, nint value)
    {
        try
        {
            if (value == 0 || !s_bindings.TryGetValue(receiver, out var binding)) return;
            if (LookupNode(receiver) is not { } node ||
                !CocoaAccessibilityPolicy.IsValueSettable(node)) return;
            string? text = StringFromNative(value);
            bool applied = text != null && binding.Registration.Source.TrySetValue(binding.NodeId, text);
            Trace($"setAccessibilityValue '{text}' applied={applied}");
        }
        catch
        {
            // Never unwind a managed exception through AppKit.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementIsAttributeSettable(nint receiver, nint selector, nint attribute)
    {
        try
        {
            if (attribute == 0 || !s_bindings.TryGetValue(receiver, out var binding)) return 0;
            if (LookupNode(receiver) is not { } node) return 0;
            string? name = StringFromNative(attribute);
            if (name == "AXValue")
                return CocoaAccessibilityPolicy.IsValueSettable(node) ? (byte)1 : (byte)0;
            if (name == "AXFocused") return node.IsFocusable ? (byte)1 : (byte)0;
            if (name == "AXExpanded") return CocoaAccessibilityPolicy.IsExpandable(node) ? (byte)1 : (byte)0;
            return 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ElementSetValueForAttribute(nint receiver, nint selector, nint value, nint attribute)
    {
        Trace($"set value for attribute {StringFromNative(attribute)}");
        try
        {
            if (value == 0 || attribute == 0 || !s_bindings.TryGetValue(receiver, out var binding)) return;
            if (LookupNode(receiver) is not { } setNode) return;
            string? attributeName = StringFromNative(attribute);
            if (string.Equals(attributeName, "AXExpanded", StringComparison.Ordinal))
            {
                if (!CocoaAccessibilityPolicy.IsExpandable(setNode)) return;
                if (!IsKindOfClass(value, "NSNumber")) return;
                bool expanded = MessageBool(value, Selector("boolValue\0"u8)) != 0;
                _ = binding.Registration.Source.TrySetExpanded(binding.NodeId, expanded);
                return;
            }
            if (!CocoaAccessibilityPolicy.IsValueSettable(setNode)) return;
            if (!string.Equals(attributeName, "AXValue", StringComparison.Ordinal)) return;
            string? text = StringFromNative(value);
            if (text != null) binding.Registration.Source.TrySetValue(binding.NodeId, text);
        }
        catch
        {
            // Never unwind a managed exception through AppKit.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityNumberOfCharacters(nint receiver, nint selector)
    {
        try
        {
            if (LookupNode(receiver) is not { } node || node.IsSecure) return 0;
            return node.Value?.Length ?? 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static CocoaRange ElementAccessibilitySelectedTextRange(nint receiver, nint selector)
    {
        try
        {
            if (LookupNode(receiver) is not { SelectionStart: >= 0, IsSecure: false } node) return default;
            return new CocoaRange((nuint)node.SelectionStart, (nuint)Math.Max(0, node.SelectionLength));
        }
        catch { return default; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityStringForRange(nint receiver, nint selector, CocoaRange range)
    {
        try
        {
            if (LookupNode(receiver) is not { } node || node.IsSecure) return CreateString(string.Empty);
            string? text = node.Value;
            if (text == null) return 0;
            ulong start = range.Location;
            if (start >= (ulong)text.Length) return CreateString(string.Empty);
            int length = (int)Math.Min(range.Length, (ulong)(text.Length - (int)start));
            return CreateString(text.Substring((int)start, length));
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ElementPerformPress(nint receiver, nint selector) => PressCore(receiver);

    private static byte PressCore(nint receiver)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            if (LookupNode(receiver) is not { } node || !CocoaAccessibilityPolicy.IsPressable(node))
                return 0;
            bool applied = binding.Registration.Source.PerformPress(binding.NodeId);
            Trace($"press {binding.NodeId} applied={applied}");
            return applied ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementActionNames(nint receiver, nint selector)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            Refresh(binding.Registration);
            if (!binding.Registration.Nodes.TryGetValue(binding.NodeId, out var node))
                return CreateEmptyArray();
            return CreateStringArray(ActionNames(node));
        }
        catch
        {
            return 0;
        }
    }

    internal static string[] ActionNames(in CocoaAccessibilityNode node)
    {
        var actions = new List<string>();
        if (CocoaAccessibilityPolicy.IsPressable(node)) actions.Add("AXPress");
        if (CocoaAccessibilityPolicy.IsShowMenu(node)) actions.Add("AXShowMenu");
        if (CocoaAccessibilityPolicy.IsRangeRole(node))
        {
            actions.Add("AXIncrement");
            actions.Add("AXDecrement");
        }
        actions.Add("AXScrollToVisible");
        return actions.ToArray();
    }

    /// <summary>Test seam: whether the runtime element class implements a selector.</summary>
    internal static bool ElementRespondsToForTest(string selectorName)
    {
        if (!OperatingSystem.IsMacOS()) return false;
        NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _);
        if (!EnsureClasses()) return false;
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(selectorName + "\0");
        fixed (byte* pointer = utf8)
            return class_getInstanceMethod(s_elementClass, Selector(new ReadOnlySpan<byte>(pointer, utf8.Length))) != 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ElementAccessibilityChildren(nint receiver, nint selector)
    {
        try
        {
            if (!s_bindings.TryGetValue(receiver, out var binding)) return 0;
            Trace($"element.children enter {binding.NodeId}");
            Refresh(binding.Registration, propertyRead: false);
            nint result = BuildChildArray(binding.Registration, binding.NodeId, receiver);
            Trace($"element.children exit {binding.NodeId}");
            return result;
        }
        catch
        {
            return 0;
        }
    }

    internal static bool IsSnapshotFresh(bool valid, long revision, long cachedRevision,
        long builtAt, long now, bool propertyRead, bool force = false)
    {
        if (force || !valid || revision != cachedRevision) return false;
        // Property-only changes may not raise a subscribed event, so property reads
        // rebuild at most once per 250 ms. Structural reads (children/hit test) stay
        // revision-driven to avoid rebuilding the graph on every tree walk.
        if (!propertyRead) return true;
        // Guard a non-monotonic/restarted clock: treat it as stale, never fresh.
        return now >= builtAt && now - builtAt < 250;
    }

    internal static void Refresh(Registration registration, bool propertyRead = true, bool force = false)
    {
        long revision = registration.Source.Revision;
        if (IsSnapshotFresh(registration.SnapshotValid, revision, registration.Revision,
                registration.BuiltAtMilliseconds, Environment.TickCount64, propertyRead, force))
            return;

        IReadOnlyList<CocoaAccessibilityNode> nodes = registration.Source.CreateNodes();
        registration.Nodes.Clear();
        registration.Children.Clear();
        if (nodes != null)
        {
            foreach (var node in nodes)
            {
                if (string.IsNullOrEmpty(node.Id) || registration.Nodes.ContainsKey(node.Id)) continue;
                registration.Nodes[node.Id] = node;
                string key = node.ParentId ?? string.Empty;
                if (!registration.Children.TryGetValue(key, out var siblings))
                {
                    siblings = new List<string>();
                    registration.Children[key] = siblings;
                }
                siblings.Add(node.Id);
            }
        }

        List<string>? stale = null;
        foreach (string id in registration.Elements.Keys)
        {
            if (registration.Nodes.ContainsKey(id)) continue;
            (stale ??= new List<string>()).Add(id);
        }
        if (stale != null)
        {
            foreach (string id in stale)
            {
                nint element = registration.Elements[id];
                registration.Elements.Remove(id);
                s_bindings.Remove(element);
                // The refresh may be running inside this element's own callback;
                // defer the ownership release until the pool drains.
                MessageVoid(element, Selector("autorelease\0"u8));
            }
        }

        registration.Revision = revision;
        registration.BuiltAtMilliseconds = Environment.TickCount64;
        registration.SnapshotValid = true;
    }

    private static nint BuildChildArray(Registration registration, string? parentId, nint parentElement,
        bool selectedOnly = false, bool rowsOnly = false)
    {
        registration.ClientEnumerated = true;
        nint array = CreateEmptyArray();
        string key = parentId ?? string.Empty;
        if (rowsOnly)
        {
            foreach (string rowId in CocoaAccessibilityPolicy.RowIds(
                         key, registration.Nodes, registration.Children, selectedOnly))
            {
                if (!registration.Nodes.TryGetValue(rowId, out var rowNode)) continue;
                nint rowElement = EnsureElement(registration, rowNode);
                if (rowElement != 0)
                    MessageVoidObject(array, Selector("addObject:\0"u8), rowElement);
            }
            return array;
        }
        if (!registration.Children.TryGetValue(key, out var children)) return array;
        foreach (string id in children)
        {
            if (!registration.Nodes.TryGetValue(id, out var node)) continue;
            if (!CocoaAccessibilityPolicy.IncludeChild(node, selectedOnly, rowsOnly)) continue;
            nint element = EnsureElement(registration, node);
            if (element == 0) continue;
            MessageVoidObject(array, Selector("addObject:\0"u8), element);
        }
        return array;
    }

    private static CocoaAccessibilityNode? LookupNode(nint element)
    {
        if (!s_bindings.TryGetValue(element, out var binding)) return null;
        binding.Registration.ClientEnumerated = true;
        Trace($"lookup enter {binding.NodeId}");
        Refresh(binding.Registration);
        Trace($"lookup exit {binding.NodeId}");
        return binding.Registration.Nodes.TryGetValue(binding.NodeId, out var node) ? node : null;
    }

    private static nint EnsureElement(Registration registration, CocoaAccessibilityNode node, int depth = 0)
    {
        if (depth > 64) return 0;
        if (registration.Elements.TryGetValue(node.Id, out nint existing))
        {
            ApplyElement(registration, existing, node, depth);
            return existing;
        }

        nint element = Send(Send(s_elementClass, "alloc\0"u8), "init\0"u8);
        if (element == 0) return 0;
        registration.Elements[node.Id] = element;
        s_bindings[element] = new ElementBinding(registration, node.Id);
        ApplyElement(registration, element, node, depth);
        return element;
    }

    private static void ApplyElement(Registration registration, nint element, CocoaAccessibilityNode node,
        int depth)
    {
        nint parent = 0;
        if (!string.IsNullOrEmpty(node.ParentId) &&
            registration.Nodes.TryGetValue(node.ParentId, out var parentNode))
            parent = EnsureElement(registration, parentNode, depth + 1);
        if (parent == 0) parent = registration.Overlay;
        MessageVoidObject(element, Selector("setAccessibilityParent:\0"u8), parent);

        CocoaMenuRect frame = ToScreen(registration, node.Frame);
        MessageVoidRect(element, Selector("setAccessibilityFrame:\0"u8), frame);
    }

    private static CocoaMenuRect ToScreen(Registration registration, CocoaAccessibilityFrame frame)
    {
        CocoaMenuRect bounds = ReadRectangle(registration.Overlay, "bounds\0"u8);
        double localY = bounds.Height - frame.Y - frame.Height;
        var local = new CocoaMenuRect(frame.X, localY, frame.Width, frame.Height);
        CocoaMenuRect inWindow = ConvertRectToView(registration.Overlay, local, 0);
        return ConvertRectToScreen(registration.Window, inWindow);
    }

    private static string RoleString(CocoaAccessibilityRole role) => role switch
    {
        CocoaAccessibilityRole.Group => "AXGroup",
        CocoaAccessibilityRole.Button => "AXButton",
        CocoaAccessibilityRole.StaticText => "AXStaticText",
        CocoaAccessibilityRole.TextField => "AXTextField",
        CocoaAccessibilityRole.CheckBox => "AXCheckBox",
        CocoaAccessibilityRole.RadioButton => "AXRadioButton",
        CocoaAccessibilityRole.ComboBox => "AXComboBox",
        CocoaAccessibilityRole.List => "AXList",
        CocoaAccessibilityRole.ListItem => "AXRow",
        CocoaAccessibilityRole.Slider => "AXSlider",
        CocoaAccessibilityRole.ScrollBar => "AXScrollBar",
        CocoaAccessibilityRole.MenuItem => "AXMenuItem",
        CocoaAccessibilityRole.Link => "AXLink",
        CocoaAccessibilityRole.Image => "AXImage",
        CocoaAccessibilityRole.ProgressBar => "AXProgressIndicator",
        CocoaAccessibilityRole.TabGroup => "AXTabGroup",
        CocoaAccessibilityRole.TabItem => "AXRadioButton",
        CocoaAccessibilityRole.Tree => "AXOutline",
        CocoaAccessibilityRole.TreeItem => "AXRow",
        CocoaAccessibilityRole.Table => "AXTable",
        CocoaAccessibilityRole.Cell => "AXCell",
        CocoaAccessibilityRole.ScrollArea => "AXScrollArea",
        CocoaAccessibilityRole.DisclosureTriangle => "AXDisclosureTriangle",
        CocoaAccessibilityRole.Header => "AXHeading",
        CocoaAccessibilityRole.Popover => "AXPopover",
        CocoaAccessibilityRole.Handle => "AXHandle",
        CocoaAccessibilityRole.Incrementor => "AXIncrementor",
        CocoaAccessibilityRole.PopUpButton => "AXPopUpButton",
        CocoaAccessibilityRole.Grid => "AXGrid",
        CocoaAccessibilityRole.Toolbar => "AXToolbar",
        CocoaAccessibilityRole.StatusBar => "AXGroup",
        CocoaAccessibilityRole.TitleBar => "AXGroup",
        CocoaAccessibilityRole.MenuBar => "AXMenuBar",
        CocoaAccessibilityRole.Menu => "AXMenu",
        _ => "AXGroup",
    };

    private static bool Contains(CocoaMenuRect frame, double x, double y) =>
        x >= frame.X && x < frame.X + frame.Width && y >= frame.Y && y < frame.Y + frame.Height;

    private static bool IsKindOfClass(nint instance, string className) =>
        instance != 0 && MessageBoolArgument(instance, Selector("isKindOfClass:\0"u8),
            CreateClassName(className)) != 0;

    private static nint CreateClassName(string className)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(className + "\0");
        fixed (byte* value = utf8) return objc_getClass(value);
    }

    private static string? StringFromNative(nint native)
    {
        if (native == 0) return null;
        // AX may pass an NSNumber (range values) or other object; never message
        // UTF8String on anything that is not an NSString.
        if (MessageBoolArgument(native, Selector("isKindOfClass:\0"u8), Class("NSString\0"u8)) == 0)
            return null;
        nint utf8 = MessageCString(native, Selector("UTF8String\0"u8));
        return utf8 == 0 ? null : Marshal.PtrToStringUTF8(utf8);
    }

    private static nint CreateOptionalString(string? value) => value == null ? 0 : CreateString(value);

    private static nint CreateString(string value)
    {
        // AppKit requires a NUL-terminated C string; an empty array would also
        // pin to a null pointer and raise inside stringWithUTF8String:.
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* buffer = utf8)
            return SendString(Class("NSString\0"u8), Selector("stringWithUTF8String:\0"u8), buffer);
    }

    private static nint CreateEmptyArray() => Send(Class("NSMutableArray\0"u8), "array\0"u8);

    private static nint CreateStringArray(params string[] values)
    {
        nint array = CreateEmptyArray();
        foreach (string value in values)
        {
            nint item = CreateString(value);
            if (item != 0) MessageVoidObject(array, Selector("addObject:\0"u8), item);
        }
        return array;
    }

    private static bool IsLiveApplicationWindow(nint window)
    {
        try
        {
            nint applicationClass = Class("NSApplication\0"u8);
            if (applicationClass == 0) return false;
            nint application = Send(applicationClass, "sharedApplication\0"u8);
            return application != 0 && IsApplicationWindow(application, window);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsApplicationWindow(nint application, nint window)
    {
        if (window == 0) return false;
        nint windows = Send(application, "windows\0"u8);
        return windows != 0 &&
            MessageIntegerObject(windows, Selector("indexOfObjectIdenticalTo:\0"u8), window) != nint.MaxValue;
    }

    private static CocoaMenuRect ReadRectangle(nint receiver, ReadOnlySpan<byte> name)
    {
        nint selector = Selector(name);
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return MessageRect(receiver, selector);
        MessageRectStret(out CocoaMenuRect result, receiver, selector);
        return result;
    }

    private static CocoaMenuRect ConvertRectToView(nint view, CocoaMenuRect rect, nint targetView)
    {
        nint selector = Selector("convertRect:toView:\0"u8);
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return MessageRectRectObject(view, selector, rect, targetView);
        MessageRectRectObjectStret(out CocoaMenuRect result, view, selector, rect, targetView);
        return result;
    }

    private static CocoaMenuRect ConvertRectToScreen(nint window, CocoaMenuRect rect)
    {
        nint selector = Selector("convertRectToScreen:\0"u8);
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return MessageRectRect(window, selector, rect);
        MessageRectRectStret(out CocoaMenuRect result, window, selector, rect);
        return result;
    }

    private static nint Class(ReadOnlySpan<byte> value)
    { fixed (byte* pointer = value) return objc_getClass(pointer); }
    private static nint Selector(ReadOnlySpan<byte> value)
    { fixed (byte* pointer = value) return sel_registerName(pointer); }
    private static nint Send(nint receiver, ReadOnlySpan<byte> selector) => MessageObject(receiver, Selector(selector));
    private static void Release(nint value)
    { if (value != 0) MessageVoid(value, Selector("release\0"u8)); }

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int pthread_main_np();
    // AppKit is resolved at run time, not through [LibraryImport]: the iOS and Mac Catalyst linkers turn every static import of
    // /System/Library/Frameworks/X.framework into "-framework X", and AppKit does not exist in the iOS SDK, so an app that only
    // references this assembly would fail to link.
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private static nint s_postNotification;
    private static nint s_postNotificationWithUserInfo;

    private static nint AppKitExport(ref nint cache, string name)
    {
        if (cache == 0 && NativeLibrary.TryLoad(AppKit, out nint appKit) && NativeLibrary.TryGetExport(appKit, name, out nint export))
            cache = export;
        return cache;
    }

    private static void PostAccessibilityNotification(nint element, nint notification)
    {
        nint function = AppKitExport(ref s_postNotification, "NSAccessibilityPostNotification");
        if (function != 0)
            ((delegate* unmanaged[Cdecl]<nint, nint, void>)function)(element, notification);
    }

    private static void PostAccessibilityNotificationWithUserInfo(nint element, nint notification, nint userInfo)
    {
        nint function = AppKitExport(ref s_postNotificationWithUserInfo, "NSAccessibilityPostNotificationWithUserInfo");
        if (function != 0)
            ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)function)(element, notification, userInfo);
    }
    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint objc_getClass(byte* name);
    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint sel_registerName(byte* name);
    [LibraryImport(ObjC, EntryPoint = "objc_allocateClassPair")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint AllocateClassPair(nint parent, byte* name, nuint extraBytes);
    [LibraryImport(ObjC, EntryPoint = "objc_disposeClassPair")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void DisposeClassPair(nint type);
    [LibraryImport(ObjC, EntryPoint = "objc_registerClassPair")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void RegisterClassPair(nint type);
    [LibraryImport(ObjC, EntryPoint = "class_addMethod")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte AddMethod(nint type, nint selector, nint callback, byte* signature);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageObject(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSendSuper")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageSuperObject(ref ObjcSuper super, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSendSuper")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte MessageSuperBoolArgument(ref ObjcSuper super, nint selector, nint argument);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte MessageBoolArgument(nint receiver, nint selector, nint argument);
    [LibraryImport(ObjC, EntryPoint = "object_getClass")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint ObjectGetClass(nint instance);
    [LibraryImport(ObjC)]
    private static partial nint class_getInstanceMethod(nint cls, nint selector);
    [LibraryImport(ObjC, EntryPoint = "class_getSuperclass")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint ClassGetSuperclass(nint type);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageCString(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendInt(nint receiver, nint selector, int value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendBool(nint receiver, nint selector, byte value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte MessageBool(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageIntegerObject(nint receiver, nint selector, nint argument);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoid(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoidObject(nint receiver, nint selector, nint argument);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoidObjectObject(nint receiver, nint selector, nint first, nint second);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSendSuper")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageSuperObjectArgument(ref ObjcSuper super, nint selector, nint argument);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoidUnsigned(nint receiver, nint selector, nuint value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoidRect(nint receiver, nint selector, CocoaMenuRect rect);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendRect(nint receiver, nint selector, CocoaMenuRect rect);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendString(nint receiver, nint selector, byte* value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial CocoaMenuRect MessageRect(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageRectStret(out CocoaMenuRect result, nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial CocoaMenuRect MessageRectRect(nint receiver, nint selector, CocoaMenuRect rect);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageRectRectStret(out CocoaMenuRect result, nint receiver, nint selector, CocoaMenuRect rect);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial CocoaMenuRect MessageRectRectObject(nint receiver, nint selector, CocoaMenuRect rect, nint view);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageRectRectObjectStret(out CocoaMenuRect result, nint receiver, nint selector, CocoaMenuRect rect, nint view);
}
