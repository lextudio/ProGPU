using System.Globalization;
using System.Numerics;
using OpenAvalon.Dialogs;
using OpenAvalon.Dialogs.Hosting;
using ProGPU.Fonts.Inter;
using ProGPU.Scene;
using Xunit;

namespace ProGPU.Dialogs.Tests;

public sealed class DialogSessionTests
{
    private static readonly DialogTheme s_theme = DialogTheme.CreateLight(InterFontFamily.Regular, InterFontFamily.GetFont(600));
    private static readonly DialogStrings s_english = DialogStrings.ForCulture(CultureInfo.GetCultureInfo("en-US"));

    private static DialogSession Show(DialogPage page)
    {
        var session = new DialogSession(page, s_theme, s_english);
        session.NotifyShown();
        return session;
    }

    private static DialogElement Find(DialogSession session, DialogPart part) =>
        session.Layout.Elements.Single(element => ReferenceEquals(element.Part, part));

    private static Vector2 Center(DialogSession session, DialogElement element)
    {
        Vector2 center = element.Bounds.Position + element.Bounds.Size / 2;
        return element.InViewport ? center with { Y = center.Y - session.Scroll } : center;
    }

    private static void ClickAt(DialogSession session, Vector2 point)
    {
        session.PointerDown(point);
        session.PointerUp(point);
    }

    [Theory]
    [InlineData(MessageBoxButtonSet.OK, DialogCommand.OK)]
    [InlineData(MessageBoxButtonSet.OKCancel, DialogCommand.Cancel)]
    [InlineData(MessageBoxButtonSet.YesNoCancel, DialogCommand.Cancel)]
    [InlineData(MessageBoxButtonSet.RetryCancel, DialogCommand.Cancel)]
    [InlineData(MessageBoxButtonSet.CancelTryContinue, DialogCommand.Cancel)]
    [InlineData(MessageBoxButtonSet.YesNo, null)]
    [InlineData(MessageBoxButtonSet.AbortRetryIgnore, null)]
    public void EscapeAndTheCloseButtonGiveTheAnswerOfWindowsOrNone(MessageBoxButtonSet buttons, DialogCommand? expected)
    {
        using DialogSession byKey = Show(MessageBoxPage.Create("Text", buttons: buttons));
        Assert.Equal(expected is not null, byKey.CanClose);
        Assert.Equal(expected is not null, byKey.KeyDown(DialogKey.Escape));
        Assert.Equal(expected, byKey.Result?.Command);

        using DialogSession byWindow = Show(MessageBoxPage.Create("Text", buttons: buttons));
        Assert.Equal(expected is not null, byWindow.RequestClose());
        Assert.Equal(expected, byWindow.Result?.Command);
    }

    [Fact]
    public void EnterPressesTheDefaultButtonAndThenTheOneWithTheFocus()
    {
        using DialogSession first = Show(MessageBoxPage.Create("Text", buttons: MessageBoxButtonSet.YesNoCancel, defaultButton: 1));
        Assert.False(first.KeyDown(DialogKey.Enter, isRepeat: true)); // The key that opened the dialog.
        Assert.True(first.KeyDown(DialogKey.Enter));
        Assert.Equal(DialogCommand.No, first.Result?.Command);

        using DialogSession second = Show(MessageBoxPage.Create("Text", buttons: MessageBoxButtonSet.YesNoCancel));
        second.KeyDown(DialogKey.Tab);
        second.KeyDown(DialogKey.Tab);
        second.KeyDown(DialogKey.Tab, DialogModifiers.Shift);
        second.KeyDown(DialogKey.Right);
        Assert.True(second.ShowsFocus);
        second.KeyDown(DialogKey.Enter);
        Assert.Equal(DialogCommand.Cancel, second.Result?.Command);
    }

