namespace ProGPU.Backend;

/// <summary>
/// Platform-neutral capability rules shared by the native element callbacks and
/// their tests. Keeping them out of the objc entry points makes the policy
/// testable without an AppKit window.
/// </summary>
internal static class CocoaAccessibilityPolicy
{
    internal static bool IsPressable(in CocoaAccessibilityNode node) =>
        node.Enabled && node.Role is CocoaAccessibilityRole.Button
            or CocoaAccessibilityRole.CheckBox or CocoaAccessibilityRole.RadioButton
            or CocoaAccessibilityRole.TabItem
            or CocoaAccessibilityRole.DisclosureTriangle or CocoaAccessibilityRole.MenuItem
            or CocoaAccessibilityRole.PopUpButton or CocoaAccessibilityRole.ComboBox;

    internal static bool IsShowMenu(in CocoaAccessibilityNode node) =>
        node.Enabled && node.Role is CocoaAccessibilityRole.ComboBox
            or CocoaAccessibilityRole.PopUpButton;

    internal static bool IsRangeRole(in CocoaAccessibilityNode node) =>
        node.Enabled && node.Role is CocoaAccessibilityRole.Slider
            or CocoaAccessibilityRole.Incrementor;

    internal static bool IsValueSettable(in CocoaAccessibilityNode node) =>
        node.Enabled && !node.IsSecure && node.Role is CocoaAccessibilityRole.TextField
            or CocoaAccessibilityRole.ComboBox;

    /// <summary>
    /// Whether the named NSAccessibility action may run for this node. Shared by the
    /// generic action dispatcher, so a direct selector call cannot bypass role/state.
    /// </summary>
    internal static bool CanPerformAction(in CocoaAccessibilityNode node, string? action) =>
        action switch
        {
            "AXPress" => IsPressable(node),
            "AXShowMenu" => IsShowMenu(node),
            "AXIncrement" or "AXDecrement" => IsRangeRole(node),
            "AXScrollToVisible" => true,
            _ => false,
        };

    internal static bool IsExpandable(in CocoaAccessibilityNode node) =>
        node.Enabled && node.IsExpanded.HasValue;

    internal static bool? ExpandedValue(in CocoaAccessibilityNode node) => node.IsExpanded;

    internal static bool IsHeading(in CocoaAccessibilityNode node) =>
        node.Role == CocoaAccessibilityRole.Header && node.HeadingLevel > 0;

    /// <summary>
    /// Text an AX read of AXValue should expose. Secure fields never return their
    /// content; headings expose their level as a number instead (caller checks
    /// <see cref="IsHeading"/> first).
    /// </summary>
    internal static string? ValueString(in CocoaAccessibilityNode node) =>
        node.IsSecure ? string.Empty : node.Value;
}
