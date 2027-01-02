using Newtonsoft.Json.Linq;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>
/// Builds the dirtyDocuments reply. The default leaves out a buffer over 2,000,000 characters (the code index relies on that).
/// includeLarge keeps every dirty buffer and adds the capability marker; the rename check requires the marker, so a bridge
/// that ignores includeLarge is refused. See conformance/protocol.md.
/// </summary>
public static class DirtyDocumentsReply
{
    public const int MaxTextChars = 2_000_000;
    public const string Capability = "dirtyDocuments/2";

    public static JObject Build(IEnumerable<(string File, string Text)> documents, bool includeLarge)
    {
        var list = new JArray();
        foreach (var (file, text) in documents)
        {
            if (includeLarge || text.Length <= MaxTextChars)
            {
                list.Add(new JObject { ["file"] = file, ["text"] = text });
            }
        }

        var reply = new JObject { ["documents"] = list };
        if (includeLarge)
        {
            reply["capability"] = Capability;
        }

        return reply;
    }
}
