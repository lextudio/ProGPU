namespace ProGPU.RichText;

/// <summary>Multi-level undo for one document. Consecutive typing in a paragraph undoes as one step.</summary>
public sealed class RichTextHistory
{
    private readonly record struct Edit(RichTextNode[] Before, RichTextNode[] After, RichTextDocumentChange Change);

    private sealed class Step(bool isTyping, object? label)
    {
        public object? Label { get; } = label;
        public List<Edit> Edits { get; } = [];
        public bool IsTyping { get; set; } = isTyping;
    }

    private readonly RichTextDocument _document;
    private readonly LinkedList<Step> _undo = new();
    private readonly Stack<Step> _redo = new();
    private Step? _group;
    private int _groupDepth;
    private int _limit = 100;

    internal RichTextHistory(RichTextDocument document) => _document = document;

    public bool CanUndo => _undo.Count > 0 && _groupDepth == 0;
    public bool CanRedo => _redo.Count > 0 && _groupDepth == 0;

    /// <summary>
    /// Describes the edits recorded from now on, for example for an undo menu. Typing under another label starts a
    /// new step. A group takes the label that was set when it began.
    /// </summary>
    public object? Label { get; set; }

    /// <summary>The label of the step that <see cref="Undo"/> would undo.</summary>
    public object? UndoLabel => _undo.Last?.Value.Label;

    /// <summary>The label of the step that <see cref="Redo"/> would repeat.</summary>
    public object? RedoLabel => _redo.TryPeek(out Step? step) ? step.Label : null;

    /// <summary>The most steps kept. Zero turns recording off.</summary>
    public int Limit
    {
        get => _limit;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _limit = value;
            Trim();
            if (value == 0) _redo.Clear();
        }
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _group?.Edits.Clear();
    }

    /// <summary>Ends the current typing step, so that later typing undoes separately.</summary>
    public void BreakTyping()
    {
        if (_undo.Last is { } last) last.Value.IsTyping = false;
    }

    /// <summary>Records every edit until disposal as one step. Groups can nest.</summary>
    public IDisposable BeginGroup()
    {
        if (_groupDepth++ == 0) _group = new Step(isTyping: false, Label);
        return new Group(this);
    }

    /// <summary>Undoes one step and returns the range it restored, or null when there is none.</summary>
    public (int Start, int Length)? Undo()
    {
        if (!CanUndo) return null;
        Step step = _undo.Last!.Value;
        _undo.RemoveLast();
        step.IsTyping = false;
        _redo.Push(step);
        (int, int) range = default;
        for (int index = step.Edits.Count - 1; index >= 0; index--)
        {
            Edit edit = step.Edits[index];
            _document.Apply(edit.Change.FirstParagraph, edit.After.Length, edit.Before, edit.Change.Reverse());
            range = (edit.Change.Start, edit.Change.OldLength);
        }
        return range;
    }

    /// <summary>Repeats one undone step and returns the range it changed, or null when there is none.</summary>
    public (int Start, int Length)? Redo()
    {
        if (!CanRedo) return null;
        Step step = _redo.Pop();
        _undo.AddLast(step);
        (int, int) range = default;
        foreach (Edit edit in step.Edits)
        {
            _document.Apply(edit.Change.FirstParagraph, edit.Before.Length, edit.After, edit.Change);
            range = (edit.Change.Start, edit.Change.NewLength);
        }
        return range;
    }

    internal void Record(RichTextNode[] before, RichTextNode[] after, RichTextDocumentChange change)
    {
        _redo.Clear();
        if (_limit == 0) return;
        var edit = new Edit(before, after, change);
        if (_group is not null)
        {
            _group.Edits.Add(edit);
            return;
        }

        bool isTyping = change is { TextChanged: true, OldLength: 0, OldParagraphCount: 1, NewParagraphCount: 1 } &&
            change.NewLength is 1 or 2;
        if (isTyping && _undo.Last?.Value is { IsTyping: true } typing &&
            Equals(typing.Label, Label) &&
            typing.Edits[0] is var first &&
            first.Change.FirstParagraph == change.FirstParagraph &&
            first.Change.Start + first.Change.NewLength == change.Start)
        {
            typing.Edits[0] = new Edit(first.Before, after,
                first.Change with { NewLength = first.Change.NewLength + change.NewLength });
            return;
        }
        var step = new Step(isTyping, Label);
        step.Edits.Add(edit);
        _undo.AddLast(step);
        Trim();
    }

    private void Trim()
    {
        while (_undo.Count > _limit) _undo.RemoveFirst();
    }

    private void EndGroup()
    {
        if (--_groupDepth > 0) return;
        Step step = _group!;
        _group = null;
        if (step.Edits.Count == 0) return;
        _undo.AddLast(step);
        Trim();
    }

    private sealed class Group(RichTextHistory owner) : IDisposable
    {
        private RichTextHistory? _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.EndGroup();
    }
}
