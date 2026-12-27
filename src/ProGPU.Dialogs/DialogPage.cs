using System.Collections.ObjectModel;
using System.ComponentModel;

namespace OpenAvalon.Dialogs;

/// <summary>What a button stands for. Everything but <see cref="Custom"/> has a text of its own in the UI language.</summary>
public enum DialogCommand
{
    Custom,
    OK,
    Cancel,
    Abort,
    Retry,
    Ignore,
    Yes,
    No,
    Close,
    Help,
    TryAgain,
    Continue,
}

public enum DialogProgressState
{
    Normal,
    Paused,
    Error,
    Marquee,
    MarqueePaused,
    None,
}

public enum DialogExpanderPosition
{
    AfterText,
    AfterFootnote,
}

/// <summary>A part of a page. A part belongs to one page at a time and tells it about changes.</summary>
public abstract class DialogPart
{
    private string _text = string.Empty;

    /// <summary>The page that has this part, or null.</summary>
    public DialogPage? Page { get; internal set; }

    /// <summary>For the framework that translates its own object into this one.</summary>
    public object? Tag { get; set; }

    public string Text
    {
        get => _text;
        set => Set(ref _text, value ?? string.Empty);
    }

    private protected bool Set<T>(ref T field, T value, bool changesLayout = true)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Page?.OnChanged(changesLayout);
        return true;
    }
}

/// <summary>A push button or, with <see cref="IsCommandLink"/>, a large button with a description.</summary>
public sealed class DialogButton : DialogPart
{
    private bool _enabled = true;
    private bool _visible = true;
    private bool _showShield;
    private string _description = string.Empty;

    public DialogButton(DialogCommand command) => Command = command;

    /// <summary>A button of the program. "&amp;" stands before its access key and stays in <see cref="DialogPart.Text"/>.</summary>
    public DialogButton(string text, string? description = null, bool isCommandLink = false)
    {
        Text = text;
        _description = description ?? string.Empty;
        IsCommandLink = isCommandLink;
    }

    public DialogCommand Command { get; }

    public bool IsCommandLink { get; }

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value, changesLayout: false); }

    public bool Visible { get => _visible; set => Set(ref _visible, value); }

    public bool ShowShield { get => _showShield; set => Set(ref _showShield, value); }

    public string Description { get => _description; set => Set(ref _description, value ?? string.Empty); }

    /// <summary>False for a button that raises <see cref="Click"/> and leaves the dialog open.</summary>
    public bool AllowClose { get; set; } = true;

    public event EventHandler? Click;

    internal bool CanClick => _enabled && _visible;

    internal void RaiseClick() => Click?.Invoke(this, EventArgs.Empty);
}

public sealed class DialogRadioButton : DialogPart
{
    private bool _enabled = true;
    private bool _checked;

    public DialogRadioButton(string text) => Text = text;

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value, changesLayout: false); }

    /// <summary>Checking one unchecks the others of its page, which hear of it first.</summary>
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            DialogRadioButton? previous = value
                ? Page?.RadioButtons.FirstOrDefault(other => !ReferenceEquals(other, this) && other._checked)
                : null;
            if (previous is not null) previous._checked = false;
            Set(ref _checked, value, changesLayout: false);
            previous?.CheckedChanged?.Invoke(previous, EventArgs.Empty);
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? CheckedChanged;
}

public sealed class DialogCheckBox : DialogPart
{
    private bool _checked;

    public DialogCheckBox(string text, bool isChecked = false)
    {
        Text = text;
        _checked = isChecked;
    }

