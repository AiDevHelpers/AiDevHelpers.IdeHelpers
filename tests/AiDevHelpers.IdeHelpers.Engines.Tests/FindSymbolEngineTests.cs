using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Engines.Tests;

public class FindSymbolEngineTests
{
    private const string Source = """
        namespace Sample;

        public class Widget
        {
            public void Spin() { }
        }
        """;

    private const string Overloads = """
        namespace Sample;

        public class Widget
        {
            public void Spin() { }
            public void Spin(int times) { }
        }
        """;

    private const string SameNameDifferentKinds = """
        namespace Sample;

        public class Widget
        {
            public int Size { get; set; }
            public void Size() { }
            public Widget() { }
        }
        """;

    private const string Nested = """
        namespace Sample;

        public class Outer
        {
            public class Inner
            {
                public void Spin() { }
            }

            public void Spin() { }
        }
        """;

    private const string Ranged = """
        namespace Sample;

        public class Ranged
        {
            /// <summary>Doc.</summary>
            [Obsolete]
            public void Both() { }

            [Obsolete]
            /// <summary>Doc.</summary>
            public void AttrFirst() { }

            [Obsolete]
            public void AttrOnly() { }

            /// <summary>Doc.</summary>
            public void DocOnly() { }

            // plain comment
            public void Plain() { }
        }
        """;

    private const string Partial = """
        namespace Sample;

        public partial class Part
        {
            public void One() { }
        }

        public partial class Part
        {
            public void Two() { }
        }
        """;

