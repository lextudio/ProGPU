using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>
/// The wait of a managed window loop between two turns. Any thread can end it with <see cref="Set"/>; what the loop waits
/// for, and for how long, stays with the framework that runs the loop.
/// </summary>
/// <remarks>The signal stays set until <see cref="Reset"/>, so a wake-up between two waits is not lost.</remarks>
public sealed unsafe partial class NativeLoopSignal : IDisposable
{
    private const uint QS_ALLINPUT = 0x04FF;
    private const uint MWMO_INPUTAVAILABLE = 0x0004;
    private const uint WAIT_TIMEOUT = 0x0102;
    private const uint WAIT_FAILED = 0xFFFFFFFF;

    // Without the spinning before a wait: a loop that polls every millisecond spends most of its time at rest with it.
    private readonly ManualResetEventSlim _signal = new(false, spinCount: 0);

    /// <summary>
    /// Whether the platform's events end <see cref="WaitForEvents"/>. Where they do not, the loop has to poll for them and
    /// must not wait for long.
    /// </summary>
    public static bool EndsForNativeEvents => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    public bool IsSet => _signal.IsSet;

    /// <summary>
    /// Ends the wait. On macOS a thread inside <see cref="WaitForEvents"/> needs an event in the application's queue as well.
    /// </summary>
    public void Set() => _signal.Set();

    public void Reset() => _signal.Reset();

    /// <summary>Waits for the signal alone; true when it is set.</summary>
    public bool Wait(TimeSpan timeout) => _signal.Wait(timeout);

    /// <summary>
    /// Waits for the signal or, where <see cref="EndsForNativeEvents"/>, for an event of the calling thread; true when
    /// either came. The event stays in the queue: a loop that does not take it does not wait again.
    /// </summary>
    public bool WaitForEvents(TimeSpan timeout)
    {
        if (_signal.IsSet)
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            return WaitForMessage(timeout);
        }

        return OperatingSystem.IsMacOS() ? CocoaEventWait.Wait(timeout) : _signal.Wait(timeout);
    }

    public void Dispose() => _signal.Dispose();

    private bool WaitForMessage(TimeSpan timeout)
    {
        nint signal = _signal.WaitHandle.SafeWaitHandle.DangerousGetHandle();
        uint milliseconds = (uint)Math.Clamp(Math.Ceiling(timeout.TotalMilliseconds), 0, int.MaxValue);
        uint result = MsgWaitForMultipleObjectsEx(1, &signal, milliseconds, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        GC.KeepAlive(_signal);
        // Without the message queue the loop polls, as a frame's length at most.
        return result == WAIT_FAILED
            ? _signal.Wait(TimeSpan.FromMilliseconds(Math.Min(milliseconds, 16)))
            : result != WAIT_TIMEOUT;
    }

    [LibraryImport("user32.dll")]
    private static partial uint MsgWaitForMultipleObjectsEx(
        uint count, nint* handles, uint milliseconds, uint wakeMask, uint flags);
}