    public bool Checked
    {
        get => _checked;
        set
        {
            if (Set(ref _checked, value, changesLayout: false)) CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? CheckedChanged;
}

public sealed class DialogExpander : DialogPart
{
    private bool _expanded;
    private string _expandedButtonText = string.Empty;
    private string _collapsedButtonText = string.Empty;
    private DialogExpanderPosition _position;

    public DialogExpander(string text) => Text = text;

    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (Set(ref _expanded, value)) ExpandedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The text of the button while the details are visible; empty for the one in the UI language.</summary>
    public string ExpandedButtonText
    {
        get => _expandedButtonText;
        set => Set(ref _expandedButtonText, value ?? string.Empty);
    }

    /// <summary>The text of the button while the details are hidden; empty for the one in the UI language.</summary>
    public string CollapsedButtonText
    {
        get => _collapsedButtonText;
        set => Set(ref _collapsedButtonText, value ?? string.Empty);
    }

    public DialogExpanderPosition Position { get => _position; set => Set(ref _position, value); }

    public event EventHandler? ExpandedChanged;
}

public sealed class DialogFootnote : DialogPart
{
    private DialogIcon _icon = DialogIcon.None;

    public DialogFootnote(string text) => Text = text;

    public DialogIcon Icon { get => _icon; set => Set(ref _icon, value ?? DialogIcon.None); }
}

public sealed class DialogProgressBar : DialogPart
{
    private DialogProgressState _state;
    private int _minimum;
    private int _maximum = 100;
    private int _value;

    public DialogProgressState State { get => _state; set => Set(ref _state, value); }

    public int Minimum { get => _minimum; set => Set(ref _minimum, value, changesLayout: false); }

    public int Maximum { get => _maximum; set => Set(ref _maximum, value, changesLayout: false); }

    public int Value { get => _value; set => Set(ref _value, value, changesLayout: false); }

    internal float Fraction => _maximum <= _minimum
        ? 0
        : Math.Clamp((float)(((double)_value - _minimum) / ((double)_maximum - _minimum)), 0f, 1f);
}

public sealed class DialogLinkClickedEventArgs(string href) : EventArgs
{
    public string Href { get; } = href;
}

/// <summary>
/// The contents of a dialog. A page that is shown can be changed, and the dialog follows. The names and the rules are
/// those of TaskDialogPage in Windows Forms. Not safe for threads: change a page on the thread that shows it.
/// </summary>
public sealed partial class DialogPage
{
    private string _caption = string.Empty;
    private string _heading = string.Empty;
    private string _text = string.Empty;
    private DialogIcon _icon = DialogIcon.None;
    private DialogCheckBox? _verification;
    private DialogExpander? _expander;
    private DialogFootnote? _footnote;
    private DialogProgressBar? _progressBar;
    private bool _enableLinks;
    private bool _rightToLeft;
    private bool _rightAlign;
    private bool _allowCancel;

    public DialogPage()
    {
        Buttons = new PartCollection<DialogButton>(this);
        RadioButtons = new PartCollection<DialogRadioButton>(this);
    }

    public string Caption { get => _caption; set => Set(ref _caption, value ?? string.Empty); }

    public string Heading { get => _heading; set => Set(ref _heading, value ?? string.Empty); }

    public string Text { get => _text; set => Set(ref _text, value ?? string.Empty); }

    public DialogIcon Icon { get => _icon; set => Set(ref _icon, value ?? DialogIcon.None); }

    /// <summary>The buttons from left to right. A page without one gets an OK button.</summary>
    public IList<DialogButton> Buttons { get; }

    public IList<DialogRadioButton> RadioButtons { get; }

    public DialogCheckBox? Verification { get => _verification; set => SetPart(ref _verification, value); }

    public DialogExpander? Expander { get => _expander; set => SetPart(ref _expander, value); }

    public DialogFootnote? Footnote { get => _footnote; set => SetPart(ref _footnote, value); }

    public DialogProgressBar? ProgressBar { get => _progressBar; set => SetPart(ref _progressBar, value); }

    /// <summary>The button that has the focus at first; null for the first one that can be used.</summary>
    public DialogButton? DefaultButton { get; set; }

    /// <summary>
    /// The button that Escape and the close button of the window stand for, if it is not a Cancel button. A message box
    /// with nothing but OK has its OK button here.
    /// </summary>
    public DialogButton? CloseButton { get; set; }

    /// <summary>Lets Escape and the close button of the window close a page that has no Cancel button.</summary>
    public bool AllowCancel { get => _allowCancel; set => Set(ref _allowCancel, value); }

    public bool AllowMinimize { get; set; }

    /// <summary>Shows &lt;a href="…"&gt;…&lt;/a&gt; in the texts as links. Off, because a text can come from anywhere.</summary>
    public bool EnableLinks { get => _enableLinks; set => Set(ref _enableLinks, value); }

    public bool RightToLeft { get => _rightToLeft; set => Set(ref _rightToLeft, value); }

    public bool RightAlign { get => _rightAlign; set => Set(ref _rightAlign, value); }

    /// <summary>True for the page of a message box, whose text is copied in the format of a message box.</summary>
    public bool IsMessageBox { get; init; }

    public event EventHandler? Created;

    public event EventHandler? Destroyed;

    public event EventHandler? HelpRequest;

    /// <summary>
    /// The user cancels a page with <see cref="AllowCancel"/> that has no Cancel button to click. A handler can keep it open.
    /// </summary>
    public event EventHandler<CancelEventArgs>? Cancelling;

    public event EventHandler<DialogLinkClickedEventArgs>? LinkClicked;

    /// <summary>Raised for each change; true when the change can move or resize something.</summary>
    internal event Action<bool>? Changed;

    /// <summary>Throws for a page that cannot be shown.</summary>
    public void Validate()
    {
        if (IsShown) throw new InvalidOperationException("The page is shown by a dialog already.");
        if (RadioButtons.Count(static button => button.Checked) > 1)
            throw new InvalidOperationException("Only one radio button of a page can be checked.");
        if (Buttons.Any(static button => button.IsCommandLink) &&
            Buttons.Any(static button => !button.IsCommandLink && button.Command == DialogCommand.Custom))
            throw new InvalidOperationException("A page cannot have custom buttons and command links at the same time.");
        if (Buttons.Any(static button => button.Visible && button.Command == DialogCommand.Custom && button.Text.Length == 0))
            throw new InvalidOperationException("A custom button needs a text.");
        if (RadioButtons.Any(static button => button.Text.Length == 0))
            throw new InvalidOperationException("A radio button needs a text.");
        if (DefaultButton is not null && !Buttons.Contains(DefaultButton))
            throw new InvalidOperationException("The default button has to be one of the buttons of the page.");
        if (CloseButton is not null && !Buttons.Contains(CloseButton))
            throw new InvalidOperationException("The close button has to be one of the buttons of the page.");
    }

    internal void OnChanged(bool changesLayout) => Changed?.Invoke(changesLayout);

    internal void RaiseCreated() => Created?.Invoke(this, EventArgs.Empty);

    internal void RaiseDestroyed() => Destroyed?.Invoke(this, EventArgs.Empty);

    internal void RaiseHelpRequest() => HelpRequest?.Invoke(this, EventArgs.Empty);

    internal bool RaiseCancelling()
    {
        var args = new CancelEventArgs();
        Cancelling?.Invoke(this, args);
        return !args.Cancel;
    }

    internal void RaiseLinkClicked(string href) => LinkClicked?.Invoke(this, new DialogLinkClickedEventArgs(href));

    private void Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(changesLayout: true);
    }

    private void SetPart<T>(ref T? field, T? value) where T : DialogPart
    {
        if (ReferenceEquals(field, value)) return;
        Attach(value);
        if (field is not null) field.Page = null;
        field = value;
        OnChanged(changesLayout: true);
    }

    private void Attach(DialogPart? part)
    {
        if (part is null) return;
        if (part.Page is not null) throw new InvalidOperationException("The part belongs to a page already.");
        part.Page = this;
    }

    private sealed class PartCollection<T>(DialogPage page) : Collection<T> where T : DialogPart
    {
        protected override void InsertItem(int index, T item)
        {
            ArgumentNullException.ThrowIfNull(item);
            page.Attach(item);
            base.InsertItem(index, item);
            page.OnChanged(changesLayout: true);
        }

        protected override void SetItem(int index, T item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (ReferenceEquals(this[index], item)) return;
            page.Attach(item);
            this[index].Page = null;
            base.SetItem(index, item);
            page.OnChanged(changesLayout: true);
        }

        protected override void RemoveItem(int index)
        {
            this[index].Page = null;
            base.RemoveItem(index);
            page.OnChanged(changesLayout: true);
        }

        protected override void ClearItems()
        {
            foreach (T item in this) item.Page = null;
            base.ClearItems();
            page.OnChanged(changesLayout: true);
        }
    }
}
