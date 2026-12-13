using System.Collections.Concurrent;
using ProGPU.Text;

namespace ProGPU.RichText.Native;

/// <summary>A font face, and the styles the renderer must imitate because the face lacks them.</summary>
public readonly record struct RichTextFontFace(TtfFont Font, bool SyntheticBold = false, bool SyntheticItalic = false);

/// <summary>Chooses faces for text. Implementations must return the same face object for the same request.</summary>
public interface IRichTextFontResolver
{
    RichTextFontFace Resolve(RichTextFormat format);

    /// <summary>A face that has a character the requested face lacks, or null.</summary>
    RichTextFontFace? ResolveFallback(RichTextFormat format, RichTextFontFace requested, int codePoint);
}

/// <summary>Resolves faces through <see cref="FontApi.Manager"/>.</summary>
/// <param name="defaultFont">Used when a format names no family or one that is not available.</param>
public sealed class RichTextFontResolver(TtfFont defaultFont) : IRichTextFontResolver
{
    private readonly TtfFont _defaultFont = defaultFont ?? throw new ArgumentNullException(nameof(defaultFont));
    private readonly ConcurrentDictionary<(string? Family, bool Bold, bool Italic), RichTextFontFace> _faces = new();

    public RichTextFontFace Resolve(RichTextFormat format) =>
        _faces.GetOrAdd((format.FontFamily, format.IsBold, format.IsItalic), key =>
        {
            FontStyleRequest style = CreateStyle(key.Bold, key.Italic);
            TtfFont font = FontApi.Manager.MatchFamily(key.Family, style) ?? FontApi.Manager.MatchTypeface(_defaultFont, style);
            return CreateFace(font, key.Bold, key.Italic);
        });

    public RichTextFontFace? ResolveFallback(RichTextFormat format, RichTextFontFace requested, int codePoint) =>
        FontApi.TryResolvePlatformFallback(requested.Font, CreateStyle(format.IsBold, format.IsItalic), codePoint,
            out TtfFont? font, out _) && font is not null
            ? CreateFace(font, format.IsBold, format.IsItalic)
            : null;

    private static FontStyleRequest CreateStyle(bool bold, bool italic) =>
        new(bold ? 700 : 400, 5, italic ? FontSlant.Italic : FontSlant.Upright);

    private static RichTextFontFace CreateFace(TtfFont font, bool bold, bool italic) =>
        new(font, bold && font.WeightClass < 600, italic && !font.IsItalic);
}
