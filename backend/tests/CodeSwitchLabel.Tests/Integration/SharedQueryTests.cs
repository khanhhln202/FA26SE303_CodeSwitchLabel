using CodeSwitchLabel.Services.Common;

namespace CodeSwitchLabel.Tests.Integration;

public sealed class SharedQueryTests
{
    [Fact]
    public async Task OnlyOverlappingMatchingQueriesShareResults()
    {
        var queries = new SharedQuery<int, string>();
        var source = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ct = TestContext.Current.CancellationToken;
        var leader = queries.RunAsync(1, () => source.Task, ct);
        var follower = queries.RunAsync(1, () => throw new InvalidOperationException(), ct);
        Assert.Equal("other", await queries.RunAsync(2, () => Task.FromResult("other"), ct));

        using var cancel = new CancellationTokenSource();
        var abandoned = queries.RunAsync(1, () => throw new InvalidOperationException(), cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        source.SetResult("shared");
        Assert.Equal("shared", await leader);
        Assert.Equal("shared", await follower);
        Assert.Equal("fresh", await queries.RunAsync(1, () => Task.FromResult("fresh"), ct));
    }

    [Fact]
    public async Task AbortedLeaderDoesNotCancelFollowers()
    {
        var queries = new SharedQuery<int, int>();
        var source = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ct = TestContext.Current.CancellationToken;
        var leader = queries.RunAsync(1, () => source.Task, ct);
        var follower = queries.RunAsync(1, () => Task.FromResult(2), ct);
        source.SetCanceled(ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader);
        Assert.Equal(2, await follower);
    }
}
