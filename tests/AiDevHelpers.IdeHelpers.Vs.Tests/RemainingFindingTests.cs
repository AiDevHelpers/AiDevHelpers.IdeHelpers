using System;
using System.IO;
using System.Linq;
using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public class RemainingFindingTests
{
    [Fact]
    public void Replace_onto_a_read_only_file_leaves_no_temp_file()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "a.txt");
            File.WriteAllText(file, "x\n");
            File.SetAttributes(file, FileAttributes.ReadOnly);

            Assert.ThrowsAny<UnauthorizedAccessException>(() => FileEditEngine.ReplaceRegex(folder, file, SearchPatterns.Build("x", true, false), "y"));

            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        }
        finally
        {
            File.SetAttributes(Path.Combine(folder, "a.txt"), FileAttributes.Normal);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Backups_of_one_file_are_pruned_to_the_newest_twenty()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "a.txt");
            var regex = SearchPatterns.Build("x", true, false);
            for (var i = 0; i < 25; i++)
            {
                File.WriteAllText(file, "x\n");
                FileEditEngine.ReplaceRegex(folder, file, regex, "x");
            }

            var backups = Directory.GetFiles(Path.Combine(folder, ".aidevhelpers", "backups"));
            Assert.True(backups.Length <= 20, $"{backups.Length} backups kept");
            Assert.All(backups, b => Assert.EndsWith("_a.txt", Path.GetFileName(b)));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Pruning_one_file_does_not_touch_a_file_whose_name_ends_the_same_way()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        try
        {
            var other = Path.Combine(folder, "sub", "a.txt");
            var file = Path.Combine(folder, "a.txt");
            File.WriteAllText(other, "x\n");
            FileEditEngine.ReplaceRegex(folder, other, SearchPatterns.Build("x", true, false), "x");
            for (var i = 0; i < 25; i++)
            {
                File.WriteAllText(file, "x\n");
                FileEditEngine.ReplaceRegex(folder, file, SearchPatterns.Build("x", true, false), "x");
            }

            var backups = Directory.GetFiles(Path.Combine(folder, ".aidevhelpers", "backups"));
            Assert.Contains(backups, b => Path.GetFileName(b).EndsWith("_sub_a.txt", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
