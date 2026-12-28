using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>What became of a request to quit; see <see cref="NativeApplicationQuit.TryRequest"/>.</summary>
public enum ApplicationQuitAnswer
{
    /// <summary>Every window agreed, and the application is ending.</summary>
    Accepted,

    /// <summary>The user or the application wants to go on.</summary>
    Refused,

    /// <summary>The user interface did not get to the request in time, so nobody was asked.</summary>
    Unresponsive,
}

/// <summary>
/// Puts a request to quit, which comes on any thread, to the application, and brings back its answer.
/// Requests that come while the user is still being asked get the same answer.
/// </summary>
internal sealed class ApplicationQuitRequests(TimeSpan responseLimit)
{
    private readonly Lock _gate = new();
    private readonly List<Action<ApplicationQuitAnswer>> _waiting = [];
    private Func<Action<bool>, bool>? _handler;
    private Action<Action>? _post;

    internal void SetHandler(Func<Action<bool>, bool>? handler, Action<Action>? post)
    {
        lock (_gate)
        {
            _handler = handler;
            _post = post;
        }
    }

    /// <summary>False when there is no application to ask; <paramref name="answered"/> is not called then.</summary>
    internal bool Request(Action<ApplicationQuitAnswer> answered)
    {
        Func<Action<bool>, bool>? handler;
        Action<Action>? post;
        lock (_gate)
        {
            handler = _handler;
            post = _post;
            if (handler is null)
                return false;

            _waiting.Add(answered);
            if (_waiting.Count > 1)
                return true;
        }

        // The question may stay open as long as the user likes, but the user interface has to be alive to show it.
        Timer? watch = null;
        int decided = 0;
        bool Finish(ApplicationQuitAnswer answer, bool isForFirst = true)
        {
            if (Interlocked.Exchange(ref decided, 1) != 0)
                return false;

            watch?.Dispose();
            Action<ApplicationQuitAnswer>[] waiting;
            lock (_gate)
            {
                waiting = isForFirst ? [.. _waiting] : [.. _waiting.Skip(1)];
                _waiting.Clear();
            }

            foreach (Action<ApplicationQuitAnswer> callback in waiting)
                callback(answer);
            return true;
        }

        try
        {
            if (post is not null)
            {
                watch = new Timer(_ => Finish(ApplicationQuitAnswer.Unresponsive));
                watch.Change(responseLimit, Timeout.InfiniteTimeSpan);
                post(() => watch.Dispose());
            }

            if (handler(accepted => Finish(accepted ? ApplicationQuitAnswer.Accepted : ApplicationQuitAnswer.Refused)))
                return true;
        }
        catch (Exception exception)
        {
            Trace.TraceError("The quit request failed: " + exception);
        }

        // Nobody was asked. Requests that joined this one meanwhile were promised an answer.
        return !Finish(ApplicationQuitAnswer.Unresponsive, isForFirst: false);
    }
}

/// <summary>
/// SIGTERM on Linux, which a desktop or service manager sends to end a program: the application closes as
/// its user would close it, with its questions about unsaved work. Since .NET 10 the runtime does nothing
/// about the signal, and the system ends the process at once.
/// </summary>
internal static class LinuxApplicationQuit
{
    private static readonly TimeSpan s_responseLimit = TimeSpan.FromSeconds(30);
    private static readonly Lock s_gate = new();
    private static PosixSignalRegistration? s_registration;

    internal static ApplicationQuitRequests Requests { get; } = new(s_responseLimit);

    internal static bool SetHandler(Func<Action<bool>, bool>? handler, Action<Action>? post)
    {
        Requests.SetHandler(handler, post);
        lock (s_gate)
        {
            if (handler is not null)
                s_registration ??= PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
        }

        return true;
    }

    private static void OnSignal(PosixSignalContext context)
    {
        // Left alone, the signal ends the process as it does without this registration.
        if (Requests.Request(OnAnswered))
            context.Cancel = true;
    }

    private static void OnAnswered(ApplicationQuitAnswer answer)
    {
        // An accepted request ends the program by closing its windows.
        if (answer == ApplicationQuitAnswer.Unresponsive)
        {
            using Process process = Process.GetCurrentProcess();
            process.Kill();
        }
    }
}
