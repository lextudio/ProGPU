using System;
using System.Collections.Generic;
using ProGPU.RichText;

namespace Microsoft.UI.Xaml.Documents;

/// <summary>
/// Run-oriented mutable storage for rich editing. Inserts, deletes, formatting, and
/// undo operate on styled spans rather than materializing one object per character.
/// </summary>
public sealed class RichTextBuffer
{
    private readonly StyledTextBuffer<RichTextSpan, RichTextStyle> _buffer = new();

    internal event Action<StyledTextChange>? TextReplaced
    {
        add => _buffer.TextReplaced += value;
        remove => _buffer.TextReplaced -= value;
    }

    public IReadOnlyList<RichTextSpan> Spans => _buffer.Spans;
    public int Length => _buffer.Length;
    public long Version => _buffer.Version;

    public char this[int index] => _buffer[index];

    public void Reset(IEnumerable<RichTextSpan> spans) => _buffer.Reset(spans);

    public void SetText(string? text, RichTextStyle style) => _buffer.SetText(text, style);

    public RichTextStyle GetStyleAt(int position, RichTextStyle fallback) => _buffer.GetStyleAt(position, fallback);

    public void Insert(int position, string? text, RichTextStyle style) => _buffer.Insert(position, text, style);

    public void Delete(int start, int length) => _buffer.Delete(start, length);

    public void SetStyle(int start, int length, Func<RichTextStyle, RichTextStyle> transform) =>
        _buffer.SetStyle(start, length, transform);

    public bool AllStyles(int start, int length, Func<RichTextStyle, bool> predicate) =>
        _buffer.AllStyles(start, length, predicate);

    public bool AnyStyle(int start, int length, Func<RichTextStyle, bool> predicate) =>
        _buffer.AnyStyle(start, length, predicate);

    public string GetText() => _buffer.GetText();

    public string GetText(int start, int length) => _buffer.GetText(start, length);

    /// <summary>Copies only the span descriptors intersecting a range; strings are shared.</summary>
    public RichTextSpan[] GetSpans(int start, int length) => _buffer.GetSpans(start, length);

    /// <summary>Replaces a range with styled spans in one linear, versioned transaction.</summary>
    public int Replace(int start, int length, IReadOnlyList<RichTextSpan> replacement) =>
        _buffer.Replace(start, length, replacement);

    public RichTextBufferSnapshot CreateSnapshot() => new(_buffer.CreateSnapshot());

    public void Restore(RichTextBufferSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _buffer.Restore(snapshot.Content);
    }

    internal bool TryConsumeChange(out StyledTextChange change) => _buffer.TryConsumeChange(out change);

    internal int FindParagraphStart(int position) => _buffer.FindParagraphStart(position);

    internal int FindParagraphEndIncludingSeparator(int position) =>
        _buffer.FindParagraphEndIncludingSeparator(position);
}
