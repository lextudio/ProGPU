namespace ProGPU.Backend;

/// <summary>
/// Accessibility role for a node published to AppKit. The native bridge maps
/// these onto the concrete <c>NSAccessibility</c> role strings.
/// </summary>
public enum CocoaAccessibilityRole
{
    Group,
    Button,
    StaticText,
    TextField,
    CheckBox,
    RadioButton,
    ComboBox,
    List,
    ListItem,
    Slider,
    ScrollBar,
    MenuItem,
    Link,
    Image,
    ProgressBar,
    TabGroup,
    TabItem,
    Tree,
    TreeItem,
    Table,
    Cell,
    ScrollArea,
    DisclosureTriangle,
    Header,
    Popover,
    Handle,
    Incrementor,
    PopUpButton,
    Grid,
    Toolbar,
    StatusBar,
    TitleBar,
    MenuBar,
    Menu,
}

/// <summary>
/// Logical frame in content-view points, with a top-left origin (the same
/// convention the portable renderer and WPF use). The native bridge converts
/// it to AppKit screen coordinates when publishing an element.
/// </summary>
public readonly record struct CocoaAccessibilityFrame(
    double X, double Y, double Width, double Height);

/// <summary>
/// One accessibility element. <see cref="Id"/> must be stable for as long as the
/// source element exists; AppKit and assistive clients retain element identity.
/// <see cref="ParentId"/> is null for a direct child of the window content.
/// </summary>
public readonly record struct CocoaAccessibilityNode(
    string Id,
    string? ParentId,
    CocoaAccessibilityRole Role,
    string? Label,
    string? Value,
    CocoaAccessibilityFrame Frame,
    bool Enabled = true,
    bool IsSecure = false,
    int SelectionStart = -1,
    int SelectionLength = 0,
    bool IsFocused = false,
    bool IsSelected = false,
    string? HelpText = null,
    int HeadingLevel = 0,
    int LiveSetting = 0,
    bool IsFocusable = false,
    bool? IsExpanded = null,
    string? LabelledBy = null);

/// <summary>Live change notification kinds published by the native bridge.</summary>
public enum CocoaAccessibilityNotification
{
    ValueChanged,
    FocusedElementChanged,
    SelectedChildrenChanged,
    LayoutChanged,
    RowExpanded,
    RowCollapsed,
    LiveRegionChanged,
    TitleChanged,
}

/// <summary>
/// Managed side of the Cocoa accessibility bridge. Implementations are called on
/// the AppKit main thread while a client queries the tree, so they must not block
/// or re-enter layout/render work that can query accessibility again.
/// </summary>
public interface ICocoaAccessibilitySource
{
    /// <summary>Returns the complete current element list (flat, parent-linked).</summary>
    IReadOnlyList<CocoaAccessibilityNode> CreateNodes();

    /// <summary>Handles an <c>AXPress</c> action for one element.</summary>
    bool PerformPress(string id);

    /// <summary>Writes a new value (text field content) for one element.</summary>
    bool TrySetValue(string id, string value) => false;

    /// <summary>Asks the source element to take keyboard focus.</summary>
    bool TryRequestFocus(string id) => false;

    /// <summary>Increments a range-value element by its small change.</summary>
    bool TryIncrement(string id) => false;

    /// <summary>Decrements a range-value element by its small change.</summary>
    bool TryDecrement(string id) => false;

    /// <summary>Scrolls the element into view.</summary>
    bool TryBringIntoView(string id) => false;

    /// <summary>Selects or deselects a selection-item element.</summary>
    bool TrySetSelected(string id, bool selected) => false;

    /// <summary>Expands or collapses an expandable element.</summary>
    bool TrySetExpanded(string id, bool expanded) => false;

    /// <summary>
    /// Monotonic change revision for snapshot caching. Must advance whenever the tree
    /// or any published value changes; the host caches while it is unchanged. Property
    /// reads rebuild at most once per 250 ms so property-only changes are picked up;
    /// structural reads only rebuild when this value advances.
    /// </summary>
    long Revision { get; }

    /// <summary>Registers the live notification sink; null removes it.</summary>
    void SetNotificationSink(Action<string, CocoaAccessibilityNotification>? sink) { }
}
