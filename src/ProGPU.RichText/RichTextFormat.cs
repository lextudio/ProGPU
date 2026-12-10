namespace ProGPU.RichText;

/// <summary>
/// Immutable character format. Lengths are in points. Colors are 0xAARRGGBB, and null means the consumer's
/// automatic color.
/// </summary>
public sealed record RichTextFormat
{
    public static RichTextFormat Default { get; } = new();

    public string? FontFamily { get; init; }
    public float FontSize { get; init; } = 12f;
    public uint? Foreground { get; init; }
    public uint? Background { get; init; }
    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
    public bool IsUnderline { get; init; }
    public RichTextUnderline Underline { get; init; } = RichTextUnderline.None;
    public bool IsStrikethrough { get; init; }
    public bool IsSubscript { get; init; }
    public bool IsSuperscript { get; init; }
    public bool IsHidden { get; init; }
    public bool IsProtected { get; init; }
    public bool IsAllCaps { get; init; }
    public bool IsSmallCaps { get; init; }
    public bool IsOutline { get; init; }
    public float CharacterSpacing { get; init; }

    /// <summary>Distance above the normal baseline; negative values lower the text.</summary>
    public float BaselineOffset { get; init; }

    public string? LanguageTag { get; init; }
    public string? Link { get; init; }
    public RichTextDirection? Direction { get; init; }

    /// <summary>The object drawn in place of a U+FFFC character.</summary>
    public RichTextObject? EmbeddedObject { get; init; }
}