    [Fact]
    public void SpacePressesWhenItIsReleasedAndOnlyIfItWentDownHere()
    {
        using DialogSession session = Show(MessageBoxPage.Create("Text"));
        session.KeyUp(DialogKey.Space);
        Assert.True(session.IsOpen);
        session.KeyDown(DialogKey.Space);
        Assert.True(session.IsOpen);
        session.KeyUp(DialogKey.Space);
        Assert.Equal(DialogCommand.OK, session.Result?.Command);
    }

    [Fact]
    public void AnAccessKeyWorksWithAndWithoutAltButNotWithControl()
    {
        foreach (DialogModifiers modifiers in new[] { DialogModifiers.None, DialogModifiers.Alt })
        {
            using DialogSession session = Show(MessageBoxPage.Create("Text", buttons: MessageBoxButtonSet.YesNo));
            Assert.False(session.CharacterDown('n', DialogModifiers.Control));
            Assert.True(session.CharacterDown('n', modifiers));
            Assert.Equal(DialogCommand.No, session.Result?.Command);
        }
    }

    [Fact]
    public void AClickCountsOnlyWhereItBegan()
    {
        DialogPage page = MessageBoxPage.Create("Text", buttons: MessageBoxButtonSet.OKCancel);
        using DialogSession session = Show(page);
        Vector2 cancel = Center(session, Find(session, page.Buttons[1]));
        session.PointerDown(cancel);
        session.PointerUp(new Vector2(2, 2));
        Assert.True(session.IsOpen);
        ClickAt(session, cancel);
        Assert.Same(page.Buttons[1], session.Result);
    }

    [Fact]
    public void AButtonCanKeepTheDialogOpenAndADisabledOneDoesNothing()
    {
        var stay = new DialogButton("&Apply") { AllowClose = false };
        var off = new DialogButton("&Never") { Enabled = false };
        var page = new DialogPage { Buttons = { stay, off, new DialogButton(DialogCommand.Close) } };
        using DialogSession session = Show(page);
        int clicks = 0;
        stay.Click += (_, _) => clicks++;
        session.CharacterDown('a');
        ClickAt(session, Center(session, Find(session, stay)));
        ClickAt(session, Center(session, Find(session, off)));
        Assert.False(session.CharacterDown('n'));
        Assert.Equal(2, clicks);
        Assert.True(session.IsOpen);
        Assert.False(session.CanClose);
        page.AllowCancel = true;
        Assert.True(session.RequestClose());
        Assert.Equal(DialogCommand.Cancel, session.Result?.Command);
    }

    [Fact]
    public void NavigationInAClickLeavesTheDialogOpenWithTheOtherPage()
    {
        var events = new List<string>();
        var next = new DialogButton("Next");
        var first = new DialogPage { Buttons = { next } };
        var second = new DialogPage { Buttons = { new DialogButton(DialogCommand.OK) } };
        first.Created += (_, _) => events.Add("first created");
        first.Destroyed += (_, _) => events.Add("first destroyed");
        second.Created += (_, _) => events.Add("second created");
        second.Destroyed += (_, _) => events.Add("second destroyed");
        using DialogSession session = Show(first);
        next.Click += (_, _) => session.Navigate(second);
        session.KeyDown(DialogKey.Enter);
        Assert.True(session.IsOpen);
        Assert.Same(second, session.Page);
        session.KeyDown(DialogKey.Enter);
        Assert.Same(second.Buttons[0], session.Result);
        Assert.Equal(["first created", "first destroyed", "second created", "second destroyed"], events);
        first.Validate(); // The first page can be shown again.
    }

    [Fact]
    public void HelpRaisesTheEventAndStaysOpen()
    {
        DialogPage page = MessageBoxPage.Create("Text", showHelp: true);
        int help = 0;
        page.HelpRequest += (_, _) => help++;
        using DialogSession session = Show(page);
        session.KeyDown(DialogKey.F1);
        session.Click(page.Buttons[1]);
        Assert.Equal(2, help);
        Assert.True(session.IsOpen);
    }

