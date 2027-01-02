using AiDevHelpers.IdeHelpers.Vs;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

// Runs the shared findSymbol fixtures (conformance/findSymbol/cases.json) through the VS bridge's dispatch. The VS Code
// helper and the Roslyn helper run the same cases; all three must return the same reply.
public class FindSymbolFixtureTests
{
    public static IEnumerable<object[]> Cases()
    {
        var root = FixtureRoot();
        var document = JObject.Parse(File.ReadAllText(Path.Combine(root, "cases.json")));
        foreach (var testCase in (JArray)document["cases"]!)
        {
            yield return new object[] { testCase };
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task findSymbol_matches_the_shared_fixture(JToken testCase)
    {
        var root = FixtureRoot();
        var source = File.ReadAllBytes(Path.Combine(root, "src", "Sample.cs"));
        var file = Path.Combine(Path.GetTempPath(), "findSymbol-" + Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllBytes(file, source);
        try
        {
            var request = testCase["request"]!;
            var args = new JObject { ["file"] = file, ["name"] = request.Value<string>("name") };
            if (request["line"] is not null) args["line"] = request["line"];
            if (request["column"] is not null) args["column"] = request["column"];

            var actions = new IdeActions(null!);
            var reply = JToken.FromObject(await actions.TryInvokeAsync("findSymbol", args)!);

            var expect = testCase["expect"]!;
            Assert.Equal(expect.Value<string>("status"), reply.Value<string>("status"));
            Assert.Equal(FileHashHex(source), reply.Value<string>("hash"));

            var wanted = (JArray)expect["declarations"]!;
            var got = (JArray)reply["declarations"]!;
            Assert.Equal(wanted.Count, got.Count);
            for (var i = 0; i < wanted.Count; i++)
            {
                Assert.Equal(wanted[i].Value<string>("kind"), got[i].Value<string>("kind"));
                Assert.Equal(wanted[i].Value<string>("containingType"), got[i].Value<string>("containingType"));
                Assert.Equal(wanted[i].Value<int>("line"), got[i].Value<int>("line"));
                Assert.Equal(wanted[i].Value<int>("column"), got[i].Value<int>("column"));
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string FileHashHex(byte[] bytes)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
    }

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
