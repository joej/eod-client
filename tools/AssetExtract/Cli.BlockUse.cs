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
        if (Options.Parse(args, 2, ["--out", "--tsv", "--extra", "--known"]) is not { } o || o["--out"] is not { } outPath || !Directory.Exists(root))
            return Usage();

        var total = new Dictionary<string, int>(StringComparer.Ordinal);
        var used = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var unusedFiles = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var unreadable = new List<string>();
        var patches = new List<string>();
        using TextWriter? tsv = o["--tsv"] is { } tsvPath ? new StreamWriter(tsvPath) : null;
        tsv?.WriteLine("file\tblock\ttype");
        int files = 0;
        KnownList known = KnownList.Load(o["--known"]);
        int unexplainedBlocks = 0, unexplainedKeys = 0;
        var unexplainedGroups = new Dictionary<string, int>(StringComparer.Ordinal);
        // --extra: every extra-data key (a line's "key=" or first word, digits folded; 10.1 blocks by their name), how often,
        // how often the converter used the block, and sample values and files.
        var extra = new Dictionary<string, (int N, int Used, Dictionary<string, int> Values, HashSet<string> Files)>(StringComparer.Ordinal);
        static string Fold(string s) => System.Text.RegularExpressions.Regex.Replace(s.Trim().ToLowerInvariant(), @"\d+", "#");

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
            // An unused extra-data block is judged by its keys (the --extra audit): explained here when every key it holds is.
            var keysExplained = new Dictionary<int, bool>();
            foreach (NifFile.ExtraDatum x in NifFile.ExtraData(bytes))
                {
                    bool use = how.TryGetValue(x.Index, out string? h) && !h.StartsWith("dropped:", StringComparison.Ordinal);
                    IEnumerable<(string Key, string Value)> pairs = x.Type is "NiStringExtraData"
                        ? x.Value.Split('\n', '\r', ';').Where(l => l.Trim().Length > 0).Select(l =>
                            l.Contains('=') ? (Fold(l[..l.IndexOf('=')]), l[(l.IndexOf('=') + 1)..].Trim()) : (Fold(l.Split(' ', '\t')[0]), l.Trim()))
                        : [(x.Name.Length > 0 ? Fold(x.Name) : "", x.Value)];
                    foreach ((string key, string value) in pairs)
                    {
                        string k = $"{x.Type.Replace("ExtraData", "")}: {(x.Name.Length > 0 && x.Type is "NiStringExtraData" ? Fold(x.Name) + " / " : "")}{key}";
                        keysExplained[x.Index] = keysExplained.GetValueOrDefault(x.Index, true) && known.Why("extra", k) is not null;
                        if (o["--extra"] is null)
                            continue;
                        if (!extra.TryGetValue(k, out var e))
                            extra[k] = e = (0, 0, new(StringComparer.Ordinal), new(StringComparer.Ordinal));
                        string v = value.Length > 40 ? value[..40] + "…" : value;
                        e.Values[v] = e.Values.GetValueOrDefault(v) + 1;
                        if (e.Files.Count < 3) e.Files.Add(name);
                        extra[k] = (e.N + 1, e.Used + (use ? 1 : 0), e.Values, e.Files);
                    }
                }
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
                    string subject = $"{t} @ {KnownList.Fold(name)}";
                    if (known.Why("block", subject) is null && !keysExplained.GetValueOrDefault(i))
                    {
                        unexplainedBlocks++;
                        string g = $"{t} @ {KnownList.Fold(Path.GetDirectoryName(name.Split(':')[0]) ?? "")}";
                        unexplainedGroups[g] = unexplainedGroups.GetValueOrDefault(g) + 1;
                    }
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
        md.AppendLine($"**Unexplained: {unexplainedBlocks} unused blocks in {unexplainedGroups.Count} groups** (tools/audit-known.txt explains the rest).").AppendLine();
        foreach ((string g, int n) in unexplainedGroups.OrderByDescending(x => x.Value).Take(60))
            md.AppendLine($"- {g}: {n}");
        md.AppendLine();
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
        if (o["--extra"] is { } extraPath)
        {
            var x = new System.Text.StringBuilder();
            x.AppendLine("# NIF extra data keys (mpk blockuse --extra)").AppendLine();
            x.AppendLine("| Key | Count | Used | Values (top) | Files (e.g.) |").AppendLine("|---|---:|---:|---|---|");
            foreach ((string k, var e) in extra.OrderByDescending(x => x.Value.N))
                if (e.Used < e.N && known.Why("extra", k) is null)
                    unexplainedKeys++;
            x.Insert("# NIF extra data keys (mpk blockuse --extra)\n\n".Length, $"**Unexplained: {unexplainedKeys} keys** (read less often than they appear and not in tools/audit-known.txt).\n\n");
            foreach ((string k, var e) in extra.OrderByDescending(x => x.Value.N))
                x.AppendLine($"| {k.Replace("|", "/")} | {e.N} | {e.Used} | {(known.Why("extra", k) is { } why ? "explained: " + why + "; " : "")}" +
                    $"{string.Join(", ", e.Values.OrderByDescending(v => v.Value).Take(6).Select(v => $"`{v.Key.Replace("|", "/").Replace("`", "'")}` {v.Value}"))} " +
                    $"({e.Values.Count} distinct) | {string.Join(", ", e.Files)} |");
            File.WriteAllText(extraPath, x.ToString());
        }
        Console.WriteLine($"{files} NIFs, {total.Values.Sum()} blocks, {total.Values.Sum() - used.Values.Sum(d => d.Values.Sum())} unused -> {Path.GetFullPath(outPath)}");
        Console.WriteLine($"UNEXPLAINED blocks {unexplainedBlocks} ({unexplainedGroups.Count} groups), extra keys {unexplainedKeys}");
        return 0;
    }
}
