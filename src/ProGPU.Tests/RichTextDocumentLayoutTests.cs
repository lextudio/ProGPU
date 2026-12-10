using ProGPU.RichText;
using Xunit;

namespace ProGPU.Tests;

/// <summary>Document stacking and navigation over a fixed-pitch formatter, without the native engine.</summary>
public sealed class RichTextDocumentLayoutTests
{
    private readonly RichTextDocument _document = new();
    private readonly FixedFormatter _formatter = new();

    [Fact]
    public void ParagraphsStackWithTheirSpacing()
    {
        using RichTextDocumentLayout layout = Create("ab\n\ncd", width: 100);
        _document.SetParagraphFormat(3, 0, format => { format.SpaceBefore = 3; format.SpaceAfter = 4; });
        Assert.Equal(37, layout.ContentHeight);
        Assert.Equal(20, layout.ContentWidth);
        Assert.Equal(3, layout.LineCount);
        Assert.Equal([0f, 13f, 27f], Enumerable.Range(0, 3).Select(index => layout.GetLine(index).Top));
        Assert.Equal((1, 2), layout.GetParagraphsBetween(12, 30));
        Assert.Equal((2, 1), layout.GetParagraphsBetween(500, 600));
    }

    [Fact]
    public void OnlyChangedParagraphsAreFormattedAgain()
    {
        using RichTextDocumentLayout layout = Create("a\nb\nc\nd", width: 100);
        _ = layout.ContentHeight;
        _formatter.Count = 0;
        _document.Replace(2, 1, "x\ny");
        Assert.Equal(50, layout.ContentHeight);
        Assert.Equal(2, _formatter.Count);
        Assert.Equal("a\nx\ny\nc\nd", _document.Text);
        Assert.Equal(new RichTextCaret(8), layout.HitTest(0, 45));
        _document.History.Undo();
        Assert.Equal(40, layout.ContentHeight);
    }

    [Fact]
    public void FirstQueriesFormatOnlyWhatTheyReach()
    {
        using RichTextDocumentLayout layout = Create(string.Concat(Enumerable.Repeat("a\n", 5000)), width: 100);
        layout.HitTest(0, 95);
        Assert.InRange(_formatter.Count, 1, 12);
        Assert.Equal(50010, layout.ContentHeight);
        // Paragraphs dropped from the cache come back on demand.
        Assert.Equal(new RichTextCaret(1, true), layout.HitTest(50, 5));
    }

    [Fact]
    public void EveryCaretRoundTripsThroughItsBounds()
    {
        using RichTextDocumentLayout layout = Create("abcdefg\n\nhi\n", width: 30);
        Assert.Equal(6, layout.LineCount);
        for (int position = 0; position <= _document.Length; position++)
        {
            var caret = new RichTextCaret(position);
            RichTextRectangle bounds = layout.GetCaretBounds(caret);
            Assert.Equal(position, layout.HitTest(bounds.X, bounds.Y + bounds.Height / 2).Position);
        }
        // The two sides of a soft break differ only in affinity.
        Assert.Equal(0, layout.GetLineFromCaret(new RichTextCaret(3, true)));
        Assert.Equal(1, layout.GetLineFromCaret(new RichTextCaret(3)));
        Assert.Equal(30, layout.GetCaretBounds(new RichTextCaret(3, true)).X);
        Assert.Equal(0, layout.GetCaretBounds(new RichTextCaret(3)).X);
    }

    [Fact]
    public void HorizontalMovementVisitsEveryPositionOnce()
    {
        using RichTextDocumentLayout layout = Create("abcdefg\n\nhi", width: 30);
        float? x = null;
        var caret = new RichTextCaret(0);
        var forward = new List<int> { 0 };
        for (int step = 0; step < _document.Length; step++)
            forward.Add((caret = layout.Move(caret, RichTextMovement.Right, ref x)).Position);
        Assert.Equal(Enumerable.Range(0, _document.Length + 1), forward);
        Assert.Equal(caret, layout.Move(caret, RichTextMovement.Right, ref x));
        for (int position = _document.Length - 1; position >= 0; position--)
            Assert.Equal(position, (caret = layout.Move(caret, RichTextMovement.Left, ref x)).Position);
        Assert.Equal(caret, layout.Move(caret, RichTextMovement.Left, ref x));
    }

