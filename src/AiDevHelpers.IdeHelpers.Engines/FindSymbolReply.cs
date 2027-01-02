using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>
/// Builds the findSymbol reply shared by the bridges (conformance/protocol.md). The hash is SHA-256 over the raw file
/// bytes, so it describes exactly what was read; the text is decoded from those same bytes, so the positions match them.
/// A refused lookup still carries the hash.
/// </summary>
public static class FindSymbolReply
{
    public const string Capability = "findSymbol/1";

    /// <summary>The lookup timeout the bridges apply (plan 2, unit 2).</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public static JObject Build(byte[] fileBytes, string name, int? line, int? column, string? kind, string? containingType, CancellationToken cancellation = default)
    {
        string hash;
        using (var sha = SHA256.Create())
        {
            hash = BitConverter.ToString(sha.ComputeHash(fileBytes)).Replace("-", string.Empty).ToLowerInvariant();
        }
        var text = Decode(fileBytes);
        var result = FindSymbolEngine.Find(text, name, line, column, kind, containingType, cancellation);

        return new JObject
        {
            ["status"] = StatusName(result.Status),
            ["capability"] = Capability,
            ["hash"] = hash,
            ["declarations"] = new JArray(result.Declarations.Select(d => new JObject
            {
                ["kind"] = d.Kind,
                ["containingType"] = d.ContainingType,
                ["name"] = d.Name,
                ["line"] = d.Line,
                ["column"] = d.Column,
                ["startLine"] = d.StartLine,
                ["startColumn"] = d.StartColumn,
                ["endLine"] = d.EndLine,
                ["endColumn"] = d.EndColumn,
            })),
        };
    }

    /// <summary>SHA-256 of the bytes as lowercase hex. Portable to net48, which lacks <c>SHA256.HashData</c>.</summary>
    public static string Sha256Hex(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
    }

    // A byte order mark selects its encoding; without one, UTF-8 is assumed. Invalid UTF-8 throws rather than guessing.
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, start, bytes.Length - start);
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
}
