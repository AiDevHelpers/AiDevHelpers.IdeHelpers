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

// Open documents, search, replace and formatting.
public sealed partial class IdeActions
{
    // Makes one file use a single line-ending style before the IDE opens it, so VS does not ask whether to normalize.
    // The dominant style wins; a BOM is kept. Only files the caller is about to write to are passed here.
    private static void NormalizeLineEndings(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
        var crlf = 0;
        var lf = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n')
            {
                continue;
            }

            if (i > 0 && text[i - 1] == '\r')
            {
                crlf++;
            }
            else
            {
                lf++;
            }
        }

        if (crlf == 0 || lf == 0)
        {
            return; // already one style (or no line breaks)
        }

        var normalized = (crlf >= lf ? text.Replace("\r\n", "\n").Replace("\n", "\r\n") : text.Replace("\r\n", "\n"));
        File.WriteAllText(path, normalized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom));
    }

    // Formats every C# file under the solution folder through the IDE: each file is opened, formatted and saved. The
    // files are found on disk, so ones that belong to no project are formatted too.
    private object FormatSolution()
    {
        var solutionDir = Path.GetDirectoryName(dte.Solution.FullName);
        if (string.IsNullOrEmpty(solutionDir))
        {
            throw new InvalidOperationException(Strings.Get("NoSolutionOpenToFormat"));
        }

        var formatted = new List<string>();
        foreach (var path in Directory.EnumerateFiles(solutionDir, "*.cs", SearchOption.AllDirectories))
        {
            var relative = path.Substring(solutionDir.TrimEnd(Path.DirectorySeparatorChar).Length + 1);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or ".git" or "TestResults" or "node_modules"))
            {
                continue;
            }

            NormalizeLineEndings(path);
            dte.ItemOperations.OpenFile(path);
            var window = dte.ActiveDocument;
            if (window is null || !string.Equals(window.FullName, path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            dte.ExecuteCommand("Edit.FormatDocument");
            window.Save();
            formatted.Add(path);
        }

        return new { formatted = formatted.Count, files = formatted };
    }

    private object FormatDocument()
    {
        if (dte.ActiveDocument is null)
        {
            throw new InvalidOperationException(Strings.Get("NoActiveDocumentToFormat"));
        }

        dte.ExecuteCommand("Edit.FormatDocument");
        return new { document = dte.ActiveDocument.FullName };
    }

    // Puts the caret on file:line:column, then runs one IDE command that works on the caret. The result is the IDE state after the
    // command: results of find commands appear in their own windows, so they are not returned as data.
    private object RunAtCaret(string file, int line, int column, string command)
    {
        if (!Path.IsPathRooted(file))
        {
            throw new ArgumentException(Strings.Get("PathMustBeAbsolute"), nameof(file));
        }

        var full = Path.GetFullPath(file);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException(Strings.Get("FileNotFound"), full);
        }

        if (line < 1 || column < 1)
        {
            throw new ArgumentException(Strings.Get("LineAndColumnStartAtOne"));
        }

        dte.ItemOperations.OpenFile(full);
        var document = dte.ActiveDocument;
        if (document is null || !string.Equals(document.FullName, full, StringComparison.OrdinalIgnoreCase)
            || document.Selection is not TextSelection selection)
        {
            throw new InvalidOperationException(Strings.Get("NoTextDocumentAtCaret"));
        }

        var lastLine = document.Object("TextDocument") is TextDocument text ? text.EndPoint.Line : int.MaxValue;
        if (line > lastLine)
        {
            throw new ArgumentException(Strings.Format("LineBeyondEnd", line, lastLine));
        }

        selection.MoveToLineAndOffset(line, column);
        try
        {
            dte.ExecuteCommand(command);
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            throw new InvalidOperationException(Strings.Format("CommandUnavailable", command, ex.HResult), ex);
        }

        return new { file = full, requested_line = line, requested_column = column, command, caret_line = selection.CurrentLine, caret_column = selection.CurrentColumn, active_document = dte.ActiveDocument?.FullName };
    }

    private object OpenDocument(string file, int? line)
    {
        if (!File.Exists(file))
        {
            throw new FileNotFoundException(Strings.Get("FileNotFound"), file);
        }

        dte.ItemOperations.OpenFile(file);
        if (line is int oneBased && oneBased >= 1)
        {
            ((TextSelection)dte.ActiveDocument.Selection).GotoLine(oneBased, true);
        }

        return new { file, line, opened = true };
    }

    private object FindInFiles(string pattern, bool matchCase, bool useRegex, string scope, string? projectName)
    {
        var regex = SearchPatterns.Build(pattern, matchCase, useRegex);
        var matches = new List<object>();
        var truncated = false;
        foreach (var file in SearchScopeFiles(scope, projectName))
        {
            foreach (var (line, text) in SearchFile(file, regex))
            {
                if (matches.Count >= MaxSearchMatches)
                {
                    truncated = true;
                    break;
                }

                matches.Add(new { file, line, text });
            }

            if (truncated)
            {
                break;
            }
        }

        return new { matches, truncated };
    }

    // Counts matches per file without writing. Applied: writes the replacement to each file that has matches, except files open
    // with unsaved changes, which are reported as skipped. Per-file write errors are reported in failed, not thrown.
    // One file, through FileEditEngine (backup, BOM, atomic write). Without confirm it only plans.
    private object ReplaceInFile(JToken args)
    {
        var file = RequireString(args, "file");
        if (ArgumentParsers.Property(args, "edits") is not JArray editsJson || editsJson.Count == 0)
        {
            throw new ArgumentException(Strings.Get("FileEditMissingEdits"));
        }

        var edits = new List<FileEditEngine.Edit>();
        foreach (var edit in editsJson.Children())
        {
            var occurrence = ArgumentParsers.OptionalInt(edit, "occurrence") ?? 0;
            edits.Add(new FileEditEngine.Edit(
                (string?)edit["oldText"] ?? string.Empty,
                (string?)edit["newText"] ?? string.Empty,
                occurrence));
        }

        var root = OptionalString(args, "root") ?? Path.GetDirectoryName(dte.Solution.FullName);
        if (string.IsNullOrEmpty(root))
        {
            throw new InvalidOperationException(Strings.Get("FileEditNoSolution"));
        }

        var result = FileEditEngine.Replace(root, file, edits, OptionalBool(args, "confirm") == true);
        return result.Applied
            ? new { planned = false, file = result.File, linesChanged = result.LinesChanged, backupPath = result.BackupPath }
            : (object)new { planned = true, file = result.File, matches = result.Matches, wouldWrite = true };
    }

    private object ReplaceInFiles(string pattern, string replacement, bool matchCase, bool useRegex, string scope, string? projectName, bool confirm)
    {
        var regex = SearchPatterns.Build(pattern, matchCase, useRegex);
        var replaceWith = useRegex ? replacement : replacement.Replace("$", "$$");
        var root = Path.GetDirectoryName(dte.Solution.FullName);
        if (string.IsNullOrEmpty(root))
        {
            throw new InvalidOperationException(Strings.Get("FileEditNoSolution"));
        }

        var planned = new List<object>();
        var skipped = new List<object>();
        var targets = new List<(string File, int Count)>();
        foreach (var file in SearchScopeFiles(scope, projectName).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var count = SearchFile(file, regex).Count;
            if (count == 0)
            {
                continue;
            }

            var openDirty = OpenDocumentFor(file) is { Saved: false };
            if (openDirty)
            {
                skipped.Add(new { file, reason = Strings.Get("OpenWithUnsavedChanges") });
                continue;
            }

            targets.Add((file, count));
            planned.Add(new { file, matches = count });
        }

        if (!confirm)
        {
            return new { planned = true, would = new { files = planned, skipped } };
        }

        var applied = new List<object>();
        var failed = new List<object>();
        foreach (var (file, count) in targets)
        {
            try
            {
                FileEditEngine.ReplaceRegex(root!, file, regex, replaceWith);
                applied.Add(new { file, matches = count });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RegexMatchTimeoutException)
            {
                failed.Add(new { file, error = ex.Message });
            }
        }

        return new { planned = false, applied = new { files = applied, skipped }, failed };
    }

    private object ListDocuments()
    {
        var list = new List<object>();
        foreach (var document in DocumentListing.Documents(dte.Documents))
        {
            list.Add(new { fullName = document.FullName, saved = document.Saved, readOnly = document.ReadOnly });
        }

        return new { documents = list };
    }

    private object DirtyDocuments()
    {
        var list = new List<object>();
        foreach (Document document in dte.Documents)
        {
            if (document.Saved || !Path.IsPathRooted(document.FullName) || document.Object("TextDocument") is not TextDocument text)
            {
                continue;
            }

            var content = text.StartPoint.CreateEditPoint().GetText(text.EndPoint);
            if (content.Length <= MaxDirtyTextChars)
            {
                list.Add(new { file = document.FullName, text = content });
            }
        }

        return new { documents = list };
    }

    private object SaveDocument(string file, bool confirm)
    {
        var document = OpenDocumentFor(file) ?? throw new ArgumentException(Strings.Format("NoOpenDocument", file));
        var change = new { file = document.FullName, saved = document.Saved };
        if (!confirm)
        {
            return new { planned = true, would = new { save = change } };
        }

        document.Save();
        return new { planned = false, applied = new { file = document.FullName, saved = document.Saved } };
    }

    // Closes an open document. A document with unsaved changes is refused unless discardChanges is also set.
    private object CloseDocument(string file, bool discardChanges, bool confirm)
    {
        var document = OpenDocumentFor(file) ?? throw new ArgumentException(Strings.Format("NoOpenDocument", file));
        if (!document.Saved && !discardChanges)
        {
            throw new ArgumentException(Strings.Format("DocumentDirty", file));
        }

        var change = new { file = document.FullName, saved = document.Saved, discard_changes = discardChanges };
        if (!confirm)
        {
            return new { planned = true, would = new { close = change } };
        }

        document.Close(discardChanges ? vsSaveChanges.vsSaveChangesNo : vsSaveChanges.vsSaveChangesYes);
        return new { planned = false, applied = change };
    }

    // Applies a list of range edits inside one undo group, so the IDE undoes them as one step. Each edit's result is reported;
    // a failed edit does not stop the others, and the group always closes.
    private object UndoGroup(string name, JToken args, bool confirm)
    {
        var edits = ParseEdits(args);
        if (!confirm)
        {
            return new { planned = true, would = new { name, edits = edits.Select(e => new { e.File, e.StartLine, e.StartColumn, e.EndLine, e.EndColumn, e.NewText }).ToList() } };
        }

        var results = new List<object>();
        dte.UndoContext.Open(name, false);
        try
        {
            foreach (var edit in edits)
            {
                try
                {
                    ApplyEdit(edit);
                    results.Add(new { edit.File, ok = true });
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException)
                {
                    results.Add(new { edit.File, ok = false, error = ex.Message });
                }
            }
        }
        finally
        {
            dte.UndoContext.Close();
        }

        return new { planned = false, applied = new { name, edits = results } };
    }

    private static List<(int Line, string Text)> SearchFile(string path, Regex regex)
    {
        var hits = new List<(int Line, string Text)>();
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return hits;
        }

        for (var i = 0; i < lines.Length; i++)
        {
            if (regex.IsMatch(lines[i]))
            {
                hits.Add((i + 1, lines[i]));
            }
        }

        return hits;
    }

    private IEnumerable<string> SearchScopeFiles(string scope, string? projectName)
    {
        switch (scope)
        {
            case "solution":
                var all = new List<string>();
                foreach (Project project in dte.Solution.Projects)
                {
                    all.AddRange(ProjectFiles(project.ProjectItems));
                }

                return all;
            case "project":
                var named = FindProject(projectName ?? throw new ArgumentException(Strings.Get("ProjectScopeNeedsName")))
                    ?? throw new ArgumentException(Strings.Format("NoProjectNamed", projectName));
                return ProjectFiles(named.ProjectItems);
            case "openDocuments":
                var open = new List<string>();
                foreach (Document document in dte.Documents)
                {
                    if (!string.IsNullOrEmpty(document.FullName) && File.Exists(document.FullName))
                    {
                        open.Add(document.FullName);
                    }
                }

                return open;
            default:
                throw new ArgumentException(Strings.Format("UnknownScope", scope));
        }
    }

    private static List<string> ProjectFiles(ProjectItems? items)
    {
        var files = new List<string>();
        if (items is null)
        {
            return files;
        }

        foreach (ProjectItem item in items)
        {
            if (item.FileCount > 0 && item.FileNames[1] is string path && File.Exists(path))
            {
                files.Add(path);
            }

            if (item.SubProject is { } sub)
            {
                files.AddRange(ProjectFiles(sub.ProjectItems));
            }
            else
            {
                files.AddRange(ProjectFiles(item.ProjectItems));
            }
        }

        return files;
    }

    private Document? OpenDocumentFor(string file)
    {
        foreach (Document document in dte.Documents)
        {
            if (SameFile(document.FullName, file))
            {
                return document;
            }
        }

        return null;
    }

    // Replaces one range through the editor's selection, so the change goes through the IDE's undo stack.
    private void ApplyEdit((string File, int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText) edit)
    {
        var document = OpenDocumentFor(edit.File) ?? dte.Documents.Open(edit.File);
        var selection = (TextSelection)document.Selection;
        selection.MoveToLineAndOffset(edit.StartLine, edit.StartColumn);
        selection.MoveToLineAndOffset(edit.EndLine, edit.EndColumn, true);
        selection.Delete();
        selection.Insert(edit.NewText);
    }
}
