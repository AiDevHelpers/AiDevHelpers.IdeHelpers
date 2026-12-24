using AiDevHelpers.IdeHelpers.Core;
using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public class TimeLimitTests
{
    // The router must still be listening when a plan gives up, or the "plan incomplete" reply is never read.
    [Fact]
    public void The_router_waits_longer_than_a_plan_may_run()
    {
        Assert.True(IdeInstanceRouter.ReplyTimeout > PlanRunner.DefaultTimeout);
    }
}
