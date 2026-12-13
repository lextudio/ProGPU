namespace ProGPU.RichText;

/// <summary>Immutable copy of a buffer's spans. The strings are shared with the buffer.</summary>
public sealed class StyledTextSnapshot<TSpan>
{
    internal StyledTextSnapshot(TSpan[] spans, int length)
    {
        Spans = spans;
        Length = length;
    }

    internal TSpan[] Spans { get; }
    public int Length { get; }
}