    [Fact]
    public void RadioButtonsAreOneStopAndTheArrowsChooseThem()
    {
        var radios = new[] { new DialogRadioButton("One") { Checked = true }, new DialogRadioButton("Two"), new DialogRadioButton("Three") };
        var page = new DialogPage { Buttons = { new DialogButton(DialogCommand.OK) }, Verification = new DialogCheckBox("&Remember") };
        foreach (DialogRadioButton radio in radios) page.RadioButtons.Add(radio);
        using DialogSession session = Show(page);
        var changes = new List<string>();
        foreach (DialogRadioButton radio in radios) radio.CheckedChanged += (_, _) => changes.Add($"{radio.Text} {radio.Checked}");

        ClickAt(session, Center(session, Find(session, radios[0])));
        session.KeyDown(DialogKey.Down);
        Assert.True(radios[1].Checked);
        Assert.Equal(["One False", "Two True"], changes);
        // Enter answers with the default button, also from here.
        session.KeyDown(DialogKey.Tab);
        session.KeyDown(DialogKey.Tab);
        Assert.Same(page.Verification, session.Layout.Elements.Single(session.IsFocused).Part);
        session.CharacterDown('r');
        Assert.True(page.Verification.Checked);
        session.KeyDown(DialogKey.Enter);
        Assert.Equal(DialogCommand.OK, session.Result?.Command);
    }

    [Fact]
    public void ALongTextScrollsAndTheButtonsStayInTheWindow()
    {
        DialogPage page = MessageBoxPage.Create(string.Join('\n', Enumerable.Range(1, 100).Select(static line => $"Line {line}")));
        using DialogSession session = Show(page);
        session.MaximumSize = new Vector2(500, 300);
        Assert.True(session.Size.Y <= 300);
        Assert.True(Find(session, page.Buttons[0]).Bounds.Bottom < session.Size.Y);
        Assert.True(session.Layout.MaximumScroll > 1000);
        Assert.True(session.Wheel(1));
        Assert.True(session.KeyDown(DialogKey.End));
        Assert.Equal(session.Layout.MaximumScroll, session.Scroll);
        Assert.False(session.KeyDown(DialogKey.PageDown));
        Rect thumb = session.GetScrollThumb();
        session.PointerDown(new Vector2(thumb.X + 2, thumb.Y + 2));
        session.PointerMove(new Vector2(thumb.X + 2, -50));
        session.PointerUp(new Vector2(thumb.X + 2, -50));
        Assert.Equal(0, session.Scroll);

        // A finger holds the text itself; the mouse does not.
        session.PointerDown(new Vector2(100, 150));
        session.PointerMove(new Vector2(100, 50));
        Assert.Equal(0, session.Scroll);
        session.PointerUp(new Vector2(100, 50));
        session.PointerDown(new Vector2(100, 150), isTouch: true);
        session.PointerMove(new Vector2(100, 50));
        session.PointerUp(new Vector2(100, 50));
        Assert.Equal(100, session.Scroll);
        session.PointerMove(new Vector2(100, 10));
        Assert.Equal(100, session.Scroll);
    }

    [Fact]
    public void AScreenReaderGivesAButtonTheFocus()
    {
        DialogPage page = MessageBoxPage.Create("Text", buttons: MessageBoxButtonSet.YesNo);
        using DialogSession session = Show(page);
        DialogSemanticNode no = session.GetSemantics().Last();
        Assert.False(no.State.HasFlag(DialogSemanticState.Focused));
        Assert.True(session.SetFocus(no.Id));
        Assert.True(session.GetSemantics().Last().State.HasFlag(DialogSemanticState.Focused));
        Assert.False(session.SetFocus(-1));
        session.KeyDown(DialogKey.Enter);
        Assert.Equal(DialogCommand.No, session.Result!.Command);
    }

