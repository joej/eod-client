// SPDX-License-Identifier: GPL-3.0-or-later
//
// Random character names from the player's own install: charman/names.dat (make pregame copies it into the
// library's pregame/ folder). Each race has three sections of name parts, "[troll-first]", "[troll-second]" and
// "[troll-third]", one part a line. A name is one part from each, joined and capitalised (inferred from the parts:
// "thorbra" + "unnla" + "d"; whether retail weights the parts, or offers blank lines as an empty part, is unknown;
// we skip blank lines). The server's own rule still applies: at least 3 letters, A to Z only, a capital first.

namespace DaocAssets.Library;

public sealed class CreationNames
{
    private readonly Dictionary<string, string[]> _sections;

    private CreationNames(Dictionary<string, string[]> sections) => _sections = sections;

    public static readonly CreationNames Empty = new(new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase));

    /// <summary>A race's section prefix in names.dat, by race id (OpenDAoC's eRace; the three Minotaur ids share one).</summary>
    public static readonly IReadOnlyDictionary<byte, string> RaceKeys = new Dictionary<byte, string>
    {
        [1] = "briton", [2] = "avalon", [3] = "highlander", [4] = "saracen", [5] = "viking", [6] = "troll",
        [7] = "dwarf", [8] = "kobold", [9] = "celt", [10] = "firbolg", [11] = "elf", [12] = "lurikeen",
        [13] = "inconnu", [14] = "valkyn", [15] = "sylvan", [16] = "halfogre", [17] = "frostalf", [18] = "shar",
        [19] = "minotaur", [20] = "minotaur", [21] = "minotaur",
    };

    public static CreationNames Parse(string text)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<string>? current = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 2 && line[0] == '[' && line[^1] == ']')
            {
                string key = line[1..^1];
                if (!sections.TryGetValue(key, out current))
                    sections[key] = current = [];
            }
            else if (current is not null && line.Length > 0)
            {
                current.Add(line);
            }
        }
        return new CreationNames(sections.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Reads names.dat, or gives <see cref="Empty"/> when it isn't there (not converted yet).</summary>
    public static CreationNames Load(string path) => File.Exists(path) ? Parse(File.ReadAllText(path)) : Empty;

    /// <summary>Whether the race has all three sections, each with a part.</summary>
    public bool Has(byte raceId) => Parts(raceId) is not null;

    /// <summary>A random name for the race that the server will accept, or null when the race has no name parts.</summary>
    public string? Random(byte raceId, Random rng)
    {
        if (Parts(raceId) is not { } parts)
            return null;
        for (int attempt = 0; attempt < 100; attempt++)
        {
            string joined = string.Concat(parts.Select(p => p[rng.Next(p.Length)]));
            string name = char.ToUpperInvariant(joined[0]) + joined[1..].ToLowerInvariant();
            if (IsAcceptable(name))
                return name;
        }
        return null;
    }

    /// <summary>OpenDAoC's name rule for a create: 3 or more letters, A–Z only, starting with a capital.</summary>
    public static bool IsAcceptable(string name) =>
        name.Length >= 3 && char.IsAsciiLetterUpper(name[0]) && name.All(char.IsAsciiLetter);

    private string[][]? Parts(byte raceId)
    {
        if (!RaceKeys.TryGetValue(raceId, out string? race))
            return null;
        var parts = new string[3][];
        string[] suffixes = ["first", "second", "third"];
        for (int i = 0; i < 3; i++)
        {
            if (!_sections.TryGetValue($"{race}-{suffixes[i]}", out string[]? section) || section.Length == 0)
                return null;
            parts[i] = section;
        }
        return parts;
    }
}