    [Fact]
    public void VerticalMovementKeepsItsColumnAcrossShortLines()
    {
        using RichTextDocumentLayout layout = Create("abcd\ne\nfghi", width: 100);
        float? x = null;
        var caret = new RichTextCaret(3);
        caret = layout.Move(caret, RichTextMovement.Down, ref x);
        Assert.Equal(6, caret.Position);
        caret = layout.Move(caret, RichTextMovement.Down, ref x);
        Assert.Equal(10, caret.Position);
        Assert.Equal(caret, layout.Move(caret, RichTextMovement.Down, ref x));
        Assert.Equal(7, layout.Move(caret, RichTextMovement.LineStart, ref x).Position);
        Assert.Null(x);
        Assert.Equal(11, layout.Move(caret, RichTextMovement.LineEnd, ref x).Position);
    }

    [Fact]
    public void SelectionCoversWrappedLinesParagraphBreaksAndEmptyParagraphs()
    {
        using RichTextDocumentLayout layout = Create("abcde\n\nf", width: 30);
        Assert.Equal(
            [
                new RichTextRectangle(10, 0, 20, 10), new RichTextRectangle(0, 10, 20, 10),
                new RichTextRectangle(20, 10, 2.5f, 10), new RichTextRectangle(0, 20, 2.5f, 10),
                new RichTextRectangle(0, 30, 10, 10)
            ],
            layout.GetSelectionRectangles(1, 7));
        Assert.Empty(layout.GetSelectionRectangles(3, 0));
    }

    [Fact]
    public void ListNumbersFollowEdits()
    {
        using RichTextDocumentLayout layout = Create("a\nb\nc\nd", width: 100);
        _document.SetParagraphFormat(0, 7, format => format.ListType = RichTextMarker.Arabic);
        Assert.Equal(["1.", "2.", "3.", "4."], Markers(layout));
        _document.SetParagraphFormat(2, 1, format => format.ListLevelIndex = 1);
        Assert.Equal(["1.", "1.", "2.", "3."], Markers(layout));
        _document.Replace(0, 2, "");
        Assert.Equal(["1.", "1.", "2."], Markers(layout));
        _document.SetParagraphFormat(2, 1, format => format.ListType = RichTextMarker.None);
        Assert.Equal(["1.", null, "1."], Markers(layout));
    }

    private RichTextDocumentLayout Create(string text, float width)
    {
        _document.Replace(0, 0, text);
        return new RichTextDocumentLayout(_document, _formatter) { Width = width };
    }

    private string?[] Markers(RichTextDocumentLayout layout) =>
        [.. Enumerable.Range(0, _document.ParagraphCount).Select(index => ((FixedLayout)layout.GetParagraph(index).Layout).Marker)];

    private sealed class FixedFormatter : IRichParagraphFormatter
    {
        public int Count { get; set; }

        public IRichParagraphLayout Format(RichParagraphRequest request)
        {
            Count++;
            return new FixedLayout(request.Runs.Sum(run => run.Text.Length), Math.Max(1, (int)(request.Width / 10)), request.Marker);
        }
    }

    /// <summary>Characters 10 units wide on lines 10 units high.</summary>
    private sealed class FixedLayout : IRichParagraphLayout
    {
        public FixedLayout(int length, int columns, string? marker)
        {
            var lines = new List<RichTextLine>();
            for (int start = 0; start < length || lines.Count == 0; start += columns)
            {
                int end = Math.Min(length, start + columns);
                lines.Add(new RichTextLine(start, end, 0, lines.Count * 10, (end - start) * 10, 10, 8));
            }
            Lines = lines;
            Marker = marker;
        }

        public string? Marker { get; }
        public float Width => Lines.Max(line => line.Width);
        public float Height => Lines.Count * 10;
        public bool IsRightToLeft => false;
        public IReadOnlyList<RichTextLine> Lines { get; }

        public RichTextCaret HitTest(int line, float x)
        {
            int position = Math.Clamp(Lines[line].Start + (int)MathF.Round(x / 10), Lines[line].Start, Lines[line].End);
            return new RichTextCaret(position, position == Lines[line].End && position > Lines[line].Start);
        }

        public float GetCaretX(int line, RichTextCaret caret) => (caret.Position - Lines[line].Start) * 10;

        public bool TryMoveVisually(int line, RichTextCaret caret, int direction, out RichTextCaret result)
        {
            int position = caret.Position + direction;
            result = new RichTextCaret(position, direction > 0);
            return position >= Lines[line].Start && position <= Lines[line].End;
        }

        public void AddSelection(int line, int start, int end, ICollection<RichTextRectangle> rectangles) =>
            rectangles.Add(new RichTextRectangle((start - Lines[line].Start) * 10, line * 10, (end - start) * 10, 10));
    }
}
