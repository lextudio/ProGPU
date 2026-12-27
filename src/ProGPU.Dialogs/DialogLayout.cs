using System.Numerics;
using ProGPU.Scene;
using ProGPU.Text;
using ProGPU.Text.Shaping;

namespace OpenAvalon.Dialogs.Hosting;

internal enum DialogElementKind
{
    Button,
    CommandLink,
    Radio,
    Verification,
    Expander,
    Link,
}

internal enum DialogTextKind
{
    Heading,
    Text,
    Expanded,
    Footnote,
    ElementText,
    ElementDescription,
}

/// <summary>Something the user can point at or give the focus to.</summary>
internal sealed class DialogElement(DialogElementKind kind, DialogPart? part, Rect bounds, bool inViewport)
{
    internal DialogElementKind Kind { get; } = kind;
    internal DialogPart? Part { get; } = part;
    private Rect _bounds = bounds;

    internal Rect Bounds
    {
        get => Block is null ? _bounds : Union(GetRows());
        set => _bounds = value;
    }

    internal bool InViewport { get; } = inViewport;
    internal char AccessKey { get; init; }
    internal string Name { get; init; } = string.Empty;
    internal string Href { get; init; } = string.Empty;

    /// <summary>The text that a link is in, and the rows of the link in the box of that text.</summary>
    internal DialogTextBlock? Block { get; init; }
    internal Rect[] Rows { get; init; } = [];

    internal Rect[] GetRows() => Block is null
        ? [_bounds]
        : [.. Rows.Select(row => new Rect(Block.Box.X + row.X, Block.Box.Y + row.Y, row.Width, row.Height))];

    private static Rect Union(Rect[] rows)
    {
        float left = rows.Min(static row => row.X);
        float top = rows.Min(static row => row.Y);
        return new Rect(left, top, rows.Max(static row => row.Right) - left, rows.Max(static row => row.Bottom) - top);
    }

    internal bool Enabled => Part switch
    {
        DialogButton button => button.Enabled,
        DialogRadioButton radio => radio.Enabled,
        _ => true,
    };

    internal bool IsSame(DialogElement? other) => other is not null && Kind == other.Kind &&
        ReferenceEquals(Part, other.Part) && Href == other.Href && (Kind != DialogElementKind.Link || Index == other.Index);

    /// <summary>The number of a link in its page.</summary>
    internal int Index { get; init; }

    internal bool Contains(Vector2 point) => GetRows().Any(row => row.Contains(point));
}

internal sealed class DialogTextBlock(DialogTextKind kind, TextLayout layout, Rect box, bool inViewport)
{
    internal DialogTextKind Kind { get; } = kind;
    internal TextLayout Layout { get; } = layout;
    internal Rect Box { get; set; } = box;
    internal bool InViewport { get; } = inViewport;
    internal DialogElement? Element { get; init; }
    internal DialogLink[] Links { get; init; } = [];

    /// <summary>The place of the access key in the text, or -1.</summary>
    internal int KeyIndex { get; init; } = -1;
}

/// <summary>Where everything of a page is, for one width, theme and largest height. Units are independent of the scale.</summary>
internal sealed class DialogLayout
{
    internal const float Margin = 20;
    internal const float IconSize = 32;
    internal const float FootnoteIconSize = 16;
    internal const float ButtonHeight = 30;
    internal const float CheckSize = 16;
    private const float Gap = 12;
    private const float ButtonGap = 8;
    private const float ButtonPadding = 16;
    private const float MinimumButtonWidth = 84;
    private const float CommandMargin = 14;
    private const float CommandLinkPadding = 12;
    private const float CommandLinkArrow = 24;
    private const float ProgressHeight = 6;
    private const float MinimumWidth = 300;
    private const float MinimumTaskWidth = 380;
    private const float PreferredWidth = 520;
    private const float MinimumViewport = 48;

    private readonly DialogPage _page;
    private readonly DialogTheme _theme;
    private readonly IDialogStrings _strings;
    private int _linkCount;

