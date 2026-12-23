using System.Linq;
using AiDevHelpers.IdeHelpers.Engines;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public class CodeElementNamesTests
{
    [Theory]
    [InlineData("namespace A.B { class C { } }")]
    [InlineData("namespace A.B; class C { }")]
    public void Namespace_and_type_are_named(string code)
    {
        var names = CSharpSyntaxTree.ParseText(code).GetRoot().DescendantNodes().Select(CodeElementNames.Of).Where(n => n is not null);

        Assert.Equal(new[] { "A.B", "C" }, names);
    }
}
