namespace ProGPU.RichText;

/// <summary>
/// Decoded rich text. A paragraph can contain line breaks (RTF <c>\line</c>), which are also stored as '\n', so a
/// '\n' does not always end a paragraph.
/// </summary>
public sealed class RichTextContent
{
    public required RichTextRun[] Runs { get; init; }
    public required RichTextParagraph[] Paragraphs { get; init; }

    /// <summary>The document defaults the source declared, or null when the source was not RTF.</summary>
    public RichTextFormat? DefaultFormat { get; init; }

    public RichParagraphFormat? DefaultParagraphFormat { get; init; }
}
