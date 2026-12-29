using AiDevHelpers.IdeHelpers.Engines;
using System.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using System.Runtime.InteropServices;

using EnvDTE;
using EnvDTE80;

using static AiDevHelpers.IdeHelpers.Engines.ArgumentParsers;

namespace AiDevHelpers.IdeHelpers.Vs;

// Debugger, breakpoints, watches and processes.
public sealed partial class IdeActions
{
    private object SetStartupProject(string projectName)
    {
        var project = FindProject(projectName)
            ?? throw new InvalidOperationException(Strings.Format("NoProjectNamed", projectName));

        dte.Solution.SolutionBuild.StartupProjects = new object[] { project.UniqueName };
        return new { startup_project = project.UniqueName };
    }

    private object StartDebugging()
    {
        dte.Debugger.Go(false);
        return new { debugger_mode = dte.Debugger.CurrentMode.ToString() };
    }

    private object StopDebugging()
    {
        dte.Debugger.Stop(false);
        return new { debugger_mode = dte.Debugger.CurrentMode.ToString() };
    }

    private object GetLocals(int maxItems)
    {
        if (dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
        {
            throw new InvalidOperationException(Strings.Get("NotAtBreakpointLocals"));
        }

        var frame = dte.Debugger.CurrentStackFrame
            ?? throw new InvalidOperationException(Strings.Get("NoCurrentStackFrame"));

        var locals = new List<object>();
        foreach (Expression expression in frame.Locals)
        {
            if (locals.Count >= maxItems)
            {
                break;
            }

            locals.Add(new { name = expression.Name, value = expression.Value, type = expression.Type });
        }

        return new { function = frame.FunctionName, count = locals.Count, locals };
    }

    private object SetBreakpoint(string file, int line)
    {
        var breakpoints = dte.Debugger.Breakpoints.Add(File: file, Line: line);
        return new { file, line, added = breakpoints.Count };
    }

    private object RemoveBreakpoint(string file, int line)
    {
        var breakpoints = dte.Debugger.Breakpoints;
        var removed = 0;
        for (var i = breakpoints.Count; i >= 1; i--)
        {
            var bp = breakpoints.Item(i);
            if (SameFile(bp.File, file) && bp.FileLine == line)
            {
                bp.Delete();
                removed++;
            }
        }

        return new { file, line, removed };
    }

    private object ListBreakpoints()
    {
        var breakpoints = dte.Debugger.Breakpoints;
        var list = new List<object>();
        for (var i = 1; i <= breakpoints.Count; i++)
        {
            var bp = breakpoints.Item(i);
            list.Add(new { file = bp.File, line = bp.FileLine, enabled = bp.Enabled, condition = bp.Condition, function = bp.FunctionName });
        }

        return new { count = list.Count, breakpoints = list };
    }

    private object Step(string mode)
    {
        switch (mode.ToUpperInvariant())
        {
            case "OVER":
                dte.Debugger.StepOver(false);
                break;
            case "INTO":
                dte.Debugger.StepInto(false);
                break;
            case "OUT":
                dte.Debugger.StepOut(false);
                break;
            default:
                throw new ArgumentException(Strings.Get("StepModeInvalid"));
        }

        return new { mode, debugger_mode = dte.Debugger.CurrentMode.ToString() };
    }

    private object DebugState()
    {
        var breakMode = dte.Debugger.CurrentMode == dbgDebugMode.dbgBreakMode;
        return new
        {
            debugger_mode = dte.Debugger.CurrentMode.ToString(),
            function = breakMode ? dte.Debugger.CurrentStackFrame?.FunctionName : null,
        };
    }

    private object Evaluate(string expression)
    {
        RequireBreakMode();
        var result = dte.Debugger.GetExpression(expression, false, 5000);
        return new
        {
            expression,
            valid = result.IsValidValue,
            value = result.Value,
            type = result.Type,
        };
    }

