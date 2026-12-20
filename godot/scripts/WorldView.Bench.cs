// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView.Bench: a crowd benchmark, offline. `--crowd N` spawns N NPCs in a grid in front of the character through
// the same path a server's 0xDA takes, lets them load, then measures frame times for a while, logs [bench] lines and
// quits. `--crowd-models A,B,...` picks the models (default: a mix of creatures and humanoids); `--crowd-move` sends
// them walking to random nearby points every 4 s, as roaming NPCs do. Vsync and the frame cap are off for the run.
//
// Per frame it keeps what that frame did (entity update, ground probes and physics steps, clip switches, garbage
// collections, render CPU) beside how long the frame took, and reports what the slow frames have in common.
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private const ushort CrowdFirstId = 61000;
    private bool _crowdBench;
    private int _crowdCount;
    private bool _crowdMove;
    private double _crowdNextMove;
    private double _crowdMeasureFrom = -1, _crowdMeasureUntil = -1;
    private readonly System.Random _crowdRandom = new(1);
    private bool CrowdMeasuring => _crowdBench && _seconds >= _crowdMeasureFrom && _seconds < _crowdMeasureUntil;

    // This frame's work so far (Stopwatch ticks; the physics steps run before _Process in a frame).
    private long _crowdFrameInterp, _crowdFrameGround;
    private int _crowdFramePhysics;
    private bool _crowdFrameRetarget;
    private static int s_clipSwitches;
    private bool _crowdShot;
    private int _crowdSkip;
    private int _clipSwitchesBefore, _gc0, _gc1, _gc2;

    private readonly record struct CrowdFrame(double DeltaMs, double InterpMs, double GroundMs, int Physics, int Clips,
        int Gc0, int Gc1, int Gc2, double RenderCpuMs, bool Retarget, double Draws,
        double WorldMs = 0, double GpuMs = 0, int Canvas = 0, int Surface = 0, int Draw = 0, int Mesh = 0);

    // Pipeline compilations so far (Godot's counters run up): canvas, surface cache, while drawing, mesh loading. A
    // compilation while drawing is a stutter the first time a shader variant is needed.
    private (int Canvas, int Surface, int Draw, int Mesh) _pipelines;
    private long _crowdWorldLast;

    private static (int, int, int, int) Pipelines() => (
        (int)Performance.GetMonitor(Performance.Monitor.PipelineCompilationsCanvas),
        (int)Performance.GetMonitor(Performance.Monitor.PipelineCompilationsSurface),
        (int)Performance.GetMonitor(Performance.Monitor.PipelineCompilationsDraw),
        (int)Performance.GetMonitor(Performance.Monitor.PipelineCompilationsMesh));

    private readonly List<CrowdFrame> _crowdFrames = new();
    private long _crowdWorldFrom, _crowdAllocFrom;
    private System.TimeSpan _crowdPauseFrom;

    private void StartCrowdBench(string[] args)
    {
        int at = System.Array.IndexOf(args, "--crowd");
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out int n) || n < 0)
            return;
        ushort[] models = [56, 57, 60, 96, 425, 8];
        int m = System.Array.IndexOf(args, "--crowd-models");
        if (m >= 0 && m + 1 < args.Length)
            models = args[m + 1].Split(',').Select(s => ushort.TryParse(s, out ushort v) ? v : (ushort)0)
                .Where(v => v != 0).ToArray();
        _crowdBench = true;
        _crowdCount = n;
        _crowdMove = args.Contains("--crowd-move");
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = 0;
        // --scale3d X: the 3D scene drawn at X of the window's resolution and scaled up (the interface stays sharp), so a large
        // screen can be measured at a window's GPU load.
        int sc = System.Array.IndexOf(args, "--scale3d");
        if (sc >= 0 && sc + 1 < args.Length && float.TryParse(args[sc + 1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float scale3d) && scale3d is > 0.1f and <= 1f)
            GetViewport().Scaling3DScale = scale3d;
        Log.Print(Inv($"[bench] screens: ") + string.Join(", ", Enumerable.Range(0, DisplayServer.GetScreenCount()).Select(k =>
            Inv($"{k} {DisplayServer.ScreenGetSize(k).X}x{DisplayServer.ScreenGetSize(k).Y} {DisplayServer.ScreenGetRefreshRate(k):0} Hz"))));
        // Frame times follow the display on macOS even with vsync off, so the render's own CPU time is measured too.
        RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);

        // A square grid 150 units apart (3.75 m), starting 300 units south of the character, in front of it at heading 0.
        int side = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(n)));
        for (int k = 0; k < n; k++)
        {
            float x = _world.Position.X + 150 * (k % side - (side - 1) / 2f);
            float y = _world.Position.Y + 300 + 150 * (k / side);   // heading 0 faces south (+y): in front
            ushort model = models[k % models.Length];
            OnNpcSpawned(new DaocProtocol.Packets.NpcCreate((ushort)(CrowdFirstId + k), 0, 0, (ushort)_world.Position.Z,
                (uint)x, (uint)y, model, 50, 1, 0x40, $"npc {k}", ""));
        }
        // 20 s to load the figures and settle, then 20 s measured.
        _crowdMeasureFrom = _seconds + 20;
        _crowdMeasureUntil = _seconds + 40;
        _crowdNextMove = _seconds + 1;
        Log.Print($"[bench] crowd {n} ({string.Join(",", models)}){(_crowdMove ? ", walking" : ", standing")}");
    }

    private void UpdateCrowdBench(double delta)
    {
        if (!_crowdBench)
            return;
        bool retarget = false;
        if (_crowdMove && _seconds >= _crowdNextMove)
        {
            _crowdNextMove = _seconds + 4;
            retarget = true;
            for (int k = 0; k < _crowdCount; k++)
            {
                if (!_entities.TryGetValue((ushort)(CrowdFirstId + k), out Entity? e))
                    continue;
                // A point up to 200 units away; the speed (units/s) as a walking NPC's.
                float a = (float)(_crowdRandom.NextDouble() * Mathf.Tau), r = (float)(_crowdRandom.NextDouble() * 200);
                Vector3 to = e.Node.Position + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * r * RegionMetresPerUnit;
                (e.Destination, e.MoveSpeed, e.LastUpdate) = (to, 120, _seconds);
            }
        }
        if (CrowdMeasuring)
        {
            Rid vp = GetViewport().GetViewportRid();
            if (!_crowdShot)
            {
                // What the crowd looks like where it's measured (a dev shot: private/build, not progress). Saving it
                // takes ~130 ms, so this frame and the next (whose delta holds it) aren't measured.
                _crowdShot = true;
                _crowdSkip = 2;
                Image img = GetViewport().GetTexture().GetImage();
                img.SavePng(ProjectSettings.GlobalizePath("res://").PathJoin(
                    $"../private/build/crowdbench-{_crowdCount}{(_crowdMove ? "-walk" : "")}.png"));
            }
            if (_crowdSkip > 0)
            {
                if (--_crowdSkip == 0)
                {
                    (_gc0, _gc1, _gc2) = (System.GC.CollectionCount(0), System.GC.CollectionCount(1), System.GC.CollectionCount(2));
                    _clipSwitchesBefore = s_clipSwitches;
                    _sectionTicks = new long[FrameSections.Length];   // the world's frame, part by part (WorldView.Lap)
                    _sectionBytes = new long[FrameSections.Length];
                    (_physicsBytes, _physicsTicks) = (0, 0);
                    _crowdWorldFrom = _worldTicks;
                    (_crowdAllocFrom, _crowdPauseFrom) = (System.GC.GetTotalAllocatedBytes(), System.GC.GetTotalPauseDuration());
                    _pipelines = Pipelines();
                    _crowdWorldLast = _worldTicks;
                }
                (_crowdFrameInterp, _crowdFrameGround, _crowdFramePhysics) = (0, 0, 0);
                return;
            }
            int g0 = System.GC.CollectionCount(0), g1 = System.GC.CollectionCount(1), g2 = System.GC.CollectionCount(2);
            double tick = 1000.0 / Stopwatch.Frequency;
            (int Canvas, int Surface, int Draw, int Mesh) now = Pipelines();
            _crowdFrames.Add(new CrowdFrame(delta * 1000, _crowdFrameInterp * tick, _crowdFrameGround * tick, _crowdFramePhysics,
                s_clipSwitches - _clipSwitchesBefore, g0 - _gc0, g1 - _gc1, g2 - _gc2,
                RenderingServer.ViewportGetMeasuredRenderTimeCpu(vp) + RenderingServer.GetFrameSetupTimeCpu(),
                retarget || _crowdFrameRetarget, Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame),
                (_worldTicks - _crowdWorldLast) * tick, RenderingServer.ViewportGetMeasuredRenderTimeGpu(vp), now.Canvas - _pipelines.Canvas, now.Surface - _pipelines.Surface,
                now.Draw - _pipelines.Draw, now.Mesh - _pipelines.Mesh));
            (_pipelines, _crowdWorldLast) = (now, _worldTicks);
            (_gc0, _gc1, _gc2, _clipSwitchesBefore) = (g0, g1, g2, s_clipSwitches);
        }
        else if (_seconds >= _crowdMeasureUntil && _crowdMeasureUntil > 0)
        {
            _crowdMeasureUntil = -1;
            ReportCrowdBench();
            // The garbage made while measuring and the collector's pauses (what the slow frames with a collection hold).
            {
                double secs = _crowdMeasureFromSeconds();
                long alloc = System.GC.GetTotalAllocatedBytes() - _crowdAllocFrom;
                double pauseMs = (System.GC.GetTotalPauseDuration() - _crowdPauseFrom).TotalMilliseconds;
                System.GCMemoryInfo last = System.GC.GetGCMemoryInfo(System.GCKind.Any);
                Log.Print(Inv($"[bench] garbage {alloc / 1048576.0 / secs:0.0} MB/s over {secs:0} s; collector paused {pauseMs:0} ms in all; ") +
                    Inv($"last collection gen {last.Generation}, pause {(last.PauseDurations.Length > 0 ? last.PauseDurations[0].TotalMilliseconds : 0):0.0} ms, ") +
                    Inv($"heap {last.HeapSizeBytes / 1048576.0:0} MB, promoted {last.PromotedBytes / 1048576.0:0.0} MB, finalizable {last.FinalizationPendingCount}; ") +
                    $"server {System.Runtime.GCSettings.IsServerGC}, latency {System.Runtime.GCSettings.LatencyMode}");
            }
            if (_sectionTicks is { } sections && _crowdFrames.Count > 0)
            {
                double perFrame = 1000.0 / Stopwatch.Frequency / _crowdFrames.Count;
                Log.Print(Inv($"[bench] world per frame {(_worldTicks - _crowdWorldFrom) * perFrame:0.00} ms: ") + string.Join(", ", sections
                    .Select((t, k) => (Ms: t * perFrame, Name: FrameSections[k])).Where(x => x.Ms >= 0.05)
                    .OrderByDescending(x => x.Ms).Select(x => Inv($"{x.Name} {x.Ms:0.00}"))) + " ms (the rest: physics steps)");
                _sectionTicks = null;
                if (_sectionBytes is { } bytes)
                {
                    double perSecond = 1.0 / 1024 / _crowdMeasureFromSeconds();
                    Log.Print(Inv($"[bench] garbage KB/s by part: physics {_physicsBytes * perSecond:0}, ") + string.Join(", ", bytes
                        .Select((b, k) => (Kb: b * perSecond, Name: FrameSections[k])).Where(x => x.Kb >= 1)
                        .OrderByDescending(x => x.Kb).Select(x => Inv($"{x.Name} {x.Kb:0}"))));
                    _sectionBytes = null;
                }
            }
            CleanQuit.Quit(GetTree());
        }
        (_crowdFrameInterp, _crowdFrameGround, _crowdFramePhysics, _crowdFrameRetarget) = (0, 0, 0, false);
    }

    private double _crowdMeasureFromSeconds() => 20;   // the measured window (StartCrowdBench: 20 s after settling)

    private static string Inv(System.FormattableString f) => System.FormattableString.Invariant(f);

    private void ReportCrowdBench()
    {
        // A frame's delta is how long the frame before it took, so frame i's work is paired with delta i + 1.
        var rows = new List<(double Ms, CrowdFrame Work)>();
        for (int i = 0; i + 1 < _crowdFrames.Count; i++)
            rows.Add((_crowdFrames[i + 1].DeltaMs, _crowdFrames[i]));
        if (rows.Count == 0)
        {
            Log.Print("[bench] no frames measured");
            return;
        }
        double[] ms = rows.Select(r => r.Ms).OrderBy(v => v).ToArray();
        double P(double q) => ms[Mathf.Clamp((int)(q * ms.Length), 0, ms.Length - 1)];
        double avg = ms.Average();
        int loaded = Enumerable.Range(0, _crowdCount).Count(k => _entities.ContainsKey((ushort)(CrowdFirstId + k)));
        int on = DisplayServer.WindowGetCurrentScreen();
        Log.Print(Inv($"[bench] window: screen {on} ({DisplayServer.ScreenGetRefreshRate(on):0} Hz), {DisplayServer.WindowGetMode()}, ") +
            Inv($"{DisplayServer.WindowGetSize().X}x{DisplayServer.WindowGetSize().Y}, 3D at {GetViewport().Scaling3DScale:0.00}"));
        Log.Print(string.Concat(
            Inv($"[bench] npcs {_crowdCount} (present {loaded}) {(_crowdMove ? "walking" : "standing")}: frames {ms.Length}, fps {1000 / avg:0.0}, "),
            Inv($"frame ms avg {avg:0.00} p50 {P(0.5):0.00} p95 {P(0.95):0.00} p99 {P(0.99):0.00} max {ms[^1]:0.00}; "),
            Inv($"render cpu ms {rows.Average(r => r.Work.RenderCpuMs):0.00}, draw calls {rows.Average(r => r.Work.Draws):0}, "),
            Inv($"nodes {Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):0}")));

        // Slow frames: more than twice the median. What did they do, against the others?
        double slowAbove = 2 * P(0.5);
        void Group(string name, List<(double Ms, CrowdFrame Work)> g)
        {
            if (g.Count == 0)
            {
                Log.Print($"[bench]   {name}: none");
                return;
            }
            Log.Print(Inv($"[bench]   {name}: {g.Count} frames, ms {g.Average(r => r.Ms):0.0}; entity update {g.Average(r => r.Work.InterpMs):0.00}, ") +
                Inv($"ground {g.Average(r => r.Work.GroundMs):0.00} over {g.Average(r => r.Work.Physics):0.0} physics steps, ") +
                Inv($"clip switches {g.Average(r => r.Work.Clips):0.0}, render cpu {g.Average(r => r.Work.RenderCpuMs):0.00}; ") +
                Inv($"with gc0 {g.Count(r => r.Work.Gc0 > 0)}, gc1 {g.Count(r => r.Work.Gc1 > 0)}, gc2 {g.Count(r => r.Work.Gc2 > 0)}, ") +
                Inv($"retarget {g.Count(r => r.Work.Retarget)}; ") +
                Inv($"world {g.Average(r => r.Work.WorldMs):0.00}, gpu {g.Average(r => r.Work.GpuMs):0.00}; pipelines compiled in {g.Count(r => r.Work.Canvas + r.Work.Surface + r.Work.Draw + r.Work.Mesh > 0)}"));
        }
        Group(Inv($"slow (> {slowAbove:0.0} ms)"), rows.Where(r => r.Ms > slowAbove).ToList());
        Group("normal", rows.Where(r => r.Ms <= slowAbove).ToList());
        foreach (var (rowMs, w) in rows.OrderByDescending(r => r.Ms).Take(12))
            Log.Print(Inv($"[bench]   {rowMs:0.0} ms: update {w.InterpMs:0.00}, ground {w.GroundMs:0.00} / {w.Physics} steps, clips {w.Clips}, ") +
                Inv($"render cpu {w.RenderCpuMs:0.00}, gc {w.Gc0}/{w.Gc1}/{w.Gc2}{(w.Retarget ? ", retarget" : "")}, ") +
                Inv($"world {w.WorldMs:0.00}, gpu {w.GpuMs:0.00}, ") +
                Inv($"pipelines canvas/surface/draw/mesh {w.Canvas}/{w.Surface}/{w.Draw}/{w.Mesh}"));
        (int c, int sf, int d, int m) = Pipelines();
        Log.Print(Inv($"[bench] pipelines compiled in all (canvas/surface/draw/mesh): {c}/{sf}/{d}/{m}"));
    }
}
