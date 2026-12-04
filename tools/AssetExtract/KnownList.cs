// SPDX-License-Identifier: GPL-3.0-or-later
//
// The full audit's list of explained findings (tools/audit-known.txt): "kind<TAB>pattern<TAB>why", one per line, # comments.
// kind: block (pattern "NiType @ path", path lower case with digit runs as #), extra (an extra-data key as `--extra` prints
// it), loss (a model glb name, then " : " and the difference's start). * matches any run of characters. A finding no line
// explains is counted as unexplained; `make audit` wants that count at zero.

using System.Text.RegularExpressions;

internal sealed class KnownList
{
    private readonly List<(string Kind, Regex Pattern, string Why)> _lines = [];

    public static KnownList Load(string? path)
    {
        var list = new KnownList();
        if (path is null || !File.Exists(path))
            return list;
        foreach (string raw in File.ReadLines(path))
        {
            if (raw.TrimStart().StartsWith('#') || raw.Split('\t') is not [var kind, var pattern, var why, ..])
                continue;
            list._lines.Add((kind.Trim(), new Regex("^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*") + "$",
                RegexOptions.IgnoreCase), why.Trim()));
        }
        return list;
    }

    /// <summary>Why a finding is explained, or null.</summary>
    public string? Why(string kind, string subject) =>
        _lines.FirstOrDefault(l => l.Kind == kind && l.Pattern.IsMatch(subject)).Why;

    /// <summary>A path as the patterns see it: lower case, digit runs as #.</summary>
    public static string Fold(string path) => Regex.Replace(path.ToLowerInvariant(), @"\d+", "#");
}
