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
            or CocoaAccessibilityRole.TabItem or CocoaAccessibilityRole.Link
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

    internal static bool IsRowRole(in CocoaAccessibilityNode node) =>
        node.Role is CocoaAccessibilityRole.ListItem or CocoaAccessibilityRole.TreeItem;

    /// <summary>
    /// Zero-based position of <paramref name="id"/> among its row siblings (table/list) or in the
    /// flattened visible row order (outline), or -1 when it is not a row or its container is
    /// unavailable. Non-row siblings (headers, cells) do not count, matching AXIndex.
    /// </summary>
    internal static int RowIndex(string id, IReadOnlyDictionary<string, CocoaAccessibilityNode> nodes,
        IReadOnlyDictionary<string, List<string>> children)
    {
        if (!nodes.TryGetValue(id, out var node) || !IsRowRole(node)) return -1;
        if (node.Role == CocoaAccessibilityRole.TreeItem)
        {
            // Outline rows are indexed in the flat visible order AXRows reports.
            string? ancestor = node.ParentId;
            for (int guard = 0; ancestor != null && guard < 256; guard++)
            {
                if (!nodes.TryGetValue(ancestor, out var candidate)) return -1;
                if (candidate.Role == CocoaAccessibilityRole.Tree)
                    return RowIds(ancestor, nodes, children, selectedOnly: false).IndexOf(id);
                ancestor = candidate.ParentId;
            }
            return -1;
        }
        if (!children.TryGetValue(node.ParentId ?? string.Empty, out var siblings)) return -1;
        int index = 0;
        foreach (string siblingId in siblings)
        {
            if (siblingId == id) return index;
            if (nodes.TryGetValue(siblingId, out var sibling) && IsRowRole(sibling)) index++;
        }
        return -1;
    }

    /// <summary>
    /// Outline nesting level of a tree item: the number of tree-item ancestors. A cycle or
    /// dangling parent stops the walk instead of looping.
    /// </summary>
    internal static int DisclosureLevel(string id, IReadOnlyDictionary<string, CocoaAccessibilityNode> nodes)
    {
        if (!nodes.TryGetValue(id, out var node) || node.Role != CocoaAccessibilityRole.TreeItem) return 0;
        int level = 0;
        string? parent = node.ParentId;
        for (int guard = 0; parent != null && guard < 256; guard++)
        {
            if (!nodes.TryGetValue(parent, out var ancestor)) break;
            if (ancestor.Role == CocoaAccessibilityRole.TreeItem) level++;
            parent = ancestor.ParentId;
        }
        return level;
    }

    /// <summary>
    /// Ids a rows query returns for <paramref name="parentId"/>. A table or list reports its
    /// direct row children; an outline reports every row beneath it, depth first, because
    /// published tree items are nested under their parents (collapsed branches are not
    /// published) and clients navigate the flat visible row list.
    /// </summary>
    internal static List<string> RowIds(string parentId,
        IReadOnlyDictionary<string, CocoaAccessibilityNode> nodes,
        IReadOnlyDictionary<string, List<string>> children, bool selectedOnly)
    {
        var result = new List<string>();
        bool flatten = nodes.TryGetValue(parentId, out var parent) &&
            parent.Role == CocoaAccessibilityRole.Tree;
        // Each row is published once even when a child list repeats or loops.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectRows(parentId, nodes, children, selectedOnly, flatten, 0, result, seen);
        return result;
    }

    private static void CollectRows(string parentId,
        IReadOnlyDictionary<string, CocoaAccessibilityNode> nodes,
        IReadOnlyDictionary<string, List<string>> children, bool selectedOnly, bool recurse,
        int depth, List<string> result, HashSet<string> seen)
    {
        if (depth > 64 || !children.TryGetValue(parentId, out var ids)) return;
        foreach (string id in ids)
        {
            if (!nodes.TryGetValue(id, out var node) || !seen.Add(id)) continue;
            if (IncludeChild(node, selectedOnly, rowsOnly: true)) result.Add(id);
            if (recurse) CollectRows(id, nodes, children, selectedOnly, true, depth + 1, result, seen);
        }
    }

    /// <summary>Whether a child belongs in a rows/selected-rows/selected-children query.</summary>
    internal static bool IncludeChild(in CocoaAccessibilityNode child, bool selectedOnly, bool rowsOnly) =>
        (!selectedOnly || child.IsSelected) && (!rowsOnly || IsRowRole(child));

    /// <summary>Structure attributes a node advertises beyond AppKit's role defaults.</summary>
    internal static IReadOnlyList<string> StructureAttributeNames(in CocoaAccessibilityNode node)
    {
        var names = new List<string>(4);
        if (node.Role is CocoaAccessibilityRole.Table or CocoaAccessibilityRole.List
            or CocoaAccessibilityRole.Tree)
        {
            names.Add("AXRows");
            names.Add("AXSelectedRows");
        }
        if (IsRowRole(node)) names.Add("AXIndex");
        if (node.Role == CocoaAccessibilityRole.TreeItem)
        {
            names.Add("AXDisclosureLevel");
            if (IsExpandable(node)) names.Add("AXDisclosing");
        }
        return names;
    }

    internal static string? SubroleString(in CocoaAccessibilityNode node)
    {
        if (node.IsSecure) return "AXSecureTextField";
        return node.Role switch
        {
            CocoaAccessibilityRole.List => "AXContentList",
            CocoaAccessibilityRole.ListItem => "AXTableRow",
            CocoaAccessibilityRole.TreeItem => "AXOutlineRow",
            _ => null,
        };
    }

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
