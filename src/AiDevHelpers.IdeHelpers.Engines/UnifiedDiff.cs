using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>
/// A unified diff of one file, for the plan reply, so the user can read a change before approving it: one hunk, without context
/// lines, for each run of changed lines. Past the line limit only the hunk headers are written, so no change goes unmentioned.
/// </summary>
internal static class UnifiedDiff
{
    public const int MaxFiles = 40;

    public const int MaxLinesPerFile = 400;

    // The largest table the line matching builds. A bigger changed region is shown as one hunk.
    private const long MaxCells = 4_000_000;

    /// <summary>The diff of one file, or null when the text did not change.</summary>
    public static string? Of(string path, string before, string after)
    {
        if (string.Equals(Normalize(before), Normalize(after), StringComparison.Ordinal))
        {
            return null;
        }

        var oldLines = Split(before);
        var newLines = Split(after);
        var sb = new StringBuilder();
        sb.Append("--- a/").Append(path).Append('\n');
        sb.Append("+++ b/").Append(path).Append('\n');

        var written = 0;
        var truncated = false;
        void Line(char sign, string line)
        {
            if (written < MaxLinesPerFile)
            {
                written++;
                sb.Append(sign).Append(line).Append('\n');
            }
            else if (!truncated)
            {
                truncated = true;
                sb.Append(Strings.Format("DiffTruncatedAfter", MaxLinesPerFile)).Append('\n');
            }
        }

        foreach (var (oldStart, oldCount, newStart, newCount) in Hunks(oldLines, newLines))
        {
            sb.Append("@@ -").Append(oldStart + 1).Append(',').Append(oldCount)
              .Append(" +").Append(newStart + 1).Append(',').Append(newCount).Append(" @@\n");
            for (var i = oldStart; i < oldStart + oldCount; i++)
            {
                Line('-', oldLines[i]);
            }

            for (var i = newStart; i < newStart + newCount; i++)
            {
                Line('+', newLines[i]);
            }
        }

        return sb.ToString();
    }

    // The changed runs, found by the longest common subsequence of the lines between the common start and end.
    private static List<(int OldStart, int OldCount, int NewStart, int NewCount)> Hunks(List<string> oldLines, List<string> newLines)
    {
        var start = 0;
        while (start < oldLines.Count && start < newLines.Count && oldLines[start] == newLines[start])
        {
            start++;
        }

        var oldEnd = oldLines.Count;
        var newEnd = newLines.Count;
        while (oldEnd > start && newEnd > start && oldLines[oldEnd - 1] == newLines[newEnd - 1])
        {
            oldEnd--;
            newEnd--;
        }

        var hunks = new List<(int, int, int, int)>();
        var n = oldEnd - start;
        var m = newEnd - start;
        if (n == 0 || m == 0 || (long)n * m > MaxCells)
        {
            hunks.Add((start, n, start, m));
            return hunks;
        }

        var common = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                common[i, j] = oldLines[start + i] == newLines[start + j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var x = 0;
        var y = 0;
        while (x < n || y < m)
        {
            if (x < n && y < m && oldLines[start + x] == newLines[start + y])
            {
                x++;
                y++;
                continue;
            }

            var fromX = x;
            var fromY = y;
            while ((x < n || y < m) && !(x < n && y < m && oldLines[start + x] == newLines[start + y]))
            {
                if (y >= m || (x < n && common[x + 1, y] >= common[x, y + 1]))
                {
                    x++;
                }
                else
                {
                    y++;
                }
            }

            hunks.Add((start + fromX, x - fromX, start + fromY, y - fromY));
        }

        return hunks;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n");

    private static List<string> Split(string text) => Normalize(text).Split('\n').ToList();
}
