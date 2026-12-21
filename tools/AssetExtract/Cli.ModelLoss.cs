// SPDX-License-Identifier: GPL-3.0-or-later
//
// mpk modelloss: what each converted model lost between its NIF and its glb (the full audit, item 4). Owner-run; the report
// describes the owner's files, so it goes under private/.

using DaocAssets.Library;
using DaocAssets.Nif;
using System.Numerics;
using SharpGLTF.Schema2;

internal static partial class Cli
{
    // modelloss --index index.json --library LIBDIR --out FILE.md: for every glb in the library's models folder (and its
    // scoped subfolders), reads its NIF again as the converter does and compares: drawn meshes and triangles, collision
    // volumes, door and object animations, and textures named by the model but not in the library. Each difference is a line.
    private static int ModelLossCmd(string[] args)
    {
        if (Options.Parse(args, 1, ["--index", "--library", "--out", "--known"]) is not { } o || o["--index"] is not { } indexPath
            || o["--library"] is not { } libDir || o["--out"] is not { } outPath)
            return Usage();
        AssetIndex index = AssetIndex.Load(indexPath);
        string models = Path.Combine(libDir, "models"), textures = Path.Combine(libDir, "textures");
        var have = new HashSet<string>(Directory.EnumerateFiles(textures, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetFileNameWithoutExtension(p).ToLowerInvariant()));
        var rows = new List<string>();
        var missingTextures = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        int checkedModels = 0, noNif = 0, unexplained = 0;
        KnownList known = KnownList.Load(o["--known"]);
        foreach (string glb in Directory.EnumerateFiles(models, "*.glb", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string rel = Path.GetRelativePath(models, glb);
            if (rel.StartsWith("trails", StringComparison.Ordinal))
                continue;
            string nif = Path.GetFileNameWithoutExtension(glb) + ".nif";
            // A glb in a scope's folder was converted from that scope's copy of the NIF (items/PScogship is the items folder's
            // ship, not the zones' one of the same name).
            string[]? folders = ScopeFolders(rel);
            byte[]? bytes = index.Read(nif, folders);
            if (bytes is null)
            {
                noNif++;   // figures, effects and other models named differently from their NIF
                continue;
            }
            NifModel model;
            try { model = NifFile.Read(bytes, index.ReadPatches(nif, folders)); }
            catch (Exception e) when (e is NifFormatException or InvalidOperationException) { rows.Add($"| {rel} | NIF unreadable now: {e.Message} |"); continue; }
            ModelRoot root;
            try { root = ModelRoot.Load(glb); }
            catch (Exception e) { rows.Add($"| {rel} | glb unreadable: {e.Message} |"); continue; }
            checkedModels++;

            static bool IsVolume(string name) => name.StartsWith("eod", StringComparison.Ordinal);
            // A triangle with two corners at one point has no area and draws nothing; the glTF writer leaves it out, so it
            // isn't counted (the boiling-oil pot's 400, the dungeon folder's one-triangle patch volumes).
            static int Solid(NifMesh m) => m.Triangles.Count(t => m.Vertices[t.A] != m.Vertices[t.B]
                && m.Vertices[t.B] != m.Vertices[t.C] && m.Vertices[t.A] != m.Vertices[t.C]);
            int nifTris = model.Meshes.Where(m => !m.Helper).Sum(Solid);
            int nifVolumeTris = model.Meshes.Where(m => m.Helper && (m.Collision || m.Climb != 0 || m.Bounding)).Sum(Solid);
            int glbTris = 0, glbVolumeTris = 0;
            foreach (Node n in root.LogicalNodes)
                if (n.Mesh is { } mesh)
                {
                    int t = mesh.Primitives.Sum(p => p.GetIndices()?.Count / 3 ?? 0);
                    if (IsVolume(n.Name ?? "")) glbVolumeTris += t; else glbTris += t;
                }
            int nifAnims = model.Doors.Count(d => !d.FourState && model.Movers.Any(m => m.Door == d.Name && !m.Still)) + model.Animations.Count;
            int glbAnims = root.LogicalAnimations.Count;
            var issues = new List<string>();
            if (glbTris != nifTris) issues.Add($"drawn triangles {nifTris} → {glbTris}");
            if (glbVolumeTris != nifVolumeTris) issues.Add($"volume triangles {nifVolumeTris} → {glbVolumeTris}");
            if (glbAnims < nifAnims) issues.Add($"animations {nifAnims} → {glbAnims} ({AnimationCause(model)})");
            if (model.Meshes.Any(m => !m.Helper && m.TextureMissing)) issues.Add($"{model.Meshes.Count(m => !m.Helper && m.TextureMissing)} mesh(es) with a texture slot but no name");
            foreach (string t in model.Meshes.Where(m => !m.Helper)
                .SelectMany(m => new[] { m.TextureFile, m.DarkTextureFile, m.DetailTextureFile, m.DecalTextureFile, m.GlowTextureFile })
                .OfType<string>().Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                if (!have.Contains(Path.GetFileNameWithoutExtension(t).ToLowerInvariant()))
                {
                    if (!missingTextures.TryGetValue(t, out var users)) missingTextures[t] = users = [];
                    if (users.Count < 5) users.Add(rel);
                    issues.Add($"texture {t} not in the library");
                }
            issues.RemoveAll(i => known.Why("loss", $"{rel} : {i}") is not null);
            unexplained += issues.Count;
            if (issues.Count > 0)
                rows.Add($"| {rel} | {string.Join("; ", issues)} |");
        }
        var md = new System.Text.StringBuilder("# Model loss: NIF against converted glb (mpk modelloss)\n\n");
        md.AppendLine($"**Unexplained: {unexplained} differences** (tools/audit-known.txt explains the rest).").AppendLine();
        md.AppendLine($"{checkedModels} models compared ({noNif} glbs with no NIF of the same name skipped); {rows.Count} with a difference; " +
            $"{missingTextures.Count} textures named but not in the library.").AppendLine();
        md.AppendLine("## Textures named by models but not in the library").AppendLine();
        foreach ((string t, var users) in missingTextures.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            md.AppendLine($"- {t}: {string.Join(", ", users)}");
        md.AppendLine().AppendLine("## Models with a difference").AppendLine().AppendLine("| Model | Differences |").AppendLine("|---|---|");
        foreach (string r in rows)
            md.AppendLine(r);
        File.WriteAllText(outPath, md.ToString());
        Console.WriteLine($"{checkedModels} models, {rows.Count} with a difference, {missingTextures.Count} missing textures -> {Path.GetFullPath(outPath)}");
        Console.WriteLine($"UNEXPLAINED model differences {unexplained}");
        return 0;
    }

    // The install folders a library subfolder's models come from (AssetLibrary.Scoped / ZoneScoped), or null for the root.
    private static string[]? ScopeFolders(string relativeGlb)
    {
        int slash = relativeGlb.IndexOfAny(['/', '\\']);
        if (slash < 0)
            return null;
        string scope = relativeGlb[..slash];
        return scope switch
        {
            "items" => ItemFolders, "effects" => EffectFolders, "figures" => FigureFolders, "keeps" or "frontiers" => KeepFolders,
            "tutorial" => ["tutorial/"], "dnifs" => ["zones/dnifs/"],
            _ when scope.StartsWith("zone", StringComparison.Ordinal) => [$"zones/{scope}/"],
            _ => null,
        };
    }

    // Why a model's animations may be missing, from its NIF: the skinned path (bones; it writes only .kfa clips), and how
    // many of the moving nodes outside doors really move (a key that differs from the first) against tracks of one value.
    private static string AnimationCause(NifModel model)
    {
        var outside = model.Movers.Where(m => m.Door.Length == 0 && !m.Still).ToList();
        int moving = outside.Count(Moves);
        // The moving nodes that carry a drawn mesh (a mesh's Mover is the nearest moving node above it).
        var carried = model.Meshes.Where(m => !m.Helper && m.Mover >= 0).Select(m => model.Movers[m.Mover]).ToHashSet();
        int drawn = outside.Count(m => Moves(m) && carried.Contains(m));
        var ridden = model.Particles.SelectMany(p => new[] { p.Mover, p.EmitterMover })
            .Where(m => m >= 0 && m < model.Movers.Count).Select(m => model.Movers[m]).ToHashSet();
        bool particles = outside.Any(m => Moves(m) && ridden.Contains(m));
        string what = moving == 0 ? $"{outside.Count} nodes, none moves"
            : $"{moving} of {outside.Count} nodes move ({string.Join(", ", outside.Where(Moves).Select(m => m.Node).Take(4))}), " +
              $"{outside.Where(Moves).Max(m => m.Length):0.##} s, " +
              (drawn > 0 ? $"{drawn} carry drawn meshes" : particles ? "particles ride on them" : "nothing visible rides on them");
        return (model.Joints.Count > 0 ? "skinned path; " : "") + what;

        static bool Moves(NifMover m) =>
            m.Keys.Rotations.Any(k => Quaternion.Dot(k.Value, m.Keys.Rotations[0].Value) is < 0.99999f and > -0.99999f)
            || m.Keys.Translations.Any(k => Vector3.DistanceSquared(k.Value, m.Keys.Translations[0].Value) > 1e-4f)
            || m.Keys.Scales.Any(k => MathF.Abs(k.Value - m.Keys.Scales[0].Value) > 1e-4f);
    }
}
