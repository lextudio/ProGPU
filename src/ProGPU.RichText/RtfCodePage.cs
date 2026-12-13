using System.Globalization;
using System.Text;

namespace ProGPU.RichText;

/// <summary>Decodes the bytes RTF writes as <c>\'xx</c>, which belong to the code page of the current font.</summary>
internal sealed class RtfCodePage
{
    private const int Western = 1252;
    private static readonly Dictionary<int, RtfCodePage> s_cache = [];
    private readonly Encoding? _encoding;

    private RtfCodePage(int number)
    {
        Number = number;
        // The provider is asked directly, so the process-wide encoding list is not changed.
        _encoding = CodePagesEncodingProvider.Instance.GetEncoding(number);
    }

    public int Number { get; }

    public static RtfCodePage Default { get; } = new(Western);

    public static RtfCodePage Get(int number)
    {
        if (number == Western) return Default;
        lock (s_cache)
        {
            if (!s_cache.TryGetValue(number, out RtfCodePage? page))
            {
                page = new RtfCodePage(number);
                if (page._encoding is null) return Default;
                s_cache.Add(number, page);
            }
            return page;
        }
    }

    /// <summary>The code page a <c>\fcharset</c> value names, or null when the document's own applies.</summary>
    public static int? FromCharset(int charset) => charset switch
    {
        0 or 2 => Western,
        77 => 10000,
        128 => 932,
        129 => 949,
        130 => 1361,
        134 => 936,
        136 => 950,
        161 => 1253,
        162 => 1254,
        163 => 1258,
        177 => 1255,
        178 => 1256,
        186 => 1257,
        204 => 1251,
        222 => 874,
        238 => 1250,
        254 => 437,
        255 => 850,
        _ => null
    };

    /// <summary>True when <paramref name="value"/> is the first of two bytes that make one character.</summary>
    public bool IsLeadByte(byte value) => Number switch
    {
        932 => value is >= 0x81 and <= 0x9F or >= 0xE0 and <= 0xFC,
        936 or 949 or 950 => value is >= 0x81 and <= 0xFE,
        1361 => value is >= 0x84 and <= 0xD3 or >= 0xD8 and <= 0xDE or >= 0xE0 and <= 0xF9,
        _ => false
    };

    public void Append(byte value, StringBuilder text) => Append([value], text);

    public void Append(byte lead, byte trail, StringBuilder text) => Append([lead, trail], text);

    private void Append(ReadOnlySpan<byte> bytes, StringBuilder text)
    {
        if (_encoding is null) text.Append((char)bytes[0]);
        else text.Append(_encoding.GetString(bytes));
    }
}

/// <summary>The font table: names, and the code page of each font that names a character set.</summary>
internal sealed class RtfFontTable
{
    public Dictionary<int, string> Names { get; } = [];
    private readonly Dictionary<int, RtfCodePage> _codePages = [];
    private readonly RtfCodePage _document;

    public RtfFontTable(ReadOnlySpan<char> table, RtfCodePage document)
    {
        _document = document;
        for (int index = 0; index < table.Length - 2; index++)
        {
            if (table[index] != '\\' || table[index + 1] != 'f' || !char.IsDigit(table[index + 2])) continue;
            int cursor = index + 2;
            int font = 0;
            while (cursor < table.Length && char.IsDigit(table[cursor]))
                font = checked(font * 10 + table[cursor++] - '0');
            if (!ReadEntry(table, ref cursor, font)) break;
            index = cursor;
        }
    }

    public RtfCodePage GetCodePage(int font) => _codePages.GetValueOrDefault(font, _document);

    private bool ReadEntry(ReadOnlySpan<char> table, ref int cursor, int font)
    {
        var name = new StringBuilder();
        RtfCodePage page = _document;
        byte lead = 0;
        int depth = 0;
        int skip = 0;
        for (; cursor < table.Length; cursor++)
        {
            char character = table[cursor];
            // Nested groups hold the panose number and the alternative name, not the name itself.
            if (character == '{') depth++;
            else if (character == '}')
            {
                if (--depth < 0) return Finish(); // An entry without its semicolon.
            }
            else if (character == '\\' && cursor + 1 < table.Length)
            {
                if (table[++cursor] == '\'' && cursor + 2 < table.Length &&
                    byte.TryParse(table.Slice(cursor + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value))
                {
                    cursor += 2;
                    if (depth > 0) continue;
                    if (skip > 0) skip--;
                    else if (lead != 0) { page.Append(lead, value, name); lead = 0; }
                    else if (page.IsLeadByte(value)) lead = value;
                    else page.Append(value, name);
                    continue;
                }
                int start = cursor;
                while (cursor < table.Length && char.IsLetter(table[cursor])) cursor++;
                ReadOnlySpan<char> word = table[start..cursor];
                start = cursor;
                while (cursor < table.Length && (table[cursor] == '-' || char.IsDigit(table[cursor]))) cursor++;
                _ = int.TryParse(table[start..cursor], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number);
                if (cursor >= table.Length || table[cursor] != ' ') cursor--;
                if (depth > 0) continue;
                if (word.SequenceEqual("fcharset") && RtfCodePage.FromCharset(number) is { } charsetPage)
                    _codePages[font] = page = RtfCodePage.Get(charsetPage);
                else if (word.SequenceEqual("cpg") && number > 0)
                    _codePages[font] = page = RtfCodePage.Get(number);
                else if (word.SequenceEqual("u"))
                {
                    name.Append(unchecked((char)number));
                    skip = 1;
                }
            }
            else if (depth > 0 || character is '\r' or '\n') continue;
            else if (skip > 0) skip--;
            else if (lead != 0) { page.Append(lead, (byte)character, name); lead = 0; }
            else if (character == ';') return Finish();
            else name.Append(character);
        }
        return false;

        bool Finish()
        {
            string family = name.ToString().Trim();
            if (family.Length > 0) Names[font] = family;
            return true;
        }
    }
}
