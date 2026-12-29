using AiDevHelpers.IdeHelpers.Engines;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;

namespace AiDevHelpers.IdeHelpers.Vs;

/// <summary>
/// Code elements of one file from Roslyn, through the Visual Studio workspace. Replaces the EnvDTE code model, which the
/// IDE's C# implementation refuses (E_FAIL). Must run on the UI thread; the async Roslyn calls run through the join factory.
/// </summary>
internal static class CodeModelActions
{
    public static object ListCodeElements(string file)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ThreadHelper.JoinableTaskFactory.Run(() => ListCodeElementsAsync(file));
    }

    private static async Task<object> ListCodeElementsAsync(string file)
    {
        var model = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel
            ?? throw new InvalidOperationException(Strings.Get("ComponentModelUnavailable"));
        var workspace = model.GetService<VisualStudioWorkspace>();
        var solution = workspace.CurrentSolution;
        var documentId = solution.GetDocumentIdsWithFilePath(file).FirstOrDefault()
            ?? throw new ArgumentException(Strings.Format("NoRoslynDocumentFor", file));
        var document = solution.GetDocument(documentId)
            ?? throw new ArgumentException(Strings.Format("NoRoslynDocumentFor", file));

        var tree = await document.GetSyntaxTreeAsync().ConfigureAwait(true)
            ?? throw new InvalidOperationException(Strings.Format("NoSyntaxTreeFor", file));
        var root = await tree.GetRootAsync().ConfigureAwait(true);

        var list = new List<object>();
        foreach (var node in root.DescendantNodes())
        {
            var name = CodeElementNames.Of(node);
            if (name is null)
            {
                continue;
            }

            var span = tree.GetLineSpan(node.Span);
            list.Add(new
            {
                kind = node.Kind().ToString(),
                name,
                start_line = span.StartLinePosition.Line + 1,
                end_line = span.EndLinePosition.Line + 1,
            });
        }

        return new { elements = list };
    }

    // Documentation comment IDs of the declarations in files the open solution contains. The code index prefers these to the keys it builds from syntax. Read-only.
    public static object SymbolKeys(IReadOnlyList<string> files)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ThreadHelper.JoinableTaskFactory.Run(() => SymbolKeysAsync(files));
    }

    private static async Task<object> SymbolKeysAsync(IReadOnlyList<string> files)
    {
        var model = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel
            ?? throw new InvalidOperationException(Strings.Get("ComponentModelUnavailable"));
        var solution = model.GetService<VisualStudioWorkspace>().CurrentSolution;

        var results = new List<object>();
        foreach (var file in files)
        {
            if (!solution.GetDocumentIdsWithFilePath(file).Any())
            {
                continue;
            }

            var keys = await SymbolKeyEngine.ListAsync(solution, file).ConfigureAwait(true);
            results.Add(new { file, keys = keys.Select(k => new { key = k.Key, name = k.Name, line = k.Line }).ToList() });
        }

        return new { files = results };
    }

    // Symbol at a position: every reference to it across the solution. Read-only.
    public static object SemanticReferences(string file, int line, int column)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ThreadHelper.JoinableTaskFactory.Run(() => SemanticReferencesAsync(file, line, column));
    }

    // Symbol at a position: where it is declared in source. Read-only.
    public static object SemanticDefinition(string file, int line, int column)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ThreadHelper.JoinableTaskFactory.Run(() => SemanticDefinitionAsync(file, line, column));
    }

    private static async Task<object> SemanticReferencesAsync(string file, int line, int column)
    {
        var (solution, document, position) = await ResolvePositionAsync(file, line, column).ConfigureAwait(true);
        var symbol = await SymbolFinder.FindSymbolAtPositionAsync(document, position).ConfigureAwait(true)
            ?? throw new ArgumentException(Strings.Get("NoSymbolAtPosition"));

        // One referenced symbol comes back per project, so the same location can repeat. Report each location once.
        var found = new List<object>();
        var seen = new HashSet<(string File, int Line, int Column)>();
        foreach (var referenced in await SymbolFinder.FindReferencesAsync(symbol, solution).ConfigureAwait(true))
        {
            foreach (var reference in referenced.Locations)
            {
                var location = (File: reference.Location.GetLineSpan().Path,
                    Line: reference.Location.GetLineSpan().StartLinePosition.Line,
                    Column: reference.Location.GetLineSpan().StartLinePosition.Character);
                if (seen.Add(location))
                {
                    found.Add(ToLocation(reference.Location));
                }
            }
        }

        return new { symbol = symbol.ToDisplayString(), locations = found };
    }

    private static async Task<object> SemanticDefinitionAsync(string file, int line, int column)
    {
        var (_, document, position) = await ResolvePositionAsync(file, line, column).ConfigureAwait(true);
        var symbol = await SymbolFinder.FindSymbolAtPositionAsync(document, position).ConfigureAwait(true)
            ?? throw new ArgumentException(Strings.Get("NoSymbolAtPosition"));

        var locations = new List<object>();
        foreach (var location in symbol.Locations)
        {
            if (location.IsInSource)
            {
                locations.Add(ToLocation(location));
            }
        }

        return new { symbol = symbol.ToDisplayString(), locations };
    }

    /// <summary>Completion candidates at a position, from the open VS workspace (unsaved editor text included).</summary>
    public static object CompleteAt(string file, int line, int column, int limit)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ThreadHelper.JoinableTaskFactory.Run(() => CompleteAtAsync(file, line, column, limit));
    }

    private static async Task<object> CompleteAtAsync(string file, int line, int column, int limit)
    {
        var (_, document, position) = await ResolvePositionAsync(file, line, column).ConfigureAwait(true);
        var service = CompletionService.GetService(document)
            ?? throw new InvalidOperationException(Strings.Get("CompletionUnavailable"));
        var list = await service.GetCompletionsAsync(document, position).ConfigureAwait(true);
        var all = list?.ItemsList ?? [];
        var items = all.Take(Math.Max(limit, 1)).Select(i => new
        {
            displayText = i.DisplayText,
            filterText = i.FilterText,
            sortText = i.SortText,
            inlineDescription = i.InlineDescription,
            tags = i.Tags.ToArray(),
        }).ToList();

        return new { count = items.Count, total = all.Count, items };
    }

    // Renames the symbol at a position across the solution. Plan-only lists the files that would change. Applied writes them
    // through the VS workspace, so the change is one undoable edit set in the IDE.
    internal static async Task<object> RenameSymbolAsync(string file, int line, int column, string newName, bool confirm, Action<Action> quietly)
    {
        RenameNames.Require(newName);
        var (solution, document, position) = await ResolvePositionAsync(file, line, column).ConfigureAwait(true);
        var symbol = await SymbolFinder.FindSymbolAtPositionAsync(document, position).ConfigureAwait(true)
            ?? throw new ArgumentException(Strings.Get("NoSymbolAtPosition"));

        // The rename itself can take long on a large solution, so it runs off the UI thread.
        await TaskScheduler.Default;
        var renamed = await Renamer.RenameSymbolAsync(solution, symbol, new SymbolRenameOptions(), newName).ConfigureAwait(true);
        var files = new List<string>();
        foreach (var projectChanges in renamed.GetChanges(solution).GetProjectChanges())
        {
            foreach (var documentId in projectChanges.GetChangedDocuments())
            {
                var path = renamed.GetDocument(documentId)?.FilePath;
                if (path is not null)
                {
                    files.Add(path);
                }
            }
        }

        var change = new { symbol = symbol.ToDisplayString(), new_name = newName, files };
        if (!confirm)
        {
            return new { planned = true, would = change };
        }

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var model = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel
            ?? throw new InvalidOperationException(Strings.Get("ComponentModelUnavailable"));
        var workspace = model.GetService<VisualStudioWorkspace>();
        quietly(() =>
        {
            if (!workspace.TryApplyChanges(renamed))
            {
                throw new InvalidOperationException(Strings.Get("RenameNotApplied"));
            }
        });

        return new { planned = false, applied = change };
    }

    // Read only: lists the code actions offered at a line (CodeActionEngine). Runs on the UI thread against the current solution.
    public static object ListCodeActions(string file, int line)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ThreadHelper.JoinableTaskFactory.Run(async () =>
        {
            var model = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel
                ?? throw new InvalidOperationException(Strings.Get("ComponentModelUnavailable"));
            var workspace = model.GetService<VisualStudioWorkspace>();
            return (object)await CodeActionEngine.ListAsync(workspace.CurrentSolution, file, line).ConfigureAwait(true);
        });
    }

    // Read only: reports doc comments that disagree with their method (DocCheckEngine). Runs on the UI thread against the current solution.
    public static object CheckDocs(string file)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ThreadHelper.JoinableTaskFactory.Run(async () =>
        {
            var model = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel
                ?? throw new InvalidOperationException(Strings.Get("ComponentModelUnavailable"));
            var workspace = model.GetService<VisualStudioWorkspace>();
            return (object)await DocCheckEngine.CheckAsync(workspace.CurrentSolution, file).ConfigureAwait(true);
        });
    }

    // Lists private and internal members and types with no references (read only). Public ones only when includePublic is set.
    public static object ListUnused(string? project, bool includePublic)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ThreadHelper.JoinableTaskFactory.Run(async () =>
        {
            var model = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel
                ?? throw new InvalidOperationException(Strings.Get("ComponentModelUnavailable"));
            var workspace = model.GetService<VisualStudioWorkspace>();
            var unused = await UnusedFinder.FindAsync(workspace.CurrentSolution, project, includePublic).ConfigureAwait(true);
            return (object)new { count = unused.Count, unused };
        });
    }

    internal static async Task<(Solution Solution, Document Document, int Position)> ResolvePositionAsync(string file, int line, int column)
    {
        var model = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel
            ?? throw new InvalidOperationException(Strings.Get("ComponentModelUnavailable"));
        var solution = model.GetService<VisualStudioWorkspace>().CurrentSolution;
        var documentId = solution.GetDocumentIdsWithFilePath(file).FirstOrDefault()
            ?? throw new ArgumentException(Strings.Format("NoRoslynDocumentFor", file));
        var document = solution.GetDocument(documentId)
            ?? throw new ArgumentException(Strings.Format("NoRoslynDocumentFor", file));

        var text = await document.GetTextAsync().ConfigureAwait(true);
        if (line < 1 || line > text.Lines.Count)
        {
            throw new ArgumentException(Strings.Format("LineOutOfRange", line, file));
        }

        var position = text.Lines[line - 1].Start + Math.Max(0, column - 1);
        return (solution, document, Math.Min(position, text.Length));
    }

    private static object ToLocation(Location location)
    {
        var span = location.GetLineSpan();
        return new
        {
            file = span.Path,
            line = span.StartLinePosition.Line + 1,
            column = span.StartLinePosition.Character + 1,
        };
    }

}
