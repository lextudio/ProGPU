namespace ProGPU.RichText;

/// <summary>
/// One immutable paragraph. Runs include the ending '\n', which only the last paragraph lacks. Callers must never
/// change <see cref="Format"/>: undo entries and layouts share it.
/// </summary>
internal sealed class RichTextNode
{
    private string? _text;

    public RichTextNode(RichTextRun[] runs, RichParagraphFormat format, RichTextFormat endFormat)
    {
        Runs = runs;
        Format = format;
        EndFormat = endFormat;
        foreach (RichTextRun run in runs) Length += run.Text.Length;
        ContentLength = Length > 0 && runs[^1].Text[^1] == '\n' ? Length - 1 : Length;
    }

    public RichTextRun[] Runs { get; }
    public RichParagraphFormat Format { get; }

    /// <summary>Format of the paragraph mark, which sets the height of an empty paragraph.</summary>
    public RichTextFormat EndFormat { get; }

    public int Length { get; }
    public int ContentLength { get; }
    public string Text => _text ??= Runs.Length == 1 ? Runs[0].Text : string.Concat(Runs.Select(static run => run.Text));

    public RichTextFormat GetFormatAt(int offset)
    {
        foreach (RichTextRun run in Runs)
        {
            if (offset < run.Text.Length) return run.Format;
            offset -= run.Text.Length;
        }
        return EndFormat;
    }
}
