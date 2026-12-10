namespace ProGPU.RichText;

/// <summary>
/// Editable rich text. Positions are UTF-16 offsets and every paragraph except the last ends with '\n'; other line
/// endings are converted on the way in. Paragraphs are stored as immutable nodes, so an edit touches only the
/// paragraphs it reaches, and undo history and layouts can keep nodes instead of copies.
/// </summary>
public sealed class RichTextDocument
{
    private readonly List<RichTextNode> _nodes = [];
    private readonly StyledTextBuffer<RichTextRun, RichTextFormat> _scratch = new();
    private int[] _starts = [0];
    private int _validStarts = 1;
    private string? _text;
    private RichTextFormat _defaultFormat;
    private RichParagraphFormat _defaultParagraphFormat;

    public RichTextDocument(RichTextFormat? defaultFormat = null, RichParagraphFormat? defaultParagraphFormat = null)
    {
        _defaultFormat = defaultFormat ?? RichTextFormat.Default;
        _defaultParagraphFormat = defaultParagraphFormat?.Clone() ?? new RichParagraphFormat();
        _nodes.Add(new RichTextNode([], _defaultParagraphFormat, _defaultFormat));
        History = new RichTextHistory(this);
    }

    /// <summary>Raised after every edit, including undo and redo.</summary>
    public event Action<RichTextDocumentChange>? Changed;

    public RichTextHistory History { get; }
    public int Length { get; private set; }
    public int ParagraphCount => _nodes.Count;
    public long Version { get; private set; }

    public string Text => _text ??= string.Concat(_nodes.Select(static node => node.Text));

    /// <summary>Format of content loaded without its own. Changing it does not reformat existing text.</summary>
    public RichTextFormat DefaultFormat
    {
        get => _defaultFormat;
        set => _defaultFormat = value ?? throw new ArgumentNullException(nameof(value));
    }

    public RichParagraphFormat DefaultParagraphFormat
    {
        get => _defaultParagraphFormat.Clone();
        set => _defaultParagraphFormat = (value ?? throw new ArgumentNullException(nameof(value))).Clone();
    }

    internal IReadOnlyList<RichTextNode> Nodes => _nodes;

    public RichTextParagraph GetParagraph(int index)
    {
        RichTextNode node = _nodes[index];
        return new RichTextParagraph(GetParagraphStart(index), node.ContentLength, node.Format.Clone())
        {
            IsTableRow = node.Format.IsTableRow,
            TableCellRightEdges = (float[]?)node.Format.TableCellRightEdges?.Clone()
        };
    }

