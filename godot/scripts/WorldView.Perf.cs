// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView.Perf: the world benchmark, offline. With `--perf SECONDS` beside a shot set (`--shots FILE --shots-out DIR`),
// every pose is held for SECONDS after its shot is saved, with vsync and the frame cap off, and measured: frame times,
// the render's CPU and GPU time, draw calls, objects and primitives drawn, video memory. Each pose prints a [perf] line
// and a row of DIR/perf.tsv, so runs before and after a rendering change compare pose by pose (tools/perf.sh).
//
// Each pose also counts the visible mesh instances that share a mesh (the same model placed many times): the candidates
// for MultiMesh, listed in DIR/perf-repeats.tsv.
//
// With `--perf-split` each pose is measured again with one thing switched off at a time (sun shadows, fog, sky, MSAA,
// terrain, objects, water, everything), and once at half resolution: rows "<pose>:<variant>", so a pose's GPU time can be
// split by what it is spent on.
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private double _perfSeconds;
    private string? _perfTsv;
    private bool _perfSplit;

    private void StartPerf(string[] args, string dir)
    {
        int at = System.Array.IndexOf(args, "--perf");
        if (at < 0 || at + 1 >= args.Length || !double.TryParse(args[at + 1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double s) || s <= 0)
            return;
        _perfSeconds = s;
        _perfSplit = System.Array.IndexOf(args, "--perf-split") >= 0;
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = 0;
        // Frame times follow the display on macOS even with vsync off, so the render's own CPU and GPU times are measured too.
        RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
        DirAccess.MakeDirRecursiveAbsolute(dir);
        _perfTsv = dir.PathJoin("perf.tsv");
        System.IO.File.WriteAllText(_perfTsv, "pose\tframes\tfps\tavg_ms\tp50_ms\tp95_ms\tp99_ms\tmax_ms\trender_cpu_ms\tgpu_ms\t" +
            "process_peak_ms\tworld_ms\tdraw_calls\tobjects\tprimitives\tvideo_mb\tnodes\tmesh_instances\tdistinct_meshes\trepeated_instances\n");
        System.IO.File.WriteAllText(dir.PathJoin("perf-repeats.tsv"), "pose\tcount\tmesh\n");
        // Run with Godot's --debug and the visual profiler times each render pass on the GPU (perf-passes.tsv).
        _perfPasses = EngineDebugger.IsActive() && EngineDebugger.HasProfiler("visual");
        if (_perfPasses)
        {
            EngineDebugger.ProfilerEnable("visual", true);
            System.IO.File.WriteAllText(dir.PathJoin("perf-passes.tsv"), "pose\tpass\tgpu_ms\n");
        }
        Log.Print(Inv($"[perf] {s:0.#} s per pose, vsync off{(_perfPasses ? ", GPU time per pass" : "")}"));
    }

    private async System.Threading.Tasks.Task MeasurePose(string name, string dir)
    {
        if (_perfSeconds <= 0)
            return;
        await MeasureOne(name, dir);
        if (!_perfSplit)
            return;
        Viewport root = GetViewport();
        void Scale3d(float scale, bool fsr)
        {
            root.Scaling3DMode = fsr ? Viewport.Scaling3DModeEnum.Fsr : Viewport.Scaling3DModeEnum.Bilinear;
            root.Scaling3DScale = scale;
        }
        Viewport.Msaa msaa = root.Msaa3D;   // the project's setting (4x)
        Node3D?[] Parts(System.Func<ZoneParts, Node3D?> f) => _zones.Values.Select(f).ToArray();
        void SkyMode(Sky.RadianceSizeEnum? size, Sky.ProcessModeEnum? mode)
        {
            if (_environment.Sky is not { } sky)
                return;
            if (size is { } z)
                sky.RadianceSize = z;
            if (mode is { } m)
                sky.ProcessMode = m;
        }
        var flatSaved = new Dictionary<GeometryInstance3D, Material?>();
        var flat = new StandardMaterial3D { AlbedoColor = new Color(0.4f, 0.45f, 0.3f), Roughness = 1f };
        void FlatTerrain(Node3D?[] roots, bool on)
        {
            if (!on)
            {
                foreach ((GeometryInstance3D g, Material? m) in flatSaved)
                    if (IsInstanceValid(g))
                        g.MaterialOverride = m;
                flatSaved.Clear();
                return;
            }
            foreach (Node3D? r in roots)
                if (r is not null)
                    foreach (Node n in r.FindChildren("*", nameof(GeometryInstance3D), true, false))
                        if (n is GeometryInstance3D g)
                            (flatSaved[g], g.MaterialOverride) = (g.MaterialOverride, flat);
        }
        void Show(Node3D?[] nodes, bool on) { foreach (Node3D? n in nodes) if (n is not null) n.Visible = on; }
        var variants = new (string Name, System.Action Off, System.Action On)[]
        {
            ("noshadow", () => _sun.ShadowEnabled = false, () => _sun.ShadowEnabled = SunShadowsOn),
            ("nofog", () => _environment.FogEnabled = false, () => _environment.FogEnabled = _fogShare > 0),
            ("nosky", () => _environment.BackgroundMode = Godot.Environment.BGMode.Color,
                () => _environment.BackgroundMode = _environment.Sky is null ? Godot.Environment.BGMode.Color : Godot.Environment.BGMode.Sky),
            ("nomsaa", () => root.Msaa3D = Viewport.Msaa.Disabled, () => root.Msaa3D = msaa),
            // As Settings → Edge smoothing does: the cut-outs' edges follow MSAA.
            ("msaa2x", () => Smooth(ClientSettings.SmoothingKind.Msaa2x), () => Smooth(null)),
            ("msaa4x", () => Smooth(ClientSettings.SmoothingKind.Msaa4x), () => Smooth(null)),
            ("fxaa", () => Smooth(ClientSettings.SmoothingKind.Fxaa), () => Smooth(null)),
            ("smoothoff", () => Smooth(ClientSettings.SmoothingKind.Off), () => Smooth(null)),
            // The full-screen glow Modern particles turn on (NifParticles.ApplyGlow), for the flames brighter than white.
            ("noglow", () => { NifParticles.HoldGlow = true; _environment.GlowEnabled = false; },
                () => { NifParticles.HoldGlow = false; _environment.GlowEnabled = NifParticles.ModernOn; }),
            ("glowon", () => { NifParticles.HoldGlow = true; _environment.GlowEnabled = NifParticles.ModernOn; },
                () => NifParticles.HoldGlow = false),
            ("glowlinear", () => RenderingServer.EnvironmentGlowSetUseBicubicUpscale(false), () => RenderingServer.EnvironmentGlowSetUseBicubicUpscale(true)),
            ("halfres", () => root.Scaling3DScale = 0.5f, () => ClientSettings.ApplyRenderScale(root)),
            // The 3D resolution setting's steps, with its FSR 1 upscaling and with plain bilinear (what FSR costs).
            ("fsr75", () => Scale3d(0.75f, true), () => ClientSettings.ApplyRenderScale(root)),
            ("fsr67", () => Scale3d(0.67f, true), () => ClientSettings.ApplyRenderScale(root)),
            ("bilinear75", () => Scale3d(0.75f, false), () => ClientSettings.ApplyRenderScale(root)),
            ("sky64", () => SkyMode(Sky.RadianceSizeEnum.Size64, null), () => SkyMode(Sky.RadianceSizeEnum.Size256, null)),
            ("sky256", () => SkyMode(Sky.RadianceSizeEnum.Size256, null), () => { }),   // changes nothing: the noise floor
            ("sky32", () => SkyMode(Sky.RadianceSizeEnum.Size32, null), () => SkyMode(Sky.RadianceSizeEnum.Size256, null)),
            ("skyincr", () => SkyMode(null, Sky.ProcessModeEnum.Incremental), () => SkyMode(null, Sky.ProcessModeEnum.Automatic)),
            ("norefl", () => _environment.ReflectedLightSource = Godot.Environment.ReflectionSource.Disabled,
                () => _environment.ReflectedLightSource = Godot.Environment.ReflectionSource.Bg),
            ("noterrain", () => Show(Parts(z => z.Terrain), false), () => Show(Parts(z => z.Terrain), true)),
            // The ground with a plain material: what its triangles cost, apart from its layered shading.
            ("terrain_flat", () => FlatTerrain(Parts(z => z.Terrain), true), () => FlatTerrain(Parts(z => z.Terrain), false)),
            ("noobjects", () => Show(Parts(z => z.Objects), false), () => Show(Parts(z => z.Objects), true)),
            ("notrees", () => ShowObjects(n => !IsTreeModel(n)), () => ShowObjects(_ => true)),
            ("onlytrees", () => ShowObjects(IsTreeModel), () => ShowObjects(_ => true)),
            ("far150", () => ShowObjects(n => n.GlobalPosition.DistanceTo(_camera.GlobalPosition) <= 150), () => ShowObjects(_ => true)),
            ("far300", () => ShowObjects(n => n.GlobalPosition.DistanceTo(_camera.GlobalPosition) <= 300), () => ShowObjects(_ => true)),
            ("shadow120", () => _sun.DirectionalShadowMaxDistance = 120, () => _sun.DirectionalShadowMaxDistance = 250),
            ("shadow2split", () => _sun.DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits,
                () => _sun.DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits),
            ("shadow120_2split", () => (_sun.DirectionalShadowMaxDistance, _sun.DirectionalShadowMode) = (120, DirectionalLight3D.ShadowMode.Parallel2Splits),
                () => (_sun.DirectionalShadowMaxDistance, _sun.DirectionalShadowMode) = (250, DirectionalLight3D.ShadowMode.Parallel4Splits)),
            // The Settings → Trees distances, by the same per-instance visibility range.
            ("trees250", () => TreeRangeAll(250), ApplyTreeDistance),
            ("trees400", () => TreeRangeAll(400), ApplyTreeDistance),
            ("trees600", () => TreeRangeAll(600), ApplyTreeDistance),
            // What makes a tree cost: its cut-outs drawn as plain cuts (no alpha to coverage, which puts them in the
            // transparent pass and smooths nothing without MSAA), drawn opaque (no cut at all), or unshaded.
            ("trees_cut", () => TreeMaterials("cut", b => b.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor
                && b.AlphaAntialiasingMode != BaseMaterial3D.AlphaAntiAliasing.Off
                && (b.AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.Off) == BaseMaterial3D.AlphaAntiAliasing.Off), RestoreTreeMaterials),
            ("trees_opaque", () => TreeMaterials("opaque", b => b.Transparency != BaseMaterial3D.TransparencyEnum.Disabled
                && (b.Transparency = BaseMaterial3D.TransparencyEnum.Disabled) == BaseMaterial3D.TransparencyEnum.Disabled), RestoreTreeMaterials),
            ("trees_unshaded", () => TreeMaterials("unshaded", b => (b.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded) == BaseMaterial3D.ShadingModeEnum.Unshaded),
                RestoreTreeMaterials),
            ("nowater", () => Show(Parts(z => z.Water), false), () => Show(Parts(z => z.Water), true)),
            ("empty", () => { Show(Parts(z => z.Root), false); _entityRoot.Visible = false; ListDrawn(name); },
                () => { Show(Parts(z => z.Root), true); _entityRoot.Visible = true; }),
        };
        // The empty scene's own cost, split further: with the interface hidden, without MSAA, without the sky, and all three
        // with the sun off too ("bare": what a frame costs with nothing in it).
        bool glow = _environment.GlowEnabled;
        Viewport.ScreenSpaceAAEnum ssaa = root.ScreenSpaceAA;
        CanvasLayer[] huds = FindChildren("*", nameof(CanvasLayer), true, false).OfType<CanvasLayer>().Where(c => c.Visible).ToArray();
        void Empty(bool on) { Show(Parts(z => z.Root), !on); _entityRoot.Visible = !on; }
        void Hud(bool on) { foreach (CanvasLayer c in huds) c.Visible = on; }
        System.Action sky = () => _environment.BackgroundMode = _environment.Sky is null ? Godot.Environment.BGMode.Color : Godot.Environment.BGMode.Sky;
        variants =
        [
            .. variants,
            ("empty_nohud", () => { Empty(true); Hud(false); }, () => { Empty(false); Hud(true); }),
            // The whole scene as a player sees it: without the dev panels (F12), and without any interface at all.
            ("nodev", () => _dev.PanelsVisible = false, () => _dev.PanelsVisible = true),
            ("nohud", () => Hud(false), () => Hud(true)),
            ("empty_nomsaa", () => { Empty(true); root.Msaa3D = Viewport.Msaa.Disabled; }, () => { Empty(false); root.Msaa3D = msaa; }),
            ("empty_nosky", () => { Empty(true); _environment.BackgroundMode = Godot.Environment.BGMode.Color; }, () => { Empty(false); sky(); }),
            ("empty_nosun", () => { Empty(true); _sun.Visible = false; }, () => { Empty(false); _sun.Visible = true; }),
            ("empty_nofog", () => { Empty(true); _environment.FogEnabled = false; }, () => { Empty(false); _environment.FogEnabled = _fogShare > 0; }),
            ("empty_noshadow", () => { Empty(true); _sun.ShadowEnabled = false; }, () => { Empty(false); _sun.ShadowEnabled = SunShadowsOn; }),
            ("empty_noglow", () => { Empty(true); NifParticles.HoldGlow = true; _environment.GlowEnabled = false; },
                () => { Empty(false); NifParticles.HoldGlow = false; _environment.GlowEnabled = glow; }),
            ("empty_nofxaa", () => { Empty(true); root.ScreenSpaceAA = Viewport.ScreenSpaceAAEnum.Disabled; }, () => { Empty(false); root.ScreenSpaceAA = ssaa; }),
            ("nosun", () => _sun.Visible = false, () => _sun.Visible = true),
            ("bare", () => { Empty(true); Hud(false); root.Msaa3D = Viewport.Msaa.Disabled; _environment.BackgroundMode = Godot.Environment.BGMode.Color;
                    _environment.FogEnabled = false; _sun.Visible = false; },
                () => { Empty(false); Hud(true); root.Msaa3D = msaa; sky(); _environment.FogEnabled = _fogShare > 0; _sun.Visible = true; }),
        ];
        // --perf-variants a,b,c: only those variants.
        string[] args = OS.GetCmdlineUserArgs();
        int only = System.Array.IndexOf(args, "--perf-variants");
        string[]? wanted = only >= 0 && only + 1 < args.Length ? args[only + 1].Split(',') : null;
        bool pictures = System.Array.IndexOf(args, "--perf-pictures") >= 0;
        Log.Print(Inv($"[perf] {name}: sun visible {_sun.Visible}, shadows {_sun.ShadowEnabled}, fog {_environment.FogEnabled}, glow {_environment.GlowEnabled}, far plane {_camera.Far:0} m"));
        foreach (var (variant, off, on) in variants)
        {
            if (wanted is not null && !wanted.Contains(variant))
                continue;
            off();
            // --perf-pictures: a picture of every variant (which part of the scene draws something).
            if (pictures || variant is "nomsaa" or "msaa2x" or "msaa4x" or "fxaa" or "trees_cut" or "fsr75" or "fsr67" or "bilinear75" or "noglow" or "glowon" or "sky64" or "sky32" or "sky256" or "skyincr")   // choices that change the look: compare it too
            {
                for (int k = 0; k < 4; k++)
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                GetViewport().GetTexture().GetImage().SavePng(dir.PathJoin($"{name}-{variant}.png"));
            }
            await MeasureOne(name + ":" + variant, dir, listRepeats: false);
            on();
        }
    }

    private bool _perfPasses;

    // GPU time between each captured timestamp and the next, added up by the first one's name (the frame the device last
    // finished; the names are the renderer's own: "Render Opaque Pass", "Tonemap", ...).
    private static void AddPasses(Dictionary<string, double> passes, ref ulong lastFrame)
    {
        RenderingDevice? rd = RenderingServer.GetRenderingDevice();
        if (rd is null || rd.GetCapturedTimestampsFrame() == lastFrame)
            return;
        lastFrame = rd.GetCapturedTimestampsFrame();
        uint count = rd.GetCapturedTimestampsCount();
        for (uint k = 0; k + 1 < count; k++)
        {
            string pass = rd.GetCapturedTimestampName(k);
            if (pass.StartsWith("vp_") || pass.StartsWith('<') || pass.StartsWith('>'))
                continue;   // viewport markers and nesting brackets: their span covers the passes inside
            passes[pass] = passes.GetValueOrDefault(pass)
                + (rd.GetCapturedTimestampGpuTime(k + 1) - rd.GetCapturedTimestampGpuTime(k)) / 1e6;   // nanoseconds
        }
    }

    private async System.Threading.Tasks.Task MeasureOne(string name, string dir, bool listRepeats = true)
    {
        var passes = new Dictionary<string, double>();
        ulong passFrame = 0;
        int passFrames = 0;
        Rid vp = GetViewport().GetViewportRid();
        var ms = new List<double>();
        double cpu = 0, gpu = 0, process = 0, draws = 0, objects = 0, prims = 0;
        long worldFrom = 0;
        ulong last = Time.GetTicksUsec();
        double until = Time.GetTicksMsec() / 1000.0 + _perfSeconds;
        // Ten frames first, so the saved shot's frame and a switch's one-off stall (MSAA buffers, shader compiles) don't count.
        for (int k = 0; k < 10; k++)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        last = Time.GetTicksUsec();
        worldFrom = _worldTicks;
        _sectionTicks = new long[FrameSections.Length];
        while (Time.GetTicksMsec() / 1000.0 < until)
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            ulong now = Time.GetTicksUsec();
            ms.Add((now - last) / 1000.0);
            last = now;
            cpu += RenderingServer.ViewportGetMeasuredRenderTimeCpu(vp) + RenderingServer.GetFrameSetupTimeCpu();
            gpu += RenderingServer.ViewportGetMeasuredRenderTimeGpu(vp);
            // The engine's process time is the slowest frame of the last second (Main::iteration's process_max), not this
            // frame's: a peak. world_ms below is this view's own callbacks, per frame.
            process += Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000;
            draws += Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
            objects += Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame);
            prims += Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame);
            if (_perfPasses)
            {
                ulong before = passFrame;
                AddPasses(passes, ref passFrame);
                if (passFrame != before)
                    passFrames++;
            }
        }
        if (passFrames > 0)
        {
            var top = passes.Select(kv => (Pass: kv.Key, Ms: kv.Value / passFrames)).Where(x => x.Ms >= 0.02)
                .OrderByDescending(x => x.Ms).ToList();
            Log.Print($"[perf] {name} gpu by pass: " + string.Join(", ", top.Take(12).Select(x => Inv($"{x.Pass} {x.Ms:0.00}"))) + " ms");
            System.IO.File.AppendAllLines(dir.PathJoin("perf-passes.tsv"), top.Select(x => Inv($"{name}\t{x.Pass}\t{x.Ms:0.000}")));
        }
        if (ms.Count == 0)
            return;
        int n = ms.Count;
        double worldMs = (_worldTicks - worldFrom) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / n;
        long[] sections = _sectionTicks;
        _sectionTicks = null;
        Log.Print($"[perf] {name} world per frame: " + string.Join(", ", sections
            .Select((t, k) => (Ms: t * 1000.0 / System.Diagnostics.Stopwatch.Frequency / n, Name: FrameSections[k]))
            .Where(x => x.Ms >= 0.05).OrderByDescending(x => x.Ms).Select(x => $"{x.Name} {x.Ms:0.00}")) + " ms");
        double[] sorted = ms.OrderBy(v => v).ToArray();
        double P(double q) => sorted[Mathf.Clamp((int)(q * n), 0, n - 1)];
        double avg = ms.Average();
        double videoMb = Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / (1024 * 1024);
        double nodes = Performance.GetMonitor(Performance.Monitor.ObjectNodeCount);

        // Visible mesh instances by mesh: the same model placed many times draws once per copy today.
        var byMesh = new Dictionary<Mesh, int>();
        int instances = 0;
        var stack = new Stack<Node>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            Node node = stack.Pop();
            if (node is CanvasItem)
                continue;
            if (node is Node3D n3 && !n3.Visible)
                continue;
            if (node is MeshInstance3D mi && mi.Mesh is Mesh mesh)
            {
                instances++;
                byMesh[mesh] = byMesh.GetValueOrDefault(mesh) + 1;
            }
            foreach (Node child in node.GetChildren())
                stack.Push(child);
        }
        var repeats = byMesh.Where(kv => kv.Value > 1).OrderByDescending(kv => kv.Value).ToList();
        int repeated = repeats.Sum(kv => kv.Value);

        Log.Print(Inv($"[perf] {name}: fps {1000 / avg:0.0}, frame ms avg {avg:0.00} p95 {P(0.95):0.00} p99 {P(0.99):0.00} max {sorted[^1]:0.00}; ") +
            Inv($"render cpu {cpu / n:0.00}, gpu {gpu / n:0.00}, process peak {process / n:0.00}, world {worldMs:0.00}; draws {draws / n:0}, objects {objects / n:0}, ") +
            Inv($"primitives {prims / n / 1000:0}k, video {videoMb:0} MB; mesh instances {instances} ({byMesh.Count} meshes, {repeated} repeated)"));
        System.IO.File.AppendAllText(_perfTsv!, Inv($"{name}\t{n}\t{1000 / avg:0.0}\t{avg:0.00}\t{P(0.5):0.00}\t{P(0.95):0.00}\t{P(0.99):0.00}\t") +
            Inv($"{sorted[^1]:0.00}\t{cpu / n:0.00}\t{gpu / n:0.00}\t{process / n:0.00}\t{worldMs:0.00}\t{draws / n:0}\t{objects / n:0}\t{prims / n:0}\t") +
            Inv($"{videoMb:0}\t{nodes:0}\t{instances}\t{byMesh.Count}\t{repeated}\n"));
        if (listRepeats)
            System.IO.File.AppendAllLines(dir.PathJoin("perf-repeats.tsv"),
            repeats.Take(25).Select(kv => $"{name}\t{kv.Value}\t{MeshLabel(kv.Key)}"));
    }

    // The placed objects (zone.csv rows, under each zone's Objects) shown or hidden by a test on the placed model.
    private void ShowObjects(System.Func<Node3D, bool> show)
    {
        foreach (ZoneParts z in _zones.Values)
            if (z.Objects is not null)
                foreach (Node c in z.Objects.GetChildren())
                    if (c is Node3D n)
                        n.Visible = show(n);
    }

    private readonly System.Collections.Generic.List<(MeshInstance3D Mesh, int Surface, Material? Before)> _treeMaterialsBefore = [];

    // Gives every tree surface a changed copy of its material (the classic-lit version when Classic lighting is on);
    // change returns false to leave a material as it is. Logs how many surfaces and distinct materials changed.
    private void TreeMaterials(string what, System.Func<BaseMaterial3D, bool> change)
    {
        var copies = new System.Collections.Generic.Dictionary<BaseMaterial3D, Material?>();
        int surfaces = 0, total = 0;
        foreach (Node tree in GetTree().GetNodesInGroup(TreeGroup))
            foreach (Node n in tree.FindChildren("*", "MeshInstance3D", true, false))
            {
                var mi = (MeshInstance3D)n;
                if (mi.Mesh is null)
                    continue;
                for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                {
                    total++;
                    if (ClassicLighting.Source(mi.GetActiveMaterial(s)) is not { } src)
                        continue;
                    if (!copies.TryGetValue(src, out Material? copy))
                    {
                        var b = (BaseMaterial3D)src.Duplicate();
                        copy = change(b) ? ClassicLighting.Wrap(b) : null;
                        copies[src] = copy;
                    }
                    if (copy is null)
                        continue;
                    _treeMaterialsBefore.Add((mi, s, mi.GetSurfaceOverrideMaterial(s)));
                    mi.SetSurfaceOverrideMaterial(s, copy);
                    surfaces++;
                }
            }
        Log.Print($"[perf] trees {what}: {surfaces} of {total} surface(s), {copies.Values.Count(c => c is not null)} of {copies.Count} material(s) changed");
    }

    private void RestoreTreeMaterials()
    {
        foreach (var (mi, s, before) in _treeMaterialsBefore)
            if (GodotObject.IsInstanceValid(mi))
                mi.SetSurfaceOverrideMaterial(s, before);
        _treeMaterialsBefore.Clear();
    }

    private void Smooth(ClientSettings.SmoothingKind? kind)
    {
        if (kind is { } k)
            ClientSettings.ApplySmoothing(GetTree().Root, k);
        else
            ClientSettings.ApplySmoothing(GetTree().Root);
        UpdateManuscript();
    }

    private void TreeRangeAll(float metres)
    {
        foreach (Node tree in GetTree().GetNodesInGroup(TreeGroup))
            SetTreeRange(tree, metres);
    }

    private bool IsTreeModel(Node3D placed) => placed.HasMeta("glb")
        && (_treeModels ?? []).Contains(System.IO.Path.GetFileNameWithoutExtension(placed.GetMeta("glb").AsString()).ToLowerInvariant());

    // --list-drawn: ListDrawn with every zone and entity hidden, then shown again.
    private void ListDrawnEmpty(string pose)
    {
        foreach (ZoneParts z in _zones.Values)
            z.Root.Visible = false;
        _entityRoot.Visible = false;
        ListDrawn(pose);
        foreach (ZoneParts z in _zones.Values)
            z.Root.Visible = true;
        _entityRoot.Visible = true;
    }

    // What still draws with every zone and entity hidden: visible geometry anywhere in the tree, grouped by where it hangs
    // (the first two levels below the tree's root, then the node's type), and every SubViewport with its update mode.
    private void ListDrawn(string pose)
    {
        var groups = new SortedDictionary<string, int>();
        var stack = new Stack<Node>();
        stack.Push(GetTree().Root);
        while (stack.Count > 0)
        {
            Node node = stack.Pop();
            if (node is Node3D n3 && !n3.Visible)
                continue;
            if (node is CanvasItem ci && !ci.Visible)
                continue;
            if (node is SubViewport sv)
                Log.Print($"[perf] {pose}: SubViewport {sv.GetPath()} update {sv.RenderTargetUpdateMode} size {sv.Size}");
            if (node is CanvasItem && node.GetClass() is string cls)
            {
                string[] cp = node.GetPath().ToString().Split('/', System.StringSplitOptions.RemoveEmptyEntries);
                string ck = "2D " + string.Join('/', cp.Take(System.Math.Min(4, cp.Length - 1)));
                groups[ck] = groups.GetValueOrDefault(ck) + 1;
            }
            if (node is GeometryInstance3D or Light3D or Decal or ReflectionProbe or VoxelGI)
            {
                string path = node.GetPath().ToString();
                string[] parts = path.Split('/', System.StringSplitOptions.RemoveEmptyEntries);
                string key = string.Join('/', parts.Take(System.Math.Min(5, parts.Length - 1))) + " : " + node.GetClass()
                    + (node is MeshInstance3D { Mesh: Mesh m } ? " " + MeshLabel(m) : "");
                groups[key] = groups.GetValueOrDefault(key) + 1;
            }
            foreach (Node child in node.GetChildren())
                stack.Push(child);
        }
        foreach (var (key, count) in groups.OrderByDescending(kv => kv.Value).Take(40))
            Log.Print($"[perf] {pose}: still shown {count} x {key}");
    }

    // A mesh's name for the repeats list: its resource name, else its file, else the first surface's material.
    private static string MeshLabel(Mesh mesh)
    {
        if (!string.IsNullOrEmpty(mesh.ResourceName))
            return mesh.ResourceName;
        if (!string.IsNullOrEmpty(mesh.ResourcePath))
            return mesh.ResourcePath.GetFile();
        return mesh.GetSurfaceCount() > 0 && mesh.SurfaceGetMaterial(0) is Material m && !string.IsNullOrEmpty(m.ResourceName)
            ? "material " + m.ResourceName
            : "(unnamed)";
    }
}
