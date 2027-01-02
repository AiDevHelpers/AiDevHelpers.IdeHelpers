using AiDevHelpers.IdeHelpers.Engines;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Engines.Tests;

public class DirtyDocumentsReplyTests
{
    [Fact]
    public void Default_reply_leaves_out_a_buffer_over_the_cap_and_has_no_capability()
    {
        var big = new string('x', 2_000_001);
        var reply = DirtyDocumentsReply.Build(new[] { ("F:/a.cs", "class A {}"), ("F:/big.cs", big) }, includeLarge: false);

        Assert.Null(reply["capability"]);
        var documents = (JArray)reply["documents"]!;
        Assert.Single(documents);
        Assert.Equal("F:/a.cs", documents[0].Value<string>("file"));
    }

    [Fact]
    public void Include_large_keeps_a_buffer_over_the_cap_and_sets_the_capability_marker()
    {
        var big = new string('x', 2_000_001);
        var reply = DirtyDocumentsReply.Build(new[] { ("F:/big.cs", big) }, includeLarge: true);

        Assert.Equal("dirtyDocuments/2", reply.Value<string>("capability"));
        var documents = (JArray)reply["documents"]!;
        Assert.Single(documents);
        Assert.Equal(big.Length, documents[0].Value<string>("text")!.Length);
    }

    [Fact]
    public void Buffer_exactly_at_the_cap_is_kept_by_default()
    {
        var atCap = new string('x', 2_000_000);
        var reply = DirtyDocumentsReply.Build(new[] { ("F:/edge.cs", atCap) }, includeLarge: false);

        Assert.Single((JArray)reply["documents"]!);
    }
}
