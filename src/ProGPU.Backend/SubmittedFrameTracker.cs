using System;

namespace ProGPU.Backend;

/// <summary>
/// Counts the presented frames the device has not finished yet. A host that asks before it starts a frame
/// never has to wait on its event thread for a device that is slower than the frames it is given.
/// The caller holds the render lock.
/// </summary>
internal sealed class SubmittedFrameTracker
{
    public long SubmittedFrames { get; private set; }
    public long CompletedFrames { get; private set; }
    public long CompletedSubmissions { get; private set; }
    public long UnfinishedFrames => SubmittedFrames - CompletedFrames;

    public long Submit() => ++SubmittedFrames;

    /// <summary>The device has finished this frame, and with it every submission up to the given one.</summary>
    public void Complete(long frame, long submissions)
    {
        CompletedFrames = Math.Max(CompletedFrames, Math.Min(frame, SubmittedFrames));
        CompletedSubmissions = Math.Max(CompletedSubmissions, submissions);
    }

    /// <summary>The queue is empty, whether or not each frame has reported so.</summary>
    public void CompleteAll(long submissions) => Complete(SubmittedFrames, submissions);
}
