using System.Globalization;
using System.Text;

namespace ProGPU.RichText;

internal static class RichTextListMarker
{
    public static bool IsList(RichParagraphFormat format) => format.ListType > RichTextMarker.None;

    public static string Format(RichTextMarker type, int number) => type switch
    {
        RichTextMarker.Bullet or RichTextMarker.BlackCircleWingding => "•",
        RichTextMarker.WhiteCircleWingding => "◦",
        RichTextMarker.LowercaseEnglishLetter => Letters(number, 'a') + ".",
        RichTextMarker.UppercaseEnglishLetter => Letters(number, 'A') + ".",
        RichTextMarker.LowercaseRoman => Roman(number).ToLowerInvariant() + ".",
        RichTextMarker.UppercaseRoman => Roman(number) + ".",
        RichTextMarker.CircledNumber when number is >= 1 and <= 20 => char.ConvertFromUtf32(0x245F + number),
        _ => number.ToString(CultureInfo.InvariantCulture) + "."
    };

    private static string Letters(int number, char first)
    {
        string result = string.Empty;
        for (; number > 0; number = (number - 1) / 26) result = (char)(first + (number - 1) % 26) + result;
        return result;
    }

    private static string Roman(int number)
    {
        if (number is <= 0 or > 3999) return number.ToString(CultureInfo.InvariantCulture);
        ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        ReadOnlySpan<string> symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
        var builder = new StringBuilder();
        for (int index = 0; index < values.Length; index++)
            for (; number >= values[index]; number -= values[index]) builder.Append(symbols[index]);
        return builder.ToString();
    }
}
