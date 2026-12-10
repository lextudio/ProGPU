namespace ProGPU.RichText;

/// <summary>Text that shares one character format.</summary>
public readonly record struct RichTextRun(string Text, RichTextFormat Format)
    : IStyledTextSpan<RichTextRun, RichTextFormat>
{
    RichTextFormat IStyledTextSpan<RichTextRun, RichTextFormat>.Style => Format;

    static RichTextRun IStyledTextSpan<RichTextRun, RichTextFormat>.Create(string text, RichTextFormat style) =>
        new(text, style);
}