    private DialogLayout(DialogPage page, DialogTheme theme, IDialogStrings strings)
    {
        _page = page;
        _theme = theme;
        _strings = strings;
    }

    internal Vector2 Size { get; private set; }

    /// <summary>The part above the buttons. Its contents are at its top left corner, moved up by the scroll offset.</summary>
    internal Rect Viewport { get; private set; }

    internal float ContentHeight { get; private set; }

    internal float MaximumScroll => MathF.Max(0, ContentHeight - Viewport.Height);

    internal List<DialogElement> Elements { get; } = [];
    internal List<DialogTextBlock> Texts { get; } = [];
    internal Rect Icon { get; private set; }

    /// <summary>The colored bar of some icons, in the viewport.</summary>
    internal Rect Bar { get; private set; }

    internal Rect Progress { get; private set; }
    internal Rect FootnoteIcon { get; private set; }

    /// <summary>The top edges of the areas under the viewport, which begin with a line.</summary>
    internal List<float> Separators { get; } = [];

    internal static DialogLayout Create(DialogPage page, DialogTheme theme, IDialogStrings strings, Vector2 maximumSize)
    {
        // A window cannot be larger than the work area, and text needs some room in any case.
        maximumSize = Vector2.Max(maximumSize, new Vector2(160, 120));
        DialogLayout layout = new(page, theme, strings);
        layout.Arrange(layout.ChooseWidth(maximumSize.X), maximumSize.Y, detailsInViewport: false);
        if (layout.Size.Y > maximumSize.Y && page.Expander is { Expanded: true, Position: DialogExpanderPosition.AfterFootnote })
        {
            // Long details under the footnote could not be scrolled: they go where they can be.
            float width = layout.Size.X;
            layout = new DialogLayout(page, theme, strings);
            layout.Arrange(width, maximumSize.Y, detailsInViewport: true);
        }
        if (page.RightToLeft) layout.Mirror();
        return layout;
    }

    internal string GetText(DialogButton button) =>
        button.Command == DialogCommand.Custom || button.Text.Length != 0 ? button.Text : _strings.GetCommandText(button.Command);

    private bool HasIconColumn => _page.Icon.Kind != DialogIconKind.None;

    private float TextLeft => Margin + (HasIconColumn ? IconSize + Gap + 4 : 0);

    private float ChooseWidth(float maximum)
    {
        float limit = MathF.Min(maximum, PreferredWidth);
        float width = _page.IsMessageBox ? MinimumWidth : MinimumTaskWidth;
        float text = MathF.Max(
            MeasureText(DialogMarkupText(_page.Text), _theme.Font, _theme.FontSize),
            MeasureText(_page.Heading, HeadingFont, _theme.HeadingFontSize));
        width = MathF.Max(width, MathF.Min(limit, TextLeft + text + Margin));
        width = MathF.Max(width, MathF.Min(limit, GetCommandRowWidth()));
        return MathF.Ceiling(MathF.Min(width, maximum));
    }

    private string DialogMarkupText(string text) => _page.EnableLinks ? DialogMarkup.ParseLinks(text).Text : text;

    private TtfFont HeadingFont => _theme.HeadingFont ?? _theme.Font;

    private static float MeasureText(string text, TtfFont font, float size) =>
        text.Length == 0 ? 0 : MathF.Ceiling(new TextLayout(text, font, size).MeasuredSize.X) + 1;

    private float GetButtonWidth(DialogButton button) => MathF.Max(MinimumButtonWidth,
        MeasureText(DialogMarkup.ParseAccessKey(GetText(button)).Text, _theme.Font, _theme.FontSize)
        + 2 * ButtonPadding + (button.ShowShield ? 20 : 0));

    private List<DialogButton> GetPushButtons() =>
        [.. _page.Buttons.Where(static button => button.Visible && !button.IsCommandLink)];

