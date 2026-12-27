using OpenAvalon.Dialogs.Hosting;

namespace OpenAvalon.Dialogs;

public sealed partial class DialogPage
{
    // The dialog that shows this page. A navigation hands it to the next page.
    private DialogSession? _session;
    // From ShowAsync until the dialog opens.
    private bool _isOpening;
    private DialogButton? _earlyAnswer;

    /// <summary>True from <see cref="Show"/> or <see cref="ShowAsync"/> until the dialog is closed or shows another page.</summary>
    public bool IsShown => _isOpening || _session is not null;

    internal DialogSession? Session { set => _session = value; }

    /// <summary>Makes the page of a message box: one text and standard buttons, the first of which is the default one.</summary>
    /// <param name="commands">The buttons from left to right; OK if there are none.</param>
    /// <remarks>
    /// As in a message box, Escape and the close button of the window stand for Cancel, or for the only button. A question
    /// without Cancel, such as Yes and No, has to be answered.
    /// </remarks>
    public static DialogPage Message(string? text, string? caption = null, params DialogCommand[] commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var page = new DialogPage { IsMessageBox = true, Text = text ?? string.Empty, Caption = caption ?? string.Empty };
        foreach (DialogCommand command in commands.Length == 0 ? [DialogCommand.OK] : commands)
        {
            if (command == DialogCommand.Custom)
                throw new ArgumentException("A button of the program needs a text: add a DialogButton to the page.", nameof(commands));
            page.Buttons.Add(new DialogButton(command));
        }
        page.DefaultButton = page.Buttons[0];
        if (page.Buttons.Count == 1) page.CloseButton = page.Buttons[0];
        return page;
    }

    /// <summary>Shows the page in a dialog and returns when it is closed. Call it on the thread of the user interface.</summary>
    /// <param name="owner">
    /// A Window of WPF or a control or form of Windows Forms; null for the active window of the program. The user cannot use
    /// it while the dialog is open. A window that is not visible counts as null.
    /// </param>
    /// <returns>
    /// The button that closed the dialog. Without one, for example with <see cref="AllowCancel"/> or when the program ends,
    /// it is a new button with <see cref="DialogCommand.Cancel"/>.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="owner"/> is not a window.</exception>
    /// <exception cref="InvalidOperationException">The page is shown already, or its parts contradict each other.</exception>
    public DialogButton Show(object? owner = null)
    {
        IDialogPresenter presenter = DialogPresenters.Get(owner);
        Validate();
        return presenter.ShowModal(this, owner, static _ => { }) ?? new DialogButton(DialogCommand.Cancel);
    }

    /// <summary>
    /// Shows the page in a dialog without holding up the caller. Call it on the thread of the user interface; the dialog
    /// opens as soon as that thread is free, and the task ends when the dialog is closed.
    /// </summary>
    /// <param name="cancellationToken">Closes the dialog and cancels the task.</param>
    /// <inheritdoc cref="Show"/>
    public Task<DialogButton> ShowAsync(object? owner = null, CancellationToken cancellationToken = default)
    {
        SynchronizationContext context = SynchronizationContext.Current
            ?? throw new InvalidOperationException("ShowAsync has to be called on the thread of the user interface.");
        IDialogPresenter presenter = DialogPresenters.Get(owner);
        Validate();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<DialogButton>(cancellationToken);
        _isOpening = true;
        _earlyAnswer = null;
        return OpenAsync(context, presenter, owner, cancellationToken);
    }

    /// <summary>Closes the dialog with an answer of the program. Without effect if the page is not shown any more.</summary>
    /// <param name="answer">What <see cref="Show"/> returns. It does not have to be a button of the page and is not clicked.</param>
    public void Close(DialogButton answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (_session is { } session) session.Close(answer);
        else if (_isOpening) _earlyAnswer ??= answer;
    }

    /// <summary>Shows another page in the same dialog, from now on the only one that can change or close it.</summary>
    /// <exception cref="InvalidOperationException">The dialog is not open, or the other page cannot be shown.</exception>
    public void Navigate(DialogPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (_session is not { } session) throw new InvalidOperationException("The page is not shown by an open dialog.");
        session.Navigate(page);
    }

    // The dialog runs in the nested loop of the framework, as ShowDialogAsync of Windows Forms does: only the caller is free.
    private async Task<DialogButton> OpenAsync(
        SynchronizationContext context, IDialogPresenter presenter, object? owner, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<DialogButton>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new DialogButton(DialogCommand.Cancel);
        DialogSession? opened = null;
        context.Post(_ =>
        {
            _isOpening = false;
            try
            {
                DialogButton? answer = _earlyAnswer ?? presenter.ShowModal(this, owner, session => opened = session);
                completion.SetResult(answer ?? new DialogButton(DialogCommand.Cancel));
            }
            catch (Exception failure)
            {
                completion.SetException(failure);
            }
        }, null);
        // Posted after the opening, so there is a session unless the dialog is over.
        using CancellationTokenRegistration registration =
            cancellationToken.Register(() => context.Post(_ => opened?.Close(cancelled), null));
        DialogButton result = await completion.Task;
        if (ReferenceEquals(result, cancelled)) throw new OperationCanceledException(cancellationToken);
        return result;
    }
}
