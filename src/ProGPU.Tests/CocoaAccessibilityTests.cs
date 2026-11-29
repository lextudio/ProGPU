using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class CocoaAccessibilityTests
{
    [Fact]
    public void PublicSurfaceRejectsInvalidWindow()
    {
        NativeWindowHandle handle = NativeWindowHandle.Empty;

        Assert.False(CocoaAccessibility.TryAttach(handle, new EmptySource()));
        Assert.False(CocoaAccessibility.Detach(handle));
        Assert.False(CocoaAccessibility.Notify(handle, "element",
            CocoaAccessibilityNotification.ValueChanged));
    }

    [Fact]
    public void EligibilityIsolatesThreadAndWindowGates()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var valid = new NativeWindowHandle(NativeWindowKind.Cocoa, 1, 0, "NSWindow");

        Assert.True(CocoaNativeAccessibility.IsEligible(valid, isMainThread: true));
        Assert.False(CocoaNativeAccessibility.IsEligible(valid, isMainThread: false));
        Assert.False(CocoaNativeAccessibility.IsEligible(NativeWindowHandle.Empty, isMainThread: true));
    }

    [Fact]
    public void AttachRejectsOffMainThreadCalls()
    {
        var handle = new NativeWindowHandle(NativeWindowKind.Cocoa, 1, 0, "NSWindow");
        bool attached = true;
        var thread = new Thread(() => attached = CocoaAccessibility.TryAttach(handle, new EmptySource()));
        thread.Start();
        thread.Join();

        Assert.False(attached);
    }

    [Fact]
    public void PressIsGatedByRoleAndEnabledState()
    {
        Assert.True(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.Button)));
        Assert.True(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.DisclosureTriangle)));
        Assert.True(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.PopUpButton)));
        Assert.False(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.Group)));
        Assert.False(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.StaticText)));
        Assert.False(CocoaAccessibilityPolicy.IsPressable(
            Node(CocoaAccessibilityRole.Button, enabled: false)));
    }

    [Fact]
    public void RangeRolesAndValueSettabilityAreRoleAccurate()
    {
        Assert.True(CocoaAccessibilityPolicy.IsRangeRole(Node(CocoaAccessibilityRole.Slider)));
        Assert.False(CocoaAccessibilityPolicy.IsRangeRole(Node(CocoaAccessibilityRole.Button)));
        Assert.False(CocoaAccessibilityPolicy.IsRangeRole(
            Node(CocoaAccessibilityRole.Slider, enabled: false)));

        Assert.True(CocoaAccessibilityPolicy.IsValueSettable(Node(CocoaAccessibilityRole.TextField)));
        Assert.True(CocoaAccessibilityPolicy.IsValueSettable(Node(CocoaAccessibilityRole.ComboBox)));
        Assert.False(CocoaAccessibilityPolicy.IsValueSettable(
            Node(CocoaAccessibilityRole.TextField, enabled: false)));
        Assert.False(CocoaAccessibilityPolicy.IsValueSettable(
            Node(CocoaAccessibilityRole.ComboBox, enabled: false)));
        Assert.False(CocoaAccessibilityPolicy.IsValueSettable(Node(CocoaAccessibilityRole.StaticText)));
        Assert.False(CocoaAccessibilityPolicy.IsValueSettable(
            Node(CocoaAccessibilityRole.TextField, secure: true)));
    }

    [Fact]
    public void ActionDispatchSharesTheCapabilityPolicy()
    {
        Assert.True(CocoaAccessibilityPolicy.CanPerformAction(
            Node(CocoaAccessibilityRole.Button), "AXPress"));
        Assert.False(CocoaAccessibilityPolicy.CanPerformAction(
            Node(CocoaAccessibilityRole.Button, enabled: false), "AXPress"));
        Assert.False(CocoaAccessibilityPolicy.CanPerformAction(
            Node(CocoaAccessibilityRole.StaticText), "AXPress"));
        Assert.False(CocoaAccessibilityPolicy.CanPerformAction(
            Node(CocoaAccessibilityRole.Button), "AXIncrement"));

        Assert.True(CocoaAccessibilityPolicy.CanPerformAction(
            Node(CocoaAccessibilityRole.Slider), "AXIncrement"));
        Assert.True(CocoaAccessibilityPolicy.CanPerformAction(
            Node(CocoaAccessibilityRole.Slider), "AXDecrement"));
        Assert.False(CocoaAccessibilityPolicy.CanPerformAction(
            Node(CocoaAccessibilityRole.Slider, enabled: false), "AXIncrement"));

        Assert.True(CocoaAccessibilityPolicy.CanPerformAction(
            Node(CocoaAccessibilityRole.StaticText), "AXScrollToVisible"));
        Assert.False(CocoaAccessibilityPolicy.CanPerformAction(
            Node(CocoaAccessibilityRole.Button), "AXUnknownAction"));
    }

    [Fact]
    public void ExpandedStateIsOnlyAdvertisedForExpandableNodes()
    {
        Assert.True(CocoaAccessibilityPolicy.IsExpandable(
            Node(CocoaAccessibilityRole.DisclosureTriangle, expanded: false)));
        Assert.True(CocoaAccessibilityPolicy.IsExpandable(
            Node(CocoaAccessibilityRole.TreeItem, expanded: true)));
        Assert.False(CocoaAccessibilityPolicy.IsExpandable(
            Node(CocoaAccessibilityRole.TextField)));
        Assert.False(CocoaAccessibilityPolicy.IsExpandable(
            Node(CocoaAccessibilityRole.Group)));
        Assert.False(CocoaAccessibilityPolicy.IsExpandable(
            Node(CocoaAccessibilityRole.DisclosureTriangle, enabled: false, expanded: false)));

        Assert.Null(CocoaAccessibilityPolicy.ExpandedValue(
            Node(CocoaAccessibilityRole.TextField)));
        Assert.False(CocoaAccessibilityPolicy.ExpandedValue(
            Node(CocoaAccessibilityRole.DisclosureTriangle, expanded: false)));
        Assert.True(CocoaAccessibilityPolicy.ExpandedValue(
            Node(CocoaAccessibilityRole.TreeItem, expanded: true)));
    }

    [Fact]
    public void SecureValuesAreRedactedAndHeadingsCarryLevels()
    {
        var secure = Node(CocoaAccessibilityRole.TextField, value: "secret", secure: true);
        Assert.Equal(string.Empty, CocoaAccessibilityPolicy.ValueString(secure));

        var heading = Node(CocoaAccessibilityRole.Header, headingLevel: 2);
        Assert.True(CocoaAccessibilityPolicy.IsHeading(heading));
        Assert.False(CocoaAccessibilityPolicy.IsHeading(Node(CocoaAccessibilityRole.StaticText, headingLevel: 2)));

        var text = Node(CocoaAccessibilityRole.TextField, value: "hello");
        Assert.Equal("hello", CocoaAccessibilityPolicy.ValueString(text));
    }

    private static CocoaAccessibilityNode Node(CocoaAccessibilityRole role, bool enabled = true,
        string? value = null, bool secure = false, int headingLevel = 0, bool? expanded = null) =>
        new("id", null, role, "label", value, default, enabled, secure,
            SelectionStart: -1, SelectionLength: 0, IsFocused: false, IsSelected: false,
            HelpText: null, HeadingLevel: headingLevel, LiveSetting: 0, IsFocusable: false,
            IsExpanded: expanded);

    private sealed class EmptySource : ICocoaAccessibilitySource
    {
        public long Revision => 0;

        public IReadOnlyList<CocoaAccessibilityNode> CreateNodes() => [];

        public bool PerformPress(string id) => false;
    }
}