    private float GetCommandRowWidth()
    {
        List<DialogButton> buttons = GetPushButtons();
        float width = 2 * CommandMargin + buttons.Sum(GetButtonWidth) + ButtonGap * MathF.Max(0, buttons.Count - 1);
        float options = MathF.Max(GetOptionWidth(GetExpanderText()), GetOptionWidth(_page.Verification?.Text));
        return options == 0 ? width : width + options + Gap;
    }

    private float GetOptionWidth(string? text) => string.IsNullOrEmpty(text)
        ? 0
        : CheckSize + 8 + MeasureText(DialogMarkup.ParseAccessKey(text).Text, _theme.Font, _theme.FontSize);

    private string? GetExpanderText()
    {
        if (_page.Expander is not { Text.Length: > 0 } expander) return null;
        string text = expander.Expanded ? expander.ExpandedButtonText : expander.CollapsedButtonText;
        return text.Length != 0 ? text : expander.Expanded ? _strings.HideDetails : _strings.ShowDetails;
    }

    private void Arrange(float width, float maximumHeight, bool detailsInViewport)
    {
        ContentHeight = ArrangeContent(width, detailsInViewport);
        float below = 0;
        var fixedParts = new List<(float Height, Action<float> Place)>();
        AddCommandArea(width, fixedParts);
        AddFootnote(width, fixedParts, detailsInViewport);
        foreach ((float height, _) in fixedParts) below += height;

        float viewport = MathF.Min(ContentHeight, MathF.Max(MinimumViewport, maximumHeight - below));
        Viewport = new Rect(0, 0, width, MathF.Ceiling(viewport));
        float y = Viewport.Height;
        foreach ((float height, Action<float> place) in fixedParts)
        {
            Separators.Add(y);
            place(y);
            y += height;
        }
        Size = new Vector2(width, MathF.Ceiling(y));
    }

    private float ArrangeContent(float width, bool detailsInViewport)
    {
        float left = TextLeft;
        float textWidth = MathF.Max(40, width - left - Margin);
        float y = Margin;
        bool hasContent = false;
        if (HasIconColumn) Icon = new Rect(Margin, Margin, IconSize, IconSize);

        if (_page.Heading.Length != 0)
        {
            DialogTextBlock heading = AddText(DialogTextKind.Heading, _page.Heading, HeadingFont, _theme.HeadingFontSize,
                left, y, textWidth, inViewport: true);
            if (HasIconColumn && heading.Box.Height < IconSize)
                heading.Box = heading.Box with { Y = y + (IconSize - heading.Box.Height) / 2 };
            y = MathF.Max(heading.Box.Bottom, HasIconColumn ? Icon.Bottom : 0);
            hasContent = true;
        }

        if (_page.Icon.HasBar)
        {
            y = MathF.Max(y, Icon.Bottom) + Margin - 6;
            Bar = new Rect(0, 0, width, y);
            y += 2;
        }

        if (_page.Text.Length != 0)
        {
            if (hasContent) y += _page.Icon.HasBar ? Gap : 10;
            DialogTextBlock text = AddText(DialogTextKind.Text, _page.Text, _theme.Font, _theme.FontSize, left, y, textWidth,
                inViewport: true, links: true);
            // One or two lines stand in the middle of the icon.
            if (!hasContent && HasIconColumn && text.Box.Height < IconSize)
                text.Box = text.Box with { Y = y + (IconSize - text.Box.Height) / 2 };
            y = text.Box.Bottom;
            hasContent = true;
        }

        if (_page.Expander is { Expanded: true, Text.Length: > 0 } expander &&
            (detailsInViewport || expander.Position == DialogExpanderPosition.AfterText))
        {
            y = AddText(DialogTextKind.Expanded, expander.Text, _theme.Font, _theme.FontSize, left, y + Gap, textWidth,
                inViewport: true, links: true).Box.Bottom;
        }

        if (_page.ProgressBar is { } progress && progress.State != DialogProgressState.None)
        {
            y += Gap + 4;
            Progress = new Rect(left, y, textWidth, ProgressHeight);
            y = Progress.Bottom;
        }

        if (_page.RadioButtons.Count != 0)
        {
            y += Gap;
            foreach (DialogRadioButton radio in _page.RadioButtons)
            {
                y = AddOption(DialogElementKind.Radio, radio, radio.Text, left, y, textWidth, inViewport: true) + 2;
            }
        }

        DialogButton[] commandLinks = [.. _page.Buttons.Where(static button => button.Visible && button.IsCommandLink)];
        if (commandLinks.Length != 0)
        {
            y += Gap;
            foreach (DialogButton link in commandLinks) y = AddCommandLink(link, left, y, textWidth) + 4;
        }

        return MathF.Ceiling(MathF.Max(y, HasIconColumn ? Icon.Bottom : 0) + Margin);
    }

