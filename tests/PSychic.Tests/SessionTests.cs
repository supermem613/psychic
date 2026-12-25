namespace PSychic.Tests;

public sealed class SessionTests
{
    [Fact]
    public async Task ReplacedRequestCannotPaintOverTheNewResult()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new PreviewSession((plan, directory, token) =>
        {
            if (plan.Path == "old")
            {
                first.SetResult();
                release.Task.GetAwaiter().GetResult();
            }
            return directory + plan.Path;
        });
        var pending = session.Update("code old", 8, "A");
        try
        {
            await first.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var current = session.Update("code new", 8, "B");
            Assert.Null(session.Result);
            release.SetResult();
            await Task.WhenAll(pending, current).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("Bnew", session.Result);
            await session.Update("", 0, "B");
            Assert.Null(session.Result);
        }
        finally
        {
            release.TrySetResult();
        }
    }
}
