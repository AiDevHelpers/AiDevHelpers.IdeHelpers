using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>
/// The plan-then-confirm flow every edit action shares: plan on a snapshot with a time limit, refuse logical documents,
/// add diffs and the plan hash, then either return the plan (not confirmed, or refused) or apply it. The host supplies the
/// apply step (Visual Studio writes through the workspace; the helper writes to disk) and the post-apply file moves and deletes.
/// The reply shape is the same for every host.
/// </summary>
internal static class PlanFlow
{
    public static async Task<object> RunAsync(
        Solution current,
        Func<Solution, Task<MethodEditPlan>> plan,
        bool confirm,
        string? expectedHash,
        Func<Solution, Task> apply,
        Func<MethodEditPlan, (object Moved, object Deleted)> afterApply)
    {
        var outcome = await PlanRunner.RunAsync(current, plan, PlanRunner.DefaultTimeout).ConfigureAwait(true);
        var planned = outcome.Plan ?? PlanRunner.Incomplete(PlanRunner.DefaultTimeout);
        foreach (var path in planned.Files)
        {
            if (LogicalDocuments.RefusalFor(current, path) is { } refusal)
            {
                planned.Reasons.Add(refusal);
            }
        }

        foreach (var path in planned.Divergent)
        {
            planned.Warnings.Add(Strings.Format("LogicalDivergent", path));
        }

        // Comparing and hashing whole files stays off the caller's (UI) thread.
        planned.Hash = await Task.Run(async () =>
        {
            if (planned.Result is { } changed)
            {
                await AddDiffsAsync(current, changed, planned).ConfigureAwait(false);
            }

            return await PlanHash.ComputeAsync(current, planned.Result).ConfigureAwait(false);
        }).ConfigureAwait(true);

        if (confirm && expectedHash is not null && !PlanHash.Matches(expectedHash, planned.Hash))
        {
            planned.Reasons.Add(Strings.Get("PlanHashChanged"));
        }

        if (planned.Refused || !confirm)
        {
            return new { planned = !planned.Refused, applied = false, check = planned.ToReply() };
        }

        await apply(planned.Result!).ConfigureAwait(true);

        // Files move on disk only after the text changes are in, and only when the plan asked for it.
        var (moved, deleted) = afterApply(planned);
        return new { planned = false, applied = true, check = planned.ToReply(), moved, deleted };
    }

    private static async Task AddDiffsAsync(Solution before, Solution after, MethodEditPlan plan)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in PlanHash.ChangedIds(before, after))
        {
            var oldDocument = before.GetDocument(id);
            var newDocument = after.GetDocument(id);
            var path = newDocument?.FilePath ?? oldDocument?.FilePath ?? id.ToString();
            if (!seen.Add(path))
            {
                continue; // a linked file is one file
            }

            if (seen.Count > UnifiedDiff.MaxFiles)
            {
                plan.Diffs.Add(Strings.Format("DiffFilesTruncated", UnifiedDiff.MaxFiles));
                return;
            }

            var oldText = oldDocument is null ? "" : (await oldDocument.GetTextAsync().ConfigureAwait(false)).ToString();
            var newText = newDocument is null ? "" : (await newDocument.GetTextAsync().ConfigureAwait(false)).ToString();
            if (UnifiedDiff.Of(path, oldText, newText) is { } diff)
            {
                plan.Diffs.Add(diff);
            }
        }
    }
}