    [Theory]
    [InlineData(DialogExpanderPosition.AfterText)]
    [InlineData(DialogExpanderPosition.AfterFootnote)]
    public void TheDetailsMakeTheDialogLargerButNotLargerThanTheScreen(DialogExpanderPosition position)
    {
        var expander = new DialogExpander(string.Join('\n', Enumerable.Repeat("at Program.Main()", 60))) { Position = position };
        var page = new DialogPage { Text = "It failed.", Expander = expander, Footnote = new DialogFootnote("Note") };
        using DialogSession session = Show(page);
        session.MaximumSize = new Vector2(520, 400);
        float collapsed = session.Size.Y;
        int layouts = 0;
        session.LayoutChanged += (_, _) => layouts++;
        ClickAt(session, Center(session, Find(session, expander)));
        Assert.True(expander.Expanded);
        Assert.Equal(1, layouts);
        Assert.InRange(session.Size.Y, collapsed + 50, 400);
        Assert.True(session.Layout.MaximumScroll > 0);
    }

    [Fact]
    public void TheOptionsEndBeforeTheButtonsBesideThem()
    {
        // The frame of the focus and the clicks follow these bounds.
        var expander = new DialogExpander("Details") { CollapsedButtonText = "Show" };
        var check = new DialogCheckBox("Do not ask again");
        var page = new DialogPage
        {
            Text = string.Join(' ', Enumerable.Repeat("A long text that makes the dialog wide.", 6)),
            Expander = expander,
            Verification = check,
            Buttons = { new DialogButton(DialogCommand.OK), new DialogButton(DialogCommand.Cancel) },
        };
        using DialogSession session = Show(page);
        float buttons = Find(session, page.Buttons[0]).Bounds.X;
        Assert.InRange(Find(session, expander).Bounds.Right, 0, buttons);
        Assert.InRange(Find(session, check).Bounds.Right, 0, buttons);
        Assert.True(Find(session, expander).Bounds.Right < Find(session, check).Bounds.Right);
    }

    [Fact]
    public void ANarrowScreenStacksTheButtonsAndNothingIsOutside()
    {
        var page = new DialogPage
        {
            Text = "A_very_long_name_without_any_space_that_does_not_fit_into_one_line_of_a_narrow_dialog.txt",
            Icon = DialogIcon.Warning,
            Buttons = { new DialogButton("Replace the file"), new DialogButton("Keep both files"), new DialogButton(DialogCommand.Cancel) },
        };
        using DialogSession session = Show(page);
        session.MaximumSize = new Vector2(280, 600);
        Assert.Equal(280, session.Size.X);
        Assert.All(session.Layout.Elements, element =>
            Assert.True(element.Bounds.X >= 0 && element.Bounds.Right <= 280 && element.Bounds.Bottom <= session.Size.Y));
        Assert.True(Find(session, page.Buttons[1]).Bounds.Y > Find(session, page.Buttons[0]).Bounds.Y);
        Assert.All(session.Layout.Texts, static text => Assert.True(text.Layout.MeasuredSize.X <= text.Box.Width + 1));
    }

    [Fact]
    public void ALinkIsOneOnlyIfThePageAllowsItAndIsFoundInBothDirections()
    {
        const string text = "See <a href=\"https://example.com/?a=1\">the page</a> for more.";
        foreach (bool rightToLeft in new[] { false, true })
        {
            var page = new DialogPage { Text = text, RightToLeft = rightToLeft, Icon = DialogIcon.Information };
            using DialogSession session = Show(page);
            Assert.DoesNotContain(session.Layout.Elements, static element => element.Kind == DialogElementKind.Link);
            page.EnableLinks = true;
            DialogElement link = session.Layout.Elements.Single(static element => element.Kind == DialogElementKind.Link);
            Assert.Equal("the page", link.Name);
            string? clicked = null;
            page.LinkClicked += (_, e) => clicked = e.Href;
            ClickAt(session, Center(session, link));
            Assert.Equal("https://example.com/?a=1", clicked);
            Assert.True(session.IsOpen);
        }
    }

