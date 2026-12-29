using System.Linq;
using System.Threading.Tasks;
using AiDevHelpers.IdeHelpers.Engines;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public class NullGuardTests
{
    private const string Code = @"using System;
enum Color { Red }
struct Point { }
class C
{
    void M(string name, Color color, Point point, DateTime when, int? count, out string result, object thing)
    {
        result = name;
    }
}
";

    [Fact]
    public async Task Only_reference_type_parameters_that_are_read_get_a_guard()
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.CurrentSolution
            .AddProject("P", "P", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        var document = project.AddDocument("C.cs", SourceText.From(Code), filePath: @"C:\p\C.cs");

        var plan = await ConvertEngine.PlanAsync(document.Project.Solution, @"C:\p\C.cs", 6, "null-guards");

        Assert.NotNull(plan.Result);
        var text = (await plan.Result!.GetDocument(document.Id)!.GetTextAsync()).ToString();
        var guarded = new[] { "name", "color", "point", "when", "count", "result", "thing" }.Where(p => text.Contains("nameof(" + p + ")"));
        Assert.Equal(new[] { "name", "thing" }, guarded);
    }
}
