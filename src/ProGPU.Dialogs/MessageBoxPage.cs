namespace OpenAvalon.Dialogs.Hosting;

/// <summary>The button sets of a message box, with the numbers of Windows.</summary>
public enum MessageBoxButtonSet
{
    OK = 0,
    OKCancel = 1,
    AbortRetryIgnore = 2,
    YesNoCancel = 3,
    YesNo = 4,
    RetryCancel = 5,
    CancelTryContinue = 6,
}

/// <summary>Makes the page of a message box: one text, one icon and the standard buttons.</summary>
public static class MessageBoxPage
{
    /// <param name="defaultButton">The number of the default button from 0; the first one if there are fewer.</param>
    public static DialogPage Create(
        string? text,
        string? caption = null,
        MessageBoxButtonSet buttons = MessageBoxButtonSet.OK,
        DialogIcon? icon = null,
        int defaultButton = 0,
        bool showHelp = false,
        bool rightToLeft = false,
        bool rightAlign = false)
    {
        DialogPage page = DialogPage.Message(text, caption, GetCommands(buttons));
        page.Icon = icon ?? DialogIcon.None;
        page.RightToLeft = rightToLeft;
        page.RightAlign = rightAlign;
        if (showHelp) page.Buttons.Add(new DialogButton(DialogCommand.Help));
        page.DefaultButton = page.Buttons[(uint)defaultButton < (uint)page.Buttons.Count ? defaultButton : 0];
        return page;
    }

    private static DialogCommand[] GetCommands(MessageBoxButtonSet buttons) => buttons switch
    {
        MessageBoxButtonSet.OK => [DialogCommand.OK],
        MessageBoxButtonSet.OKCancel => [DialogCommand.OK, DialogCommand.Cancel],
        MessageBoxButtonSet.AbortRetryIgnore => [DialogCommand.Abort, DialogCommand.Retry, DialogCommand.Ignore],
        MessageBoxButtonSet.YesNoCancel => [DialogCommand.Yes, DialogCommand.No, DialogCommand.Cancel],
        MessageBoxButtonSet.YesNo => [DialogCommand.Yes, DialogCommand.No],
        MessageBoxButtonSet.RetryCancel => [DialogCommand.Retry, DialogCommand.Cancel],
        MessageBoxButtonSet.CancelTryContinue => [DialogCommand.Cancel, DialogCommand.TryAgain, DialogCommand.Continue],
        _ => throw new ArgumentOutOfRangeException(nameof(buttons), buttons, null),
    };
}
