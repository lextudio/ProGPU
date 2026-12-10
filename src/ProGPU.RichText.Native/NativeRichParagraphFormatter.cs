using System.Globalization;
using System.Numerics;
using System.Text;
using ProGPU.Backend.Native;
using ProGPU.Text;

namespace ProGPU.RichText.Native;

/// <summary>
/// Formats rich paragraphs with the native text engine. The engine shapes, wraps and orders text; this class adds
/// font choice, indents, tab stops, line spacing and list markers.
/// </summary>
/// <remarks>
/// Fonts are copied into one native context and stay there, so share a formatter between documents. Not supported:
/// character spacing, justified tabs, and table cells, whose text is laid out as tabbed lines. Variable fonts are
/// measured at their default instance. A word longer than a line breaks only where the font shapes both sides
/// independently, so one that the font shapes as a whole stays on one line.
/// </remarks>
public sealed class NativeRichParagraphFormatter : IRichParagraphFormatter, IDisposable
{
    private const char ObjectCharacter = '￼';
    private const float ScriptSize = 2f / 3f;
    private const int MaximumTabPasses = 4;

    private readonly IRichTextFontResolver _fonts;
    private readonly Lock _lock = new();
    private readonly Dictionary<TtfFont, uint> _fontIndices = new(ReferenceEqualityComparer.Instance);
    private NativeTextShapingContext? _context;
    private bool _isDisposed;

    public NativeRichParagraphFormatter(IRichTextFontResolver fonts)
    {
        ArgumentNullException.ThrowIfNull(fonts);
        _fonts = fonts;
    }

    IRichParagraphLayout IRichParagraphFormatter.Format(RichParagraphRequest request) => Format(request);

