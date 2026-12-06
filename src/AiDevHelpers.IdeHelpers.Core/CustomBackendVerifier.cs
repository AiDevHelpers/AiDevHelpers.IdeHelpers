using System.Security.Cryptography;

namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>Result of checking a backend file against its pinned hash.</summary>
public sealed record CustomBackendVerifyResult(bool Ok, string? Error);

/// <summary>
/// Checks a backend .exe against its pinned SHA-256. Callers must run the same bytes they hashed: copy the file to a private
/// folder, verify the copy, and execute that copy, so the file cannot change between the check and the run.
/// </summary>
public static class CustomBackendVerifier
{
    /// <summary>Verifies a custom backend file against its pinned SHA-256 hash.</summary>
    public static CustomBackendVerifyResult Verify(string path, string pinnedSha256)
    {
        if (!File.Exists(path))
        {
            return new CustomBackendVerifyResult(false, $"The backend file was not found: {path}");
        }

        byte[] hash;
        using (var sha = SHA256.Create())
        {
            hash = sha.ComputeHash(File.ReadAllBytes(path));
        }

        var actual = BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        return string.Equals(actual, pinnedSha256.ToLowerInvariant(), StringComparison.Ordinal)
            ? new CustomBackendVerifyResult(true, null)
            : new CustomBackendVerifyResult(false, $"The file {path} does not match its pinned sha256.");
    }
}