    private float AddCommandLink(DialogButton button, float x, float y, float width)
    {
        float textX = x + CommandLinkPadding + CommandLinkArrow;
        float textWidth = MathF.Max(40, width - 2 * CommandLinkPadding - CommandLinkArrow);
        (string text, int key) = DialogMarkup.ParseAccessKey(button.Text);
        var element = new DialogElement(DialogElementKind.CommandLink, button, default, inViewport: true)
        {
            AccessKey = GetAccessKey(text, key),
            Name = DialogMarkup.RemoveAccessKey(button.Text),
        };
        float bottom = AddText(DialogTextKind.ElementText, text, HeadingFont, _theme.FontSize + 1, textX, y + 10, textWidth,
            inViewport: true, element: element, keyIndex: key).Box.Bottom;
        if (button.Description.Length != 0)
        {
            bottom = AddText(DialogTextKind.ElementDescription, button.Description, _theme.Font, _theme.FontSize - 0.5f,
                textX, bottom + 3, textWidth, inViewport: true, element: element).Box.Bottom;
        }
        element.Bounds = new Rect(x, y, width, bottom + 10 - y);
        Elements.Add(element);
        return element.Bounds.Bottom;
    }

    /// <summary>A mark with a text at its side: a radio button, the check box or the button of the details.</summary>
    private float AddOption(DialogElementKind kind, DialogPart part, string source, float x, float y, float width, bool inViewport)
    {
        (string text, int key) = DialogMarkup.ParseAccessKey(source);
        var element = new DialogElement(kind, part, default, inViewport)
        {
            AccessKey = GetAccessKey(text, key),
            Name = DialogMarkup.RemoveAccessKey(source),
        };
        float textX = x + CheckSize + 8;
        DialogTextBlock block = AddText(DialogTextKind.ElementText, text, _theme.Font, _theme.FontSize, textX, y + 4,
            MathF.Max(20, width - CheckSize - 8), inViewport, element: element, keyIndex: key);
        // The layout of the block reports the width it may use, not the width of its text.
        float textWidth = MathF.Min(block.Box.Width, MeasureText(text, _theme.Font, _theme.FontSize) + 4);
        element.Bounds = new Rect(x, y, textX + textWidth - x, MathF.Max(24, block.Box.Height + 8));
        Elements.Add(element);
        return element.Bounds.Bottom;
    }