    private object AddWatch(string expression)
    {
        if (!_watches.Contains(expression))
        {
            _watches.Add(expression);
        }

        return new { count = _watches.Count, watches = _watches.ToList() };
    }

    private object RemoveWatch(string expression)
    {
        var removed = _watches.Remove(expression);
        return new { removed, count = _watches.Count, watches = _watches.ToList() };
    }

    // Values are evaluated now. Outside break mode they are reported as unavailable, not as errors.
    private const int WatchBudgetMs = 10_000;

    private object ListWatches()
    {
        var breakMode = dte.Debugger.CurrentMode == dbgDebugMode.dbgBreakMode;
        // Each evaluation holds the UI thread, so all of them share one time budget.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var items = _watches.Select(expression =>
        {
            if (!breakMode)
            {
                return new { expression, valid = false, value = (string?)null, type = (string?)null, reason = (string?)Strings.Get("NotAtBreakpointReason") };
            }

            var remaining = WatchBudgetMs - (int)clock.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                return new { expression, valid = false, value = (string?)null, type = (string?)null, reason = (string?)Strings.Get("WatchTimeBudgetSpent") };
            }

            var result = dte.Debugger.GetExpression(expression, false, Math.Min(5000, remaining));
            return new { expression, valid = result.IsValidValue, value = (string?)result.Value, type = (string?)result.Type, reason = (string?)null };
        }).ToList();

