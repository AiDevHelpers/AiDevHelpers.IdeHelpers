using AiDevHelpers.IdeHelpers.Engines;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AiDevHelpers.IdeHelpers.Vs;

// The single-file edit engine behind the replaceInFile bridge action. It follows FileEditHelper's rules: a byte-exact backup
// before every write, the BOM kept, an atomic write, and a batch that stops at the first failing edit. It mirrors the VS Code
// bridge's fileEdit.ts, and the shared fixtures in conformance/ hold both to the same refusals.
public static class FileEditEngine
{
    public static class Encodings
    {
        public const string Utf8 = "utf8";
        public const string Utf16Le = "utf16le";
        public const string Utf16Be = "utf16be";
    }

    public readonly record struct BomInfo(string Encoding, int BomLength);

    public readonly record struct Edit(string OldText, string NewText, int Occurrence);

    public readonly record struct ApplyResult(string Text, int Matches);

    public readonly record struct ReplaceResult(bool Applied, string File, int Matches, int LinesChanged, string? BackupPath);

    // Reads the byte order mark. No BOM means UTF-8.
    public static BomInfo DetectBom(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return new BomInfo(Encodings.Utf8, 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return new BomInfo(Encodings.Utf16Le, 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return new BomInfo(Encodings.Utf16Be, 2);
        }

        return new BomInfo(Encodings.Utf8, 0);
    }

    // Applies the edits in order. Each edit needs at least one match. occurrence 0 replaces every match, N replaces only the Nth.
    public static ApplyResult ApplyEdits(string text, IReadOnlyList<Edit> edits)
    {
        var current = text;
        var total = 0;
        foreach (var edit in edits)
        {
            if (string.IsNullOrEmpty(edit.OldText))
            {
                throw new InvalidOperationException(Strings.Get("FileEditEmptyOldText"));
            }

            var positions = new List<int>();
            for (var from = 0; ;)
            {
                var at = current.IndexOf(edit.OldText, from, StringComparison.Ordinal);
                if (at < 0)
                {
                    break;
                }

                positions.Add(at);
                from = at + edit.OldText.Length;
            }

            if (positions.Count == 0)
            {
                throw new InvalidOperationException(Strings.Format("FileEditNoMatch", edit.OldText));
            }

            total += positions.Count;
            var chosen = edit.Occurrence == 0
                ? positions
                : edit.Occurrence <= positions.Count
                    ? new List<int> { positions[edit.Occurrence - 1] }
                    : new List<int>();
            if (chosen.Count == 0)
            {
                throw new InvalidOperationException(Strings.Format("FileEditOccurrenceMissing", positions.Count, edit.Occurrence));
            }

            // Replace from the end so earlier positions stay valid.
            for (var i = chosen.Count - 1; i >= 0; i--)
            {
                var at = chosen[i];
                current = current.Substring(0, at) + edit.NewText + current.Substring(at + edit.OldText.Length);
            }
        }

        return new ApplyResult(current, total);
    }

    // Plans or applies one file's edits. A plan writes nothing. An apply writes a byte-exact backup first, then the new text atomically.
    public static ReplaceResult Replace(string root, string file, IReadOnlyList<Edit> edits, bool confirm)
    {
        var resolvedRoot = Path.GetFullPath(root);
        var target = Path.GetFullPath(Path.Combine(resolvedRoot, file));
        if (!IsInside(resolvedRoot, target))
        {
            throw new InvalidOperationException(Strings.Format("FileEditOutsideRoot", file));
        }

        var relative = RelativeTo(resolvedRoot, target);
        RefuseLinks(resolvedRoot, target, relative);
        if (!File.Exists(target))
        {
            throw new InvalidOperationException(Strings.Format("FileEditNotFound", relative));
        }

        var original = File.ReadAllBytes(target);
        var bom = DetectBom(original);
        var body = original.Skip(bom.BomLength).ToArray();
        var decoded = Decode(body, bom.Encoding);
        var result = ApplyEdits(decoded, edits);

        if (!confirm)
        {
            return new ReplaceResult(false, relative, result.Matches, 0, null);
        }

        var backupPath = WriteWithBackup(resolvedRoot, target, relative, original, bom, result.Text);

        return new ReplaceResult(true, relative, result.Matches, CountChangedLines(decoded, result.Text), backupPath);
    }

    // Regex replace over one file, for the multi-file replace. Same backup, BOM and atomic write as Replace. A linked file
    // outside the root is backed up under the root by its name.
    public static void ReplaceRegex(string root, string target, System.Text.RegularExpressions.Regex regex, string replacement)
    {
        var resolvedRoot = Path.GetFullPath(root);
        var fullTarget = Path.GetFullPath(target);
        var relative = IsInside(resolvedRoot, fullTarget) ? RelativeTo(resolvedRoot, fullTarget) : Path.GetFileName(fullTarget);
        var original = File.ReadAllBytes(fullTarget);
        var bom = DetectBom(original);
        var decoded = Decode(original.Skip(bom.BomLength).ToArray(), bom.Encoding);
        var (input, crlf) = ForMatching(decoded, regex);
        var output = regex.Replace(input, replacement);
        if (crlf)
        {
            output = output.Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        WriteWithBackup(resolvedRoot, fullTarget, relative, original, bom, output);
    }

    // The number of replacements ReplaceRegex would make. Throws, as it does, for a file that is not text.
    public static int CountMatches(string file, System.Text.RegularExpressions.Regex regex)
    {
        var original = File.ReadAllBytes(file);
        var bom = DetectBom(original);
        var body = original.Skip(bom.BomLength).ToArray();

        // A file with no match needs no verdict on whether it can be rewritten.
        var count = regex.Matches(ForMatching(DecodeForReading(body, bom.Encoding), regex).Input).Count;
        if (count > 0)
        {
            Decode(body, bom.Encoding);
        }

        return count;
    }

    // The lines on which a match starts, with their text. Reads any file, showing what it can of one that is not text.
    public static List<(int Line, string Text)> Search(string file, System.Text.RegularExpressions.Regex regex)
    {
        var original = File.ReadAllBytes(file);
        var bom = DetectBom(original);
        var input = ForMatching(DecodeForReading(original.Skip(bom.BomLength).ToArray(), bom.Encoding), regex).Input;
        var hits = new List<(int Line, string Text)>();
        var line = 1;
        var lineStart = 0;
        foreach (System.Text.RegularExpressions.Match match in regex.Matches(input))
        {
            for (var next = input.IndexOf('\n', lineStart); next >= 0 && next < match.Index; next = input.IndexOf('\n', lineStart))
            {
                line++;
                lineStart = next + 1;
            }

            if (hits.Count > 0 && hits[hits.Count - 1].Line == line)
            {
                continue;
            }

            var end = input.IndexOf('\n', lineStart);
            hits.Add((line, input.Substring(lineStart, (end < 0 ? input.Length : end) - lineStart).TrimEnd('\r')));
        }

        return hits;
    }

    // Gives a file that uses only CRLF one kind of line end while matching, so that "$" sits before it. A pattern that names
    // the carriage return is matched against the text as it is.
    private static (string Input, bool Crlf) ForMatching(string text, System.Text.RegularExpressions.Regex regex)
    {
        var pattern = regex.ToString();
        var crlf = text.Contains("\r\n") && text.Replace("\r\n", "").IndexOf('\n') < 0
            && !pattern.Contains("\\r") && pattern.IndexOf('\r') < 0;
        return (crlf ? text.Replace("\r\n", "\n") : text, crlf);
    }

    // Gives a file with mixed line endings one style: CRLF when at least half are CRLF, else LF. A file that is not UTF-8 is
    // left alone, since rewriting it would lose characters.
    public static void NormalizeLineEndings(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bom = DetectBom(bytes);
        string text;
        try
        {
            text = Decode(bytes.Skip(bom.BomLength).ToArray(), bom.Encoding);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var crlf = 0;
        var lf = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n')
            {
                continue;
            }

            if (i > 0 && text[i - 1] == '\r')
            {
                crlf++;
            }
            else
            {
                lf++;
            }
        }

        if (crlf == 0 || lf == 0)
        {
            return; // already one style (or no line breaks)
        }

        var normalized = text.Replace("\r\n", "\n");
        if (crlf >= lf)
        {
            normalized = normalized.Replace("\n", "\r\n");
        }

        File.WriteAllBytes(path, bytes.Take(bom.BomLength).Concat(Encode(normalized, bom.Encoding)).ToArray());
    }

    // Writes a byte-exact backup, then swaps the new text in atomically, keeping the BOM. Returns the backup path.
    private static string WriteWithBackup(string root, string target, string relative, byte[] original, BomInfo bom, string text)
    {
        var backupDir = Path.Combine(root, ".aidevhelpers", "backups");
        Directory.CreateDirectory(backupDir);
        var backupPath = Path.Combine(backupDir, BackupName(relative));
        File.WriteAllBytes(backupPath, original);
        PruneBackups(backupDir, relative);

        var prefix = original.Take(bom.BomLength).ToArray();
        var temp = target + "." + RandomHex(4) + ".tmp";
        File.WriteAllBytes(temp, prefix.Concat(Encode(text, bom.Encoding)).ToArray());
        // The target exists (it was just read), so File.Replace swaps the new file in atomically, as .NET Framework has no overwrite flag on Move.
        ReplaceWithRetry(temp, target);
        return backupPath;
    }

    // A scanner or indexer can hold a file for a moment, which makes the swap fail. Retry briefly, then give up and
    // leave no temp file behind.
    private static void ReplaceWithRetry(string temp, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Replace(temp, target, null);
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                System.Threading.Thread.Sleep(50);
            }
            catch (Exception)
            {
                // Any other failure, such as a read-only target, must not leave the temp file behind.
                TryDelete(temp);
                throw;
            }
        }
    }

