using AiDevHelpers.IdeHelpers.Engines;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Engines.Tests;

// Runs the shared findSymbol fixtures (conformance/findSymbol/cases.json) against the engine. The bridges run the
// same file; this checks the fixture expectations themselves. The hash is checked by the bridges, not here.
public class ConformanceFixtureTests
{
    public static IEnumerable<object[]> Cases()
    {
        var root = FixtureRoot();
        var document = JObject.Parse(File.ReadAllText(Path.Combine(root, "cases.json")));
        var source = File.ReadAllText(Path.Combine(root, document.Value<string>("file")!));
        foreach (var testCase in (JArray)document["cases"]!)
        {
            yield return new object[] { testCase.Value<string>("name")!, testCase, source };
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Engine_matches_the_shared_expectation(string name, JToken testCase, string source)
    {
        var request = testCase["request"]!;
        var expect = testCase["expect"]!;

        var result = FindSymbolEngine.Find(
            source,
            request.Value<string>("name")!,
            request["line"]?.Value<int>(),
            request["column"]?.Value<int>(),
            kind: null,
            containingType: null);

        Assert.Equal(expect.Value<string>("status"), StatusName(result.Status));
        var expected = (JArray)expect["declarations"]!;
        Assert.Equal(expected.Count, result.Declarations.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            var want = expected[i];
            var got = result.Declarations[i];
            Assert.Equal(want.Value<string>("kind"), got.Kind);
            Assert.Equal(want.Value<string>("containingType"), got.ContainingType);
            Assert.Equal(want.Value<int>("line"), got.Line);
            Assert.Equal(want.Value<int>("column"), got.Column);
        }
    }

    private static string StatusName(FindSymbolStatus status) => status switch
    {
        FindSymbolStatus.Found => "found",
        FindSymbolStatus.NotFound => "notFound",
        FindSymbolStatus.NoMatch => "noMatch",
        FindSymbolStatus.Ambiguous => "ambiguous",
        FindSymbolStatus.FileNotInSolution => "fileNotInSolution",
        FindSymbolStatus.LoadFailed => "loadFailed",
        _ => status.ToString(),
    };

    private static string FixtureRoot()
    {
        for (var dir = AppContext.BaseDirectory; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "conformance", "findSymbol");
            if (File.Exists(Path.Combine(candidate, "cases.json")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("conformance/findSymbol/cases.json not found above the test output folder.");
    }
}
