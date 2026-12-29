using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AiDevHelpers.IdeHelpers.Engines;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public class MediumFindingTests
{
    private const string A = @"C:\p\A.cs";

    private static Solution Load(AdhocWorkspace workspace, string code, int copies = 1)
    {
        var solution = workspace.CurrentSolution;
        for (var i = 0; i < copies; i++)
        {
            var projectId = ProjectId.CreateNewId();
            solution = solution
                .AddProject(projectId, "P" + i, "P" + i, LanguageNames.CSharp)
                .WithProjectCompilationOptions(projectId, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
                .AddMetadataReference(projectId, MetadataReference.CreateFromFile(typeof(object).Assembly.Location))
                .AddDocument(DocumentId.CreateNewId(projectId), "A.cs", SourceText.From(code, Encoding.UTF8), filePath: A);
        }

        return solution;
    }

    private static async Task<string[]> Texts(MethodEditPlan plan)
    {
        Assert.True(plan.Result is not null, "refused: " + string.Join("; ", plan.Reasons));
        var texts = plan.Result!.GetDocumentIdsWithFilePath(A).Select(id => plan.Result.GetDocument(id)!.GetTextAsync());
        return (await Task.WhenAll(texts)).Select(t => t.ToString()).ToArray();
    }

    [Fact]
    public async Task Plan_hash_covers_added_documents()
    {
        using var workspace = new AdhocWorkspace();
        var before = Load(workspace, "class C { }\n");
        var projectId = before.ProjectIds[0];
        Solution With(string code) => before.AddDocument(DocumentId.CreateNewId(projectId), "B.cs", SourceText.From(code), filePath: @"C:\p\B.cs");

        var first = await PlanHash.ComputeAsync(before, With("class B { }\n"));
        var second = await PlanHash.ComputeAsync(before, With("class D { }\n"));

        Assert.NotNull(first);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Diff_has_one_hunk_per_separate_change()
    {
        var middle = string.Concat(Enumerable.Range(0, 500).Select(i => "line " + i + "\n"));

        var diff = UnifiedDiff.Of("a.cs", "one\n" + middle + "two\n", "ONE\n" + middle + "TWO\n")!;

        Assert.Contains("+TWO", diff);
        Assert.DoesNotContain("line 250", diff);
    }

    [Fact]
    public async Task Adding_a_member_edits_every_linked_copy()
    {
        using var workspace = new AdhocWorkspace();
        var spec = new MemberSpec { Name = "Size", Type = "int", Accessibility = "public" };

        var plan = await MemberAddEngine.PlanAsync(Load(workspace, "class C\n{\n}\n", copies: 2), A, 1, new[] { spec }, finalize: true);

        Assert.All(await Texts(plan), t => Assert.Contains("Size", t));
    }

    [Fact]
    public async Task Adding_a_method_edits_every_linked_copy()
    {
        using var workspace = new AdhocWorkspace();

        var plan = await MethodAddEngine.PlanAsync(
            Load(workspace, "class C\n{\n}\n", copies: 2), A, 1, "void Run() { }", null, false, new DocUpdates());

        Assert.All(await Texts(plan), t => Assert.Contains("Run", t));
    }

    [Fact]
    public async Task Change_signature_leaves_the_interface_member_without_accessibility()
    {
        const string code = "interface I\n{\n    void M();\n}\nclass C : I\n{\n    public void M() { }\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await ChangeSignatureEngine.PlanAsync(
            Load(workspace, code), A, 7, 17, new[] { new NewParameter("int a = 0", null, null) },
            header: new HeaderChange { Accessibility = "public" });

        Assert.Contains("    void M(int a = 0);", Assert.Single(await Texts(plan)));
    }

    [Fact]
    public async Task Extract_interface_refuses_when_the_type_already_has_it()
    {
        const string code = "interface IRun { }\nclass C : IRun\n{\n    public void M() { }\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await ExtractInterfaceEngine.PlanAsync(Load(workspace, code), A, 2, "Run", new[] { "M" });

        Assert.Contains(plan.Reasons, r => r.Contains("Run") && !r.Contains("compile"));
    }

    [Fact]
    public async Task Summary_text_is_escaped_and_doc_tags_are_kept()
    {
        const string code = "class C\n{\n    /// <summary>One.</summary>\n    public int One { get; set; }\n}\n";
        using var workspace = new AdhocWorkspace();
        var spec = new MemberSpec { Name = "Two", Type = "int", Accessibility = "public", Summary = "A List<int> & <see cref=\"One\"/>." };

        var plan = await MemberAddEngine.PlanAsync(Load(workspace, code), A, 1, new[] { spec }, finalize: true);

        Assert.Contains("A List&lt;int> &amp; <see cref=\"One\"/>.", Assert.Single(await Texts(plan)));
    }

    [Fact]
    public void Replace_leaves_a_file_that_is_not_text()
    {
        using var folder = new TempFolder();
        var bytes = new byte[] { (byte)'a', 0xE9, (byte)'\n' };
        var file = folder.Write("a.txt", bytes);

        Assert.ThrowsAny<Exception>(() => FileEditEngine.ReplaceRegex(folder.Path, file, SearchPatterns.Build("a", true, false), "b"));
        Assert.Equal(bytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void Replace_matches_line_ends_in_crlf_files()
    {
        using var folder = new TempFolder();
        var file = folder.Write("a.txt", Encoding.UTF8.GetBytes("x a;\r\ny a;\r\n"));

        FileEditEngine.ReplaceRegex(folder.Path, file, SearchPatterns.Build("a;$", true, true), "b;");

        Assert.Equal("x b;\r\ny b;\r\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Unused_search_reports_only_the_member_without_references()
    {
        using var workspace = new AdhocWorkspace();
        var solution = Load(workspace, "class C\n{\n    private void Used() { }\n    private void Lonely() { }\n    internal void M() => Used();\n}\n");

        var (unused, truncated) = await UnusedFinder.FindAsync(solution, null, includePublic: false);

        var names = unused.Select(u => (string)u.GetType().GetProperty("name")!.GetValue(u)!).ToList();
        Assert.False(truncated);
        Assert.Contains("C.Lonely()", names);
        Assert.DoesNotContain("C.Used()", names);
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;

        public string Write(string name, byte[] bytes)
        {
            var file = System.IO.Path.Combine(Path, name);
            File.WriteAllBytes(file, bytes);
            return file;
        }

        public void Dispose() => Directory.Delete(Path, true);
    }
}
