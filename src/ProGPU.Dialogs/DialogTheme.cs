using System.Numerics;
using ProGPU.Text;

namespace OpenAvalon.Dialogs.Hosting;

/// <summary>
/// The fonts and colors of a dialog. The metrics are the same everywhere; a framework passes the font and the accent
/// color of the system. Colors are red, green, blue and alpha from 0 to 1, not premultiplied.
/// </summary>
public sealed record DialogTheme
{
    public required TtfFont Font { get; init; }

    /// <summary>The font of the heading; null for <see cref="Font"/>.</summary>
    public TtfFont? HeadingFont { get; init; }

    public float FontSize { get; init; } = 13f;

    public float HeadingFontSize { get; init; } = 17f;

    public Vector4 Window { get; init; } = Rgb(0xFFFFFF);
    public Vector4 CommandArea { get; init; } = Rgb(0xF3F3F3);
    public Vector4 Separator { get; init; } = Rgb(0xDCDCDC);
    public Vector4 Text { get; init; } = Rgb(0x1A1A1A);
    public Vector4 SecondaryText { get; init; } = Rgb(0x5C5C5C);
    public Vector4 DisabledText { get; init; } = Rgb(0x9B9B9B);
    public Vector4 Heading { get; init; } = Rgb(0x1A1A1A);
    public Vector4 Link { get; init; } = Rgb(0x0066B4);
    public Vector4 Button { get; init; } = Rgb(0xFDFDFD);
    public Vector4 ButtonHover { get; init; } = Rgb(0xEEF4FA);
    public Vector4 ButtonPressed { get; init; } = Rgb(0xDCE8F3);
    public Vector4 ButtonDisabled { get; init; } = Rgb(0xEFEFEF);
    public Vector4 ButtonBorder { get; init; } = Rgb(0xB8B8B8);
    public Vector4 Accent { get; init; } = Rgb(0x0067C0);
    public Vector4 AccentText { get; init; } = Rgb(0xFFFFFF);
    public Vector4 Focus { get; init; } = Rgb(0x1A1A1A);
    public Vector4 Track { get; init; } = Rgb(0xD6D6D6);
    public Vector4 ScrollThumb { get; init; } = Rgb(0x8A8A8A);
    public Vector4 Paused { get; init; } = Rgb(0xC98500);
    public Vector4 Error { get; init; } = Rgb(0xC42B1C);
    public Vector4 Warning { get; init; } = Rgb(0xF2B200);
    public Vector4 Information { get; init; } = Rgb(0x0067C0);
    public Vector4 Success { get; init; } = Rgb(0x2E7D32);

    /// <summary>High contrast has square corners, thicker borders and no hover color.</summary>
    public bool IsHighContrast { get; init; }

    public static DialogTheme CreateLight(TtfFont font, TtfFont? headingFont = null, Vector4? accent = null)
    {
        var theme = new DialogTheme { Font = font, HeadingFont = headingFont };
        return accent is { } color ? theme with { Accent = color, AccentText = GetTextOn(color) } : theme;
    }

    public static DialogTheme CreateDark(TtfFont font, TtfFont? headingFont = null, Vector4? accent = null)
    {
        Vector4 accentColor = accent ?? Rgb(0x4CC2FF);
        return new DialogTheme
        {
            Font = font,
            HeadingFont = headingFont,
            Window = Rgb(0x2B2B2B),
            CommandArea = Rgb(0x202020),
            Separator = Rgb(0x3D3D3D),
            Text = Rgb(0xF2F2F2),
            SecondaryText = Rgb(0xB8B8B8),
            DisabledText = Rgb(0x7A7A7A),
            Heading = Rgb(0xFFFFFF),
            Link = Rgb(0x6CCBFF),
            Button = Rgb(0x373737),
            ButtonHover = Rgb(0x434343),
            ButtonPressed = Rgb(0x303030),
            ButtonDisabled = Rgb(0x2A2A2A),
            ButtonBorder = Rgb(0x5A5A5A),
            Accent = accentColor,
            AccentText = GetTextOn(accentColor),
            Focus = Rgb(0xFFFFFF),
            Track = Rgb(0x4A4A4A),
            ScrollThumb = Rgb(0x9A9A9A),
            Paused = Rgb(0xE0A030),
            Error = Rgb(0xE0493A),
            Warning = Rgb(0xF2B200),
            Information = Rgb(0x2480D0),
            Success = Rgb(0x4CAF50),
        };
    }

    /// <summary>The colors of a high contrast scheme of the system.</summary>
    public static DialogTheme CreateHighContrast(TtfFont font, Vector4 window, Vector4 text, Vector4 highlight,
        Vector4 highlightText, Vector4 disabledText, Vector4 link, TtfFont? headingFont = null) => new()
    {
        Font = font,
        HeadingFont = headingFont,
        IsHighContrast = true,
        Window = window,
        CommandArea = window,
        Separator = text,
        Text = text,
        SecondaryText = text,
        DisabledText = disabledText,
        Heading = text,
        Link = link,
        Button = window,
        ButtonHover = window,
        ButtonPressed = window,
        ButtonDisabled = window,
        ButtonBorder = text,
        Accent = highlight,
        AccentText = highlightText,
        Focus = text,
        Track = window,
        ScrollThumb = text,
        Paused = highlight,
        Error = highlight,
        Warning = highlight,
        Information = highlight,
        Success = highlight,
    };

    /// <summary>White where it has a contrast of at least 3.5 on a color, otherwise black.</summary>
    internal static Vector4 GetTextOn(Vector4 color)
    {
        static float Linear(float channel) => channel <= 0.04045f
            ? channel / 12.92f
            : MathF.Pow((channel + 0.055f) / 1.055f, 2.4f);
        float luminance = 0.2126f * Linear(color.X) + 0.7152f * Linear(color.Y) + 0.0722f * Linear(color.Z);
        return 1.05f / (luminance + 0.05f) < 3.5f ? new Vector4(0, 0, 0, 1) : Vector4.One;
    }

    internal static Vector4 Rgb(uint rgb) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
}
