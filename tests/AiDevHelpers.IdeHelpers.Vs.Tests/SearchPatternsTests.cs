using System.Text.RegularExpressions;
using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public class SearchPatternsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_pattern_has_a_match_timeout(bool useRegex)
    {
        var regex = SearchPatterns.Build("a+", matchCase: true, useRegex);

        Assert.NotEqual(Regex.InfiniteMatchTimeout, regex.MatchTimeout);
    }

    [Fact]
    public void A_literal_pattern_is_escaped()
    {
        Assert.True(SearchPatterns.Build("a+", matchCase: true, useRegex: false).IsMatch("a+"));
        Assert.False(SearchPatterns.Build("a+", matchCase: true, useRegex: false).IsMatch("aa"));
    }
}
