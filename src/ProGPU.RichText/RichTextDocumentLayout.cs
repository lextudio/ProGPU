namespace ProGPU.RichText;

/// <summary>
/// Stacks a document's paragraphs and answers caret, hit-test, movement and selection queries in document
/// coordinates. Paragraphs are formatted when a query first needs them and again only after they change. Results
/// keep their size, but only recently used paragraphs keep their glyphs.
/// </summary>
public sealed class RichTextDocumentLayout : IDisposable
{
    private const int MaximumRetainedParagraphs = 1024;

    private sealed class Slot(RichTextNode node)
    {
        public RichTextNode Node { get; } = node;
        public int ListNumber { get; set; }
        public bool IsMeasured { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
        public int LineCount { get; set; }
        public IRichParagraphLayout? Layout { get; set; }
    }

    private readonly RichTextDocument _document;
    private readonly IRichParagraphFormatter _formatter;
    private readonly List<Slot> _slots;
    private readonly Queue<Slot> _retained = new();
    private float[] _tops = [0];
    private int[] _firstLines = [0];
    private int _validTops = 1;
    private float _width;
    private float _scale = 1f;
    private bool _wordWrap = true;

    public RichTextDocumentLayout(RichTextDocument document, IRichParagraphFormatter formatter)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(formatter);
        _document = document;
        _formatter = formatter;
        _slots = [.. document.Nodes.Select(static node => new Slot(node))];
        UpdateListNumbers(0, _slots.Count);
        document.Changed += OnDocumentChanged;
    }

    /// <summary>Width available to every paragraph, in layout units.</summary>
    public float Width
    {
        get => _width;
        set
        {
            if (!float.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_width == value) return;
            _width = value;
            InvalidateAll();
        }
    }

    /// <summary>Layout units per point: the target's dots per inch over 72, times any zoom.</summary>
    public float Scale
    {
        get => _scale;
        set
        {
            if (!float.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_scale == value) return;
            _scale = value;
            InvalidateAll();
        }
    }

    public bool WordWrap
    {
        get => _wordWrap;
        set
        {
            if (_wordWrap == value) return;
            _wordWrap = value;
            InvalidateAll();
        }
    }

    public float ContentHeight => GetTop(_slots.Count);
    public int LineCount
    {
        get
        {
            GetTop(_slots.Count);
            return _firstLines[_slots.Count];
        }
    }

    public float ContentWidth
    {
        get
        {
            float width = 0;
            for (int index = 0; index < _slots.Count; index++) width = Math.Max(width, Measure(index).Width);
            return width;
        }
    }

    public void Dispose() => _document.Changed -= OnDocumentChanged;

    /// <summary>Formats everything again, for example after the available fonts change.</summary>
    public void InvalidateAll()
    {
        foreach (Slot slot in _slots) Invalidate(slot);
        _retained.Clear();
        _validTops = 1;
    }

