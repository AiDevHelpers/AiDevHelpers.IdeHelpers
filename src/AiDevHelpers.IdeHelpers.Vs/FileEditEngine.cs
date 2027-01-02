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
        public const string Utf32Le = "utf32le";
        public const string Utf32Be = "utf32be";
    }

    public readonly record struct BomInfo(string Encoding, int BomLength);

    // Insert is null for a replace. "before" or "after" makes the edit an insert: NewText is the content added at the start or end of
    // the matched anchor (OldText), and the anchor's own bytes are never rewritten. An insert uses occurrence N, or the first match.
    public readonly record struct Edit(string OldText, string NewText, int Occurrence, string? Insert = null);

    public readonly record struct ApplyResult(string Text, int Matches);

    public readonly record struct ReplaceResult(bool Applied, string File, int Matches, int LinesChanged, string? BackupPath);

    // Reads the byte order mark. No BOM means UTF-8. UTF-32 marks are read so they can be refused by name.
    public static BomInfo DetectBom(byte[] bytes)
    {
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
        {
            return new BomInfo(Encodings.Utf32Le, 4);
        }

        if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xFE && bytes[3] == 0xFF)
        {
            return new BomInfo(Encodings.Utf32Be, 4);
        }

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
    // Matching and writing follow the newline rules in the comment above FindAll: the same as FileEditHelper's engine.
    public static ApplyResult ApplyEdits(string text, IReadOnlyList<Edit> edits)
    {
        var majority = MajorityEnding(text);
        var current = text;
        var total = 0;
        foreach (var edit in edits)
        {
            if (string.IsNullOrEmpty(edit.OldText))
            {
                throw new InvalidOperationException(Strings.Get("FileEditEmptyOldText"));
            }

            var found = FindAll(current, edit.OldText);
            if (found.Count == 0)
            {
                throw new InvalidOperationException(Strings.Format("FileEditNoMatch", edit.OldText));
            }

            total += found.Count;
            if (edit.Insert is not null)
            {
                if (edit.Insert != "before" && edit.Insert != "after")
                {
                    throw new ArgumentException(Strings.Format("FileEditBadInsert", edit.Insert));
                }

                var anchorNumber = edit.Occurrence > 0 ? edit.Occurrence : 1;
                if (anchorNumber > found.Count)
                {
                    throw new InvalidOperationException(Strings.Format("FileEditOccurrenceMissing", found.Count, anchorNumber));
                }

                var anchor = found[anchorNumber - 1];
                var content = FoldEditText(edit.NewText).Replace("\n", EndingFor(current, anchor, majority));
                var at = edit.Insert == "before" ? anchor.Start : anchor.Start + anchor.Length;
                current = current.Substring(0, at) + content + current.Substring(at);
                continue;
            }

            var chosen = edit.Occurrence == 0
                ? found
                : edit.Occurrence <= found.Count
                    ? new List<Span> { found[edit.Occurrence - 1] }
                    : new List<Span>();
            if (chosen.Count == 0)
            {
                throw new InvalidOperationException(Strings.Format("FileEditOccurrenceMissing", found.Count, edit.Occurrence));
            }

            var before = current;
            var replacement = FoldEditText(edit.NewText);
            current = Splice(before, chosen, span => replacement.Replace("\n", EndingFor(before, span, majority)));
        }

        return new ApplyResult(current, total);
    }

    // Newline rules. Matching runs over normalized text in which each CRLF is one LF, so an LF in an edit matches a CRLF in the
    // file. A match never begins inside a CRLF pair: an edit that starts with an LF does not match the LF of a CRLF. A bare CR in an
    // edit matches nothing, because a file with a lone CR is refused before it is matched. Matches do not overlap.
    private readonly record struct Span(int Start, int Length);

    // Each CRLF in the text becomes one LF. Map[i] is the original index of normalized character i; the last entry is the length.
    private static (string Text, int[] Map) Normalize(string original)
    {
        var sb = new StringBuilder(original.Length);
        var map = new List<int>(original.Length + 1);
        for (var i = 0; i < original.Length; i++)
        {
            if (original[i] == '\r' && i + 1 < original.Length && original[i + 1] == '\n')
            {
                sb.Append('\n');
                map.Add(i);
                i++;
                continue;
            }

            sb.Append(original[i]);
            map.Add(i);
        }

        map.Add(original.Length);
        return (sb.ToString(), map.ToArray());
    }

    private static string FoldEditText(string value) => value.Replace("\r\n", "\n");

    // Every non-overlapping match, left to right, as spans of the original text.
    private static List<Span> FindAll(string original, string oldText)
    {
        var spans = new List<Span>();
        var folded = FoldEditText(oldText);
        if (folded.Length == 0)
        {
            return spans;
        }

        var norm = Normalize(original);
        var idx = norm.Text.IndexOf(folded, 0, StringComparison.Ordinal);
        while (idx >= 0)
        {
            var start = norm.Map[idx];
            var insidePair = oldText[0] == '\n' && original[start] == '\r';
            if (!insidePair)
            {
                var end = norm.Map[idx + folded.Length];
                spans.Add(new Span(start, end - start));
            }

            idx = norm.Text.IndexOf(folded, idx + folded.Length, StringComparison.Ordinal);
        }

        return spans;
    }

    private static int CountCrlf(string text)
    {
        var count = 0;
        for (var i = 0; i + 1 < text.Length; i++)
        {
            if (text[i] == '\r' && text[i + 1] == '\n')
            {
                count++;
            }
        }

        return count;
    }

    private static int CountLf(string text)
    {
        var count = 0;
        foreach (var c in text)
        {
            if (c == '\n')
            {
                count++;
            }
        }

        return count;
    }

    // The file's own ending by majority: CRLF on a tie, LF when it has no line breaks.
    private static string MajorityEnding(string original)
    {
        var crlf = CountCrlf(original);
        var lf = CountLf(original) - crlf;
        if (crlf == 0 && lf == 0)
        {
            return "\n";
        }

        return crlf >= lf ? "\r\n" : "\n";
    }

    // The ending the written text takes for a matched region. A one-line region takes its line's terminator; a region on a last line
    // with no terminator takes the file's majority. A multi-line region takes its own ending when uniform, else the file's majority.
    private static string EndingFor(string original, Span span, string majority)
    {
        var regionEnd = span.Start + span.Length;
        var region = original.Substring(span.Start, span.Length);
        if (region.IndexOf('\n') < 0)
        {
            var next = original.IndexOf('\n', regionEnd);
            if (next < 0)
            {
                return majority;
            }

            return next > 0 && original[next - 1] == '\r' ? "\r\n" : "\n";
        }

        var crlf = CountCrlf(region);
        var lf = CountLf(region) - crlf;
        if (crlf > 0 && lf == 0)
        {
            return "\r\n";
        }

        if (lf > 0 && crlf == 0)
        {
            return "\n";
        }

        return majority;
    }

    private static string Splice(string text, List<Span> spans, Func<Span, string> replacement)
    {
        var sb = new StringBuilder(text.Length);
        var pos = 0;
        foreach (var span in spans)
        {
            sb.Append(text, pos, span.Start - pos);
            sb.Append(replacement(span));
            pos = span.Start + span.Length;
        }

        sb.Append(text, pos, text.Length - pos);
        return sb.ToString();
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

    // Removes a temp file, ignoring a file that is already gone or still locked.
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

    // Strict decode, the one refusal list shared with the VS Code bridge and Core: UTF-32, bytes that do not decode (they would come
    // back as U+FFFD), a NUL (a binary file), and a lone CR (not part of a CRLF). Each throws FileEditNotText.
    private static string Decode(byte[] body, string encoding)
    {
        if (encoding is Encodings.Utf32Le or Encodings.Utf32Be)
        {
            throw new InvalidOperationException(Strings.Get("FileEditNotText"));
        }

        Encoding strict = encoding switch
        {
            Encodings.Utf16Le => new UnicodeEncoding(false, false, true),
            Encodings.Utf16Be => new UnicodeEncoding(true, false, true),
            _ => new UTF8Encoding(false, true),
        };
        string text;
        try
        {
            text = strict.GetString(body);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or ArgumentException)
        {
            throw new InvalidOperationException(Strings.Get("FileEditNotText"), ex);
        }

        if (text.IndexOf('\0') >= 0 || HasLoneCr(text))
        {
            throw new InvalidOperationException(Strings.Get("FileEditNotText"));
        }

        return text;
    }

    private static bool HasLoneCr(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))
            {
                return true;
            }
        }

        return false;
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