        return new { count = items.Count, watches = items };
    }

    private void RequireBreakMode()
    {
        if (dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
        {
            throw new InvalidOperationException(Strings.Get("NotAtBreakpointExpressions"));
        }
    }

    private object ListProcesses()
    {
        var processes = dte.Debugger.LocalProcesses;
        var list = new List<object>();
        foreach (EnvDTE.Process process in processes)
        {
            list.Add(new { pid = process.ProcessID, name = process.Name });
        }

        return new { processes = list };
    }

    // Threads of the current process. Only meaningful in break mode; outside it the list is empty.
    private object ListThreads()
    {
        var mode = dte.Debugger.CurrentMode;
        if (mode != dbgDebugMode.dbgBreakMode)
        {
            return new { debugger_mode = mode.ToString(), current_thread_id = (int?)null, threads = Array.Empty<object>() };
        }

        var list = new List<object>();
        foreach (EnvDTE.Thread thread in ((EnvDTE90.Process3)dte.Debugger.CurrentProcess).Threads)
        {
            list.Add(new { id = thread.ID, name = thread.Name });
        }

        return new { debugger_mode = mode.ToString(), current_thread_id = dte.Debugger.CurrentThread?.ID, threads = list };
    }

    // Break-on-throw settings, grouped as the debugger groups them. Read-only: nothing is changed here.
    // Optional group filter: the full list is large (over 100 KB), so callers usually name one group.
    private object ListExceptions(string? groupFilter)
    {
        var list = new List<object>();
        foreach (EnvDTE90.ExceptionSettings group in ((EnvDTE100.Debugger5)dte.Debugger).ExceptionGroups)
        {
            if (groupFilter is not null && group.Name != groupFilter)
            {
                continue;
            }

            foreach (EnvDTE90.ExceptionSetting setting in group)
            {
                // Code throws for exception types that have no exception code; report null for those.
                uint? code = null;
                if (group.SupportsExceptionCodes)
                {
                    try
                    {
                        code = setting.Code;
                    }
                    catch (COMException)
                    {
                        code = null;
                    }
                }

                list.Add(new
                {
                    group = group.Name,
                    name = setting.Name,
                    code,
                    break_when_thrown = setting.BreakWhenThrown,
                    break_when_user_unhandled = setting.BreakWhenUserUnhandled,
                    user_defined = setting.UserDefined,
                });
            }
        }

        return new { exceptions = list };
    }

    // Changes break-on-throw settings for one exception. Without confirm it only reports the change.
    private object SetExceptionBreak(string group, string name, bool? breakWhenThrown, bool? breakWhenUserUnhandled, bool confirm)
    {
        if (breakWhenThrown is null && breakWhenUserUnhandled is null)
        {
            throw new ArgumentException(Strings.Get("ExceptionFlagRequired"));
        }

        foreach (EnvDTE90.ExceptionSettings groupSettings in ((EnvDTE100.Debugger5)dte.Debugger).ExceptionGroups)
        {
            if (groupSettings.Name != group)
            {
                continue;
            }

            foreach (EnvDTE90.ExceptionSetting setting in groupSettings)
            {
                if (setting.Name != name)
                {
                    continue;
                }

                var change = new
                {
                    group,
                    name,
                    break_when_thrown = new { current = setting.BreakWhenThrown, proposed = breakWhenThrown ?? setting.BreakWhenThrown },
                    break_when_user_unhandled = new { current = setting.BreakWhenUserUnhandled, proposed = breakWhenUserUnhandled ?? setting.BreakWhenUserUnhandled },
                };
                if (!confirm)
                {
                    return new { planned = true, would = change };
                }

                if (breakWhenThrown is bool thrown)
                {
                    groupSettings.SetBreakWhenThrown(thrown, setting);
                }

                if (breakWhenUserUnhandled is bool unhandled)
                {
                    groupSettings.SetBreakWhenUserUnhandled(unhandled, setting);
                }

                return new { planned = false, applied = change };
            }
        }

        throw new ArgumentException(Strings.Format("NoExceptionNamed", group, name));
    }

    // Stack frames of the current thread. Only meaningful in break mode; outside it the list is empty.
    private object ListStackFrames()
    {
        var mode = dte.Debugger.CurrentMode;
        var frames = new List<object>();
        var thread = mode == dbgDebugMode.dbgBreakMode ? dte.Debugger.CurrentThread : null;
        if (thread is not null)
        {
            var index = 0;
            foreach (EnvDTE.StackFrame frame in thread.StackFrames)
            {
                frames.Add(new { index, function = frame.FunctionName, return_type = frame.ReturnType });
                index++;
            }
        }

        return new { debugger_mode = mode.ToString(), frames };
    }

    // Changes the condition, hit-count rule, or both, on the breakpoint(s) at file:line. Without confirm it only reports the change.
    private object SetBreakpointCondition(string file, int line, string? condition, string? hitCountType, int? hitCount, bool confirm)
    {
        if (condition is null && hitCountType is null && hitCount is null)
        {
            throw new ArgumentException(Strings.Get("ConditionFlagRequired"));
        }

        var hitType = hitCountType switch
        {
            null => (dbgHitCountType?)null,
            "always" => dbgHitCountType.dbgHitCountTypeNone,
            "equal" => dbgHitCountType.dbgHitCountTypeEqual,
            "multiple" => dbgHitCountType.dbgHitCountTypeMultiple,
            "greaterOrEqual" => dbgHitCountType.dbgHitCountTypeGreaterOrEqual,
            _ => throw new ArgumentException(Strings.Format("UnknownHitCountType", hitCountType)),
        };

        var matches = new List<Breakpoint>();
        var breakpoints = dte.Debugger.Breakpoints;
        for (var i = 1; i <= breakpoints.Count; i++)
        {
            var bp = breakpoints.Item(i);
            if (SameFile(bp.File, file) && bp.FileLine == line)
            {
                matches.Add(bp);
            }
        }

        if (matches.Count == 0)
        {
            throw new ArgumentException(Strings.Format("NoBreakpointAt", file, line));
        }

        var changes = matches.Select(bp => new
        {
            file = bp.File,
            line = bp.FileLine,
            condition = new { current = bp.Condition, proposed = condition ?? bp.Condition },
            hit_count_type = new { current = bp.HitCountType.ToString(), proposed = hitType?.ToString() ?? bp.HitCountType.ToString() },
            hit_count = new { current = bp.HitCountTarget, proposed = hitCount ?? bp.HitCountTarget },
        }).ToList();

        if (!confirm)
        {
            return new { planned = true, would = changes };
        }

        // Breakpoint.Condition and the hit-count properties are read-only. The supported path is to re-add the breakpoint at the
        // same location with the new values (Breakpoints.Add overload with Condition and HitCount). Hit counts reset on re-add.
        foreach (var bp in matches)
        {
            var bpFile = bp.File;
            var bpLine = bp.FileLine;
            var wasEnabled = bp.Enabled;
            var newCondition = condition ?? bp.Condition;
            var newConditionType = condition is not null ? dbgBreakpointConditionType.dbgBreakpointConditionTypeWhenTrue : bp.ConditionType;
            var newHitType = hitType ?? bp.HitCountType;
            var newHitCount = hitCount ?? bp.HitCountTarget;

            bp.Delete();
            var added = dte.Debugger.Breakpoints.Add(
                File: bpFile,
                Line: bpLine,
                Condition: newCondition,
                ConditionType: newConditionType,
                HitCount: newHitCount,
                HitCountType: newHitType);
            added.Item(1).Enabled = wasEnabled;
        }

        return new { planned = false, applied = changes };
    }

    // Enables or disables every breakpoint at file:line. Without confirm it only reports the change.
    private object SetBreakpointEnabled(string file, int line, bool enabled, bool confirm)
    {
        var matches = new List<Breakpoint>();
        var breakpoints = dte.Debugger.Breakpoints;
        for (var i = 1; i <= breakpoints.Count; i++)
        {
            var bp = breakpoints.Item(i);
            if (SameFile(bp.File, file) && bp.FileLine == line)
            {
                matches.Add(bp);
            }
        }

        if (matches.Count == 0)
        {
            throw new ArgumentException(Strings.Format("NoBreakpointAt", file, line));
        }

        var changes = matches.Select(bp => new { file = bp.File, line = bp.FileLine, enabled = new { current = bp.Enabled, proposed = enabled } }).ToList();
        if (!confirm)
        {
            return new { planned = true, would = changes };
        }

        foreach (var bp in matches)
        {
            bp.Enabled = enabled;
        }

        return new { planned = false, applied = changes };
    }

    // Attaches the debugger to one local process. Without confirm it only reports the target.
    private object AttachProcess(int pid, bool confirm)
    {
        EnvDTE.Process? target = null;
        foreach (EnvDTE.Process process in dte.Debugger.LocalProcesses)
        {
            if (process.ProcessID == pid)
            {
                target = process;
                break;
            }
        }

        if (target is null)
        {
            throw new ArgumentException(Strings.Format("NoLocalProcess", pid));
        }

        if (!confirm)
        {
            return new { planned = true, would = new { pid, name = target.Name } };
        }

        target.Attach();
        return new { planned = false, applied = new { pid, name = target.Name } };
    }

    // Detaches from every attached process. Without confirm it lists what would be detached.
    private object DetachAll(bool confirm)
    {
        var attached = new List<object>();
        foreach (EnvDTE.Process process in ((EnvDTE90a.Debugger4)dte.Debugger).DebuggedProcesses)
        {
            attached.Add(new { pid = process.ProcessID, name = process.Name });
        }

        if (!confirm)
        {
            return new { planned = true, would = new { detached = attached } };
        }

        dte.Debugger.DetachAll();
        return new { planned = false, applied = new { detached = attached } };
    }

    private object ListDebuggedProcesses()
    {
        var debugger = (EnvDTE90a.Debugger4)dte.Debugger;
        var list = new List<object>();
        foreach (EnvDTE.Process process in debugger.DebuggedProcesses)
        {
            list.Add(new { pid = process.ProcessID, name = process.Name });
        }

        return new { processes = list };
    }
}
