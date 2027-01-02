using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Engines.Tests;

public class FindSymbolScopeTests
{
    [Fact]
    public void Same_named_types_in_different_namespaces_are_told_apart_by_a_qualified_containing_type()
    {
        const string source = "namespace A {\nclass W { void M() { } } }\nnamespace B {\nclass W { void M() { } } }";

        var result = FindSymbolEngine.Find(source, "M", line: null, column: null, kind: null, containingType: "A.W");

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(2, declaration.Line);
    }

    [Fact]
    public void A_generic_containing_type_with_its_arity_selects_only_that_type()
    {
        const string source = "class Box<T> { void Put() { } }\nclass Box { void Put() { } }";

        var result = FindSymbolEngine.Find(source, "Put", line: null, column: null, kind: null, containingType: "Box<T>");

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(1, declaration.Line);
        Assert.Equal("Box<T>", declaration.ContainingType);
    }

    [Fact]
    public void A_containing_type_without_brackets_matches_every_arity_and_is_ambiguous()
    {
        const string source = "class Box<T> { void Put() { } }\nclass Box { void Put() { } }";

        var result = FindSymbolEngine.Find(source, "Put", line: null, column: null, kind: null, containingType: "Box");

        Assert.Equal(FindSymbolStatus.Ambiguous, result.Status);
        Assert.Equal(2, result.Declarations.Count);
    }

    [Fact]
    public void A_wrong_arity_returns_no_match()
    {
        const string source = "class Box<T> { void Put() { } }";

        var result = FindSymbolEngine.Find(source, "Put", line: null, column: null, kind: null, containingType: "Box<T,U>");

        Assert.Equal(FindSymbolStatus.NoMatch, result.Status);
        Assert.Empty(result.Declarations);
    }

    [Fact]
    public void A_top_level_local_is_a_local()
    {
        const string source = "var top = 1;\nSystem.Console.WriteLine(top);";

        var result = FindSymbolEngine.Find(source, "top", line: null, column: null, kind: "local", containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("local", declaration.Kind);
        Assert.Equal(1, declaration.Line);
    }

    [Fact]
    public void A_tuple_element_name_is_a_tupleElement()
    {
        const string source = "class W { void M() { (int X, int Y) t = (1, 2); } }";

        var result = FindSymbolEngine.Find(source, "X", line: null, column: null, kind: "tupleElement", containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("tupleElement", declaration.Kind);
    }

    [Fact]
    public void A_name_inside_a_disabled_if_block_is_not_found()
    {
        const string source = "#if NEVER\nclass Hidden { }\n#endif\nclass Shown { }";

        var result = FindSymbolEngine.Find(source, "Hidden", line: null, column: null, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.NotFound, result.Status);
        Assert.Empty(result.Declarations);
    }

    [Fact]
    public void A_name_only_in_a_comment_is_not_found()
    {
        const string source = "// Ghost\nclass Shown { }";

        var result = FindSymbolEngine.Find(source, "Ghost", line: null, column: null, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.NotFound, result.Status);
    }

    [Fact]
    public void A_name_that_exists_with_another_kind_is_no_match_not_not_found()
    {
        const string source = "class W { int Size { get; set; } }";

        var result = FindSymbolEngine.Find(source, "Size", line: null, column: null, kind: "method", containingType: null);

        Assert.Equal(FindSymbolStatus.NoMatch, result.Status);
    }
}
