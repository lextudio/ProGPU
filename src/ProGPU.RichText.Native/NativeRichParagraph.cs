using System.Numerics;
using ProGPU.Backend.Native;

namespace ProGPU.RichText.Native;

/// <summary>
/// Glyphs on one line that share a format and a face. The run's box also covers text without glyphs, such as tabs,
/// so backgrounds and underlines can use it directly.
/// </summary>
/// <param name="FontSize">Em size in layout units, after any sub- or superscript reduction.</param>
/// <param name="X">Left edge of the box.</param>
/// <param name="Baseline">The run's own baseline, including any raised or lowered offset.</param>
/// <param name="Positions">Glyph origins relative to the paragraph.</param>
public sealed record RichGlyphRun(
    int Line,
    RichTextFormat Format,
    RichTextFontFace Face,
    float FontSize,
    float X,
    float Width,
    float Baseline,
    ushort[] GlyphIndices,
    Vector2[] Positions);

/// <summary>A paragraph laid out by <see cref="NativeRichParagraphFormatter"/>.</summary>
public sealed class NativeRichParagraph : IRichParagraphLayout
{
    /// <summary>Where the native counterpart of a visual line is.</summary>
    internal readonly record struct NativeLine(
        NativeTextParagraphSnapshot? Snapshot, int Index, NativeTextLineIndex? LineIndex);

    private readonly NativeLine[] _nativeLines;
    private readonly RichTextLine[] _lines;
    private readonly RichTextSegment[] _segments;

    internal NativeRichParagraph(RichTextLine[] lines, NativeLine[] nativeLines, RichTextSegment[] segments,
        bool isRightToLeft, NativeRichParagraph? marker, Vector2 markerOrigin)
    {
        _lines = lines;
        _nativeLines = nativeLines;
        _segments = segments;
        IsRightToLeft = isRightToLeft;
        Height = lines[^1].Top + lines[^1].Height;
        foreach (RichTextLine line in lines) Width = Math.Max(Width, line.Left + line.Width);
        GlyphRuns = CreateGlyphRuns(marker, markerOrigin);
    }

    public float Width { get; }
    public float Height { get; }
    public bool IsRightToLeft { get; }
    public IReadOnlyList<RichTextLine> Lines => _lines;

    /// <summary>Everything to paint, list marker included, by line.</summary>
    public IReadOnlyList<RichGlyphRun> GlyphRuns { get; }

    public RichTextCaret HitTest(int line, float x)
    {
        ReadOnlySpan<NativeTextClusterBox> boxes = GetBoxes(line);
        if (boxes.IsEmpty) return new RichTextCaret(_lines[line].Start);
        NativeTextStatus.Check(NativeTextInteractionInterop.HitTest(
            boxes, x - _lines[line].Left, boxes[0].Y, out NativeTextHitTestResult hit));
        return new RichTextCaret(hit.InputPosition, hit.Trailing != 0);
    }

    public float GetCaretX(int line, RichTextCaret caret)
    {
        ReadOnlySpan<NativeTextCaretStop> carets = GetCarets(line);
        return carets.IsEmpty ? _lines[line].Left : _lines[line].Left + carets[FindCaret(carets, caret)].X;
    }

    public bool TryMoveVisually(int line, RichTextCaret caret, int direction, out RichTextCaret result)
    {
        ReadOnlySpan<NativeTextCaretStop> carets = GetCarets(line);
        result = caret;
        if (carets.IsEmpty) return false;
        int current = FindCaret(carets, caret);
        // Neighbouring characters share an edge, and hidden text has no width. Move to the next different place.
        for (int index = current + direction; (uint)index < (uint)carets.Length; index += direction)
        {
            if (Math.Abs(carets[index].X - carets[current].X) < 0.01f) continue;
            result = new RichTextCaret(carets[index].InputPosition, carets[index].Trailing != 0);
            return true;
        }
        return false;
    }

