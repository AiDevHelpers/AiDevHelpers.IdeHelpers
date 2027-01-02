namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>
/// Waits, for a bounded time, for an IDE workspace's text to equal the file on disk before a rename edits it. Returns false
/// when the wait ends first, and the caller refuses. The clock (<paramref name="delay"/>) is injected so tests run without waiting.
/// </summary>
public static class WorkspaceCatchUp
{
    /// <summary>How long a rename waits for the workspace to catch up with disk.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(5);

    public static async Task<bool> WaitForMatchAsync(
        Func<string> workspace,
        Func<string> disk,
        TimeSpan wait,
        TimeSpan poll,
        Func<TimeSpan, Task> delay)
    {
        var waited = TimeSpan.Zero;
        while (true)
        {
            if (string.Equals(workspace(), disk(), StringComparison.Ordinal))
            {
                return true;
            }

            if (waited >= wait)
            {
                return false;
            }

            await delay(poll).ConfigureAwait(false);
            waited += poll;
        }
    }
}
