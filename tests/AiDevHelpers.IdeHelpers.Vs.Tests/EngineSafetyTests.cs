using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AiDevHelpers.IdeHelpers.Engines;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

/// <summary>An edit plan must refuse, or keep the code and behaviour it did not set out to change.</summary>
public class EngineSafetyTests
{
    private const string A = @"C:\p\A.cs";
    private const string B = @"C:\p\B.cs";

    private static Solution Load(AdhocWorkspace workspace, string a, string? b = null)
    {
        var project = workspace.CurrentSolution
            .AddProject("P", "P", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        var solution = project.AddDocument("A.cs", SourceText.From(a), filePath: A).Project.Solution;
        return b is null ? solution : solution.AddDocument(DocumentId.CreateNewId(project.Id), "B.cs", SourceText.From(b), filePath: B);
    }

    private static int Line(string code, string marker) => code.Substring(0, code.IndexOf(marker, StringComparison.Ordinal)).Count(c => c == '\n') + 1;

    private static async Task<string> Text(MethodEditPlan plan, string file)
    {
        Assert.True(plan.Result is not null, "refused: " + string.Join("; ", plan.Reasons));
        var id = plan.Result!.GetDocumentIdsWithFilePath(file).Single();
        return (await plan.Result.GetDocument(id)!.GetTextAsync()).ToString();
    }

    [Fact]
    public async Task Merge_keeps_the_other_parts_attributes_and_base_types()
    {
        const string a = "partial class P\n{\n    int x;\n}\n";
        const string b = "[System.Serializable]\npartial class P : System.IDisposable\n{\n    public void Dispose() { }\n}\n";
        using var workspace = new AdhocWorkspace();

        var text = await Text(await PartialEngine.MergeAsync(Load(workspace, a, b), A, 1), A);

        Assert.Contains("Serializable", text);
        Assert.Contains("IDisposable", text);
    }

    [Fact]
    public async Task Merge_does_not_delete_a_file_that_also_holds_an_enum()
    {
        const string a = "partial class P\n{\n    int x;\n}\n";
        const string b = "partial class P\n{\n    int y;\n}\nenum Kept { One }\n";
        using var workspace = new AdhocWorkspace();

        var plan = await PartialEngine.MergeAsync(Load(workspace, a, b), A, 1);

        Assert.Empty(plan.FileDeletes);
        Assert.Contains("enum Kept", await Text(plan, B));
    }

    [Theory]
    [InlineData("public record struct R(int Value) { }\n", "record struct R(int Value)")]
    [InlineData("public record R(int Value) { }\n", "record R(int Value)")]
    [InlineData("public record R(int Value);\n", "record R(int Value)")]
    [InlineData("public class R(int value) { public int V => value; }\n", "class R(int value)")]
    public async Task Edit_type_keeps_the_record_kind_and_primary_constructor(string code, string expected)
    {
        using var workspace = new AdhocWorkspace();

        var plan = await EditTypeEngine.PlanAsync(Load(workspace, code), A, 1, "internal", null);

        Assert.Contains("internal " + expected, await Text(plan, A));
    }

    [Fact]
    public async Task Property_to_method_keeps_every_getter_statement()
    {
        const string code = "class C\n{\n    string cache;\n    public string Name\n    {\n        get\n        {\n            if (cache == null) cache = \"a\";\n            return cache;\n        }\n    }\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await ConvertEngine.PlanAsync(Load(workspace, code), A, Line(code, "string Name"), "property-to-method");

        Assert.Contains("cache = \"a\"", await Text(plan, A));
    }

    [Theory]
    [InlineData("static")]
    [InlineData("virtual")]
    public async Task Changing_the_backing_keeps_the_property_modifiers(string modifier)
    {
        var code = "class C\n{\n    public " + modifier + " int Count { get; set; }\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await MemberEditEngine.PlanAsync(Load(workspace, code), A, 3, new MemberEdit { Backing = "field" }, new List<CallerEdit>());

        Assert.Contains("public " + modifier + " int Count", await Text(plan, A));
    }

    [Fact]
    public async Task Delete_type_removes_every_partial_part()
    {
        using var workspace = new AdhocWorkspace();
        var solution = Load(workspace, "partial class P\n{\n}\n", "partial class P\n{\n    int y;\n}\n");

        var plan = await DeleteEngine.DeleteTypeAsync(solution, A, 1, 1, new List<CallerEdit>(), new List<string>(), false);

        Assert.DoesNotContain("class P", await Text(plan, A));
        Assert.DoesNotContain("class P", await Text(plan, B));
    }

    [Fact]
    public async Task Delete_type_keeps_a_file_with_assembly_attributes()
    {
        const string code = "[assembly: System.CLSCompliant(true)]\nclass P\n{\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await DeleteEngine.DeleteTypeAsync(Load(workspace, code), A, 2, 1, new List<CallerEdit>(), new List<string>(), true);

        Assert.Empty(plan.FileDeletes);
    }

    [Fact]
    public async Task Updating_docs_keeps_text_outside_tags()
    {
        const string code = "class C\n{\n    /// <summary>Old.</summary>\n    /// Keep this note.\n    void M() { }\n}\n";
        using var workspace = new AdhocWorkspace();

        var text = await Text(await UpdateDocsEngine.PlanAsync(Load(workspace, code), A, 5, "New.", new List<DocItem>()), A);

        Assert.Contains("New.", text);
        Assert.Contains("/// Keep this note.", text);
    }

    [Theory]
    [InlineData("static int F(int x) => x * 2;", "F(a + 1)", "(a + 1) * 2")]
    [InlineData("static int F(Box box, int value) => box.value + value;", "F(new Box(), a)", "new Box().value + a")]
    public async Task Inline_keeps_the_meaning_of_the_body(string method, string call, string expected)
    {
        var code = "class Box { public int value; }\nclass C\n{\n    " + method + "\n    int M(int a) => " + call + ";\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await InlineMethodEngine.PlanAsync(Load(workspace, code), A, 4, 0);

        Assert.Contains(expected, await Text(plan, A));
    }

    [Fact]
    public async Task Inline_refuses_to_drop_an_argument_with_side_effects()
    {
        const string code = "class C\n{\n    static int F(int x) => 1;\n    static int Next() => 2;\n    int M() => F(Next());\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await InlineMethodEngine.PlanAsync(Load(workspace, code), A, 3, 0);

        Assert.Null(plan.Result);
    }

    [Theory]
    [InlineData("while (Next() > 0) { }", "Next() > 0")]
    [InlineData("if (s != null && s.Length > 0) { }", "s.Length > 0")]
    [InlineData("var n = s == null ? 0 : s.Length;", "s.Length")]
    public async Task Extract_variable_refuses_what_it_would_evaluate_differently(string statement, string expression)
    {
        var code = "class C\n{\n    int Next() => 0;\n    void M(string s)\n    {\n        " + statement + "\n    }\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await ExtractValueEngine.PlanAsync(Load(workspace, code), A, 6, expression, "v", "variable");

        Assert.Null(plan.Result);
    }

    [Fact]
    public async Task Generate_constructor_checks_the_files_that_create_the_type()
    {
        using var workspace = new AdhocWorkspace();
        var solution = Load(workspace, "class Foo\n{\n    int x;\n    int Read() => x;\n}\n", "class U\n{\n    object Make() => new Foo();\n}\n");

        var plan = await GenerateConstructorEngine.PlanAsync(solution, A, 1, new[] { "x" }, "public");

        Assert.Null(plan.Result);
    }

    [Fact]
    public async Task Thread_parameter_does_not_bind_the_value_to_an_earlier_optional_parameter()
    {
        const string code = "class C\n{\n    static void F(int a, int x = 1) { }\n    static void M() { F(5); }\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await ThreadParameterEngine.PlanAsync(Load(workspace, code), A, 3, 0, "int y = 0", "42", 0);

        Assert.Contains("F(5, y: 42)", await Text(plan, A));
    }

    [Fact]
    public async Task Change_signature_rewrites_recursive_calls()
    {
        const string code = "class C\n{\n    static int F(int a, int b) => a == 0 ? b : F(b, a);\n}\n";
        using var workspace = new AdhocWorkspace();
        var order = new[] { new NewParameter("int b", 1, null), new NewParameter("int a", 0, null) };

        var plan = await ChangeSignatureEngine.PlanAsync(Load(workspace, code), A, 3, 0, order);

        Assert.Contains("F(a, b)", await Text(plan, A));
    }

    [Theory]
    [InlineData("F(n - 1);", "await F(n - 1)")]
    public async Task Make_async_awaits_recursive_calls(string call, string expected)
    {
        var code = "class C\n{\n    void F(int n)\n    {\n        if (n > 0) " + call + "\n    }\n}\n";
        using var workspace = new AdhocWorkspace();

        var plan = await AsyncEngine.PlanAsync(Load(workspace, code), A, 3, 0, false);

        Assert.Contains(expected, await Text(plan, A));
    }

    [Fact]
    public async Task Change_signature_rewrites_a_conditional_extension_call()
    {
        const string code = "static class E\n{\n    public static void Ext(this string s, int a) { }\n    static void M(string s) { s?.Ext(1); }\n}\n";
        using var workspace = new AdhocWorkspace();
        var parameters = new[] { new NewParameter("this string s", 0, null), new NewParameter("int a", 1, null), new NewParameter("int c", null, "9") };

        var plan = await ChangeSignatureEngine.PlanAsync(Load(workspace, code), A, 3, 0, parameters);

        Assert.Contains("s?.Ext(1, 9)", await Text(plan, A));
    }
}