    public void AddSelection(int line, int start, int end, ICollection<RichTextRectangle> rectangles)
    {
        ReadOnlySpan<NativeTextClusterBox> boxes = GetBoxes(line);
        if (boxes.IsEmpty) return;
        var output = new NativeTextRectangle[boxes.Length];
        NativeTextStatus.Check(
            NativeTextInteractionInterop.GetSelection(boxes, start, end, output, out uint written));
        for (int index = 0; index < written; index++)
        {
            rectangles.Add(new RichTextRectangle(
                _lines[line].Left + output[index].X, _lines[line].Top, output[index].Width, _lines[line].Height));
        }
    }

    private static int FindCaret(ReadOnlySpan<NativeTextCaretStop> carets, RichTextCaret caret)
    {
        int best = 0;
        long bestDistance = long.MaxValue;
        for (int index = 0; index < carets.Length; index++)
        {
            long distance = Math.Abs((long)carets[index].InputPosition - caret.Position) * 2 +
                (carets[index].Trailing != 0 == caret.Trailing ? 0 : 1);
            if (distance >= bestDistance) continue;
            best = index;
            bestDistance = distance;
        }
        return best;
    }

    private ReadOnlySpan<NativeTextClusterBox> GetBoxes(int line) =>
        _nativeLines[line] is { Snapshot: { } snapshot, LineIndex: { } lines } native
            ? snapshot.Boxes.Span[lines.GetBoxes(native.Index)] : default;

    private ReadOnlySpan<NativeTextCaretStop> GetCarets(int line) =>
        _nativeLines[line] is { Snapshot: { } snapshot, LineIndex: { } lines } native
            ? snapshot.Carets.Span[lines.GetCarets(native.Index)] : default;

    private RichGlyphRun[] CreateGlyphRuns(NativeRichParagraph? marker, Vector2 markerOrigin)
    {
        var runs = new List<RichGlyphRun>();
        if (marker is not null)
        {
            foreach (RichGlyphRun run in marker.GlyphRuns)
            {
                runs.Add(run with
                {
                    X = run.X + markerOrigin.X,
                    Baseline = run.Baseline + markerOrigin.Y,
                    Positions = Array.ConvertAll(run.Positions, position => position + markerOrigin)
                });
            }
        }

        var indices = new List<ushort>();
        var positions = new List<Vector2>();
        for (int line = 0; line < _lines.Length; line++)
        {
            if (_nativeLines[line].Snapshot is not { } snapshot) continue;
            NativePositionedTextLine native = snapshot.Lines.Span[_nativeLines[line].Index];
            ReadOnlySpan<NativePositionedTextGlyph> glyphs =
                snapshot.Glyphs.Span.Slice((int)native.GlyphStart, (int)native.GlyphCount);
            for (int first = 0; first < glyphs.Length;)
            {
                RichTextSegment segment = FindSegment(glyphs[first].Cluster);
                float baseline = _lines[line].Top + _lines[line].Baseline - segment.Raise;
                float x = glyphs[first].X, right = x;
                int next = first;
                for (; next < glyphs.Length && ReferenceEquals(FindSegment(glyphs[next].Cluster), segment); next++)
                {
                    NativePositionedTextGlyph glyph = glyphs[next];
                    right = Math.Max(right, glyph.X + glyph.AdvanceX);
                    x = Math.Min(x, glyph.X);
                    if (glyph.GlyphId is NativeTextParagraphSnapshot.InlineObjectGlyphId or NativeTextParagraphSnapshot.TabGlyphId)
                        continue;
                    indices.Add((ushort)glyph.GlyphId);
                    positions.Add(new Vector2(_lines[line].Left + glyph.X, baseline + glyph.Y - native.BaselineY));
                }
                runs.Add(new RichGlyphRun(line, segment.Format, segment.Face, segment.FontSize,
                    _lines[line].Left + x, right - x, baseline, [.. indices], [.. positions]));
                indices.Clear();
                positions.Clear();
                first = next;
            }
        }
        return [.. runs];
    }

    private RichTextSegment FindSegment(int position)
    {
        int low = 0, high = _segments.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_segments[middle].Start <= position) low = middle;
            else high = middle - 1;
        }
        return _segments[low];
    }
}

/// <summary>Text with one format, face and size.</summary>
internal sealed record RichTextSegment(
    int Start, int Length, RichTextFormat Format, RichTextFontFace Face, float FontSize, float Raise);
