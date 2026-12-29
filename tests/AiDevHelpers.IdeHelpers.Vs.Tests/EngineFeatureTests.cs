using System.Linq;
using System.Threading.Tasks;
using AiDevHelpers.IdeHelpers.Engines;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public class EngineFeatureTests
{
    private const string A = @"C:\p\A.cs";
    private const string ProjectFile = @"C:\p\P.csproj";

    private static Solution Load(AdhocWorkspace workspace, string code, string path = A)
    {
        var project = workspace.CurrentSolution
            .AddProject("P", "P", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        var solution = project.Solution.WithProjectFilePath(project.Id, ProjectFile);
        var id = DocumentId.CreateNewId(project.Id);
        return solution.AddDocument(id, "A.cs", SourceText.From(code), filePath: path);
    }

    private static async Task<string> Text(MethodEditPlan plan)
    {
        Assert.True(plan.Result is not null, "refused: " + string.Join("; ", plan.Reasons));
        var id = plan.Result!.GetDocumentIdsWithFilePath(A).Single();
        return (await plan.Result.GetDocument(id)!.GetTextAsync()).ToString();
    }

    [Fact]
    public async Task Rename_file_to_type_moves_within_the_project_file()
    {
        using var workspace = new AdhocWorkspace();

        var plan = await OrganizeFileEngine.PlanAsync(Load(workspace, "class Widget { }\n"), A, 1, "rename");

        Assert.Equal(ProjectFile, Assert.Single(plan.FileMoves).Project);
    }

    [Theory]
    [InlineData("class C { StringBuilder b; }\n", "using:System.Text:StringBuilder")]
    [InlineData("class C { List<int> b; }\n", "using:System.Collections.Generic:List")]
    public async Task Add_using_offers_types_from_referenced_assemblies(string code, string id)
    {
        using var workspace = new AdhocWorkspace();
        var solution = Load(workspace, code);

        var plan = await CodeActionEngine.ApplyAsync(solution, A, 1, id);

        Assert.Contains("using " + id.Split(':')[1] + ";", await Text(plan));
    }

    [Theory]
    [InlineData("protected virtual void Run() { }", "Run", "protected override void Run()")]
    [InlineData("public virtual int Size { get; protected set; }", "Size", "protected set")]
    [InlineData("protected internal virtual void Stop() { }", "Stop", "protected internal override void Stop()")]
    public async Task Override_keeps_the_accessibility(string member, string name, string expected)
    {
        var code = "class B\n{\n    " + member + "\n}\nclass C : B\n{\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await ImplementMembersEngine.PlanAsync(Load(workspace, code), A, 5, "override", new[] { name }, false);

        Assert.Contains(expected, await Text(plan));
    }

    [Fact]
    public async Task Extract_method_takes_a_range_with_a_nested_block()
    {
        const string code = "class C\n{\n    void M(int n)\n    {\n        if (n > 0)\n        {\n            n--;\n        }\n    }\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await ExtractMethodEngine.PlanAsync(Load(workspace, code), A, 5, 8, "Lower", "");

        Assert.Contains("Lower(n);", await Text(plan));
    }

    [Fact]
    public async Task Extract_method_refuses_a_range_that_cuts_a_statement()
    {
        const string code = "class C\n{\n    void M(int n)\n    {\n        if (n > 0)\n        {\n            n--;\n        }\n    }\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await ExtractMethodEngine.PlanAsync(Load(workspace, code), A, 5, 7, "Lower", "");

        Assert.Null(plan.Result);
    }

    [Fact]
    public async Task Doc_check_reports_the_line_of_the_comment()
    {
        const string code = "class C\n{\n    /// <summary>Adds.</summary>\n    int M(int a) => a;\n}\n";
        using var workspace = new AdhocWorkspace();

        var report = Assert.Single(await DocCheckEngine.CheckAsync(Load(workspace, code), A));

        Assert.Equal(3, report.GetType().GetProperty("line")!.GetValue(report));
    }
}