    // Strict: bytes that do not decode would come back as U+FFFD when written, and a NUL marks a binary file.
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // Keeps the newest backups of one file and deletes the rest. A backup is named stamp_random_safe, so the safe name is the
    // part after a fixed-length prefix; matching on that, not on a suffix, keeps another file's backups out of reach.
    private const int BackupsKeptPerFile = 20;

    private static readonly int BackupPrefixLength = "yyyyMMdd_HHmmss_fff".Length + 1 + 6 + 1;

    private static void PruneBackups(string backupDir, string relative)
    {
        var safe = SafeBackupName(relative);
        var mine = Directory.GetFiles(backupDir)
            .Where(f => Path.GetFileName(f) is var n && n.Length > BackupPrefixLength && n.Substring(BackupPrefixLength) == safe)
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToList();
        foreach (var old in mine.Take(Math.Max(0, mine.Count - BackupsKeptPerFile)))
        {
            TryDelete(old);
        }
    }

    private static string Decode(byte[] body, string encoding)
    {
        Encoding strict = encoding switch
        {
            Encodings.Utf16Le => new UnicodeEncoding(false, false, true),
            Encodings.Utf16Be => new UnicodeEncoding(true, false, true),
            _ => new UTF8Encoding(false, true),
        };
        try
        {
            var text = strict.GetString(body);
            return text.IndexOf('\0') < 0 ? text : throw new InvalidOperationException(Strings.Get("FileEditNotText"));
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidOperationException(Strings.Get("FileEditNotText"), ex);
        }
    }