    /// <summary>A paragraph's layout and the top of its first line.</summary>
    public (IRichParagraphLayout Layout, float Top) GetParagraph(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_slots.Count, nameof(index));
        return (Format(index), GetTop(index) + SpaceBefore(index));
    }

    /// <summary>The paragraphs that reach into a vertical range, as a first index and a count.</summary>
    public (int First, int Count) GetParagraphsBetween(float top, float bottom)
    {
        int first = FindParagraphAt(top), last = FindParagraphAt(Math.Max(top, bottom));
        return (first, last - first + 1);
    }

    public RichTextLine GetLine(int line)
    {
        (int paragraph, int local) = FindLine(line);
        return ToDocument(paragraph, Format(paragraph).Lines[local]);
    }

    public int GetLineFromCaret(RichTextCaret caret)
    {
        (int paragraph, int local) = Locate(caret);
        GetTop(paragraph);
        return _firstLines[paragraph] + local;
    }

    /// <summary>The caret's position as a rectangle without width.</summary>
    public RichTextRectangle GetCaretBounds(RichTextCaret caret)
    {
        (int paragraph, int local) = Locate(caret);
        IRichParagraphLayout layout = Format(paragraph);
        RichTextLine line = ToDocument(paragraph, layout.Lines[local]);
        float x = layout.GetCaretX(local, ToParagraph(paragraph, caret));
        return new RichTextRectangle(x, line.Top, 0, line.Height);
    }

    /// <summary>The caret nearest a point.</summary>
    public RichTextCaret HitTest(float x, float y)
    {
        int paragraph = FindParagraphAt(y);
        IRichParagraphLayout layout = Format(paragraph);
        float localY = y - GetTop(paragraph) - SpaceBefore(paragraph);
        int line = 0;
        while (line < layout.Lines.Count - 1 && localY >= layout.Lines[line].Top + layout.Lines[line].Height) line++;
        return FromParagraph(paragraph, layout.HitTest(line, x));
    }

    /// <summary>
    /// Moves the caret. <paramref name="preferredX"/> is the column that vertical movement keeps; pass null to start
    /// from the caret, and pass the returned value to the next vertical movement.
    /// </summary>
    public RichTextCaret Move(RichTextCaret caret, RichTextMovement movement, ref float? preferredX)
    {
        (int paragraph, int local) = Locate(caret);
        IRichParagraphLayout layout = Format(paragraph);
        RichTextLine line = layout.Lines[local];
        if (movement is RichTextMovement.Up or RichTextMovement.Down)
        {
            preferredX ??= layout.GetCaretX(local, ToParagraph(paragraph, caret));
            local += movement == RichTextMovement.Up ? -1 : 1;
            if (local < 0)
            {
                if (paragraph == 0) return caret;
                local = (layout = Format(--paragraph)).Lines.Count - 1;
            }
            else if (local == layout.Lines.Count)
            {
                if (paragraph == _slots.Count - 1) return caret;
                layout = Format(++paragraph);
                local = 0;
            }
            return FromParagraph(paragraph, layout.HitTest(local, preferredX.Value));
        }

        preferredX = null;
        switch (movement)
        {
            case RichTextMovement.LineStart:
                return FromParagraph(paragraph, new RichTextCaret(line.Start));
            case RichTextMovement.LineEnd:
                return FromParagraph(paragraph, new RichTextCaret(line.End, line.End > line.Start));
            default:
                int direction = movement == RichTextMovement.Left ? -1 : 1;
                bool forward = direction > 0 != layout.IsRightToLeft;
                if (layout.TryMoveVisually(local, ToParagraph(paragraph, caret), direction, out RichTextCaret moved))
                {
                    // The end of a wrapped line is the start of the next one, and that is where the caret goes.
                    if (forward && moved.Position == line.End && local < layout.Lines.Count - 1)
                        moved = new RichTextCaret(moved.Position);
                    return FromParagraph(paragraph, moved);
                }
                return MoveAcrossLine(caret, paragraph, local, forward, direction);
        }
    }

    /// <summary>Rectangles that cover a range, including a narrow one for each selected paragraph break.</summary>
    public IReadOnlyList<RichTextRectangle> GetSelectionRectangles(int start, int length)
    {
        start = Math.Clamp(start, 0, _document.Length);
        int end = start + Math.Clamp(length, 0, _document.Length - start);
        var result = new List<RichTextRectangle>();
        if (start == end) return result;
        for (int paragraph = _document.FindParagraph(start); paragraph < _slots.Count; paragraph++)
        {
            int origin = _document.GetParagraphStart(paragraph);
            if (origin >= end) break;
            AddSelection(paragraph, start - origin, end - origin, result);
        }
        return result;
    }

    /// <summary>Adds one paragraph's part of a selection, given in positions relative to that paragraph.</summary>
    public void AddSelection(int paragraph, int start, int end, ICollection<RichTextRectangle> rectangles)
    {
        (IRichParagraphLayout layout, float top) = GetParagraph(paragraph);
        RichTextNode node = _slots[paragraph].Node;
        var local = new List<RichTextRectangle>();
        for (int index = 0; index < layout.Lines.Count; index++)
        {
            RichTextLine line = layout.Lines[index];
            int from = Math.Max(start, line.Start), to = Math.Min(end, line.End);
            if (from < to) layout.AddSelection(index, from, to, local);
        }
        if (start <= node.ContentLength && end > node.ContentLength && node.Length > node.ContentLength)
        {
            RichTextLine last = layout.Lines[^1];
            float width = last.Height / 4f;
            float x = layout.IsRightToLeft ? last.Left - width : last.Left + last.Width;
            local.Add(new RichTextRectangle(x, last.Top, width, last.Height));
        }
        foreach (RichTextRectangle rectangle in local) rectangles.Add(rectangle with { Y = rectangle.Y + top });
    }

    private RichTextCaret MoveAcrossLine(RichTextCaret caret, int paragraph, int local, bool forward, int direction)
    {
        IRichParagraphLayout layout = Format(paragraph);
        bool sameParagraph = forward ? local < layout.Lines.Count - 1 : local > 0;
        if (!sameParagraph)
        {
            if (forward ? paragraph == _slots.Count - 1 : paragraph == 0) return caret;
            paragraph += forward ? 1 : -1;
            layout = Format(paragraph);
            return FromParagraph(paragraph, forward
                ? new RichTextCaret(0)
                : new RichTextCaret(_slots[paragraph].Node.ContentLength, _slots[paragraph].Node.ContentLength > 0));
        }
        local += forward ? 1 : -1;
        RichTextLine line = layout.Lines[local];
        // Both sides of a soft break are one position, so step past it.
        var edge = forward ? new RichTextCaret(line.Start) : new RichTextCaret(line.End, true);
        return FromParagraph(paragraph,
            layout.TryMoveVisually(local, edge, direction, out RichTextCaret moved) ? moved : edge);
    }

    private (int Paragraph, int Line) Locate(RichTextCaret caret)
    {
        int paragraph = _document.FindParagraph(caret.Position);
        RichTextCaret local = ToParagraph(paragraph, caret);
        IReadOnlyList<RichTextLine> lines = Format(paragraph).Lines;
        int line = 0;
        while (line < lines.Count - 1 &&
               (local.Position > lines[line].End || (local.Position == lines[line].End && !local.Trailing))) line++;
        return (paragraph, line);
    }

    private RichTextCaret ToParagraph(int paragraph, RichTextCaret caret) =>
        caret with { Position = Math.Clamp(caret.Position, 0, _document.Length) - _document.GetParagraphStart(paragraph) };

    private RichTextCaret FromParagraph(int paragraph, RichTextCaret caret) =>
        caret with { Position = caret.Position + _document.GetParagraphStart(paragraph) };

    private RichTextLine ToDocument(int paragraph, RichTextLine line)
    {
        int start = _document.GetParagraphStart(paragraph);
        return line with
        {
            Start = line.Start + start,
            End = line.End + start,
            Top = line.Top + GetTop(paragraph) + SpaceBefore(paragraph)
        };
    }

    private (int Paragraph, int Line) FindLine(int line)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)line, (uint)LineCount, nameof(line));
        int index = Array.BinarySearch(_firstLines, 0, _slots.Count, line);
        if (index < 0) index = ~index - 1;
        return (index, line - _firstLines[index]);
    }

    private int FindParagraphAt(float y)
    {
        // Measure only as far down as the coordinate reaches.
        while (_validTops <= _slots.Count && _tops[_validTops - 1] <= y) GetTop(_validTops);
        int index = Array.BinarySearch(_tops, 0, Math.Min(_validTops, _slots.Count), y);
        return index >= 0 ? index : Math.Max(0, ~index - 1);
    }

    private float GetTop(int index)
    {
        if (_tops.Length <= _slots.Count)
        {
            int size = Math.Max(_slots.Count + 1, _tops.Length * 2);
            Array.Resize(ref _tops, size);
            Array.Resize(ref _firstLines, size);
        }
        for (; _validTops <= index; _validTops++)
        {
            int previous = _validTops - 1;
            Slot slot = Measure(previous);
            _tops[_validTops] = _tops[previous] + SpaceBefore(previous) + slot.Height +
                Math.Max(0, slot.Node.Format.SpaceAfter) * _scale;
            _firstLines[_validTops] = _firstLines[previous] + slot.LineCount;
        }
        return _tops[index];
    }

    private float SpaceBefore(int index) => Math.Max(0, _slots[index].Node.Format.SpaceBefore) * _scale;

    private Slot Measure(int index)
    {
        if (!_slots[index].IsMeasured) Format(index);
        return _slots[index];
    }

    private IRichParagraphLayout Format(int index)
    {
        Slot slot = _slots[index];
        if (slot.Layout is { } current) return current;
        RichTextNode node = slot.Node;
        RichTextRun[] runs = node.Runs;
        if (node.Length > node.ContentLength)
        {
            RichTextRun last = runs[^1];
            runs = last.Text.Length == 1 ? runs[..^1] : [.. runs[..^1], last with { Text = last.Text[..^1] }];
        }
        IRichParagraphLayout layout = _formatter.Format(new RichParagraphRequest
        {
            Runs = runs,
            EndFormat = node.EndFormat,
            Format = node.Format,
            Marker = RichTextListMarker.IsList(node.Format)
                ? RichTextListMarker.Format(node.Format.ListType, slot.ListNumber)
                : null,
            Width = _width,
            WordWrap = _wordWrap,
            Scale = _scale
        });
        slot.Layout = layout;
        slot.Width = layout.Width;
        slot.Height = layout.Height;
        slot.LineCount = layout.Lines.Count;
        slot.IsMeasured = true;
        _retained.Enqueue(slot);
        if (_retained.Count > MaximumRetainedParagraphs) _retained.Dequeue().Layout = null;
        return layout;
    }

    private static void Invalidate(Slot slot)
    {
        slot.IsMeasured = false;
        slot.Layout = null;
    }

    private void OnDocumentChanged(RichTextDocumentChange change)
    {
        _slots.RemoveRange(change.FirstParagraph, change.OldParagraphCount);
        _slots.InsertRange(change.FirstParagraph,
            Enumerable.Range(change.FirstParagraph, change.NewParagraphCount).Select(index => new Slot(_document.Nodes[index])));
        _validTops = Math.Min(_validTops, change.FirstParagraph + 1);
        UpdateListNumbers(change.FirstParagraph, change.NewParagraphCount);
    }

    private void UpdateListNumbers(int first, int count)
    {
        // Numbers can change only up to the next paragraph outside a list.
        for (int index = first; index < _slots.Count; index++)
        {
            Slot slot = _slots[index];
            if (!RichTextListMarker.IsList(slot.Node.Format))
            {
                if (index >= first + count) break;
                continue;
            }
            int number = GetListNumber(index);
            if (number == slot.ListNumber) continue;
            slot.ListNumber = number;
            Invalidate(slot);
            _validTops = Math.Min(_validTops, index + 1);
        }
    }

    private int GetListNumber(int index)
    {
        RichParagraphFormat format = _slots[index].Node.Format;
        for (int previous = index - 1; previous >= 0; previous--)
        {
            RichParagraphFormat other = _slots[previous].Node.Format;
            if (!RichTextListMarker.IsList(other) || other.ListLevelIndex < format.ListLevelIndex) break;
            if (other.ListLevelIndex > format.ListLevelIndex) continue;
            if (other.ListType != format.ListType || other.ListStart != format.ListStart) break;
            return _slots[previous].ListNumber + 1;
        }
        return format.ListStart;
    }
}