    public int GetParagraphStart(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_nodes.Count, nameof(index));
        if (_starts.Length < _nodes.Count) Array.Resize(ref _starts, Math.Max(_nodes.Count, _starts.Length * 2));
        for (; _validStarts <= index; _validStarts++)
            _starts[_validStarts] = _starts[_validStarts - 1] + _nodes[_validStarts - 1].Length;
        return _starts[index];
    }

    /// <summary>The paragraph holding the character at a position; the end of the document is in the last one.</summary>
    public int FindParagraph(int position)
    {
        position = Math.Clamp(position, 0, Length);
        GetParagraphStart(_nodes.Count - 1);
        int index = Array.BinarySearch(_starts, 0, _nodes.Count, position);
        return index >= 0 ? index : ~index - 1;
    }

    public string GetText(int start, int length)
    {
        ClampRange(ref start, ref length);
        return length == 0 ? string.Empty : Text.Substring(start, length);
    }

    /// <summary>The format of the character at a position, or of the final paragraph mark at the end.</summary>
    public RichTextFormat GetFormatAt(int position)
    {
        int paragraph = FindParagraph(position);
        return _nodes[paragraph].GetFormatAt(Math.Clamp(position, 0, Length) - GetParagraphStart(paragraph));
    }

    /// <summary>The format typed text gets at a position: that of the preceding character in the same paragraph.</summary>
    public RichTextFormat GetInsertionFormat(int position)
    {
        position = Math.Clamp(position, 0, Length);
        return GetFormatAt(position > GetParagraphStart(FindParagraph(position)) ? position - 1 : position);
    }

    public RichTextRun[] GetRuns(int start, int length)
    {
        ClampRange(ref start, ref length);
        if (length == 0) return [];
        int first = FindParagraph(start), last = FindParagraph(start + length - 1), origin = GetParagraphStart(first);
        LoadScratch(first, last);
        return _scratch.GetSpans(start - origin, length);
    }

    /// <summary>A range with its formats. A range that stops inside a paragraph still carries its format.</summary>
    public RichTextContent GetContent(int start, int length)
    {
        ClampRange(ref start, ref length);
        int end = start + length;
        var paragraphs = new List<RichTextParagraph>();
        for (int index = FindParagraph(start); index < _nodes.Count; index++)
        {
            RichTextParagraph paragraph = GetParagraph(index);
            int from = Math.Max(start, paragraph.Start);
            if (from > end) break;
            int to = Math.Min(end, paragraph.Start + paragraph.Length);
            paragraphs.Add(paragraph with { Start = from - start, Length = to - from });
        }
        return new RichTextContent
        {
            Runs = GetRuns(start, length),
            Paragraphs = [.. paragraphs],
            DefaultFormat = DefaultFormat,
            DefaultParagraphFormat = DefaultParagraphFormat
        };
    }

    /// <summary>Replaces the whole document and clears the undo history.</summary>
    public void Load(RichTextContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        RichTextNode[] loaded = CreateNodes(content);
        Commit(0, _nodes.Count, loaded, new RichTextDocumentChange(0, Length, 0, 0, _nodes.Count, loaded.Length, true));
        History.Clear();
    }

    /// <summary>Replaces a range with plain text and returns the length inserted.</summary>
    public int Replace(int start, int length, string? text, RichTextFormat? format = null)
    {
        ClampRange(ref start, ref length);
        text = NormalizeLineEndings(text);
        format ??= length > 0 ? GetFormatAt(start) : GetInsertionFormat(start);
        Replace(start, length, text.Length == 0 ? [] : [new RichTextRun(text, format)], null, format);
        return text.Length;
    }

    /// <summary>
    /// Replaces a range with formatted content and returns the length inserted. Whole paragraphs keep their own
    /// paragraph format; fragments that join existing text take the format of that text.
    /// </summary>
    public int Replace(int start, int length, RichTextContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ClampRange(ref start, ref length);
        RichTextNode[] nodes = CreateNodes(content);
        RichTextRun[] runs = [.. nodes.SelectMany(static node => node.Runs)];
        Replace(start, length, runs, nodes, nodes[^1].EndFormat);
        return nodes.Sum(static node => node.Length);
    }

    public void SetFormat(int start, int length, Func<RichTextFormat, RichTextFormat> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        ClampRange(ref start, ref length);
        bool reachesEnd = start + length == Length;
        if (length == 0 && !(reachesEnd && _nodes[^1].ContentLength == 0)) return;
        int first = FindParagraph(start), last = reachesEnd ? _nodes.Count - 1 : FindParagraph(start + length - 1);
        LoadScratch(first, last);
        _scratch.SetStyle(start - GetParagraphStart(first), length, transform);
        // The final paragraph mark has no character of its own, so it changes with its whole paragraph.
        RichTextFormat? endFormat = last < _nodes.Count - 1 ? null
            : reachesEnd && start <= GetParagraphStart(last) ? transform(_nodes[last].EndFormat)
            : _nodes[last].EndFormat;
        RichTextNode[] changed = Split(_scratch.Spans, endFormat, index => _nodes[first + index].Format);
        Commit(first, last - first + 1, changed,
            new RichTextDocumentChange(start, length, length, first, changed.Length, changed.Length, false));
    }

    /// <summary>Changes the format of every paragraph a range touches.</summary>
    public void SetParagraphFormat(int start, int length, Action<RichParagraphFormat> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        ClampRange(ref start, ref length);
        int first = FindParagraph(start), last = length == 0 ? first : FindParagraph(start + length - 1);
        var changed = new RichTextNode[last - first + 1];
        for (int index = 0; index < changed.Length; index++)
        {
            RichTextNode node = _nodes[first + index];
            RichParagraphFormat format = node.Format.Clone();
            change(format);
            changed[index] = new RichTextNode(node.Runs, format, node.EndFormat);
        }
        Commit(first, changed.Length, changed,
            new RichTextDocumentChange(start, length, length, first, changed.Length, changed.Length, false));
    }

    /// <summary>The value every character in a range shares, or false when they differ.</summary>
    public bool TryGetUniform<T>(int start, int length, Func<RichTextFormat, T> selector, out T value)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ClampRange(ref start, ref length);
        if (length == 0)
        {
            value = selector(GetInsertionFormat(start));
            return true;
        }
        value = selector(GetFormatAt(start));
        for (int index = FindParagraph(start), position = GetParagraphStart(index);
             index < _nodes.Count && position < start + length; index++)
        {
            foreach (RichTextRun run in _nodes[index].Runs)
            {
                if (position >= start + length) break;
                if (position + run.Text.Length > start &&
                    !EqualityComparer<T>.Default.Equals(value, selector(run.Format))) return false;
                position += run.Text.Length;
            }
        }
        return true;
    }

    /// <summary>Puts recorded nodes back without recording the edit again.</summary>
    internal void Apply(int first, int count, RichTextNode[] nodes, RichTextDocumentChange change)
    {
        for (int index = first; index < first + count; index++) Length -= _nodes[index].Length;
        foreach (RichTextNode node in nodes) Length += node.Length;
        _nodes.RemoveRange(first, count);
        _nodes.InsertRange(first, nodes);
        _validStarts = Math.Min(_validStarts, first + 1);
        _text = null;
        Version++;
        Changed?.Invoke(change);
    }

    private void Commit(int first, int count, RichTextNode[] nodes, RichTextDocumentChange change)
    {
        change = change with { NewLength = change.OldLength + nodes.Sum(static node => node.Length) - RangeLength(first, count) };
        RichTextNode[] replaced = [.. _nodes.GetRange(first, count)];
        History.Record(replaced, nodes, change);
        Apply(first, count, nodes, change);
    }

    private int RangeLength(int first, int count)
    {
        int length = 0;
        for (int index = first; index < first + count; index++) length += _nodes[index].Length;
        return length;
    }

    private void Replace(int start, int length, RichTextRun[] runs, RichTextNode[]? inserted, RichTextFormat insertedEnd)
    {
        if (length == 0 && runs.Length == 0) return;
        int end = start + length;
        int first = FindParagraph(start), last = FindParagraph(end), origin = GetParagraphStart(first);
        bool hasPrefix = start > origin;
        bool hasSuffix = end < GetParagraphStart(last) + _nodes[last].ContentLength;
        RichParagraphFormat firstFormat = _nodes[first].Format;
        // Text before the range keeps its paragraph's format, and so does text that replaces whole paragraphs.
        RichParagraphFormat joinedFormat = hasPrefix || (!hasSuffix && runs.Length > 0) ? firstFormat : _nodes[last].Format;
        RichTextFormat? endFormat = last < _nodes.Count - 1 ? null
            : !hasPrefix && !hasSuffix && runs.Length > 0 ? insertedEnd
            : _nodes[last].EndFormat;

        LoadScratch(first, last);
        _scratch.Replace(start - origin, length, runs);
        int lastInserted = inserted is null ? 0 : inserted.Length - 1;
        int count = runs.Sum(static run => run.Text.Count(static c => c == '\n')) + 1;
        RichTextNode[] changed = Split(_scratch.Spans, endFormat, index =>
        {
            if (inserted is null) return index < count - 1 ? firstFormat : joinedFormat;
            if (index == 0 && hasPrefix) return firstFormat;
            if (index < lastInserted) return inserted[index].Format;
            return hasSuffix || inserted[lastInserted].ContentLength == 0 ? _nodes[last].Format : inserted[lastInserted].Format;
        });
        Commit(first, last - first + 1, changed,
            new RichTextDocumentChange(start, length, 0, first, last - first + 1, changed.Length, true));
    }

    private void LoadScratch(int first, int last)
    {
        _scratch.Reset(_nodes.GetRange(first, last - first + 1).SelectMany(static node => node.Runs));
    }

    private RichTextNode[] CreateNodes(RichTextContent content)
    {
        var runs = new List<RichTextRun>(content.Runs.Length);
        foreach (RichTextRun run in content.Runs) runs.Add(run with { Text = NormalizeLineEndings(run.Text) });
        RichTextFormat endFormat = runs.Count > 0 ? runs[^1].Format : content.DefaultFormat ?? _defaultFormat;
        RichParagraphFormat fallback = content.DefaultParagraphFormat ?? _defaultParagraphFormat;
        int position = 0, paragraph = 0;
        var formats = new List<RichParagraphFormat>();
        foreach (int length in LineLengths(runs))
        {
            while (paragraph < content.Paragraphs.Length - 1 && content.Paragraphs[paragraph + 1].Start <= position) paragraph++;
            if (content.Paragraphs.Length == 0)
            {
                formats.Add(fallback);
            }
            else
            {
                RichTextParagraph source = content.Paragraphs[paragraph];
                RichParagraphFormat format = source.Format.Clone();
                if (position > source.Start)
                {
                    // A line break inside a paragraph becomes its own paragraph, without a second marker or indent.
                    format.ListType = RichTextMarker.None;
                    format.FirstLineIndent = 0;
                }
                formats.Add(format);
            }
            position += length;
        }
        return Split(runs, endFormat, index => formats[index]);
    }

    private static IEnumerable<int> LineLengths(List<RichTextRun> runs)
    {
        int length = 0;
        foreach (RichTextRun run in runs)
        {
            foreach (char character in run.Text)
            {
                length++;
                if (character != '\n') continue;
                yield return length;
                length = 0;
            }
        }
        yield return length;
    }

    /// <summary>Cuts runs into paragraphs. Without an end format the runs stop at a '\n', before the last paragraph.</summary>
    private static RichTextNode[] Split(IReadOnlyList<RichTextRun> runs, RichTextFormat? endFormat,
        Func<int, RichParagraphFormat> format)
    {
        var nodes = new List<RichTextNode>();
        var current = new List<RichTextRun>();
        foreach (RichTextRun run in runs)
        {
            int start = 0;
            for (int end; (end = run.Text.IndexOf('\n', start)) >= 0; start = end + 1)
            {
                current.Add(start == 0 && end == run.Text.Length - 1 ? run : run with { Text = run.Text[start..(end + 1)] });
                nodes.Add(new RichTextNode([.. current], format(nodes.Count), run.Format));
                current.Clear();
            }
            if (start < run.Text.Length) current.Add(start == 0 ? run : run with { Text = run.Text[start..] });
        }
        if (endFormat is not null) nodes.Add(new RichTextNode([.. current], format(nodes.Count), endFormat));
        return [.. nodes];
    }

    private void ClampRange(ref int start, ref int length)
    {
        start = Math.Clamp(start, 0, Length);
        length = Math.Clamp(length, 0, Length - start);
    }

    private static string NormalizeLineEndings(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty
        : text.Contains('\r') ? text.Replace("\r\n", "\n").Replace('\r', '\n')
        : text;
}
