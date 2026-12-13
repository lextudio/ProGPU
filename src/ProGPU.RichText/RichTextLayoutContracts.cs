namespace ProGPU.RichText;

/// <summary>
/// A caret position. Where one position has two places, at a soft line break or a change of text direction,
/// <paramref name="Trailing"/> selects the place that follows the preceding character.
/// </summary>
public readonly record struct RichTextCaret(int Position, bool Trailing = false);

public readonly record struct RichTextRectangle(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
}

public enum RichTextMovement { Left, Right, Up, Down, LineStart, LineEnd }

/// <summary>One visual line. Positions and coordinates are relative to the paragraph or document that returned it.</summary>
/// <param name="Start">First character.</param>
/// <param name="End">End of the characters, without the paragraph break.</param>
/// <param name="Baseline">Distance from <paramref name="Top"/> to the baseline.</param>
public readonly record struct RichTextLine(
    int Start, int End, float Left, float Top, float Width, float Height, float Baseline);

/// <summary>One paragraph to format. Lengths in formats are points; the engine multiplies them by the scale.</summary>
public sealed class RichParagraphRequest
{
    /// <summary>The paragraph's runs without its paragraph break.</summary>
    public required IReadOnlyList<RichTextRun> Runs { get; init; }

    /// <summary>The format that gives an empty paragraph its height.</summary>
    public required RichTextFormat EndFormat { get; init; }

    /// <summary>Must not be changed.</summary>
    public required RichParagraphFormat Format { get; init; }

    /// <summary>List marker drawn before the first line, or null.</summary>
    public string? Marker { get; init; }

    /// <summary>
    /// Width available to text and indents. Alignment uses it even when lines do not wrap. Zero means no limit.
    /// </summary>
    public float Width { get; init; }

    public bool WordWrap { get; init; } = true;

    /// <summary>Layout units per point.</summary>
    public float Scale { get; init; } = 1f;
}

public interface IRichParagraphFormatter
{
    IRichParagraphLayout Format(RichParagraphRequest request);
}

/// <summary>Immutable layout of one paragraph, with positions and coordinates relative to it.</summary>
public interface IRichParagraphLayout
{
    /// <summary>Right edge of the widest line.</summary>
    float Width { get; }

    float Height { get; }
    bool IsRightToLeft { get; }

    /// <summary>At least one line, even for an empty paragraph.</summary>
    IReadOnlyList<RichTextLine> Lines { get; }

    RichTextCaret HitTest(int line, float x);
    float GetCaretX(int line, RichTextCaret caret);

    /// <summary>Moves one visible step within a line, or returns false at its edge.</summary>
    bool TryMoveVisually(int line, RichTextCaret caret, int direction, out RichTextCaret result);

    /// <summary>Adds the rectangles that cover a character range on one line.</summary>
    void AddSelection(int line, int start, int end, ICollection<RichTextRectangle> rectangles);
}
