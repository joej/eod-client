// SPDX-License-Identifier: GPL-3.0-or-later
//
// mpk nifinfo, convert, textures, model: one model at a time.

internal static partial class Cli
{
    // nifinfo <model.nif> [--nodes]: what the converter reads from one model: meshes (shape name, texture,
    // skinned or not, helper), the skeleton, and for skinned 10.1 files the bind-pose check; --nodes: every named node and
    // where it sits in the model; --nodes-only: just those (for marker models without geometry).
    private static int NifInfo(string nifPath)
    {
        byte[] bytes = DaocAssets.InstallFiles.ReadAllBytes(nifPath);
        if (Environment.GetCommandLineArgs().Contains("--nodes-only"))
        {
            foreach ((string name, System.Numerics.Matrix4x4 w) in NifFile.ReadNodes(bytes).OrderBy(n => n.Key, StringComparer.OrdinalIgnoreCase))
                Console.WriteLine(FormattableString.Invariant($"  node {name,-28} at ({w.M41:F1}, {w.M42:F1}, {w.M43:F1})"));
            return 0;
        }
        try
        {
            // Its patch files beside it (<stem>_p00.nif, …, stopping at the first gap), merged as the client does.
            var patches = new List<byte[]>();
            string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(nifPath))!, Path.GetFileNameWithoutExtension(nifPath));
            for (int n = 0; n < 10 && File.Exists($"{stem}_p{n:00}.nif"); n++)
                patches.Add(DaocAssets.InstallFiles.ReadAllBytes($"{stem}_p{n:00}.nif"));
            foreach ((NifPatchEffect e, int n) in NifFile.DescribePatches(bytes, patches).Select((e, n) => (e, n)))
                Console.WriteLine($"patch _p{n:00}: {e.Kind} into {string.Join("; ", e.Targets)}; replaces [{string.Join(", ", e.Replaced)}]" +
                    $", adds [{string.Join(", ", e.Added)}]{(e.Error is null ? "" : " " + e.Error)}");
            NifModel model = NifFile.Read(bytes, patches);
            Console.WriteLine($"NIF {model.Version}: {model.Meshes.Count} mesh(es), {model.Joints.Count} joint(s)");
            foreach (NifMesh m in model.Meshes)
                Console.WriteLine($"  {m.ShapeName,-28} {m}" + (m.SkinJoints is { } sj ? $" ({sj.Length} bones)" : ""));
            static string I(FormattableString f) => FormattableString.Invariant(f);
            foreach (NifParticleSystem p in model.Particles)
                Console.WriteLine(
                    I($"  particles {p.Name,-18} at ({p.Emitter.M41:F0},{p.Emitter.M42:F0},{p.Emitter.M43:F0}) {p.Texture ?? "-"} alpha 0x{p.AlphaFlags:X} ") +
                    I($"size {p.Size:0.##} rate {p.EmitRate:0.##}/s life {p.Lifetime:0.##}+{p.LifetimeRandom:0.##} speed {p.Speed:0.##}+{p.SpeedRandom:0.##} ") +
                    I($"decl {p.Declination:0.##}±{p.DeclinationVariation:0.##} max {p.MaxParticles} box ({p.StartRandom.X:0},{p.StartRandom.Y:0},{p.StartRandom.Z:0}) ") +
                    I($"emit {p.EmitStart:0.##}-{p.EmitStop:0.##} flags 0x{p.ControllerFlags:X}/0x{p.EmitFlags:X} ") +
                    $"[{string.Join(", ", p.Modifiers.Select(m => m.GetType().Name.Replace("NifParticle", "")))}]");
            foreach (NifParticleSystem p in model.Particles)
                foreach (NifParticleCollider c in p.Modifiers.OfType<NifParticleCollider>())
                    Console.WriteLine(I($"    collider of {p.Name}: {(c.Planar ? $"plane {c.Width:0.#} x {c.Height:0.#} normal ({c.Normal.X:0.##},{c.Normal.Y:0.##},{c.Normal.Z:0.##})" : $"sphere r {c.Radius:0.#}")} ") +
                        I($"at ({c.Position.X:0.#},{c.Position.Y:0.#},{c.Position.Z:0.#}) bounce {c.Bounce:0.##}{(c.Spawn ? " spawn" : "")}{(c.Die ? " die" : "")}; ") +
                        I($"shape at ({p.Shape.M41:0},{p.Shape.M42:0},{p.Shape.M43:0}), emitter at ({p.Emitter.M41:0},{p.Emitter.M42:0},{p.Emitter.M43:0})"));
            if (Environment.GetCommandLineArgs().Contains("--nodes"))
                foreach ((string name, System.Numerics.Matrix4x4 w) in model.NodeWorlds.OrderBy(n => n.Key, StringComparer.OrdinalIgnoreCase))
                    Console.WriteLine(I($"  node {name,-28} at ({w.M41:F1}, {w.M42:F1}, {w.M43:F1})"));
            for (int j = 0; j < model.Joints.Count; j++)
            {
                NifJoint joint = model.Joints[j];
                int depth = 0;
                for (int p = joint.Parent; p >= 0; p = model.Joints[p].Parent) depth++;
                Console.WriteLine($"  joint {j,3} {new string(' ', depth * 2)}{joint.Name}");
            }
            // Per skinned mesh: where the skin puts its vertices in the file's rest pose, against the
            // stored vertices. A part whose skinned box is far from its stored box binds wrongly.
            foreach (NifMesh m in model.Meshes.Where(m => m.SkinJoints is not null))
            {
                System.Numerics.Vector3[] skinned = model.Posed(m);
                string Box(System.Numerics.Vector3[] p) =>
                    $"({p.Min(q => q.X):F0},{p.Min(q => q.Y):F0},{p.Min(q => q.Z):F0})..({p.Max(q => q.X):F0},{p.Max(q => q.Y):F0},{p.Max(q => q.Z):F0})";
                Console.WriteLine($"  skin {m.ShapeName,-14} stored {Box(m.Vertices)} skinned {Box(skinned)}" +
                    $" unweighted {m.Skin!.Count(x => x.Length == 0)}");
            }
            if (model.Joints.Count == 0)
                foreach ((string name, System.Numerics.Matrix4x4 w) in model.NodeWorlds)
                    Console.WriteLine($"  node {name,-28} at ({w.M41:F1},{w.M42:F1},{w.M43:F1})");
            if (Environment.GetEnvironmentVariable("NIFINFO_SKINS") == "1")
                foreach (string line in NifFile.SkinReport(bytes))
                    Console.WriteLine("  " + line);
            if (model.Version.A >= 10 && NifFile.BindPoseError(bytes) is { } err)
                Console.WriteLine($"Bind-pose check: max difference {err:G4} (near 0 = skeleton in bind pose)");
            return 0;
        }
        catch (NifFormatException e)
        {
            Console.Error.WriteLine($"{nifPath}: {e.Message}");
            return 1;
        }
    }

