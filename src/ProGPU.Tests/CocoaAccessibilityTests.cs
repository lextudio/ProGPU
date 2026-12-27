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
    public void UnregisteredNonZeroHandleIsRejectedWithoutThrowing()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var handle = new NativeWindowHandle(NativeWindowKind.Cocoa, 1, 0, "NSWindow");

        Assert.False(CocoaAccessibility.Detach(handle));
        Assert.False(CocoaAccessibility.Notify(handle, "element",
            CocoaAccessibilityNotification.ValueChanged));
    }

    [Fact]
    public void ClientEnumeratedFlagSurvivesARefreshThatPublishesNoNodes()
    {
        var registration = new CocoaNativeAccessibility.Registration(0, 0, new EmptySource())
        {
            ClientEnumerated = true,
        };

        CocoaNativeAccessibility.Refresh(registration, force: true);

        Assert.True(registration.ClientEnumerated);
        Assert.Empty(registration.Nodes);
    }

    [Fact]
    public void LayoutChangedUsesChildrenOrTarget()
    {
        var registration = new CocoaNativeAccessibility.Registration(0, 0, new EmptySource());
        registration.Children["ax1"] = ["ax2", "ax3"];
        Assert.Equal(["ax2", "ax3"],
            CocoaNativeAccessibility.LayoutChangedElementIds(registration, "ax1"));
        Assert.Equal(["ax9"],
            CocoaNativeAccessibility.LayoutChangedElementIds(registration, "ax9"));
    }

    [Fact]
    public void MenuRoleMapsToAppKitMenu()
    {
        Assert.Equal("AXMenu", CocoaNativeAccessibility.RoleStringForTest(
            CocoaAccessibilityRole.Menu));
    }

    [Fact]
    public void TitleChangedMapsToAppKitNotification()
    {
        Assert.Equal("AXTitleChanged", CocoaNativeAccessibility.NotificationNameForTest(
            CocoaAccessibilityNotification.TitleChanged));
    }

    [Fact]
    public void TitleUIElementAttributeIsGatedByReceivableResolution()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Assert.True(CocoaNativeAccessibility.ElementRespondsToForTest("accessibilityPerformPress"));
        var source = new NodeSource();
        var node = Node(CocoaAccessibilityRole.Button) with { Id = "ax1", LabelledBy = "ax2" };
        source.Add(node);
        var registration = new CocoaNativeAccessibility.Registration(0, 0, source);
        nint element = CocoaNativeAccessibility.EnsureElementForTest(registration, node);
        Assert.NotEqual(0, element);
        Assert.False(CocoaNativeAccessibility.AttributeNamesContainForTest(element, "AXTitleUIElement"));
        Assert.Equal(0, CocoaNativeAccessibility.TitleUIElementForTest(element));

        source.Add(Node(CocoaAccessibilityRole.StaticText) with { Id = "ax2" });
        Assert.True(CocoaNativeAccessibility.AttributeNamesContainForTest(element, "AXTitleUIElement"));
        Assert.NotEqual(0, CocoaNativeAccessibility.TitleUIElementForTest(element));

        // A mutual pair must not advertise a cyclic title relation.
        source.Replace(Node(CocoaAccessibilityRole.StaticText) with { Id = "ax2", LabelledBy = "ax1" });
        Assert.False(CocoaNativeAccessibility.AttributeNamesContainForTest(element, "AXTitleUIElement"));
        Assert.Equal(0, CocoaNativeAccessibility.TitleUIElementForTest(element));
    }

    [Fact]
    public void TitleUIElementPredicateRejectsEmptyAndSelfReferences()
    {
        Assert.False(CocoaNativeAccessibility.HasTitleUIElement(Node(CocoaAccessibilityRole.Button)));
        var self = Node(CocoaAccessibilityRole.Button) with { LabelledBy = "id" };
        Assert.False(CocoaNativeAccessibility.HasTitleUIElement(self));
        var label = Node(CocoaAccessibilityRole.Button) with { LabelledBy = "ax9" };
        Assert.True(CocoaNativeAccessibility.HasTitleUIElement(label));

        var registration = new CocoaNativeAccessibility.Registration(0, 0, new EmptySource());
        Assert.False(CocoaNativeAccessibility.HasResolvedTitleUIElement(registration, label));
        registration.Nodes["ax9"] = label with { Id = "ax9", LabelledBy = null };
        Assert.True(CocoaNativeAccessibility.HasResolvedTitleUIElement(registration, label));
    }

    [Theory]
    [InlineData(false, CocoaAccessibilityNotification.ValueChanged, false)]
    [InlineData(false, CocoaAccessibilityNotification.FocusedElementChanged, false)]
    [InlineData(false, CocoaAccessibilityNotification.LayoutChanged, false)]
    [InlineData(false, CocoaAccessibilityNotification.LiveRegionChanged, true)]
    [InlineData(true, CocoaAccessibilityNotification.ValueChanged, true)]
    [InlineData(true, CocoaAccessibilityNotification.LiveRegionChanged, true)]
    public void NotificationSuppressionRequiresAClientThatEnumerated(
        bool clientEnumerated, CocoaAccessibilityNotification notification, bool expected)
    {
        Assert.Equal(expected,
            CocoaNativeAccessibility.ShouldPostNotification(clientEnumerated, notification));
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
    public void ComboBoxAndPopUpButtonAdvertiseShowMenu()
    {
        var combo = Node(CocoaAccessibilityRole.ComboBox);
        var popup = Node(CocoaAccessibilityRole.PopUpButton);
        var button = Node(CocoaAccessibilityRole.Button);

        Assert.Contains("AXPress", CocoaNativeAccessibility.ActionNames(combo));
        Assert.Contains("AXShowMenu", CocoaNativeAccessibility.ActionNames(combo));
        Assert.Contains("AXShowMenu", CocoaNativeAccessibility.ActionNames(popup));
        Assert.DoesNotContain("AXShowMenu", CocoaNativeAccessibility.ActionNames(button));
        Assert.DoesNotContain("AXShowMenu", CocoaNativeAccessibility.ActionNames(Node(CocoaAccessibilityRole.ComboBox, enabled: false)));
    }

    [Fact]
    public void ElementClassRegistersShowMenuSelector()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Assert.True(CocoaNativeAccessibility.ElementRespondsToForTest("accessibilityPerformPress"));
        Assert.True(CocoaNativeAccessibility.ElementRespondsToForTest("accessibilityPerformShowMenu"));
        Assert.True(CocoaNativeAccessibility.ElementRespondsToForTest("accessibilityTitleUIElement"));
        Assert.False(CocoaNativeAccessibility.ElementRespondsToForTest("accessibilityPerformTeleport"));
    }

    [Fact]
    public void PressIsGatedByRoleAndEnabledState()
    {
        Assert.True(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.Button)));
        Assert.True(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.DisclosureTriangle)));
        Assert.True(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.PopUpButton)));
        Assert.True(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.ComboBox)));
        Assert.True(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.TabItem)));
        Assert.True(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.Link)));
        Assert.True(CocoaAccessibilityPolicy.IsShowMenu(Node(CocoaAccessibilityRole.ComboBox)));
        Assert.True(CocoaAccessibilityPolicy.IsShowMenu(Node(CocoaAccessibilityRole.PopUpButton)));
        Assert.False(CocoaAccessibilityPolicy.IsShowMenu(Node(CocoaAccessibilityRole.Button)));
        Assert.False(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.Group)));
        Assert.False(CocoaAccessibilityPolicy.IsPressable(Node(CocoaAccessibilityRole.StaticText)));
        Assert.False(CocoaAccessibilityPolicy.IsPressable(
            Node(CocoaAccessibilityRole.Button, enabled: false)));
    }

    [Fact]
    public void RowIndexAndDisclosureLevelFollowTheStructure()
    {
        var nodes = new Dictionary<string, CocoaAccessibilityNode>
        {
            ["table"] = Node(CocoaAccessibilityRole.Table) with { Id = "table" },
            ["head"] = Node(CocoaAccessibilityRole.Button) with { Id = "head", ParentId = "table" },
            ["r0"] = Node(CocoaAccessibilityRole.ListItem) with { Id = "r0", ParentId = "table" },
            ["r1"] = Node(CocoaAccessibilityRole.ListItem) with { Id = "r1", ParentId = "table" },
            ["t0"] = Node(CocoaAccessibilityRole.TreeItem) with { Id = "t0", ParentId = null },
            ["t1"] = Node(CocoaAccessibilityRole.TreeItem) with { Id = "t1", ParentId = "t0" },
            ["t2"] = Node(CocoaAccessibilityRole.TreeItem) with { Id = "t2", ParentId = "t1" },
            ["loopA"] = Node(CocoaAccessibilityRole.TreeItem) with { Id = "loopA", ParentId = "loopB" },
            ["loopB"] = Node(CocoaAccessibilityRole.TreeItem) with { Id = "loopB", ParentId = "loopA" },
        };
        var children = new Dictionary<string, List<string>>
        {
            ["table"] = ["head", "r0", "r1"],
        };

        Assert.Equal(0, CocoaAccessibilityPolicy.RowIndex("r0", nodes, children));
        Assert.Equal(1, CocoaAccessibilityPolicy.RowIndex("r1", nodes, children));
        Assert.Equal(-1, CocoaAccessibilityPolicy.RowIndex("head", nodes, children));
        Assert.Equal(-1, CocoaAccessibilityPolicy.RowIndex("missing", nodes, children));
        Assert.Equal(0, CocoaAccessibilityPolicy.DisclosureLevel("t0", nodes));
        Assert.Equal(2, CocoaAccessibilityPolicy.DisclosureLevel("t2", nodes));
        Assert.Equal(0, CocoaAccessibilityPolicy.DisclosureLevel("r0", nodes));
        Assert.True(CocoaAccessibilityPolicy.DisclosureLevel("loopA", nodes) <= 256);
        Assert.Equal("AXRow", CocoaNativeAccessibility.RoleStringForTest(CocoaAccessibilityRole.TreeItem));
    }

    [Fact]
    public void RowQueriesExcludeChromeAndAdvertiseStructureAttributes()
    {
        var header = Node(CocoaAccessibilityRole.Button);
        var row = Node(CocoaAccessibilityRole.ListItem);
        var selectedRow = row with { IsSelected = true };
        var cell = Node(CocoaAccessibilityRole.Cell) with { IsSelected = true };
        Assert.False(CocoaAccessibilityPolicy.IncludeChild(header, selectedOnly: false, rowsOnly: true));
        Assert.True(CocoaAccessibilityPolicy.IncludeChild(row, selectedOnly: false, rowsOnly: true));
        Assert.False(CocoaAccessibilityPolicy.IncludeChild(row, selectedOnly: true, rowsOnly: true));
        Assert.True(CocoaAccessibilityPolicy.IncludeChild(selectedRow, selectedOnly: true, rowsOnly: true));
        Assert.False(CocoaAccessibilityPolicy.IncludeChild(cell, selectedOnly: true, rowsOnly: true));
        Assert.True(CocoaAccessibilityPolicy.IncludeChild(cell, selectedOnly: true, rowsOnly: false));

        Assert.Equal(["AXRows", "AXSelectedRows"],
            CocoaAccessibilityPolicy.StructureAttributeNames(Node(CocoaAccessibilityRole.Table)));
        Assert.Equal(["AXIndex"],
            CocoaAccessibilityPolicy.StructureAttributeNames(row));
        Assert.Empty(CocoaAccessibilityPolicy.StructureAttributeNames(header));
        Assert.Equal(["AXIndex", "AXDisclosureLevel"],
            CocoaAccessibilityPolicy.StructureAttributeNames(Node(CocoaAccessibilityRole.TreeItem)));
        Assert.Equal(["AXIndex", "AXDisclosureLevel", "AXDisclosing"],
            CocoaAccessibilityPolicy.StructureAttributeNames(
                Node(CocoaAccessibilityRole.TreeItem, expanded: true)));

        Assert.Equal("AXOutlineRow", CocoaAccessibilityPolicy.SubroleString(Node(CocoaAccessibilityRole.TreeItem)));
        Assert.Equal("AXTableRow", CocoaAccessibilityPolicy.SubroleString(row));
        Assert.Null(CocoaAccessibilityPolicy.SubroleString(header));

        var orphan = new Dictionary<string, CocoaAccessibilityNode>
        {
            ["o"] = Node(CocoaAccessibilityRole.ListItem) with { Id = "o", ParentId = "gone" },
        };
        Assert.Equal(-1, CocoaAccessibilityPolicy.RowIndex("o", orphan,
            new Dictionary<string, List<string>>()));
    }

    [Fact]
    public void OutlineRowsAreFlattenedAndTablesStayDirect()
    {
        var nodes = new Dictionary<string, CocoaAccessibilityNode>
        {
            ["tree"] = Node(CocoaAccessibilityRole.Tree) with { Id = "tree" },
            ["a"] = Node(CocoaAccessibilityRole.TreeItem) with { Id = "a", ParentId = "tree" },
            ["a1"] = Node(CocoaAccessibilityRole.TreeItem) with { Id = "a1", ParentId = "a", IsSelected = true },
            ["b"] = Node(CocoaAccessibilityRole.TreeItem) with { Id = "b", ParentId = "tree" },
            ["table"] = Node(CocoaAccessibilityRole.Table) with { Id = "table" },
            ["r"] = Node(CocoaAccessibilityRole.ListItem) with { Id = "r", ParentId = "table" },
            ["rcell"] = Node(CocoaAccessibilityRole.Cell) with { Id = "rcell", ParentId = "r" },
        };
        var children = new Dictionary<string, List<string>>
        {
            ["tree"] = ["a", "b"],
            ["a"] = ["a1"],
            ["table"] = ["r"],
            ["r"] = ["rcell"],
        };

        Assert.Equal(["a", "a1", "b"], CocoaAccessibilityPolicy.RowIds("tree", nodes, children, false));
        Assert.Equal(["a1"], CocoaAccessibilityPolicy.RowIds("tree", nodes, children, true));
        Assert.Equal(["r"], CocoaAccessibilityPolicy.RowIds("table", nodes, children, false));
        Assert.Empty(CocoaAccessibilityPolicy.RowIds("missing", nodes, children, false));

        var loop = new Dictionary<string, CocoaAccessibilityNode>
        {
            ["tree"] = Node(CocoaAccessibilityRole.Tree) with { Id = "tree" },
            ["x"] = Node(CocoaAccessibilityRole.TreeItem) with { Id = "x", ParentId = "tree" },
        };
        var loopChildren = new Dictionary<string, List<string>>
        {
            ["tree"] = ["x"],
            ["x"] = ["x"],
        };
        Assert.Equal(["x"], CocoaAccessibilityPolicy.RowIds("tree", loop, loopChildren, false));

        var duplicate = new Dictionary<string, List<string>> { ["tree"] = ["a", "a", "b"] };
        Assert.Equal(["a", "b"], CocoaAccessibilityPolicy.RowIds("tree", nodes, duplicate, false));

        // AXIndex follows the flat visible order for outline rows.
        Assert.Equal(0, CocoaAccessibilityPolicy.RowIndex("a", nodes, children));
        Assert.Equal(1, CocoaAccessibilityPolicy.RowIndex("a1", nodes, children));
        Assert.Equal(2, CocoaAccessibilityPolicy.RowIndex("b", nodes, children));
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
    public void SnapshotFreshnessUsesRevisionAndPropertyBound()
    {
        Assert.True(CocoaNativeAccessibility.IsSnapshotFresh(true, 1, 1, 1000, 1249, true));
        Assert.False(CocoaNativeAccessibility.IsSnapshotFresh(true, 1, 1, 1000, 1250, true));
        Assert.True(CocoaNativeAccessibility.IsSnapshotFresh(true, 1, 1, 1000, 5000, false));
        Assert.False(CocoaNativeAccessibility.IsSnapshotFresh(true, 2, 1, 1000, 1100, false));
        Assert.False(CocoaNativeAccessibility.IsSnapshotFresh(false, 1, 1, 1000, 1100, true));
        Assert.False(CocoaNativeAccessibility.IsSnapshotFresh(true, 1, 1, 1000, 1001, true, force: true));
        Assert.False(CocoaNativeAccessibility.IsSnapshotFresh(true, 1, 1, 1000, 999, true));
    }

    [Fact]
    public void StructuralAccessibilityReadsSkipPropertyRefresh()
    {
        string? source = FindSource("src/ProGPU.Backend/CocoaNativeAccessibility.cs");
        Assert.NotNull(source);
        string text = File.ReadAllText(source!);

        AssertStructuralRead(text, "private static nint ViewAccessibilityChildren");
        AssertStructuralRead(text, "private static nint ViewAccessibilityHitTest");
        AssertStructuralRead(text, "private static nint ElementAccessibilityChildren");
        AssertStructuralRead(text, "private static nint BuildChildElements");
    }

    private static void AssertStructuralRead(string text, string signature)
    {
        int index = text.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(index >= 0, $"missing {signature}");
        string body = text[index..];
        int next = body.IndexOf("private static", 10, StringComparison.Ordinal);
        if (next > 0) body = body[..next];
        Assert.Contains("propertyRead: false", body, StringComparison.Ordinal);
    }

    private static string? FindSource(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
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

    private sealed class NodeSource : ICocoaAccessibilitySource
    {
        private long _revision;
        internal List<CocoaAccessibilityNode> Nodes { get; } = [];
        public long Revision => _revision;
        internal void Add(CocoaAccessibilityNode node)
        {
            Nodes.Add(node);
            _revision++;
        }
        internal void Replace(CocoaAccessibilityNode node)
        {
            int index = Nodes.FindIndex(existing => existing.Id == node.Id);
            if (index >= 0) Nodes[index] = node;
            else Nodes.Add(node);
            _revision++;
        }
        public IReadOnlyList<CocoaAccessibilityNode> CreateNodes() => Nodes;
        public bool PerformPress(string id) => false;
    }

    private sealed class EmptySource : ICocoaAccessibilitySource
    {
        public long Revision => 0;

        public IReadOnlyList<CocoaAccessibilityNode> CreateNodes() => [];

        public bool PerformPress(string id) => false;
    }
}
