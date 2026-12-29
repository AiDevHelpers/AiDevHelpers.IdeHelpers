using System;
using System.Text.RegularExpressions;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>Builds the regular expressions of the search actions from caller-supplied patterns.</summary>
internal static class SearchPatterns
{
    // The searches run on the IDE's UI thread, so a pattern that backtracks without end must give up.
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);

    public static Regex Build(string pattern, bool matchCase, bool useRegex) =>
        new(useRegex ? pattern : Regex.Escape(pattern), RegexOptions.Multiline | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase), MatchTimeout);
}
