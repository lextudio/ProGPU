using System;
using Silk.NET.Maths;

namespace ProGPU.Wayland;

/// <summary>
/// One axis of an <c>xdg_positioner</c> that puts a popup where WPF wants it and says on which side of its target
/// it stands, so that the compositor can put it on the other side when there is no room.
/// </summary>
/// <param name="AnchorStart">Where the anchor rectangle starts in the parent.</param>
/// <param name="AnchorLength">Its length, at least 1.</param>
/// <param name="After">The anchor is the end of the rectangle, not its start.</param>
/// <param name="GrowsForward">The popup extends right or down from the anchor, not left or up.</param>
/// <param name="Offset">What is left to the place WPF chose, such as the margin for a popup's shadow.</param>
/// <param name="CanFlip">The popup stands beside its target.</param>
internal readonly record struct WaylandPopupAxis(
    int AnchorStart, int AnchorLength, bool After, bool GrowsForward, int Offset, bool CanFlip)
{
    // A popup's window is larger than what it shows: themes leave room for a shadow, so a popup that stands beside
    // its target still overlaps it by that much.
    private const int ShadowMargin = 20;

    /// <summary>
    /// Moves a popup that lies apart from its parent, such as a notification in a corner of the screen, to the nearest place
    /// within it. xdg_popup requires a popup to overlap its parent or to touch one of its edges, and Mutter closes one that
    /// does not. Another place is left as it is.
    /// </summary>
    /// <param name="position">Counted from the parent's content. The title bar above it does not count for Mutter.</param>
    internal static Vector2D<int> BringToParent(Vector2D<int> position, Vector2D<int> size, Vector2D<int> parentSize)
    {
        Vector2D<int> end = position + size;
        bool touches = position.X <= parentSize.X && end.X >= 0 && position.Y <= parentSize.Y && end.Y >= 0;
        bool isBeside = (position.X < parentSize.X && end.X > 0) || (position.Y < parentSize.Y && end.Y > 0);
        return touches && isBeside ? position : new(
            Math.Clamp(position.X, 0, Math.Max(0, parentSize.X - size.X)),
            Math.Clamp(position.Y, 0, Math.Max(0, parentSize.Y - size.Y)));
    }

    internal static WaylandPopupAxis Place(int position, int length, int targetStart, int targetEnd, int parentLength)
    {
        // The anchor rectangle must lie within the parent.
        int last = Math.Max(0, parentLength - 1);
        int start = Math.Clamp(targetStart, 0, last);
        int end = Math.Clamp(targetEnd, start + 1, last + 1);
        bool hasTarget = targetEnd > targetStart || targetStart != 0;
        // Half of a small target at most: a popup that starts at its near edge does not stand beside it. The
        // pointer is a target without a size.
        int targetLength = targetEnd - targetStart;
        int margin = targetLength <= 1 ? ShadowMargin : Math.Min(ShadowMargin, targetLength / 2);
        if (hasTarget && position >= targetEnd - margin && position + length > targetEnd)
        {
            return new(start, end - start, After: true, GrowsForward: true, position - end, CanFlip: true);
        }

        if (hasTarget && position + length <= targetStart + margin && position < targetStart)
        {
            return new(start, end - start, After: false, GrowsForward: false, position + length - start, CanFlip: true);
        }

        int anchor = Math.Clamp(position, 0, last);
        return new(anchor, 1, After: false, GrowsForward: true, position - anchor, CanFlip: false);
    }
}
