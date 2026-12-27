using System.Text;

namespace OpenAvalon.Dialogs.Hosting;

/// <summary>A link in a text: a range of the text that is shown, and its target.</summary>
internal readonly record struct DialogLink(int Start, int Length, string Href);

internal static class DialogMarkup
{
    /// <summary>Takes the access key out of a text: "&amp;Yes" is "Yes" with Y at 0, and "&amp;&amp;" an ampersand.</summary>
    internal static (string Text, int KeyIndex) ParseAccessKey(string text)
    {
        if (!text.Contains('&')) return (text, -1);
        var plain = new StringBuilder(text.Length);
        int key = -1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '&')
            {
                if (++i == text.Length) break;
                if (text[i] != '&') key = plain.Length;
            }
            plain.Append(text[i]);
        }
        return (plain.ToString(), key);
    }

    /// <summary>The text of a button without its access key and without "(X)", in which some languages have it.</summary>
    internal static string RemoveAccessKey(string text)
    {
        (string plain, int key) = ParseAccessKey(text);
        return key > 0 && key == plain.Length - 2 && plain[key - 1] == '(' && plain[^1] == ')' ? plain[..(key - 1)] : plain;
    }

    /// <summary>Takes &lt;a href="…"&gt;…&lt;/a&gt; out of a text. What is not such a link stays as it is.</summary>
    internal static (string Text, DialogLink[] Links) ParseLinks(string text)
    {
        const string open = "<a href=\"";
        const string close = "</a>";
        var plain = new StringBuilder(text.Length);
        var links = new List<DialogLink>();
        int position = 0;
        while (true)
        {
            int start = text.IndexOf(open, position, StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            int hrefEnd = text.IndexOf("\">", start + open.Length, StringComparison.Ordinal);
            int end = hrefEnd < 0 ? -1 : text.IndexOf(close, hrefEnd + 2, StringComparison.OrdinalIgnoreCase);
            if (end < 0) break;
            plain.Append(text, position, start - position);
            links.Add(new DialogLink(plain.Length, end - hrefEnd - 2, text[(start + open.Length)..hrefEnd]));
            plain.Append(text, hrefEnd + 2, end - hrefEnd - 2);
            position = end + close.Length;
        }
        if (links.Count == 0) return (text, []);
        plain.Append(text, position, text.Length - position);
        return (plain.ToString(), [.. links]);
    }
}
