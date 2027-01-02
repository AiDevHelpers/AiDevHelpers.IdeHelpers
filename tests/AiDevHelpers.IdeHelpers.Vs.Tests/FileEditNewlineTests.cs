using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

// Newline-aware matching and writing for the VS bridge's replaceInFile. The shared cases are in conformance/newline-cases.json, the
// same file the Core and VS Code tests load; a missing file or a file with no cases fails here.
public sealed class FileEditNewlineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fe-newline-" + Guid.NewGuid().ToString("N"));

    public FileEditNewlineTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string SharedCasesPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            foreach (var candidate in new[]
            {
                Path.Combine(dir.FullName, "conformance", "newline-cases.json"),
                Path.Combine(dir.FullName, "external", "IdeHelpers", "conformance", "newline-cases.json"),
            })
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException("newline-cases.json was not found; the shared cases are required.");
    }

    public static IEnumerable<object[]> SharedCases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SharedCasesPath()));
        var cases = doc.RootElement.GetProperty("cases").EnumerateArray().ToList();
        Assert.NotEmpty(cases);
        foreach (var c in cases)
        {
            yield return new object[] { c.GetProperty("name").GetString()! };
        }
    }

    [Theory]
    [MemberData(nameof(SharedCases))]
    public void Shared_case(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SharedCasesPath()));
        var c = doc.RootElement.GetProperty("cases").EnumerateArray().First(x => x.GetProperty("name").GetString() == name);
        var input = FromHex(c.GetProperty("inputHex").GetString()!);
        var edits = c.GetProperty("edits").EnumerateArray()
            .Select(e => new FileEditEngine.Edit(
                e.GetProperty("oldText").GetString()!,
                e.GetProperty("newText").GetString()!,
                e.TryGetProperty("occurrence", out var occ) ? occ.GetInt32() : 0))
            .ToList();
        var expect = c.GetProperty("expect");
        var file = Path.Combine(_root, "case.txt");
        File.WriteAllBytes(file, input);

        if (expect.TryGetProperty("refused", out var refused) && refused.GetBoolean())
        {
            Assert.ThrowsAny<Exception>(() => FileEditEngine.Replace(_root, "case.txt", edits, confirm: true));
            Assert.Equal(input, File.ReadAllBytes(file));
            return;
        }

        var planned = FileEditEngine.Replace(_root, "case.txt", edits, confirm: false);
        Assert.Equal(expect.GetProperty("matches").GetInt32(), planned.Matches);
        Assert.Equal(input, File.ReadAllBytes(file));

        FileEditEngine.Replace(_root, "case.txt", edits, confirm: true);
        Assert.Equal(expect.GetProperty("hex").GetString(), ToHex(File.ReadAllBytes(file)));
    }

    private static byte[] FromHex(string hex)
    {
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        }

        return bytes;
    }

    private static string ToHex(byte[] bytes) => string.Concat(bytes.Select(b => b.ToString("x2")));

    [Fact]
    public void Utf16_be_linesChanged_is_exact()
    {
        var file = Path.Combine(_root, "be.txt");
        var text = "hi there\nline two";
        File.WriteAllBytes(file, new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray());

        var r = FileEditEngine.Replace(_root, "be.txt", new[] { new FileEditEngine.Edit("there", "you", 0) }, confirm: true);

        Assert.True(r.Applied);
        Assert.Equal(1, r.LinesChanged);
        Assert.Equal(new byte[] { 0xFE, 0xFF }, File.ReadAllBytes(file).Take(2).ToArray());
        Assert.Equal("hi you\nline two", Encoding.BigEndianUnicode.GetString(File.ReadAllBytes(file).Skip(2).ToArray()));
    }

    [Fact]
    public void Lone_carriage_return_is_refused_and_the_file_is_unchanged()
    {
        var file = Path.Combine(_root, "cr.txt");
        var bytes = Encoding.UTF8.GetBytes("a\rb");
        File.WriteAllBytes(file, bytes);

        Assert.Throws<InvalidOperationException>(() =>
            FileEditEngine.Replace(_root, "cr.txt", new[] { new FileEditEngine.Edit("a", "z", 0) }, confirm: true));
        Assert.Equal(bytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void Utf32_is_refused_by_its_byte_order_mark()
    {
        var file = Path.Combine(_root, "u32.txt");
        var bytes = new byte[] { 0xFF, 0xFE, 0x00, 0x00, 0x61, 0x00, 0x00, 0x00 };
        File.WriteAllBytes(file, bytes);

        Assert.Throws<InvalidOperationException>(() =>
            FileEditEngine.Replace(_root, "u32.txt", new[] { new FileEditEngine.Edit("a", "b", 0) }, confirm: true));
        Assert.Equal(bytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void Dry_run_and_apply_agree_on_the_match_count()
    {
        var file = Path.Combine(_root, "agree.txt");
        File.WriteAllBytes(file, Encoding.UTF8.GetBytes("x\r\ny\nx\r\n"));
        var edits = new[] { new FileEditEngine.Edit("x", "q", 0) };

        var plan = FileEditEngine.Replace(_root, "agree.txt", edits, confirm: false);
        var apply = FileEditEngine.Replace(_root, "agree.txt", edits, confirm: true);

        Assert.False(plan.Applied);
        Assert.Equal(2, plan.Matches);
        Assert.True(apply.Applied);
        Assert.Equal("q\r\ny\nq\r\n", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public void Insert_after_a_mixed_anchor_keeps_the_anchor_bytes()
    {
        var file = Path.Combine(_root, "ins-after.txt");
        File.WriteAllBytes(file, Encoding.UTF8.GetBytes("a\r\nb\nc\r\n"));

        FileEditEngine.Replace(_root, "ins-after.txt", new[] { new FileEditEngine.Edit("a\nb\nc", "x\ny", 0, "after") }, confirm: true);

        Assert.Equal("a\r\nb\ncx\r\ny\r\n", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public void Insert_before_takes_the_anchor_region_ending()
    {
        var file = Path.Combine(_root, "ins-before.txt");
        File.WriteAllBytes(file, Encoding.UTF8.GetBytes("a\r\nb\r\n"));

        FileEditEngine.Replace(_root, "ins-before.txt", new[] { new FileEditEngine.Edit("b", "x\ny", 0, "before") }, confirm: true);

        Assert.Equal("a\r\nx\r\nyb\r\n", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public void Insert_with_an_unknown_position_is_refused()
    {
        var file = Path.Combine(_root, "ins-bad.txt");
        File.WriteAllBytes(file, Encoding.UTF8.GetBytes("abc"));

        Assert.Throws<ArgumentException>(() =>
            FileEditEngine.Replace(_root, "ins-bad.txt", new[] { new FileEditEngine.Edit("b", "x", 0, "middle") }, confirm: true));
        Assert.Equal("abc", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }
}