    public NativeRichParagraph Format(RichParagraphRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            return FormatCore(request);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _isDisposed = true;
            _context?.Dispose();
            _context = null;
        }
    }

    private NativeRichParagraph FormatCore(RichParagraphRequest request)
    {
        RichParagraphFormat format = request.Format;
        float scale = request.Scale;
        bool wrap = request.WordWrap && request.Width > 0;
        bool rightToLeft = IsRightToLeft(request);
        float leading = Math.Max(0, format.LeftIndent) * scale;
        float trailing = Math.Max(0, format.RightIndent) * scale;
        float firstIndent = Math.Max(-leading, format.FirstLineIndent * scale);

        NativeRichParagraph? marker = null;
        float markerStart = leading + firstIndent;
        if (request.Marker is { Length: > 0 } markerText)
        {
            RichTextFormat source = request.Runs.Count > 0 ? request.Runs[0].Format : request.EndFormat;
            marker = FormatCore(new RichParagraphRequest
            {
                Runs = [new RichTextRun(markerText, CreateMarkerFormat(source))],
                EndFormat = source,
                Format = new RichParagraphFormat(),
                WordWrap = false,
                Scale = scale
            });
            // Text starts after a marker that fits in the hanging indent, or right behind a marker that does not.
            firstIndent = Math.Max(0, markerStart + marker.Width + marker.Lines[0].Height / 4f - leading);
        }

        float available = Math.Max(1, request.Width - leading - trailing);
        Content content = CreateContent(request);
        if (content.Text.Length == 0)
        {
            RichTextSegment segment = CreateSegment(0, 0, request.EndFormat, _fonts.Resolve(request.EndFormat), 1f, scale);
            (float ascent, float descent) = GetMetrics(segment);
            RichTextLine[] empty = [new RichTextLine(0, 0, 0, 0, 0, ascent + descent, ascent)];
            return Finish(request, empty, [default], [segment], rightToLeft, available, leading, trailing, firstIndent, marker, markerStart);
        }

        var lines = new List<RichTextLine>();
        var nativeLines = new List<NativeRichParagraph.NativeLine>();
        RichTextAlignment alignment = format.Alignment;
        bool justify = alignment == RichTextAlignment.Justify && wrap;
        float firstWidth = wrap ? Math.Max(1, available - firstIndent) : 0;
        NativeTextParagraphSnapshot snapshot = Shape(content, firstWidth, justify, rightToLeft, 0, format, scale,
            leading, leading + firstIndent);
        if (firstIndent != 0 && wrap && snapshot.Lines.Length > 1)
        {
            // The engine has one width for every line, so the first line and the rest are separate results.
            AddLines(snapshot, 1);
            int rest = snapshot.Lines.Span[0].InputEnd;
            snapshot = Shape(content, available, justify, rightToLeft, rest, format, scale, leading, leading);
        }
        AddLines(snapshot, snapshot.Lines.Length);
        return Finish(request, [.. lines], [.. nativeLines], content.Segments, rightToLeft, available, leading, trailing,
            firstIndent, marker, markerStart);

        void AddLines(NativeTextParagraphSnapshot source, int count)
        {
            float top = 0;
            int box = 0, caret = 0;
            for (int index = 0; index < count; index++)
            {
                NativePositionedTextLine line = source.Lines.Span[index];
                int firstBox = box, firstCaret = caret;
                while (box < source.Boxes.Length && source.Boxes.Span[box].LineIndex == index) box++;
                while (caret < source.Carets.Length && source.Carets.Span[caret].LineIndex == index) caret++;
                lines.Add(new RichTextLine(line.InputStart, line.InputEnd, 0, 0, line.Width, line.Height, line.BaselineY - top));
                nativeLines.Add(new NativeRichParagraph.NativeLine(source, index, firstBox..box, firstCaret..caret));
                top += line.Height;
            }
        }
    }

    /// <summary>Places lines: spacing, indents and alignment.</summary>
    private static NativeRichParagraph Finish(RichParagraphRequest request, RichTextLine[] lines,
        NativeRichParagraph.NativeLine[] nativeLines, RichTextSegment[] segments, bool rightToLeft, float available,
        float leading, float trailing, float firstIndent, NativeRichParagraph? marker, float markerStart)
    {
        RichTextAlignment alignment = request.Format.Alignment;
        if (alignment is RichTextAlignment.Undefined or RichTextAlignment.Justify)
            alignment = rightToLeft ? RichTextAlignment.Right : RichTextAlignment.Left;
        float top = 0;
        for (int index = 0; index < lines.Length; index++)
        {
            RichTextLine line = lines[index];
            float indent = index == 0 ? firstIndent : 0;
            float left = (rightToLeft ? trailing : leading + indent) + alignment switch
            {
                RichTextAlignment.Center => Math.Max(0, available - indent - line.Width) / 2,
                RichTextAlignment.Right => Math.Max(0, available - indent - line.Width),
                _ => 0
            };
            float height = GetLineHeight(request.Format, line.Height, request.Scale);
            // Extra space goes above the text.
            lines[index] = line with { Left = left, Top = top, Height = height, Baseline = line.Baseline + height - line.Height };
            top += height;
        }

        Vector2 markerOrigin = default;
        if (marker is not null)
        {
            // The marker keeps its distance from the text when the first line is centred or right aligned.
            float gap = leading + firstIndent - markerStart;
            markerOrigin = new Vector2(
                rightToLeft ? lines[0].Left + lines[0].Width + gap - marker.Width : lines[0].Left - gap,
                lines[0].Top + lines[0].Baseline - marker.Lines[0].Baseline);
        }
        return new NativeRichParagraph(lines, nativeLines, segments, rightToLeft, marker, markerOrigin);
    }

    private static float GetLineHeight(RichParagraphFormat format, float natural, float scale)
    {
        float spacing = format.LineSpacing;
        return format.LineSpacingRule switch
        {
            RichTextLineSpacing.OneAndHalf => natural * 1.5f,
            RichTextLineSpacing.Double => natural * 2f,
            RichTextLineSpacing.AtLeast when spacing > 0 => Math.Max(natural, spacing * scale),
            RichTextLineSpacing.Exactly when spacing > 0 => spacing * scale,
            RichTextLineSpacing.Multiple when spacing > 0 => natural * spacing,
            RichTextLineSpacing.Percent when spacing > 0 => natural * spacing / 100f,
            _ => natural
        };
    }

    private static bool IsRightToLeft(RichParagraphRequest request) =>
        request.Format.RightToLeft == RichTextToggle.On ||
        (request.Format.RightToLeft == RichTextToggle.Undefined && request.Runs.Count > 0 &&
            request.Runs[0].Format.Direction == RichTextDirection.RightToLeft);

    private static RichTextFormat CreateMarkerFormat(RichTextFormat source) => source with
    {
        IsUnderline = false,
        Underline = RichTextUnderline.None,
        IsStrikethrough = false,
        IsHidden = false,
        IsSubscript = false,
        IsSuperscript = false,
        BaselineOffset = 0,
        Background = null,
        Link = null,
        EmbeddedObject = null
    };

    // ---- Text and fonts

    /// <summary>
    /// The text the engine sees. Tabs, hidden characters and pictures are object characters there, with the widths
    /// in <see cref="Objects"/>; every position still matches the source.
    /// </summary>
    private sealed record Content(
        string Text,
        RichTextSegment[] Segments,
        NativeTextParagraphStyle[] Styles,
        NativeTextStyleMetrics[] Metrics,
        NativeTextParagraphInlineObject[] Objects,
        int[] Tabs);

    private Content CreateContent(RichParagraphRequest request)
    {
        var text = new StringBuilder();
        var segments = new List<RichTextSegment>();
        var objects = new List<NativeTextParagraphInlineObject>();
        var tabs = new List<int>();
        float scale = request.Scale;
        foreach (RichTextRun run in request.Runs)
        {
            RichTextFormat format = run.Format;
            RichTextFontFace requested = _fonts.Resolve(format);
            RichTextFontFace previous = requested;
            for (int index = 0; index < run.Text.Length;)
            {
                int position = text.Length;
                Rune.DecodeFromUtf16(run.Text.AsSpan(index), out Rune rune, out int length);
                float size = 1f;
                RichTextFontFace face = previous;
                char character = run.Text[index];
                if (format.IsHidden || character is '\t' or ObjectCharacter)
                {
                    length = 1;
                    text.Append(ObjectCharacter);
                    RichTextObject? picture = format.IsHidden || character != ObjectCharacter ? null : format.EmbeddedObject;
                    if (!format.IsHidden && character == '\t') tabs.Add(objects.Count);
                    objects.Add(new NativeTextParagraphInlineObject(position,
                        (picture?.Width ?? 0) * scale, (picture?.Height ?? 0) * scale, 0));
                }
                else
                {
                    if (!IsAttached(rune)) face = previous = ResolveFace(format, requested, rune);
                    if (format.IsAllCaps || format.IsSmallCaps)
                    {
                        Rune upper = Rune.ToUpperInvariant(rune);
                        if (upper != rune && upper.Utf16SequenceLength == length)
                        {
                            rune = upper;
                            if (!format.IsAllCaps) size = 0.8f;
                        }
                    }
                    text.Append(rune.ToString().PadRight(length));
                }

                RichTextSegment segment = CreateSegment(position, length, format, face, size, scale);
                if (segments.Count > 0 && segments[^1] is var last &&
                    last with { Start = position, Length = length } == segment)
                    segments[^1] = last with { Length = last.Length + length };
                else
                    segments.Add(segment);
                index += length;
            }
        }

        var styles = new NativeTextParagraphStyle[segments.Count];
        var metrics = new NativeTextStyleMetrics[segments.Count];
        for (int index = 0; index < styles.Length; index++)
        {
            RichTextSegment segment = segments[index];
            styles[index] = new NativeTextParagraphStyle(segment.Start, segment.Length, GetFontIndex(segment.Face.Font),
                segment.FontSize / segment.Face.Font.UnitsPerEm);
            (float ascent, float descent) = GetMetrics(segment);
            metrics[index] = new NativeTextStyleMetrics { Ascent = ascent, Descent = descent };
        }
        return new Content(text.ToString(), [.. segments], styles, metrics, [.. objects], [.. tabs]);
    }

    /// <summary>Whether a character belongs to the glyph before it and so must use the same face.</summary>
    private static bool IsAttached(Rune rune) =>
        rune.Value is 0x200C or 0x200D or (>= 0xFE00 and <= 0xFE0F) or (>= 0x1F3FB and <= 0x1F3FF) or (>= 0xE0000 and <= 0xE0FFF) ||
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or
            UnicodeCategory.SpacingCombiningMark;

    private RichTextFontFace ResolveFace(RichTextFormat format, RichTextFontFace requested, Rune rune)
    {
        if (requested.Font.HasGlyph((uint)rune.Value) || Rune.IsControl(rune) ||
            Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            return requested;
        return _fonts.ResolveFallback(format, requested, rune.Value) ?? requested;
    }

    private static RichTextSegment CreateSegment(int start, int length, RichTextFormat format, RichTextFontFace face,
        float size, float scale)
    {
        float full = Math.Max(1f, format.FontSize) * scale;
        bool script = format.IsSubscript || format.IsSuperscript;
        float raise = format.BaselineOffset * scale +
            (format.IsSuperscript ? full / 3f : format.IsSubscript ? -full / 6f : 0);
        return new RichTextSegment(start, length, format, face, full * size * (script ? ScriptSize : 1f), raise);
    }

    private static (float Ascent, float Descent) GetMetrics(RichTextSegment segment)
    {
        TtfFont font = segment.Face.Font;
        float unit = segment.FontSize / font.UnitsPerEm;
        // The line gap goes below, so that line height matches System.Drawing's Font.GetHeight.
        return (Math.Max(0, font.Ascender * unit + segment.Raise),
            Math.Max(0, (font.LineGap - font.Descender) * unit - segment.Raise));
    }

    private uint GetFontIndex(TtfFont font)
    {
        if (_fontIndices.TryGetValue(font, out uint index)) return index;
        if (_context is null)
        {
            _context = new NativeTextShapingContext(font.FontData.Span, (uint)font.FaceIndex);
        }
        else
        {
            NativeTextStatus.Check(
                _context.AddFallbackFont(font.FontData.Span, out index, (uint)font.FaceIndex));
        }
        _fontIndices.Add(font, index);
        return index;
    }

    // ---- Shaping and tab stops

    private NativeTextParagraphSnapshot Shape(Content content, float width, bool justify, bool rightToLeft, int start,
        RichParagraphFormat format, float scale, float leading, float lineStart)
    {
        // A tab's width depends on what is before it on its line, which depends on where lines break. Guess, lay out,
        // measure, and repeat until the widths hold.
        NativeTextParagraphInlineObject[] objects = content.Objects;
        if (content.Tabs.Length > 0) SetLeadingTabs();
        for (int pass = 0; ; pass++)
        {
            var options = new NativeTextParagraphOptions(content.Styles[0].Scale, width,
                Alignment: justify ? NativeTextAlignment.Justify : NativeTextAlignment.Left);
            NativeTextDirection direction = rightToLeft ? NativeTextDirection.RightToLeft : NativeTextDirection.LeftToRight;
            NativeTextParagraphSnapshot snapshot = start == 0
                ? NativeTextParagraphSnapshot.CreateWithInlineObjects(_context!, content.Text, direction, in options,
                    content.Styles, content.Metrics, objects)
                : NativeTextParagraphSnapshot.CreateContinued(_context!, content.Text, direction, in options, start,
                    styles: content.Styles, measuredLines: true, styleMetrics: content.Metrics, inlineObjects: objects);
            if (content.Tabs.Length == 0 || pass == MaximumTabPasses || !SetTabs(snapshot)) return snapshot;
        }

        void SetLeadingTabs()
        {
            float x = lineStart;
            int leadingEnd = start;
            foreach (int index in content.Tabs)
            {
                ref NativeTextParagraphInlineObject tab = ref objects[index];
                if (tab.Position < start) continue;
                bool isLeading = tab.Position == leadingEnd;
                float stop = GetNextTabStop(format, x, scale, leading).Position;
                tab = tab with { Width = isLeading ? stop - x : format.DefaultTabStop * scale / 2 };
                if (!isLeading) continue;
                x = stop;
                leadingEnd++;
            }
        }

        bool SetTabs(NativeTextParagraphSnapshot snapshot)
        {
            // Advances in logical order give distances from the line's leading edge in either direction.
            var advances = new float[content.Text.Length];
            foreach (NativePositionedTextGlyph glyph in snapshot.Glyphs.Span)
                if (glyph.Cluster >= start) advances[glyph.Cluster] += glyph.AdvanceX;
            bool changed = false;
            int next = 0;
            for (int line = 0; line < snapshot.Lines.Length; line++)
            {
                NativePositionedTextLine info = snapshot.Lines.Span[line];
                float x = line == 0 ? lineStart : leading;
                int position = info.InputStart;
                while (next < content.Tabs.Length && objects[content.Tabs[next]].Position < position) next++;
                for (; next < content.Tabs.Length && objects[content.Tabs[next]].Position < info.InputEnd; next++)
                {
                    ref NativeTextParagraphInlineObject tab = ref objects[content.Tabs[next]];
                    for (; position < tab.Position; position++) x += advances[position];
                    position++;
                    int end = next + 1 < content.Tabs.Length
                        ? Math.Min(info.InputEnd, objects[content.Tabs[next + 1]].Position)
                        : info.InputEnd;
                    RichTextTabStop stop = GetNextTabStop(format, x, scale, leading);
                    float target = stop.Position - stop.Alignment switch
                    {
                        RichTextTabAlignment.Center => Sum(advances, position, end) / 2,
                        RichTextTabAlignment.Right => Sum(advances, position, end),
                        RichTextTabAlignment.Decimal => Sum(advances, position, FindDecimal(content.Text, position, end)),
                        _ => 0
                    };
                    float tabWidth = Math.Max(0, target - x);
                    changed |= Math.Abs(tabWidth - tab.Width) > 0.01f;
                    tab = tab with { Width = tabWidth };
                    x += tabWidth;
                }
            }
            return changed;
        }
    }

    private static float Sum(float[] values, int start, int end)
    {
        float total = 0;
        for (int index = start; index < end; index++) total += values[index];
        return total;
    }

    private static int FindDecimal(string text, int start, int end)
    {
        int index = text.IndexOfAny(['.', ','], start, end - start);
        return index < 0 ? end : index;
    }

    /// <summary>The first tab stop after a distance from the paragraph edge, in layout units.</summary>
    private static RichTextTabStop GetNextTabStop(RichParagraphFormat format, float x, float scale, float leading)
    {
        const float Tolerance = 0.01f;
        RichTextTabStop? best = null;
        float last = 0;
        if (format is { IsTableRow: true, TableCellRightEdges: { } edges })
        {
            foreach (float edge in edges) Consider(new RichTextTabStop(edge));
        }
        else
        {
            foreach (RichTextTabStop stop in format.Tabs)
                if (stop.Alignment != RichTextTabAlignment.Bar) Consider(stop);
        }
        // A hanging indent is a stop of its own.
        if (format.FirstLineIndent < 0 && leading > x + Tolerance && (best is null || leading < best.Value.Position))
            return new RichTextTabStop(leading);
        if (best is not null) return best.Value;
        // Default stops continue on their own grid after the last explicit one.
        float interval = (format.DefaultTabStop > 0 ? format.DefaultTabStop : 36f) * scale;
        x = Math.Max(x, last);
        return new RichTextTabStop((MathF.Floor((x + Tolerance) / interval) + 1) * interval);

        void Consider(RichTextTabStop stop)
        {
            float position = stop.Position * scale;
            last = Math.Max(last, position);
            if (position > x + Tolerance && (best is null || position < best.Value.Position))
                best = stop with { Position = position };
        }
    }
}
