// SPDX-License-Identifier: GPL-3.0-or-later
//
// The creation screen's texts, read from the player's own install (make pregame copies them into the library's
// pregame/ folder): charman/summary.txt, a description per race and base class ("[BRIT-FIGH]", a title line, then the
// text), and pregame/realmdesc.txt, one per realm ("[ALBION]", then the text). Sections run to the next "[KEY]" line.
// The key's parts are the install's own codes for the race and the base class (RaceCodes, BaseClassCodes, read off
// the file's titles: mostly the first letters, but Saracen is SARE and the two realms' rogues differ).

namespace DaocAssets.Library;

public sealed class CreationText
{
    private readonly Dictionary<string, (string Title, string Body)> _sections;

    private CreationText(Dictionary<string, (string, string)> sections) => _sections = sections;

    public static readonly CreationText Empty = new(new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase));

    /// <summary>A race's code in summary.txt, by race id (OpenDAoC's eRace).</summary>
    public static readonly IReadOnlyDictionary<byte, string> RaceCodes = new Dictionary<byte, string>
    {
        [1] = "BRIT", [2] = "AVAL", [3] = "HIGH", [4] = "SARE", [5] = "NORS", [6] = "TROL", [7] = "DWAR", [8] = "KOBO",
        [9] = "CELT", [10] = "FIRB", [11] = "ELF", [12] = "LURI", [13] = "INCO", [14] = "VALK", [15] = "SYLV",
        [16] = "HALF", [17] = "FROS", [18] = "SHAR",
    };

    /// <summary>A base class's code in summary.txt, by class id (OpenDAoC's eCharacterClass): the Albion and Midgard
    /// rogues differ (ROGU, NROG), and a Disciple is ARAW.</summary>
    public static readonly IReadOnlyDictionary<byte, string> BaseClassCodes = new Dictionary<byte, string>
    {
        [14] = "FIGH", [15] = "ELEM", [16] = "ACOL", [17] = "ROGU", [18] = "MAGE", [20] = "ARAW",
        [35] = "WARR", [36] = "MYST", [37] = "SPIR", [38] = "NROG",
        [51] = "MAGI", [52] = "ARMS", [53] = "NATU", [54] = "STEA", [57] = "GROV",
    };

    /// <summary>Reads a file of "[KEY]" sections. <paramref name="titled"/>: the first line of each is a title
    /// (summary.txt); otherwise the whole section is the body (realmdesc.txt).</summary>
    public static CreationText Parse(string text, bool titled)
    {
        var sections = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        string? key = null;
        var lines = new List<string>();
        void Close()
        {
            if (key is null)
                return;
            while (lines.Count > 0 && lines[^1].Length == 0)
                lines.RemoveAt(lines.Count - 1);
            string title = titled && lines.Count > 0 ? lines[0] : "";
            IEnumerable<string> body = titled ? lines.Skip(1) : lines;
            sections[key] = (title, string.Join("\n", body).Trim());
            lines.Clear();
        }
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r', ' ', '\t');
            if (line.Length > 2 && line[0] == '[' && line[^1] == ']' && !line.Contains(' '))
            {
                Close();
                key = line[1..^1];
            }
            else if (key is not null)
            {
                lines.Add(line);
            }
        }
        Close();
        return new CreationText(sections);
    }

    /// <summary>Reads a file, or gives <see cref="Empty"/> when it isn't there (not converted yet).</summary>
    public static CreationText Load(string path, bool titled) =>
        File.Exists(path) ? Parse(File.ReadAllText(path), titled) : Empty;

    public int Count => _sections.Count;

    public string? Body(string key) => _sections.TryGetValue(key, out var s) ? s.Body : null;

    /// <summary>summary.txt's key for a race and base class ("BRIT-FIGH"), or null when either has no code.</summary>
    public static string? SummaryKey(byte raceId, byte baseClassId) =>
        RaceCodes.TryGetValue(raceId, out string? race) && BaseClassCodes.TryGetValue(baseClassId, out string? code)
            ? $"{race}-{code}" : null;
}
