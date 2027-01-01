using System.Diagnostics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using Xunit;

namespace ProGPU.Backend.Tests;

// WaitForEvents is left out on macOS, where it belongs to the main thread of an application.
public sealed partial class NativeLoopSignalTests
{
    private static readonly TimeSpan s_long = TimeSpan.FromSeconds(10);

    [Fact]
    public void SignalBeforeTheWaitIsNotLostAndStaysUntilReset()
    {
        using var signal = new NativeLoopSignal();
        signal.Set();
        Assert.True(signal.Wait(s_long));
        Assert.True(signal.WaitForEvents(s_long));
        signal.Reset();
        Assert.False(signal.IsSet);
        Assert.False(signal.Wait(TimeSpan.Zero));
    }

    [Fact]
    public void AnotherThreadEndsTheWait()
    {
        if (OperatingSystem.IsMacOS()) return;
        using var signal = new NativeLoopSignal();
        long start = Stopwatch.GetTimestamp();
        var thread = new Thread(() => { Thread.Sleep(50); signal.Set(); });
        thread.Start();
        Assert.True(signal.WaitForEvents(s_long));
        Assert.InRange(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 30, 5000);
        thread.Join();
    }

    [Fact]
    public void TimeEndsTheWait()
    {
        if (OperatingSystem.IsMacOS()) return;
        using var signal = new NativeLoopSignal();
        long start = Stopwatch.GetTimestamp();
        Assert.False(signal.WaitForEvents(TimeSpan.FromMilliseconds(60)));
        Assert.InRange(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 40, 5000);
    }

    [Fact]
    public void AMessageEndsTheWaitOnWindowsAndStaysInTheQueue()
    {
        if (!OperatingSystem.IsWindows()) return;
        bool first = false, second = false;
        var thread = new Thread(() =>
        {
            using var signal = new NativeLoopSignal();
            PostThreadMessageW(GetCurrentThreadId(), 0x0400, 0, 0);
            first = signal.WaitForEvents(s_long);
            second = signal.WaitForEvents(s_long);
        });
        long start = Stopwatch.GetTimestamp();
        thread.Start();
        thread.Join();
        Assert.True(first);
        Assert.True(second);
        Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 5);
    }

    [DllImport("user32.dll")]
    private static extern int PostThreadMessageW(uint thread, uint message, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
