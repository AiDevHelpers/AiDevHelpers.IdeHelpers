using System;
using System.IO;
using AiDevHelpers.IdeHelpers.Core;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Core.Tests;

public sealed class SolutionMatchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solmatch-" + Guid.NewGuid().ToString("N"));

    public SolutionMatchTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void A_solution_file_path_matches_itself()
    {
        var sln = Path.Combine(_root, "App.sln");
        File.WriteAllText(sln, "");

        Assert.True(SolutionMatch.Matches(sln, sln));
    }

    [Fact]
    public void A_folder_instance_path_matches_the_solution_in_that_folder()
    {
        var sln = Path.Combine(_root, "App.slnx");
        File.WriteAllText(sln, "");

        Assert.True(SolutionMatch.Matches(_root, sln));
    }

    [Fact]
    public void A_folder_instance_path_does_not_match_a_solution_in_another_folder()
    {
        var other = Path.Combine(_root, "other");
        Directory.CreateDirectory(other);
        var sln = Path.Combine(other, "App.sln");
        File.WriteAllText(sln, "");

        Assert.False(SolutionMatch.Matches(_root, sln));
    }

    [Fact]
    public void A_missing_or_empty_instance_path_never_matches()
    {
        var sln = Path.Combine(_root, "App.sln");
        File.WriteAllText(sln, "");

        Assert.False(SolutionMatch.Matches(null, sln));
        Assert.False(SolutionMatch.Matches("", sln));
        Assert.False(SolutionMatch.Matches(Path.Combine(_root, "Gone"), sln));
    }

    [Fact]
    public void Folder_match_is_case_insensitive()
    {
        var sln = Path.Combine(_root, "App.sln");
        File.WriteAllText(sln, "");

        Assert.True(SolutionMatch.Matches(_root.ToUpperInvariant(), sln));
    }
}