    private static int Convert(string nifPath, string[] args)
    {
        // convert <model.nif> [--out FILE.glb]
        if (Options.Parse(args, 2, ["--out"]) is not { } o)
            return Usage();
        string outPath = o["--out"] ?? Path.ChangeExtension(nifPath, ".glb");

        try
        {
            NifModel model = NifFile.Read(DaocAssets.InstallFiles.ReadAllBytes(nifPath));
            GltfExporter.SaveGlb(model, outPath);
            int verts = model.Meshes.Sum(m => m.Vertices.Length);
            int tris = model.Meshes.Sum(m => m.Triangles.Length);
            Console.WriteLine($"Converted NIF {model.Version}: {model.Meshes.Count} mesh(es), " +
                $"{verts} verts, {tris} tris -> {Path.GetFullPath(outPath)}");
            WarnDropped(DaocAssets.InstallFiles.ReadAllBytes(nifPath));
            return 0;
        }
        catch (NifFormatException e)
        {
            Console.Error.WriteLine($"{nifPath}: {e.Message}");
            return 1;
        }
    }

    // Says which of the file's block types the converter skips or only partly uses, so a gap shows
    // up at conversion time instead of as a wrong-looking model in the world.
    private static void WarnDropped(byte[] nif)
    {
        NifSurvey s = NifSurvey.Read(nif);
        foreach (var g in s.BlockTypes.GroupBy(t => t).OrderBy(g => g.Key))
        {
            NifCoverage c = NifSurvey.Coverage(g.Key, s.Version);
            if (c == NifCoverage.Handled)
                continue;
            string note = NifSurvey.CoverageNote(g.Key, s.Version);
            Console.WriteLine($"  {(c == NifCoverage.Unhandled ? "skipped" : "partial")} {g.Key} x{g.Count()}" +
                (note.Length > 0 ? $": {note}" : ""));
        }
    }

    private static int Textures(string[] args)
    {
        // textures <client-dir> <model.nif | dir-of-nifs> --out DIR
        if (args.Length < 3)
            return Usage();
        string clientDir = args[1];
        string modelArg = args[2];
        if (Options.Parse(args, 3, ["--out"]) is not { } o)
            return Usage();
        if (o["--out"] is not { } outDir)
        {
            Console.Error.WriteLine("textures: --out DIR is required.");
            return 2;
        }

        string[] nifs =
            Directory.Exists(modelArg)
                ? Directory.GetFiles(modelArg, "*.nif", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive })
                : File.Exists(modelArg) ? [modelArg]
                : [];
        if (nifs.Length == 0)
        {
            Console.Error.WriteLine($"No .nif model found at: {modelArg}");
            return 1;
        }

        TextureResolver resolver;
        try
        {
            resolver = new TextureResolver(clientDir);
        }
        catch (DirectoryNotFoundException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }

