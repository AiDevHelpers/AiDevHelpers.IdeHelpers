using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Engines.Tests;

// A rename must not edit a workspace that lags the file on disk. The VS workspace gets a bounded wait to catch up.
public class WorkspaceCatchUpTests
{
    [Fact]
    public async Task Matching_text_returns_true_without_waiting()
    {
        var delays = 0;
        var caught = await WorkspaceCatchUp.WaitForMatchAsync(() => "same", () => "same",
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100), _ => { delays++; return Task.CompletedTask; });

        Assert.True(caught);
        Assert.Equal(0, delays);
    }

    [Fact]
    public async Task A_workspace_that_catches_up_within_the_wait_returns_true()
    {
        var polls = 0;
        var caught = await WorkspaceCatchUp.WaitForMatchAsync(
            () => ++polls >= 3 ? "new" : "old",
            () => "new",
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100), _ => Task.CompletedTask);

        Assert.True(caught);
        Assert.Equal(3, polls);
    }

    [Fact]
    public async Task A_workspace_that_never_catches_up_returns_false_after_polling_for_the_whole_wait()
    {
        var polls = 0;
        var elapsed = TimeSpan.Zero;
        var caught = await WorkspaceCatchUp.WaitForMatchAsync(
            () => { polls++; return "old"; },
            () => "new",
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(250),
            d => { elapsed += d; return Task.CompletedTask; });

        Assert.False(caught);
        Assert.True(polls > 1, "the workspace must be re-read, not checked once");
        Assert.True(elapsed >= TimeSpan.FromSeconds(1), "the full wait must elapse before refusing");
    }

    [Fact]
    public void The_default_wait_is_five_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), WorkspaceCatchUp.DefaultWait);
    }
}
