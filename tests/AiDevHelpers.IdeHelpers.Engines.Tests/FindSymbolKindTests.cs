using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Engines.Tests;

public class FindSymbolKindTests
{
    [Theory]
    [InlineData("public struct Pt { }", "Pt", null, "struct")]
    [InlineData("public interface IThing { }", "IThing", null, "interface")]
    [InlineData("public record Rec { }", "Rec", null, "record")]
    [InlineData("public enum Color { Red }", "Color", null, "enum")]
    [InlineData("public enum Color { Red }", "Red", null, "enumMember")]
    [InlineData("public delegate void Handler();", "Handler", null, "delegate")]
    [InlineData("public class Cls { }", "Cls", "type", "class")]
    [InlineData("public class Cls(int size) { }", "Cls", "primaryConstructor", "primaryConstructor")]
    [InlineData("class Widget { ~Widget() { } }", "~Widget", null, "destructor")]
    [InlineData("class W { public static W operator +(W a, W b) => a; }", "+", null, "operator")]
    [InlineData("class W { public int this[int i] => i; }", "this", null, "indexer")]
    [InlineData("class W { public event System.EventHandler Changed; }", "Changed", null, "event")]
    [InlineData("class W { void Run(int count) { } }", "count", null, "parameter")]
    [InlineData("record Point(int X, int Y);", "X", null, "recordPositionalParameter")]
    [InlineData("class W { void M() { var x = 1; } }", "x", null, "local")]
    [InlineData("class W { void M() { const int K = 1; } }", "K", null, "localConst")]
    [InlineData("class W { void M() { void Inner() { } } }", "Inner", null, "localFunction")]
    [InlineData("class W { void M() { try { } catch (System.Exception ex) { } } }", "ex", null, "catch")]
    [InlineData("class W { void M(int[] xs) { foreach (var item in xs) { } } }", "item", null, "foreach")]
    [InlineData("class Box<T> { }", "T", null, "typeParameter")]
    [InlineData("class W { void M() { System.Func<int, int> f = v => v; } }", "v", null, "lambdaParameter")]
    public void Finds_each_declaration_kind(string source, string name, string? kind, string expectedKind)
    {
        var result = FindSymbolEngine.Find(source, name, line: null, column: null, kind: kind, containingType: null);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal(expectedKind, declaration.Kind);
    }

    [Fact]
    public void A_bare_type_name_returns_the_type_and_not_the_primary_constructor()
    {
        var result = FindSymbolEngine.Find("public class Cls(int size) { }", "Cls", line: null, column: null, kind: null, containingType: null);

        Assert.Equal(FindSymbolStatus.Found, result.Status);
        var declaration = Assert.Single(result.Declarations);
        Assert.Equal("class", declaration.Kind);
    }

    [Fact]
    public void Same_name_parameters_in_two_methods_are_ambiguous()
    {
        const string source = "class W { void A(int n) { } void B(int n) { } }";

        var result = FindSymbolEngine.Find(source, "n", line: null, column: null, kind: "parameter", containingType: null);

        Assert.Equal(FindSymbolStatus.Ambiguous, result.Status);
        Assert.Equal(2, result.Declarations.Count);
    }
}