        // Collect the unique texture names across all models first (one model's skin is often shared).
        var wanted = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string nif in nifs)
        {
            try
            {
                foreach (string name in TextureResolver.TextureNames(nif))
                    wanted.Add(name);
            }
            catch (NifFormatException e)
            {
                Console.Error.WriteLine($"  (skipping {Path.GetFileName(nif)}: {e.Message})");
            }
        }

        if (wanted.Count == 0)
        {
            Console.WriteLine("No texture names referenced by the model(s); nothing to gather.");
            return 0;
        }

        int loose = 0, archived = 0, missing = 0;
        foreach (string name in wanted)
        {
            TextureResult r = resolver.Resolve(name, outDir);
            switch (r.Source)
            {
                case TextureSource.Loose: loose++; Console.WriteLine($"  loose    {r.Name}"); break;
                case TextureSource.Archive: archived++; Console.WriteLine($"  archive  {r.Name}  ({Path.GetFileName(r.FoundIn)})"); break;
                default: missing++; Console.WriteLine($"  MISSING  {r.Name}"); break;
            }
        }
        Console.WriteLine($"Gathered {loose + archived} of {wanted.Count} texture(s) " +
            $"({loose} loose, {archived} from archives, {missing} missing) -> {Path.GetFullPath(outDir)}");
        return missing == 0 ? 0 : 1;
    }

    // model <name.nif> --index index.json --library LIBDIR: converts one model (and its textures)
    // into the library, always afresh. One step, one result, for the Makefile: prints one status
    // line; exit 0 converted / override / unsupported (a NIF form the reader doesn't take: recorded,
    // not an error), 1 failed (a converter bug), 3 not in the install.
    // --scope figures|items|effects: converted as that kind's converter does (its install folders first, stored under
    // models/<scope>/ where it differs from the zone file of the same name).
    // model @LIST ...: every name in LIST (one per line, or "<scope><TAB><name>" lines that set the scope per model),
    // converted with the index loaded once (the model catalog's thumbnails, tools/catalog_jobs.py --convert-list);
    // one status line per model, exit 1 if any failed.
    private static int ModelCmd(string[] args)
    {
        string name = args[1];
        if (Options.Parse(args, 2, ["--index", "--library", "--dungeon", "--scope"]) is not { } o
            || o["--index"] is not { } indexPath || o["--library"] is not { } libDir)
            return Usage();
        var library = new AssetLibrary(AssetIndex.Load(indexPath), libDir);
        if (name.StartsWith('@'))
        {
            int failed = 0;
            foreach (string raw in File.ReadAllLines(name[1..]))
            {
                string[] f = raw.Trim().Split('\t');
                if (f[0].Length == 0 || f[0].StartsWith('#'))
                    continue;
                (string? scope, string model) = f.Length >= 2 ? (f[0], f[1]) : (o["--scope"], f[0]);
                if (ScopedView(library, scope) is not { } v)
                {
                    Console.Error.WriteLine($"model: unknown scope {scope} for {model}");
                    failed++;
                    continue;
                }
                if (ConvertOne(v, library, model.EndsWith(".nif", StringComparison.OrdinalIgnoreCase) ? model : model + ".nif") == 1)
                    failed++;
            }
            return failed == 0 ? 0 : 1;
        }
        // A dungeon's piece, as its fixtures load: its dat<NNN>.mpk's nifproxy.csv and texproxy.csv applied.
        AssetLibrary? view = o["--dungeon"] is { } dat
            ? library.Dungeon(ZoneExport.DungeonScope(dat), dat)
            : ScopedView(library, o["--scope"]);
        if (view is null)
            return Usage();
        return ConvertOne(view, library, name);
    }

    // The library view a kind of model converts in (null: an unknown kind); no scope = the zone-first default.
    private static AssetLibrary? ScopedView(AssetLibrary library, string? scope) => scope switch
    {
        null or "" => library,
        "figures" => library.Scoped("figures", FigureFolders),
        "items" => library.Scoped("items", ItemFolders),
        "effects" => library.Scoped("effects", EffectFolders),
        _ => null,
    };

    private static int ConvertOne(AssetLibrary view, AssetLibrary library, string name)
    {
        ModelResult r = view.GetModel(name, reconvert: true);
        switch (r.Origin)
        {
            case AssetOrigin.Converted:
            case AssetOrigin.Override:
                Console.WriteLine($"{r.Origin.ToString().ToLowerInvariant()} {library.ManifestName(r.GlbPath!)}");
                return 0;
            case AssetOrigin.Unsupported:
                Console.WriteLine($"unsupported {r.Error}");
                return 0;
            case AssetOrigin.Missing:
                Console.Error.WriteLine($"model: {name} is not in the install index");
                return 3;
            default:
                Console.Error.WriteLine($"model: FAILED {r.Error}");
                return 1;
        }
    }
}
