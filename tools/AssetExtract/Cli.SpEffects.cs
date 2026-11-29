// SPDX-License-Identifier: GPL-3.0-or-later
//
// mpk speffects: the spell effects the client draws (DaocAssets.Effects.SpellEffectTables). Every speffects.csv row whose
// NIF is an spnifs.csv effect (ids under 1500) is converted into the library (models/effects/<name>.glb, with its
// particles beside it), and models/speffects.csv lists each effect for the client: id, model, attach node, duration (ms),
// rate (%), track angle, auto scale, spin axis, angle (degrees), focus effect, freq (ms), speed (units/s), timeout (ms),
// target effect. A row whose NIF isn't drawn yet (weapon trails, flying items, MonEffects NIFs) or isn't in the install
// keeps an empty model. The client takes the spells' own columns from spells.csv (in icons/, `mpk icons`).
// The weapon trails' textures (stylemap.csv: a style's Imagenum -> a file in the install's stylemap/ folder) are copied to
// models/trails/, with models/trails/stylemap.csv (id, file) beside them, and the ground-target marker (target.bmp); the
// styles themselves are icons/styles.csv.

using DaocAssets.Effects;
using DaocAssets.Library;

internal static partial class Cli
{
    private static int SpEffectsCmd(string[] args)
    {
        if (FigureOptions(args, 1) is not var (gamedata, indexPath, libDir)) return Usage();
        using var mpk = DaocAssets.Mpk.MpkArchive.Open(gamedata);
        string Table(string name) => System.Text.Encoding.Latin1.GetString(mpk.Extract(name));
        Dictionary<int, SpEffect> effects = SpellEffectTables.ParseEffects(Table("speffects.csv"));
        Dictionary<int, SpNif> nifs = SpellEffectTables.ParseNifs(Table("spnifs.csv"));

        var index = AssetIndex.Load(indexPath);
        var root = new AssetLibrary(index, libDir);
        // Each folder its own search: effects/, frontiers/nifs/, phousing/effects/ (spnifs' folder column).
        AssetLibrary Scope(int folder) => folder switch
        {
            1 => root.Scoped("effects", ["phousing/effects/", "phousing/"]),
            2 => root.Scoped("effects", ["frontiers/nifs/", "frontiers/"]),
            _ => root.Scoped("effects", EffectFolders),
        };
        string models = Path.Combine(libDir, "models");
        Directory.CreateDirectory(models);

        var stems = new Dictionary<int, string?>();
        int converted = 0, absent = 0, unsupported = 0, failed = 0, notDrawn = 0;
        string? Stem(int nifId)
        {
            if (stems.TryGetValue(nifId, out string? known))
                return known;
            string? stem = null;
            if (nifId is > 0 and < 1500 && nifs.TryGetValue(nifId, out SpNif? nif) && !nif.File.Equals("empty", StringComparison.OrdinalIgnoreCase))
            {
                ModelResult r = Scope(nif.Folder).GetModel(nif.File + ".nif", reconvert: true);
                switch (r.Origin)
                {
                    case AssetOrigin.Converted or AssetOrigin.Override: converted++; stem = ModelStem(models, r.GlbPath!); break;
                    case AssetOrigin.Missing: absent++; break;
                    case AssetOrigin.Unsupported: unsupported++; Console.Error.WriteLine($"  effect nif {nifId}: {r.Error}"); break;
                    default: failed++; Console.Error.WriteLine($"  effect nif {nifId}: {r.Error}"); break;
                }
            }
            else if (nifId >= 1500)
                notDrawn++;
            return stems[nifId] = stem;
        }

        static string I(FormattableString f) => FormattableString.Invariant(f);
        var csv = new System.Text.StringBuilder("id,model,node,duration,rate,track,autoscale,spin,angle,focus_effect,focus_freq,focus_speed,focus_timeout,target_fx\n");
        foreach (SpEffect e in effects.Values.OrderBy(e => e.Id))
            csv.Append(I($"{e.Id},{Stem(e.Nif) ?? ""},{e.Node.Replace(',', ' ')},{e.DurationMs},{e.Rate},{e.TrackAngle},{(e.AutoScale ? 1 : 0)},{e.SpinAxis},{e.Angle},{e.FocusEffect},{e.FocusFreqMs},{e.FocusSpeed},{e.FocusTimeoutMs},{e.TargetFx}\n"));
        File.WriteAllText(Path.Combine(models, "speffects.csv"), csv.ToString());
        int trails = WriteTrailTextures(Table("stylemap.csv"), Path.GetDirectoryName(Path.GetFullPath(gamedata)) ?? ".", models);
        Console.WriteLine($"speffects: {effects.Count} effects, {converted} effect models converted; {absent} not in the install, " +
            $"{notDrawn} effects of kinds not drawn yet (trails, items, MonEffects), {unsupported} unsupported, {failed} failed; " +
            $"{trails} weapon-trail textures");
        return failed == 0 ? 0 : 1;
    }

    // stylemap.csv rows (ID, name, Filename, spare; two header lines) whose file is in the install's stylemap/ folder.
    private static int WriteTrailTextures(string stylemap, string install, string models)
    {
        string dir = Path.Combine(models, "trails");
        Directory.CreateDirectory(dir);
        string? folder = Directory.Exists(install) ? Directory.EnumerateDirectories(install)
            .FirstOrDefault(d => Path.GetFileName(d).Equals("stylemap", StringComparison.OrdinalIgnoreCase)) : null;
        var csv = new System.Text.StringBuilder("id,file\n");
        int copied = 0;
        foreach (string line in stylemap.Split('\n').Skip(2))
        {
            string[] c = line.TrimEnd('\r').Split(',');
            if (c.Length < 3 || !int.TryParse(c[0], out int id) || c[2].Trim().Length == 0 || folder is null)
                continue;
            string file = c[2].Trim();
            string? source = Directory.EnumerateFiles(folder).FirstOrDefault(f => Path.GetFileName(f).Equals(file, StringComparison.OrdinalIgnoreCase));
            if (source is null)
                continue;
            File.Copy(source, Path.Combine(dir, file.ToLowerInvariant()), overwrite: true);
            csv.Append(FormattableString.Invariant($"{id},{file.ToLowerInvariant()}\n"));
            copied++;
        }
        File.WriteAllText(Path.Combine(dir, "stylemap.csv"), csv.ToString());
        // The ground-target marker (stylemap/target.bmp) isn't a stylemap.csv row; it goes beside the trails.
        string? marker = folder is null ? null : Directory.EnumerateFiles(folder)
            .FirstOrDefault(f => Path.GetFileName(f).Equals("target.bmp", StringComparison.OrdinalIgnoreCase));
        if (marker is not null)
            File.Copy(marker, Path.Combine(dir, "target.bmp"), overwrite: true);
        return copied;
    }
}
