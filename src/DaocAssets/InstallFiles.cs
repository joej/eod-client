// SPDX-License-Identifier: GPL-3.0-or-later
//
// The converter's file reads, so a run can record what it opens (the file-usage audit, `mpk usage`). With DAOC_FILE_LOG
// set, each distinct file read and archive member extracted is written as "path<TAB>member" (member empty for a loose file
// or an archive's directory) to "<DAOC_FILE_LOG>.<process id>": one file per process, since a parallel make's processes
// appending to one file interleaved their lines. The patch files went unnoticed because the audits only looked at what
// the converter already read; this records what it never opens.

using System.Text;

namespace DaocAssets;

/// <summary>File reads that a conversion run can log (DAOC_FILE_LOG); otherwise plain <see cref="File"/> calls.</summary>
public static class InstallFiles
{
    private static readonly string? LogPath = Environment.GetEnvironmentVariable("DAOC_FILE_LOG");
    private static readonly object Gate = new();
    private static readonly HashSet<string> Seen = [];
    private static StreamWriter? _log;

    /// <summary>Records that <paramref name="path"/> (or its archive member <paramref name="member"/>) was read.</summary>
    public static void Note(string path, string? member = null)
    {
        if (LogPath is null)
            return;
        string line = $"{Path.GetFullPath(path)}\t{member}\n";
        lock (Gate)
        {
            if (!Seen.Add(line))
                return;
            _log ??= new StreamWriter($"{LogPath}.{Environment.ProcessId}", append: true, new UTF8Encoding(false)) { AutoFlush = true };
            _log.Write(line);
        }
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <summary>Windows-1252, the install's text encoding (0x96 is an en dash, not Latin-1's control character).</summary>
    public static Encoding Windows1252 { get; } = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    /// <summary>
    /// Text that may be either ours (UTF-8) or copied from the install (Windows-1252): valid UTF-8 is read as UTF-8 (a
    /// byte-order mark dropped), anything else as Windows-1252. Pure ASCII reads the same either way.
    /// </summary>
    public static string DecodeText(byte[] bytes)
    {
        try
        {
            string text = StrictUtf8.GetString(bytes);
            return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            return Windows1252.GetString(bytes);
        }
    }

    public static byte[] ReadAllBytes(string path) { Note(path); return File.ReadAllBytes(path); }
    public static string ReadAllText(string path) { Note(path); return File.ReadAllText(path); }
    public static string ReadAllText(string path, Encoding encoding) { Note(path); return File.ReadAllText(path, encoding); }
    public static string[] ReadAllLines(string path) { Note(path); return File.ReadAllLines(path); }
    public static string[] ReadAllLines(string path, Encoding encoding) { Note(path); return File.ReadAllLines(path, encoding); }
    public static IEnumerable<string> ReadLines(string path) { Note(path); return File.ReadLines(path); }
    public static void Copy(string from, string to, bool overwrite) { Note(from); File.Copy(from, to, overwrite); }
}
