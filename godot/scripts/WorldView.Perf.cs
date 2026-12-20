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
            "process_ms\tdraw_calls\tobjects\tprimitives\tvideo_mb\tnodes\tmesh_instances\tdistinct_meshes\trepeated_instances\n");
        System.IO.File.WriteAllText(dir.PathJoin("perf-repeats.tsv"), "pose\tcount\tmesh\n");
        Log.Print(Inv($"[perf] {s:0.#} s per pose, vsync off"));
    }

    private async System.Threading.Tasks.Task MeasurePose(string name, string dir)
    {
        if (_perfSeconds <= 0)
            return;
        await MeasureOne(name, dir);
        if (!_perfSplit)
            return;
        Viewport root = GetViewport();
        Viewport.Msaa msaa = root.Msaa3D;   // the project's setting (4x)
        Node3D?[] Parts(System.Func<ZoneParts, Node3D?> f) => _zones.Values.Select(f).ToArray();
        void Show(Node3D?[] nodes, bool on) { foreach (Node3D? n in nodes) if (n is not null) n.Visible = on; }
        var variants = new (string Name, System.Action Off, System.Action On)[]
        {
            ("noshadow", () => _sun.ShadowEnabled = false, () => _sun.ShadowEnabled = SunShadowsOn),
            ("nofog", () => _environment.FogEnabled = false, () => _environment.FogEnabled = _fogShare > 0),
            ("nosky", () => _environment.BackgroundMode = Godot.Environment.BGMode.Color,
                () => _environment.BackgroundMode = _environment.Sky is null ? Godot.Environment.BGMode.Color : Godot.Environment.BGMode.Sky),
            ("nomsaa", () => root.Msaa3D = Viewport.Msaa.Disabled, () => root.Msaa3D = msaa),
            ("halfres", () => root.Scaling3DScale = 0.5f, () => root.Scaling3DScale = 1f),
            ("noterrain", () => Show(Parts(z => z.Terrain), false), () => Show(Parts(z => z.Terrain), true)),
            ("noobjects", () => Show(Parts(z => z.Objects), false), () => Show(Parts(z => z.Objects), true)),
            ("nowater", () => Show(Parts(z => z.Water), false), () => Show(Parts(z => z.Water), true)),
            ("empty", () => { Show(Parts(z => z.Root), false); _entityRoot.Visible = false; },
                () => { Show(Parts(z => z.Root), true); _entityRoot.Visible = true; }),
        };
        foreach (var (variant, off, on) in variants)
        {
            off();
            await MeasureOne(name + ":" + variant, dir, listRepeats: false);
            on();
        }
    }

    private async System.Threading.Tasks.Task MeasureOne(string name, string dir, bool listRepeats = true)
    {
        Rid vp = GetViewport().GetViewportRid();
        var ms = new List<double>();
        double cpu = 0, gpu = 0, process = 0, draws = 0, objects = 0, prims = 0;
        ulong last = Time.GetTicksUsec();
        double until = Time.GetTicksMsec() / 1000.0 + _perfSeconds;
        // Two frames first, so the saved shot's frame doesn't count.
        for (int k = 0; k < 2; k++)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        last = Time.GetTicksUsec();
        while (Time.GetTicksMsec() / 1000.0 < until)
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            ulong now = Time.GetTicksUsec();
            ms.Add((now - last) / 1000.0);
            last = now;
            cpu += RenderingServer.ViewportGetMeasuredRenderTimeCpu(vp) + RenderingServer.GetFrameSetupTimeCpu();
            gpu += RenderingServer.ViewportGetMeasuredRenderTimeGpu(vp);
            process += Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000;
            draws += Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
            objects += Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame);
            prims += Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame);
        }
        if (ms.Count == 0)
            return;
        int n = ms.Count;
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
            Inv($"render cpu {cpu / n:0.00}, gpu {gpu / n:0.00}, process {process / n:0.00}; draws {draws / n:0}, objects {objects / n:0}, ") +
            Inv($"primitives {prims / n / 1000:0}k, video {videoMb:0} MB; mesh instances {instances} ({byMesh.Count} meshes, {repeated} repeated)"));
        System.IO.File.AppendAllText(_perfTsv!, Inv($"{name}\t{n}\t{1000 / avg:0.0}\t{avg:0.00}\t{P(0.5):0.00}\t{P(0.95):0.00}\t{P(0.99):0.00}\t") +
            Inv($"{sorted[^1]:0.00}\t{cpu / n:0.00}\t{gpu / n:0.00}\t{process / n:0.00}\t{draws / n:0}\t{objects / n:0}\t{prims / n:0}\t") +
            Inv($"{videoMb:0}\t{nodes:0}\t{instances}\t{byMesh.Count}\t{repeated}\n"));
        if (listRepeats)
            System.IO.File.AppendAllLines(dir.PathJoin("perf-repeats.tsv"),
            repeats.Take(25).Select(kv => $"{name}\t{kv.Value}\t{MeshLabel(kv.Key)}"));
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