    [Fact]
    public void RightToLeftMirrorsTheDialogAndTheArrowKeys()
    {
        DialogPage page = MessageBoxPage.Create("Text", buttons: MessageBoxButtonSet.OKCancel, icon: DialogIcon.Error, rightToLeft: true);
        using DialogSession session = Show(page);
        Assert.True(session.Layout.Icon.X > session.Size.X / 2);
        Assert.True(Find(session, page.Buttons[0]).Bounds.X > Find(session, page.Buttons[1]).Bounds.X);
        session.KeyDown(DialogKey.Left);
        session.KeyDown(DialogKey.Enter);
        Assert.Equal(DialogCommand.Cancel, session.Result?.Command);
    }

    [Fact]
    public void TheTextForTheClipboardIsThatOfWindows()
    {
        using DialogSession box = Show(MessageBoxPage.Create("One\nTwo", "Title", MessageBoxButtonSet.YesNo));
        const string line = "---------------------------\r\n";
        Assert.Equal($"{line}Title\r\n{line}One\r\nTwo\r\n{line}Yes   No   \r\n{line}", box.GetClipboardText());

        using DialogSession task = Show(new DialogPage
        {
            Caption = "Title",
            Heading = "Heading",
            Text = "Text",
            Verification = new DialogCheckBox("&Remember", isChecked: true),
            Buttons = { new DialogButton("&Save"), new DialogButton(DialogCommand.Cancel) },
            Footnote = new DialogFootnote("Note"),
        });
        Assert.Equal("[Window Title]\r\nTitle\r\n\r\n[Main Instruction]\r\nHeading\r\n\r\n[Content]\r\nText\r\n\r\n" +
            "[X] Remember [Save] [Cancel]\r\n\r\n[Footer]\r\nNote\r\n", task.GetClipboardText());
    }

    [Fact]
    public void AScreenReaderSeesTheTextsAndCanPressTheButtons()
    {
        DialogPage page = MessageBoxPage.Create("Delete it?", buttons: MessageBoxButtonSet.YesNo, defaultButton: 1);
        using DialogSession session = Show(page);
        IReadOnlyList<DialogSemanticNode> nodes = session.GetSemantics();
        Assert.Equal([(DialogRole.Text, "Delete it?"), (DialogRole.Button, "Yes"), (DialogRole.Button, "No")],
            nodes.Select(static node => (node.Role, node.Name)));
        Assert.True(nodes[2].State.HasFlag(DialogSemanticState.Default | DialogSemanticState.Focused));
        Assert.False(session.Invoke(nodes[0].Id));
        Assert.True(session.Invoke(nodes[1].Id));
        Assert.Equal(DialogCommand.Yes, session.Result?.Command);
    }

    [Fact]
    public void AWrongPageIsRefusedAndAPartHasOnePage()
    {
        var page = new DialogPage { Buttons = { new DialogButton("Custom"), new DialogButton("Link", "More", isCommandLink: true) } };
        Assert.Throws<InvalidOperationException>(() => Show(page));
        Assert.Throws<InvalidOperationException>(() => new DialogPage { Buttons = { page.Buttons[0] } });
        Assert.Throws<InvalidOperationException>(() => Show(new DialogPage { DefaultButton = new DialogButton(DialogCommand.OK) }));
        DialogPage shown = MessageBoxPage.Create("Text");
        using DialogSession session = Show(shown);
        Assert.Throws<InvalidOperationException>(() => Show(shown));
    }

