using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Engines.Tests;

public class FindSymbolCancellationTests
{
    private const string Source = "class Widget\n{\n    void Spin() { }\n}\n";

    [Fact]
    public void A_lookup_whose_token_is_already_cancelled_throws_and_returns_nothing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            FindSymbolEngine.Find(Source, "Spin", null, null, null, null, cts.Token));
    }

    [Fact]
    public void A_lookup_with_a_live_token_completes_normally()
    {
        using var cts = new CancellationTokenSource();

        var result = FindSymbolEngine.Find(Source, "Spin", null, null, null, null, cts.Token);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
    }
}