    [Fact]
    public void Finds_a_method_by_line_and_name()
    {
        var result = FindSymbolEngine.Find(Source, "Spin", line: 5, column: null, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("method", declaration.Kind);
        Assert.Equal("Spin", declaration.Name);
        Assert.Equal(5, declaration.Line);
        Assert.Equal(17, declaration.Column);
    }

    [Fact]
    public void Line_and_column_select_one_of_two_overloads_on_different_lines()
    {
        var result = FindSymbolEngine.Find(Overloads, "Spin", line: 6, column: 17, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(6, declaration.Line);
    }

    [Fact]
    public void Overloads_without_a_selector_are_ambiguous_and_return_both_candidates()
    {
        var result = FindSymbolEngine.Find(Overloads, "Spin", line: null, column: null, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.Ambiguous, result.Status);
        Assert.Equal(2, result.Declarations.Count);
    }

    [Fact]
    public void A_column_without_a_line_is_refused()
    {
        var result = FindSymbolEngine.Find(Overloads, "Spin", line: null, column: 17, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.NoMatch, result.Status);
        Assert.Empty(result.Declarations);
    }

    [Fact]
    public void Kind_constructor_returns_the_constructor_and_not_the_type()
    {
        var result = FindSymbolEngine.Find(SameNameDifferentKinds, "Widget", line: null, column: null, kind: "constructor", containingType: null);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("constructor", declaration.Kind);
        Assert.Equal(7, declaration.Line);
    }

    [Fact]
    public void Kind_property_selects_the_property_among_same_named_members()
    {
        var result = FindSymbolEngine.Find(SameNameDifferentKinds, "Size", line: null, column: null, kind: "property", containingType: null);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("property", declaration.Kind);
        Assert.Equal(5, declaration.Line);
    }

    [Fact]
    public void Kind_method_selects_the_method_and_not_the_property_of_the_same_name()
    {
        var result = FindSymbolEngine.Find(SameNameDifferentKinds, "Size", line: null, column: null, kind: "method", containingType: null);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("method", declaration.Kind);
        Assert.Equal(6, declaration.Line);
    }

    [Fact]
    public void A_wrong_kind_returns_no_match()
    {
        var result = FindSymbolEngine.Find(SameNameDifferentKinds, "Size", line: null, column: null, kind: "field", containingType: null);

        Assert.Equal(FindSymbolStatus.NoMatch, result.Status);
        Assert.Empty(result.Declarations);
    }

    [Fact]
    public void Qualified_containing_type_selects_the_nested_method()
    {
        var result = FindSymbolEngine.Find(Nested, "Spin", line: null, column: null, kind: null, containingType: "Outer.Inner");

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("Outer.Inner", declaration.ContainingType);
        Assert.Equal(7, declaration.Line);
    }

    [Fact]
    public void Simple_containing_type_selects_the_outer_method_only()
    {
        var result = FindSymbolEngine.Find(Nested, "Spin", line: null, column: null, kind: null, containingType: "Outer");

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("Outer", declaration.ContainingType);
        Assert.Equal(10, declaration.Line);
    }

    [Fact]
    public void A_wrong_containing_type_returns_no_match()
    {
        var result = FindSymbolEngine.Find(Nested, "Spin", line: null, column: null, kind: null, containingType: "Missing");

        Assert.Equal(FindSymbolStatus.NoMatch, result.Status);
        Assert.Empty(result.Declarations);
    }

    [Fact]
    public void Doc_comment_before_attribute_starts_the_range_at_the_doc_comment()
    {
        var result = FindSymbolEngine.Find(Ranged, "Both", line: null, column: null, kind: null, containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(5, declaration.StartLine);
        Assert.Equal(5, declaration.StartColumn);
        Assert.Equal(7, declaration.EndLine);
        Assert.Equal(26, declaration.EndColumn);
    }

    [Fact]
    public void Attribute_before_doc_comment_starts_the_range_at_the_attribute()
    {
        var result = FindSymbolEngine.Find(Ranged, "AttrFirst", line: null, column: null, kind: null, containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(9, declaration.StartLine);
        Assert.Equal(5, declaration.StartColumn);
        Assert.Equal(11, declaration.EndLine);
        Assert.Equal(31, declaration.EndColumn);
    }

    [Fact]
    public void Attribute_only_range_starts_at_the_attribute()
    {
        var result = FindSymbolEngine.Find(Ranged, "AttrOnly", line: null, column: null, kind: null, containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(13, declaration.StartLine);
        Assert.Equal(14, declaration.EndLine);
        Assert.Equal(30, declaration.EndColumn);
    }

    [Fact]
    public void Doc_only_range_starts_at_the_doc_comment()
    {
        var result = FindSymbolEngine.Find(Ranged, "DocOnly", line: null, column: null, kind: null, containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(16, declaration.StartLine);
        Assert.Equal(17, declaration.EndLine);
        Assert.Equal(29, declaration.EndColumn);
    }

    [Fact]
    public void A_plain_comment_before_a_declaration_is_excluded_from_its_range()
    {
        var result = FindSymbolEngine.Find(Ranged, "Plain", line: null, column: null, kind: null, containingType: null);

        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(20, declaration.StartLine);
        Assert.Equal(5, declaration.StartColumn);
        Assert.Equal(27, declaration.EndColumn);
    }

    [Fact]
    public void Partial_type_parts_are_one_symbol_and_all_parts_are_returned()
    {
        var result = FindSymbolEngine.Find(Partial, "Part", line: null, column: null, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        Assert.Equal(2, result.Declarations.Count);
        Assert.All(result.Declarations, d => Assert.Equal("class", d.Kind));
    }

    [Fact]
    public void Line_zero_is_refused()
    {
        var result = FindSymbolEngine.Find(Source, "Spin", line: 0, column: null, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.NoMatch, result.Status);
        Assert.Empty(result.Declarations);
    }

    [Fact]
    public void A_line_beyond_the_file_is_refused()
    {
        var result = FindSymbolEngine.Find(Source, "Spin", line: 999, column: null, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.NoMatch, result.Status);
        Assert.Empty(result.Declarations);
    }

    [Fact]
    public void An_empty_name_is_refused()
    {
        var result = FindSymbolEngine.Find(Source, "", line: null, column: null, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.NoMatch, result.Status);
        Assert.Empty(result.Declarations);
    }

    [Fact]
    public void An_unknown_kind_is_refused()
    {
        var result = FindSymbolEngine.Find(Source, "Spin", line: null, column: null, kind: "widgetthing", containingType: null);

        Assert.Equal(FindSymbolStatus.NoMatch, result.Status);
        Assert.Empty(result.Declarations);
    }
}
