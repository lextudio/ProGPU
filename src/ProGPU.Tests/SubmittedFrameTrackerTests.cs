using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class SubmittedFrameTrackerTests
{
    [Fact]
    public void AFrameIsUnfinishedUntilTheDeviceReportsIt()
    {
        var frames = new SubmittedFrameTracker();
        long first = frames.Submit(), second = frames.Submit();
        Assert.Equal(2, frames.UnfinishedFrames);

        frames.Complete(first, 10);
        Assert.Equal(1, frames.UnfinishedFrames);
        Assert.Equal(10, frames.CompletedSubmissions);

        frames.Complete(second, 21);
        Assert.Equal(0, frames.UnfinishedFrames);
        Assert.Equal(21, frames.CompletedSubmissions);
    }

    [Fact]
    public void AnEmptyQueueFinishesAllAndALateReportChangesNothing()
    {
        var frames = new SubmittedFrameTracker();
        long first = frames.Submit();
        frames.Submit();
        frames.CompleteAll(30);
        frames.Complete(first, 10);
        Assert.Equal(0, frames.UnfinishedFrames);
        Assert.Equal(30, frames.CompletedSubmissions);

        frames.Submit();
        Assert.Equal(1, frames.UnfinishedFrames);
    }

    [Fact]
    public void TheDeviceReportsAPresentedFrameWhenItIsPolled()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        Assert.True(context.CanStartFrame(1));

        context.TrackPresentedFrame();
        Assert.True(context.CanStartFrame(2));
        Assert.True(System.Threading.SpinWait.SpinUntil(() => context.CanStartFrame(1), 5000));

        context.TrackPresentedFrame();
        context.WaitIdle();
        Assert.True(context.CanStartFrame(1));
    }
}
