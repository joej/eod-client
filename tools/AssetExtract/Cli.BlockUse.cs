// SPDX-License-Identifier: GPL-3.0-or-later
//
// mpk blockuse: which block instances of every NIF in the install the converter uses (the block audit). Owner-run; the
// report describes the owner's client files, so it goes under private/.

using DaocAssets.Nif;

internal static partial class Cli
{
    // blockuse <client-dir> --out FILE.md [--tsv FILE]: reads every NIF (loose, or inside .mpk/.npk archives) the way the
    // converter does (figures as figures) with NifUse on, and reports, per block type, how many instances were used and how,
    // and where the unused ones are. --tsv: one line per unused block (file, index, type) for grouping by pattern.
    private static int BlockUseCmd(string[] args)
    {
        string root = args[1];
        if (Options.Parse(args, 2, ["--out", "--tsv"]) is not { } o || o["--out"] is not { } outPath || !Directory.Exists(root))
            return Usage();

        var total = new Dictionary<string, int>(StringComparer.Ordinal);
        var used = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var unusedFiles = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var unreadable = new List<string>();
        var patches = new List<string>();
        using TextWriter? tsv = o["--tsv"] is { } tsvPath ? new StreamWriter(tsvPath) : null;
        tsv?.WriteLine("file\tblock\ttype");
        int files = 0;

        void One(string name, Func<byte[]> read)
        {
            string stem = Path.GetFileNameWithoutExtension(name.Split(':')[^1]);
            if (System.Text.RegularExpressions.Regex.IsMatch(stem, @"_p\d\d$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                patches.Add(name);   // merged into its base by the converter; audited with it (not yet)
                return;
            }
            byte[] bytes;
            try { bytes = read(); }
            catch (Exception e) when (e is IOException or InvalidDataException or MpkFormatException)
            {
                unreadable.Add($"{name}: {e.Message}");
                return;
            }
            string[] types = NifFile.BlockTypes(bytes);
            if (types.Length == 0)
            {
                unreadable.Add($"{name}: blocks can't be indexed");
                return;
            }
            bool figure = name.StartsWith("figures", StringComparison.OrdinalIgnoreCase);
            NifUse.Begin();
            try
            {
                if (figure)
                    NifFile.ReadFigure(bytes);
                else
                    NifFile.Read(bytes);
            }
            catch (Exception e) when (e is NifFormatException or IndexOutOfRangeException or ArgumentException or InvalidOperationException)
            {
                unreadable.Add($"{name}: {e.Message}");
            }
            IReadOnlyDictionary<int, string> how = NifUse.End();
            files++;
            for (int i = 0; i < types.Length; i++)
            {
                string t = types[i];
                total[t] = total.GetValueOrDefault(t) + 1;
                if (how.TryGetValue(i, out string? h))
                {
                    var byHow = used.TryGetValue(t, out var d) ? d : used[t] = new(StringComparer.Ordinal);
                    byHow[h] = byHow.GetValueOrDefault(h) + 1;
                }
                else
                {
                    var byFile = unusedFiles.TryGetValue(t, out var d) ? d : unusedFiles[t] = new(StringComparer.Ordinal);
                    byFile[name] = byFile.GetValueOrDefault(name) + 1;
                    tsv?.WriteLine($"{name}\t{i}\t{t}");
                }
            }
        }

        var paths = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".nif" or ".mpk" or ".npk")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        int done = 0;
        foreach (string path in paths)
        {
            string rel = Path.GetRelativePath(root, path);
            if (Path.GetExtension(path).Equals(".nif", StringComparison.OrdinalIgnoreCase))
                One(rel, () => DaocAssets.InstallFiles.ReadAllBytes(path));
            else
            {
                try
                {
                    using MpkArchive mpk = MpkArchive.Open(path);
                    foreach (MpkEntry e in mpk.Entries)
                        if (e.Name.EndsWith(".nif", StringComparison.OrdinalIgnoreCase))
                            One($"{rel}:{e.Name}", () => mpk.Extract(e));
                }
                catch (Exception e) when (e is MpkFormatException or IOException or InvalidDataException)
                {
                    unreadable.Add($"{rel}: archive: {e.Message}");
                }
            }
            if (++done % 500 == 0)
                Console.WriteLine($"  {done}/{paths.Count} files, {files} NIFs");
        }

        var md = new System.Text.StringBuilder();
        md.AppendLine("# NIF block use (mpk blockuse)").AppendLine();
        md.AppendLine($"{files} NIFs read, {patches.Count} patch files left for their bases, {unreadable.Count} unreadable.").AppendLine();
        md.AppendLine("| Type | Instances | Used | Dropped on purpose | Unused | How |").AppendLine("|---|---:|---:|---:|---:|---|");
        foreach ((string t, int n) in total.OrderByDescending(x => x.Value - used.GetValueOrDefault(x.Key)?.Values.Sum() ?? 0).ThenBy(x => x.Key))
        {
            int u = used.TryGetValue(t, out var d) ? d.Values.Sum() : 0;
            int dropped = d?.Where(x => x.Key.StartsWith("dropped:", StringComparison.Ordinal)).Sum(x => x.Value) ?? 0;
            string as_ = d is null ? "" : string.Join(", ", d.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}"));
            md.AppendLine($"| {t} | {n} | {u - dropped} | {dropped} | {n - u} | {as_} |");
        }
        md.AppendLine().AppendLine("## Unused instances by type (most files first, up to 12 per type)").AppendLine();
        foreach ((string t, var byFile) in unusedFiles.OrderByDescending(x => x.Value.Values.Sum()))
        {
            md.AppendLine($"### {t}: {byFile.Values.Sum()} in {byFile.Count} files").AppendLine();
            foreach ((string f, int n) in byFile.OrderByDescending(x => x.Value).ThenBy(x => x.Key).Take(12))
                md.AppendLine($"- {f}: {n}");
            md.AppendLine();
        }
        md.AppendLine("## Unreadable").AppendLine();
        foreach (string u in unreadable)
            md.AppendLine($"- {u}");
        File.WriteAllText(outPath, md.ToString());
        Console.WriteLine($"{files} NIFs, {total.Values.Sum()} blocks, {total.Values.Sum() - used.Values.Sum(d => d.Values.Sum())} unused -> {Path.GetFullPath(outPath)}");
        return 0;
    }
}
