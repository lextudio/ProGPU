using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class ApplicationQuitRequestsTests
{
    [Fact]
    public void RequestsDuringTheQuestionShareItsAnswer()
    {
        ApplicationQuitRequests requests = new(TimeSpan.FromMinutes(1));
        List<ApplicationQuitAnswer> answers = [];
        Assert.False(requests.Request(answers.Add));

        int asked = 0;
        Action<bool>? complete = null;
        requests.SetHandler(answer => { asked++; complete = answer; return true; }, action => action());
        Assert.True(requests.Request(answers.Add));
        Assert.True(requests.Request(answers.Add));
        Assert.Equal(1, asked);
        Assert.Empty(answers);
        complete!(false);
        complete(true);
        Assert.Equal([ApplicationQuitAnswer.Refused, ApplicationQuitAnswer.Refused], answers);

        Assert.True(requests.Request(answers.Add));
        complete(true);
        Assert.Equal(ApplicationQuitAnswer.Accepted, answers[^1]);

        requests.SetHandler(_ => false, action => action());
        Assert.False(requests.Request(answers.Add));
        Assert.Equal(3, answers.Count);

        // A request that joins one which nobody takes still gets its answer.
        requests.SetHandler(_ => { Assert.True(requests.Request(answers.Add)); return false; }, action => action());
        Assert.False(requests.Request(_ => Assert.Fail("It was refused by the return value.")));
        Assert.Equal(4, answers.Count);
        Assert.Equal(ApplicationQuitAnswer.Unresponsive, answers[^1]);
    }

    [Fact]
    public async Task ADeadUserInterfaceDoesNotHoldTheRequest()
    {
        ApplicationQuitRequests requests = new(TimeSpan.FromMilliseconds(50));
        TaskCompletionSource<ApplicationQuitAnswer> answer = new();
        requests.SetHandler(_ => true, _ => { });
        Assert.True(requests.Request(answer.SetResult));
        Assert.Equal(ApplicationQuitAnswer.Unresponsive, await answer.Task.WaitAsync(TimeSpan.FromSeconds(30)));
    }
}