    private static string DecodeForReading(byte[] body, string encoding) => encoding switch
    {
        Encodings.Utf16Le => Encoding.Unicode.GetString(body),
        Encodings.Utf16Be => Encoding.BigEndianUnicode.GetString(body),
        _ => new UTF8Encoding(false).GetString(body),
    };

    private static byte[] Encode(string text, string encoding) => encoding switch
    {
        Encodings.Utf16Le => Encoding.Unicode.GetBytes(text),
        Encodings.Utf16Be => Encoding.BigEndianUnicode.GetBytes(text),
        _ => new UTF8Encoding(false).GetBytes(text),
    };

    // True when target is root or inside it, comparing full paths.
    private static bool IsInside(string root, string target)
    {
        var rel = RelativeTo(root, target);
        return rel == "." || (!rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel));
    }

    // Path.GetRelativePath is not in .NET Framework. target is assumed to be a full path; the result is "." for the root itself.
    private static string RelativeTo(string root, string target)
    {
        var trimmedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(trimmedRoot, target, StringComparison.OrdinalIgnoreCase))
        {
            return ".";
        }

        var prefix = trimmedRoot + Path.DirectorySeparatorChar;
        return target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? target.Substring(prefix.Length)
            : "..";
    }

    private static string RandomHex(int bytes) => Guid.NewGuid().ToString("N").Substring(0, bytes * 2);

    // A reparse point (symlink or junction) on the way to the file, including the file itself, refuses the edit.
    private static void RefuseLinks(string root, string target, string relative)
    {
        for (var current = target; current != null && IsInside(root, current) && current != root; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(Strings.Format("FileEditLink", relative));
            }
        }
    }

    private static string BackupName(string relative)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", System.Globalization.CultureInfo.InvariantCulture);
        return $"{stamp}_{RandomHex(3)}_{SafeBackupName(relative)}";
    }

    private static string SafeBackupName(string relative) =>
        string.Concat(relative.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar ? '_' : c));

    private static int CountChangedLines(string before, string after)
    {
        var a = before.Split('\n');
        var b = after.Split('\n');
        var changed = Math.Abs(a.Length - b.Length);
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] != b[i])
            {
                changed++;
            }
        }

        return changed;
    }
}
