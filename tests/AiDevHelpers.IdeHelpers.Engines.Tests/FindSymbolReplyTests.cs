using System.Security.Cryptography;
using System.Text;
using AiDevHelpers.IdeHelpers.Engines;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Engines.Tests;

public class FindSymbolReplyTests
{
    private const string Body = "class Widget\n{\n    void Spin() { }\n}\n";

    private static string Sha256Hex(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
    }

    [Fact]
    public void Reply_carries_the_capability_marker_and_found_status()
    {
        var reply = FindSymbolReply.Build(Encoding.UTF8.GetBytes(Body), "Spin", 3, null, null, null);

        Assert.Equal("findSymbol/1", reply.Value<string>("capability"));
        Assert.Equal("found", reply.Value<string>("status"));
        Assert.Equal(3, ((JArray)reply["declarations"]!)[0].Value<int>("line"));
    }

    [Fact]
    public void Hash_is_the_sha256_of_the_raw_bytes_including_a_utf8_byte_order_mark()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Body)).ToArray();

        var reply = FindSymbolReply.Build(bytes, "Spin", null, null, null, null);

        Assert.Equal(Sha256Hex(bytes), reply.Value<string>("hash"));
        Assert.Equal("found", reply.Value<string>("status"));
    }

    [Fact]
    public void Utf16_little_endian_file_is_decoded_and_hashed_over_its_raw_bytes()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Body)).ToArray();

        var reply = FindSymbolReply.Build(bytes, "Spin", null, null, null, null);

        Assert.Equal(Sha256Hex(bytes), reply.Value<string>("hash"));
        Assert.Equal(3, ((JArray)reply["declarations"]!)[0].Value<int>("line"));
    }

    [Fact]
    public void Utf16_big_endian_file_is_decoded_and_hashed_over_its_raw_bytes()
    {
        var bytes = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(Body)).ToArray();

        var reply = FindSymbolReply.Build(bytes, "Spin", null, null, null, null);

        Assert.Equal(Sha256Hex(bytes), reply.Value<string>("hash"));
        Assert.Equal(3, ((JArray)reply["declarations"]!)[0].Value<int>("line"));
    }

    [Fact]
    public void Crlf_file_keeps_the_same_line_numbers_and_a_hash_over_its_crlf_bytes()
    {
        var crlf = Encoding.UTF8.GetBytes(Body.Replace("\n", "\r\n"));

        var reply = FindSymbolReply.Build(crlf, "Spin", null, null, null, null);

        Assert.Equal(Sha256Hex(crlf), reply.Value<string>("hash"));
        Assert.Equal(3, ((JArray)reply["declarations"]!)[0].Value<int>("line"));
    }

    [Fact]
    public void A_refused_lookup_still_returns_the_hash_so_the_caller_can_see_what_was_read()
    {
        var bytes = Encoding.UTF8.GetBytes(Body);

        var reply = FindSymbolReply.Build(bytes, "Missing", null, null, null, null);

        Assert.Equal("notFound", reply.Value<string>("status"));
        Assert.Equal(Sha256Hex(bytes), reply.Value<string>("hash"));
    }
}
