using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public sealed class ReplaceRegexTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "replace-regex-" + Guid.NewGuid().ToString("N"));

    public ReplaceRegexTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static byte[] Bytes(Encoding encoding, string text) => encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();

    [Theory]
    [InlineData("utf8-bom")]
    [InlineData("utf8")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    public void Encoding_and_bom_are_kept_and_the_original_is_backed_up(string name)
    {
        Encoding encoding = name switch
        {
            "utf8-bom" => new UTF8Encoding(true),
            "utf16le" => new UnicodeEncoding(false, true),
            "utf16be" => new UnicodeEncoding(true, true),
            _ => new UTF8Encoding(false),
        };
        var path = Path.Combine(_root, "a.cs");
        var original = Bytes(encoding, "one é\r\ntwo\n");
        File.WriteAllBytes(path, original);

        FileEditEngine.ReplaceRegex(_root, path, new Regex("two"), "three");

        Assert.Equal(Bytes(encoding, "one é\r\nthree\n"), File.ReadAllBytes(path));
        var backup = Assert.Single(Directory.GetFiles(Path.Combine(_root, ".aidevhelpers", "backups")));
        Assert.Equal(original, File.ReadAllBytes(backup));
    }

    [Fact]
    public async System.Threading.Tasks.Task A_briefly_locked_file_is_still_replaced()
    {
        var path = Path.Combine(_root, "a.cs");
        File.WriteAllText(path, "two");
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = System.Threading.Tasks.Task.Run(async () =>
        {
            await System.Threading.Tasks.Task.Delay(150);
            held.Dispose();
        });

        FileEditEngine.ReplaceRegex(_root, path, new Regex("two"), "three");
        await release;

        Assert.Equal("three", File.ReadAllText(path));
    }

    [Fact]
    public void A_file_outside_the_root_is_backed_up_under_the_root()
    {
        var root = Path.Combine(_root, "solution");
        Directory.CreateDirectory(root);
        var path = Path.Combine(_root, "linked.cs");
        File.WriteAllText(path, "two");

        FileEditEngine.ReplaceRegex(root, path, new Regex("two"), "three");

        Assert.Equal("three", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(Path.Combine(root, ".aidevhelpers", "backups")));
    }
}