    [Fact]
    public void EveryLanguageHasItsTextsWithoutTheSameKeyTwiceInOneSet()
    {
        foreach (string name in new[] { "en", "cs", "de", "es", "fi", "fr", "hu", "it", "ja", "ko", "nb-NO", "nl", "pl", "pt-BR", "pt-PT", "ro", "ru", "sv", "tr",
                     "zh-CN", "zh-TW" })
        {
            DialogStrings strings = DialogStrings.ForCulture(CultureInfo.GetCultureInfo(name));
            Assert.All(Enum.GetValues<DialogCommand>().Skip(1), command => Assert.NotEmpty(strings.GetCommandText(command)));
            Assert.NotEqual(strings.ShowDetails, strings.HideDetails);
            foreach (MessageBoxButtonSet set in Enum.GetValues<MessageBoxButtonSet>())
            {
                using var session = new DialogSession(MessageBoxPage.Create("Text", buttons: set), s_theme, strings);
                char[] keys = [.. session.Layout.Elements.Select(static element => element.AccessKey).Where(static key => key != '\0')];
                Assert.True(keys.Length == keys.Distinct().Count(), $"{name} {set}");
            }
        }
        Assert.Equal("确定", DialogStrings.ForCulture(CultureInfo.GetCultureInfo("zh-CN")).GetCommandText(DialogCommand.OK));
        Assert.Equal("Avbryt", DialogStrings.ForCulture(CultureInfo.GetCultureInfo("nb-NO")).GetCommandText(DialogCommand.Cancel));
        Assert.Equal("&Anular", DialogStrings.ForCulture(CultureInfo.GetCultureInfo("pt-BR")).GetCommandText(DialogCommand.Abort));
        Assert.Equal("&Abortar", DialogStrings.ForCulture(CultureInfo.GetCultureInfo("pt-PT")).GetCommandText(DialogCommand.Abort));
        Assert.Equal("Cancel", DialogStrings.ForCulture(CultureInfo.GetCultureInfo("vi")).GetCommandText(DialogCommand.Cancel));
    }

    [Fact]
    public void TheHostRunsTheLoopAndTakesTheWindowAwayOnce()
    {
        DialogPage page = MessageBoxPage.Create("Text", "Title", MessageBoxButtonSet.OKCancel);
        var host = new TestHost(static window => window.Events.Session.KeyDown(DialogKey.Escape));
        Assert.Same(page.Buttons[1], Dialog.ShowModal(host, page, s_theme, strings: s_english));
        Assert.Equal(["create", "update Title", "beep", "run", "close"], host.Calls);

        // The thread ends its loop without an answer.
        host = new TestHost(static _ => { });
        Assert.Null(Dialog.ShowModal(host, page, s_theme, strings: s_english));
        Assert.Equal("close", host.Calls[^1]);
        page.Validate();
    }

    private sealed class TestHost(Action<TestHost.Window> loop) : IDialogHost
    {
        internal List<string> Calls { get; } = [];

        public IDialogWindow Create(object? owner, IDialogWindowEvents events)
        {
            Calls.Add("create");
            return new Window(this, events);
        }

        public void RunModal(IDialogWindow window, Func<bool> isOpen)
        {
            Assert.True(isOpen());
            Calls.Add("run");
            loop((Window)window);
        }

        public bool SetClipboardText(string text) => true;

        public void Beep(DialogIconKind icon) => Calls.Add("beep");

        public void PublishAccessibility(IDialogWindow window, IReadOnlyList<DialogSemanticNode> nodes) => Assert.NotEmpty(nodes);

        internal sealed class Window(TestHost host, IDialogWindowEvents events) : IDialogWindow
        {
            internal IDialogWindowEvents Events { get; } = events;

            public Vector2 MaximumSize => new(800, 600);

            public void Update(DialogWindowRequest request) => host.Calls.Add($"update {request.Caption}");

            public void Invalidate() { }

            public void Close() => host.Calls.Add("close");
        }
    }

    [Fact]
    public void AProgramCanRefuseToCancelAndCanCloseByItself()
    {
        var page = new DialogPage { Text = "Text", AllowCancel = true };
        page.Buttons.Add(new DialogButton("Go"));
        bool refuse = true;
        page.Cancelling += (_, args) => args.Cancel = refuse;
        using (var session = new DialogSession(page, s_theme))
        {
            Assert.False(session.RequestClose());
            Assert.True(session.IsOpen);
            refuse = false;
            Assert.True(session.RequestClose());
            Assert.Equal(DialogCommand.Cancel, session.Result!.Command);
        }

        using var other = new DialogSession(page, s_theme);
        var answer = new DialogButton("Other");
        other.Close(answer);
        other.Close(new DialogButton("Too late"));
        Assert.Same(answer, other.Result);
    }
}
