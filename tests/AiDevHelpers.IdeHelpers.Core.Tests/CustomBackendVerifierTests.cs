using AiDevHelpers.IdeHelpers.Core;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Core.Tests;

public sealed class CustomBackendVerifierTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "verify-" + Guid.NewGuid().ToString("N"));

    public CustomBackendVerifierTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static string Sha256Hex(byte[] data)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", string.Empty).ToLowerInvariant();
    }

    [Fact]
    public void MatchingHashPasses()
    {
        var path = Path.Combine(_dir, "tool.exe");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        var pinned = Sha256Hex(new byte[] { 1, 2, 3 });

        var result = CustomBackendVerifier.Verify(path, pinned);

        Assert.True(result.Ok, result.Error);
    }

    [Fact]
    public void ChangedFileIsRefused()
    {
        var path = Path.Combine(_dir, "tool.exe");
        File.WriteAllBytes(path, new byte[] { 9, 9, 9 });
        var pinned = Sha256Hex(new byte[] { 1, 2, 3 });

        var result = CustomBackendVerifier.Verify(path, pinned);

        Assert.False(result.Ok);
        Assert.Contains("does not match", result.Error);
    }

    [Fact]
    public void MissingFileIsRefused()
    {
        var result = CustomBackendVerifier.Verify(Path.Combine(_dir, "nope.exe"), new string('a', 64));

        Assert.False(result.Ok);
    }
}
