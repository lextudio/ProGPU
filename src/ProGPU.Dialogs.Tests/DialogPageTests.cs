using System.Collections.Concurrent;
using OpenAvalon.Dialogs;
using OpenAvalon.Dialogs.Hosting;
using ProGPU.Fonts.Inter;
using Xunit;

namespace ProGPU.Dialogs.Tests;

/// <summary>What a program calls, on a framework that has only a queue.</summary>
public sealed class DialogPageTests
{
    [Fact]
    public void APageIsShownByTheFrameworkOfItsOwner()
    {
        using var ui = new Framework();
        ui.Post(session => session.KeyDown(DialogKey.Escape));
        DialogPage question = DialogPage.Message("Save?", "Editor", DialogCommand.Yes, DialogCommand.No, DialogCommand.Cancel);

        Assert.Same(question.Buttons[2], question.Show(ui));

        Assert.Same(ui, ui.Owner);
        Assert.False(question.IsShown);
        Assert.Throws<ArgumentException>("owner", () => question.Show("a text"));
        ui.Post(static session => session.Dispose()); // The window is gone without an answer.
        Assert.Equal(DialogCommand.Cancel, question.Show(ui).Command);
        Assert.Throws<ArgumentException>(() => DialogPage.Message("Text", null, DialogCommand.Custom));
    }

    [Fact]
    public async Task AnAsyncDialogCanBeChangedNavigatedAndClosedByTheProgram()
    {
        using var ui = new Framework();
        var done = new DialogButton("Done");
        var progress = new DialogPage { ProgressBar = new DialogProgressBar() };
        var summary = new DialogPage { Text = "Finished" };

        Task<DialogButton> closed = progress.ShowAsync(ui);
        Assert.True(progress.IsShown);
        Assert.Throws<InvalidOperationException>(() => { _ = progress.ShowAsync(ui); });
        ui.Post(_ =>
        {
            progress.ProgressBar.Value = 60;
            progress.Navigate(summary);
            progress.Close(done); // Not its dialog any more.
            Assert.True(summary.IsShown);
            summary.Close(done);
        });
        ui.Run(until: closed);
        Assert.Same(done, await closed);

        // The work can be over before the dialog has opened.
        closed = progress.ShowAsync(ui);
        progress.Close(done);
        ui.Run(until: closed);
        Assert.Same(done, await closed);
        Assert.Throws<InvalidOperationException>(() => progress.Navigate(summary));
    }

    [Fact]
    public async Task ACancelledDialogClosesAndItsTaskIsCancelled()
    {
        using var ui = new Framework();
        using var stop = new CancellationTokenSource();
        Task<DialogButton> closed = DialogPage.Message("Wait").ShowAsync(ui, stop.Token);
        ui.Post(_ => stop.Cancel());
        ui.Run(until: closed);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => closed);
        Assert.True(closed.IsCanceled);
    }

    private sealed class Framework : SynchronizationContext, IDialogPresenter, IDisposable
    {
        private readonly SynchronizationContext? _previous = Current;
        private readonly BlockingCollection<Action> _work = [];
        private DialogSession? _session;

        public Framework()
        {
            DialogPresenters.Register(this);
            SetSynchronizationContext(this);
        }

        public object? Owner { get; private set; }

        public bool HasActiveWindow => false;

        public bool IsOwner(object owner) => ReferenceEquals(owner, this);

        public DialogButton? ShowModal(DialogPage page, object? owner, Action<DialogSession> opening)
        {
            Owner = owner;
            using var session = _session = new DialogSession(page, DialogTheme.CreateLight(InterFontFamily.Regular));
            opening(session);
            session.NotifyShown();
            while (session.IsOpen) RunNext();
            return session.Result;
        }

        public void Post(Action<DialogSession> work) => _work.Add(() => work(_session!));

        public override void Post(SendOrPostCallback callback, object? state) => _work.Add(() => callback(state));

        // The rest of ShowAsync comes back to this queue, too.
        public void Run(Task until)
        {
            while (!until.IsCompleted) RunNext();
        }

        private void RunNext()
        {
            Assert.True(_work.TryTake(out Action? work, TimeSpan.FromSeconds(10)), "Nothing is left to do.");
            work();
        }

        public void Dispose() => SetSynchronizationContext(_previous);
    }
}
