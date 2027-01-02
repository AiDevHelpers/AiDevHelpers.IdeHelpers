using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Engines.Tests;

public class FindSymbolNameTests
{
    [Fact]
    public void A_name_inside_a_string_or_comment_is_not_a_declaration()
    {
        const string source = "class W { void M() { var s = \"Spin\"; /* Spin */ } void Spin() { } }";

        var result = FindSymbolEngine.Find(source, "Spin", line: null, column: null, kind: "method", containingType: null);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        Assert.Single(result.Declarations);
    }

    [Fact]
    public void Lowercase_foo_does_not_match_Foo()
    {
        const string source = "class Foo { void foo() { } }";

        var result = FindSymbolEngine.Find(source, "foo", line: null, column: null, kind: "method", containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("foo", declaration.Name);
    }

    [Fact]
    public void At_escaped_name_matches_without_the_at_and_the_column_is_at_the_at_sign()
    {
        const string source = "class W { void @class() { } }";

        var result = FindSymbolEngine.Find(source, "class", line: null, column: null, kind: "method", containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("class", declaration.Name);
        Assert.Equal(16, declaration.Column);
    }

    [Fact]
    public void A_property_named_like_its_type_is_found_as_a_property()
    {
        const string source = "class Color { public Color Color { get; set; } }";

        var result = FindSymbolEngine.Find(source, "Color", line: null, column: null, kind: "property", containingType: "Color");

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("property", declaration.Kind);
    }

    [Fact]
    public void A_tab_counts_as_one_column()
    {
        const string source = "class W {\tvoid Spin() { } }";

        var result = FindSymbolEngine.Find(source, "Spin", line: null, column: null, kind: "method", containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(16, declaration.Column);
    }

    [Fact]
    public void A_non_BMP_character_before_the_name_counts_as_two_columns()
    {
        const string source = "class W { string s = \"\U0001F600\"; void Spin() { } }";

        var result = FindSymbolEngine.Find(source, "Spin", line: null, column: null, kind: "method", containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(33, declaration.Column);
    }

    [Fact]
    public void Same_named_methods_in_different_types_are_ambiguous_without_a_containing_type()
    {
        const string source = "interface I { void M(); } class C : I { void I.M() { } void M() { } }";

        var result = FindSymbolEngine.Find(source, "M", line: null, column: null, kind: "method", containingType: null);

        Assert.Equal(FindSymbolStatus.Ambiguous, result.Status);
        Assert.Equal(3, result.Declarations.Count);
    }

    [Fact]
    public void An_explicit_interface_implementation_is_found_by_its_containing_type()
    {
        const string source = "interface I { void M(); } class C : I { void I.M() { } }";

        var result = FindSymbolEngine.Find(source, "M", line: null, column: null, kind: "method", containingType: "C");

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("C", declaration.ContainingType);
    }

    [Fact]
    public void An_out_variable_is_an_outVar()
    {
        const string source = "class W { void M() { int.TryParse(\"1\", out var n); } }";

        var result = FindSymbolEngine.Find(source, "n", line: null, column: null, kind: "outVar", containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("outVar", declaration.Kind);
    }

    [Fact]
    public void A_pattern_variable_is_a_pattern()
    {
        const string source = "class W { void M(object o) { if (o is string s) { } } }";

        var result = FindSymbolEngine.Find(source, "s", line: null, column: null, kind: "pattern", containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("pattern", declaration.Kind);
    }

    [Fact]
    public void A_query_range_variable_is_a_queryVariable()
    {
        const string source = "class W { void M(int[] xs) { var q = from x in xs select x; } }";

        var result = FindSymbolEngine.Find(source, "x", line: null, column: null, kind: "queryVariable", containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("queryVariable", declaration.Kind);
    }
}