    private void AddCommandArea(float width, List<(float, Action<float>)> parts)
    {
        List<DialogButton> buttons = GetPushButtons();
        string? expanderText = GetExpanderText();
        DialogCheckBox? verification = _page.Verification is { Text.Length: > 0 } box ? box : null;
        if (buttons.Count == 0 && expanderText is null && verification is null)
        {
            if (_page.Buttons.Any(static button => button.Visible)) return;
            // The page has no button at all: it gets the one that Windows gives it.
            buttons.Add(FallbackButton = new DialogButton(DialogCommand.OK));
        }

        float inner = width - 2 * CommandMargin;
        float[] widths = [.. buttons.Select(button => MathF.Min(inner, GetButtonWidth(button)))];
        float buttonsWidth = widths.Sum() + ButtonGap * MathF.Max(0, buttons.Count - 1);
        bool stacked = buttonsWidth > inner;
        float optionsWidth = MathF.Max(GetOptionWidth(expanderText), GetOptionWidth(verification?.Text));
        bool sideBySide = optionsWidth != 0 && !stacked && buttons.Count != 0 && optionsWidth + Gap + buttonsWidth <= inner;
        float optionsLimit = inner;

        // The order of the elements is the order of the Tab key: the buttons come first, as in Windows.
        float buttonsHeight = buttons.Count == 0 ? 0
            : stacked ? buttons.Count * ButtonHeight + (buttons.Count - 1) * ButtonGap : ButtonHeight;
        float optionsHeight = 0;
        if (expanderText is not null) optionsHeight += MeasureOption(expanderText, optionsLimit);
        if (verification is not null) optionsHeight += MeasureOption(verification.Text, optionsLimit);
        float height = 2 * CommandMargin + (sideBySide
            ? MathF.Max(buttonsHeight, optionsHeight)
            : buttonsHeight + optionsHeight + (buttonsHeight != 0 && optionsHeight != 0 ? Gap : 0));

        parts.Add((height, top =>
        {
            float buttonY = top + (sideBySide ? CommandMargin : height - CommandMargin - buttonsHeight);
            float buttonX = width - CommandMargin - (stacked ? inner : buttonsWidth);
            for (int i = 0; i < buttons.Count; i++)
            {
                float buttonWidth = stacked ? inner : widths[i];
                AddPushButton(buttons[i], new Rect(buttonX, buttonY, buttonWidth, ButtonHeight));
                if (stacked) buttonY += ButtonHeight + ButtonGap;
                else buttonX += buttonWidth + ButtonGap;
            }

            float y = top + CommandMargin + (sideBySide ? MathF.Max(0, (buttonsHeight - optionsHeight) / 2) : 0);
            if (expanderText is not null)
                y = AddOption(DialogElementKind.Expander, _page.Expander!, expanderText, CommandMargin, y, optionsLimit, inViewport: false);
            if (verification is not null)
                AddOption(DialogElementKind.Verification, verification, verification.Text, CommandMargin, y, optionsLimit, inViewport: false);
        }));
    }

    /// <summary>The OK button of a page that has no button.</summary>
    internal DialogButton? FallbackButton { get; private set; }

    private float MeasureOption(string text, float width) => MathF.Max(24, MathF.Ceiling(new TextLayout(
        DialogMarkup.ParseAccessKey(text).Text, _theme.Font, _theme.FontSize, MathF.Max(20, width - CheckSize - 8)).MeasuredSize.Y) + 8);

    private void AddPushButton(DialogButton button, Rect bounds)
    {
        string source = GetText(button);
        (string text, int key) = DialogMarkup.ParseAccessKey(source);
        var element = new DialogElement(DialogElementKind.Button, button, bounds, inViewport: false)
        {
            AccessKey = GetAccessKey(text, key),
            Name = DialogMarkup.RemoveAccessKey(source),
        };
        Elements.Add(element);
        float shield = button.ShowShield ? 20 : 0;
        float textWidth = MathF.Max(8, bounds.Width - 12 - shield);
        var layout = CreateTextLayout(text, _theme.Font, _theme.FontSize, textWidth, TextAlignment.Center);
        float textHeight = MathF.Min(layout.MeasuredSize.Y, bounds.Height);
        Texts.Add(new DialogTextBlock(DialogTextKind.ElementText, layout,
            new Rect(bounds.X + 6 + shield, bounds.Y + MathF.Round((bounds.Height - textHeight) / 2), textWidth, textHeight), false)
        {
            Element = element,
            KeyIndex = key,
        });
    }

