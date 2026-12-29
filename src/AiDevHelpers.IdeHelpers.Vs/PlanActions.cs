using AiDevHelpers.IdeHelpers.Engines;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;
using static AiDevHelpers.IdeHelpers.Engines.ArgumentParsers;
using static AiDevHelpers.IdeHelpers.Engines.MemberPlanning;

namespace AiDevHelpers.IdeHelpers.Vs;

/// <summary>
/// The edit actions that plan a change over the solution, then apply it on confirm. They are served asynchronously: planning runs
/// on a thread-pool thread and the UI thread is used only to take the snapshot and to apply, so a long plan does not freeze
/// Visual Studio. Every action takes the optional <c>confirm</c> and <c>planHash</c> arguments.
/// </summary>
internal static class PlanActions
{
    /// <summary>The planner of an action, or null when the action is not a plan action. Arguments are read when the planner runs.</summary>
    public static Func<Solution, JToken, Task<MethodEditPlan>>? Find(string action) => action switch
    {
        "editMethod" => (solution, args) =>
        {
            var file = RequireString(args, "file");
            var column = OptionalInt(args, "column") ?? 1;
            var text = RequireString(args, "newMethodText");
            var callerEdits = ParseCallerEdits(args);
            var docs = ParseDocUpdates(args);
            var rewrite = OptionalBool(args, "rewriteCallers") == true;
            return WithMembersAsync(solution, file, RequireInt(args, "line"), ParseMemberSpecs(args), (s, shift, baseline) => rewrite
                ? ChangeSignatureEngine.PlanEditAsync(s, file, shift(RequireInt(args, "line")), column, text, callerEdits, docs, baseline)
                : MethodEditEngine.PlanAsync(s, file, shift(RequireInt(args, "line")), column, text, callerEdits, docs, baseline));
        },
        "changeSignature" => (s, a) => ChangeSignatureEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), OptionalInt(a, "column") ?? 1, ParseNewParameters(a), ParseDocUpdates(a),
            new HeaderChange { ReturnType = OptionalString(a, "returnType"), Accessibility = OptionalString(a, "accessibility") }),
        "threadParameter" => (s, a) => ThreadParameterEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), OptionalInt(a, "column") ?? 1, RequireString(a, "declaration"),
            RequireString(a, "valueAtTop"), OptionalInt(a, "depth") ?? 1),
        "addEnumMember" => (s, a) => EnumMemberEngine.AddAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "name"), OptionalString(a, "value")),
        "editEnumMember" => (s, a) => EnumMemberEngine.EditValueAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "value"), OptionalBool(a, "allowValueChange") == true),
        "editType" => (s, a) => EditTypeEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), OptionalString(a, "modifiers"),
            Property(a, "baseList") is not null ? StringList(a, "baseList").ToList() : null,
            StringList(a, "attributesAdd").ToList(), StringList(a, "attributesRemove").ToList(),
            OptionalString(a, "typeParameters"), OptionalString(a, "constraints")),
        "removeUnused" => (s, a) => RemoveUnusedEngine.PlanAsync(s, ParseUnusedItems(a)),
        "updateDocs" => (s, a) => UpdateDocsEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), OptionalString(a, "summary"), ParseDocUpdates(a).Items),
        "convert" => (s, a) => ConvertEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "kind"), OptionalInt(a, "depth") ?? 0,
            OptionalBool(a, "suffix") == true),
        "extractInterface" => (s, a) => ExtractInterfaceEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "interfaceName"), StringList(a, "members").ToList()),
        "extractValue" => (s, a) => ExtractValueEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "expression"), RequireString(a, "name"),
            RequireString(a, "kind")),
        "inlineMethod" => (s, a) => InlineMethodEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), OptionalInt(a, "column") ?? 1),
        "extractMethod" => (s, a) => ExtractMethodEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "startLine"), RequireInt(a, "endLine"), RequireString(a, "name"),
            OptionalString(a, "accessibility") ?? "private"),
        "applyCodeAction" => (s, a) => CodeActionEngine.ApplyAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "id")),
        "extractPartial" => (s, a) => PartialEngine.ExtractAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), StringList(a, "members").ToList(), RequireString(a, "suffix")),
        "mergePartial" => (s, a) => PartialEngine.MergeAsync(s, RequireString(a, "file"), RequireInt(a, "line")),
        "organizeFile" => (s, a) => OrganizeFileEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "action")),
        "moveMember" => (s, a) => MoveMemberEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), OptionalInt(a, "column") ?? 1, RequireString(a, "toType"),
            ParseCallerEdits(a), OptionalBool(a, "toStatic") == true, OptionalBool(a, "pullUp") == true),
        "generateMembers" => (s, a) => GenerateMembersEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "kind"), StringList(a, "members").ToList()),
        "generateConstructor" => (s, a) => GenerateConstructorEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), StringList(a, "members").ToList(),
            OptionalString(a, "accessibility") ?? "public"),
        "implementMembers" => (s, a) => ImplementMembersEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "mode"), StringList(a, "members").ToList(),
            OptionalBool(a, "explicit") == true),
        "addType" => (s, a) => AddTypeEngine.AddAsync(
            s, RequireString(a, "anchorFile"), RequireString(a, "declaration"), StringList(a, "usings").ToList(),
            OptionalString(a, "namespaceName"), OptionalString(a, "summary"), StringList(a, "attributes").ToList(),
            OptionalBool(a, "withTests") == true),
        "addInterfaceMember" => (s, a) => InterfaceMemberEngine.AddAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "declaration")),
        "addMember" => (s, a) => MemberAddEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), ParseMemberSpecs(a), finalize: true),
        "editMember" => (s, a) => MemberEditEngine.PlanAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), ParseMemberEdit(a), ParseCallerEdits(a)),
        "addMethod" => (s, a) => AddMethodAsync(s, a, OptionalInt(a, "afterLine"), overload: false),
        "addOverload" => (s, a) => AddMethodAsync(s, a, null, overload: true),
        "tddAddTest" => (solution, args) =>
        {
            var testFile = RequireString(args, "testFile");
            var testLine = RequireInt(args, "testLine");
            var test = RequireString(args, "testMethodText");
            var methodFile = RequireString(args, "methodFile");
            var methodLine = RequireInt(args, "methodLine");
            var method = RequireString(args, "methodText");
            var docs = ParseDocUpdates(args);
            return WithMembersAsync(solution, methodFile, methodLine, ParseMemberSpecs(args), (s, shift, baseline) =>
                TddEngine.StartAsync(s, testFile, testLine, test, methodFile, shift(methodLine), method, docs, baseline));
        },
        "tddUpdateTest" => (s, a) => TddEngine.UpdateTestAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "newBody"), OptionalString(a, "targetFile"),
            OptionalInt(a, "targetLine")),
        "deleteMember" => (s, a) => DeleteEngine.DeleteMemberAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), OptionalInt(a, "column") ?? 1, ParseCallerEdits(a),
            StringList(a, "deleteTests").ToList(), _ => { }),
        "deleteType" => (s, a) => DeleteEngine.DeleteTypeAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), OptionalInt(a, "column") ?? 1, ParseCallerEdits(a),
            StringList(a, "deleteTests").ToList(), OptionalBool(a, "deleteFile") == true),
        "renameNamespace" => (s, a) => NamespaceEngine.RenameAsync(
            s, RequireString(a, "oldNamespace"), RequireString(a, "newNamespace"), OptionalBool(a, "moveFiles") == true,
            ParseCallerEdits(a)),
        "moveType" => (s, a) => TypeMoveEngine.MoveAsync(
            s, RequireString(a, "file"), RequireInt(a, "line"), RequireString(a, "newNamespace"),
            OptionalBool(a, "moveFiles") == true, ParseCallerEdits(a)),
        _ => null,
    };

    private static Task<MethodEditPlan> AddMethodAsync(Solution solution, JToken args, int? afterLine, bool overload)
    {
        var file = RequireString(args, "file");
        var line = RequireInt(args, "line");
        var text = RequireString(args, "newMethodText");
        var docs = ParseDocUpdates(args);
        return WithMembersAsync(solution, file, line, ParseMemberSpecs(args), (s, shift, baseline) =>
            MethodAddEngine.PlanAsync(s, file, shift(line), text, afterLine is { } a ? shift(a) : (int?)null, overload, docs, baseline));
    }

    /// <summary>
    /// Plans off the UI thread and applies through the VS workspace. <paramref name="quietly"/> runs the
    /// apply steps with the IDE's dialogs answered.
    /// </summary>
    public static async Task<object> RunAsync(Func<Solution, JToken, Task<MethodEditPlan>> plan, JToken args, Action<Action> quietly)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var confirm = OptionalBool(args, "confirm") == true;
        var expectedHash = OptionalString(args, "planHash");
        var model = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel
            ?? throw new InvalidOperationException(Strings.Get("ComponentModelUnavailable"));
        var workspace = model.GetService<VisualStudioWorkspace>();
        return await PlanFlow.RunAsync(
            workspace.CurrentSolution,
            solution => plan(solution, args),
            confirm,
            expectedHash,
            apply: solution =>
            {
                quietly(() =>
                {
                    if (!workspace.TryApplyChanges(solution))
                    {
                        throw new InvalidOperationException(Strings.Get("MethodEditNotApplied"));
                    }
                });
                return Task.CompletedTask;
            },
            afterApply: planned =>
            {
                object moved = new List<object>();
                object deleted = new List<object>();
                quietly(() =>
                {
                    if (planned.FileMoves.Count > 0)
                    {
                        moved = FileMover.Apply(planned.FileMoves);
                    }

                    deleted = planned.FileDeletes.Select(p => FileOperations.Delete(p, planned.DeleteProject)).ToList();
                });
                return (moved, deleted);
            }).ConfigureAwait(true);
    }
}