    private void AddFootnote(float width, List<(float, Action<float>)> parts, bool detailsInViewport)
    {
        if (_page.Footnote is { Text.Length: > 0 } footnote)
        {
            float x = CommandMargin + (footnote.Icon.Kind == DialogIconKind.None ? 0 : FootnoteIconSize + 8);
            float textWidth = MathF.Max(40, width - x - CommandMargin);
            float textHeight = MeasureHeight(footnote.Text, textWidth);
            parts.Add((MathF.Max(textHeight, FootnoteIconSize) + 20, top =>
            {
                if (footnote.Icon.Kind != DialogIconKind.None)
                    FootnoteIcon = new Rect(CommandMargin, top + 10, FootnoteIconSize, FootnoteIconSize);
                AddText(DialogTextKind.Footnote, footnote.Text, _theme.Font, _theme.FontSize - 0.5f, x, top + 10, textWidth,
                    inViewport: false, links: true);
            }));
        }

        if (!detailsInViewport &&
            _page.Expander is { Expanded: true, Text.Length: > 0, Position: DialogExpanderPosition.AfterFootnote } expander)
        {
            float textWidth = MathF.Max(40, width - 2 * CommandMargin);
            parts.Add((MeasureHeight(expander.Text, textWidth) + 20, top => AddText(DialogTextKind.Expanded, expander.Text,
                _theme.Font, _theme.FontSize - 0.5f, CommandMargin, top + 10, textWidth, inViewport: false, links: true)));
        }
    }

    private float MeasureHeight(string text, float width) => MathF.Ceiling(
        CreateTextLayout(DialogMarkupText(text), _theme.Font, _theme.FontSize - 0.5f, width, TextAlignment.Left).MeasuredSize.Y);

    private TextLayout CreateTextLayout(string text, TtfFont font, float size, float width, TextAlignment alignment) =>
        new(text, font, size, width, alignment, shapingOptions: _page.RightToLeft
            ? TextShapingOptions.Default.WithDirection(ShapingDirection.RightToLeft)
            : null);

    private DialogTextBlock AddText(DialogTextKind kind, string source, TtfFont font, float size, float x, float y, float width,
        bool inViewport, bool links = false, DialogElement? element = null, int keyIndex = -1)
    {
        (string text, DialogLink[] ranges) = links && _page.EnableLinks ? DialogMarkup.ParseLinks(source) : (source, []);
        bool right = _page.RightToLeft || (_page.RightAlign && kind == DialogTextKind.Text);
        TextLayout layout = CreateTextLayout(text, font, size, width, right ? TextAlignment.Right : TextAlignment.Left);
        var block = new DialogTextBlock(kind, layout, new Rect(x, y, width, MathF.Ceiling(layout.MeasuredSize.Y)), inViewport)
        {
            Element = element,
            KeyIndex = keyIndex,
            Links = ranges,
        };
        Texts.Add(block);
        foreach (DialogLink link in ranges)
        {
            Rect[] rows = [.. layout.GetSelectionRectangles(link.Start, link.Length)
                .Select(static row => new Rect(row.X, row.Y, row.Width, row.Height))];
            if (rows.Length == 0) continue;
            Elements.Add(new DialogElement(DialogElementKind.Link, null, default, inViewport)
            {
                Href = link.Href,
                Index = _linkCount++,
                Name = text.Substring(link.Start, link.Length),
                Block = block,
                Rows = rows,
            });
        }
        return block;
    }

    private static char GetAccessKey(string text, int index) =>
        index >= 0 && index < text.Length ? char.ToUpperInvariant(text[index]) : '\0';

    private void Mirror()
    {
        Rect Flip(Rect rect) => rect with { X = Size.X - rect.X - rect.Width };
        // A link follows the box of its text.
        foreach (DialogElement element in Elements.Where(static element => element.Block is null)) element.Bounds = Flip(element.Bounds);
        foreach (DialogTextBlock text in Texts) text.Box = Flip(text.Box);
        if (Icon.Width != 0) Icon = Flip(Icon);
        if (Progress.Width != 0) Progress = Flip(Progress);
        if (FootnoteIcon.Width != 0) FootnoteIcon = Flip(FootnoteIcon);
    }
}
