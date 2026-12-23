using Godot;

namespace EodClient;

// --probe FILE: ground heights for a list of spots, offline, without walking there. Each line is "name X Y [ZTOP]" in region
// units (ZTOP defaults to 8600, above city roofs at 8000-8400); '#' starts a comment. After --probe-wait seconds (default 8:
// the zone and city collision around the start position have to be loaded), each spot gets the player's own floor rule
// (FloorBelow: the first standable surface down from ZTOP, so a roof wins over the street under it, as a drop would land) and
// one line "[probe] name x y z collider" is printed (z "none" when nothing is below). Used to check placements (the Midwinter
// display's pieces) against both city versions.
public partial class WorldView
{
    private System.Collections.Generic.List<(string Name, float X, float Y, float Top)>? _probes;
    private double _probeWait = 8;

    private void LoadProbes()
    {
        string[] args = OS.GetCmdlineUserArgs();
        int p = System.Array.IndexOf(args, "--probe");
        if (p < 0 || p + 1 >= args.Length)
            return;
        int w = System.Array.IndexOf(args, "--probe-wait");
        if (w >= 0 && w + 1 < args.Length && double.TryParse(args[w + 1], System.Globalization.CultureInfo.InvariantCulture, out double s))
            _probeWait = s;
        _probes = new();
        foreach (string raw in System.IO.File.ReadAllLines(ResolveArgPath(args[p + 1])))
        {
            string line = raw.Split('#')[0].Trim();
            string[] f = line.Split((char[]?) null, System.StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 3 || Floats(string.Join(' ', f[1..])) is not { Length: >= 2 } c)
                continue;
            _probes.Add((f[0], c[0], c[1], c.Length > 2 ? c[2] : 8600));
        }
        Log.Print($"[probe] {_probes.Count} spots, read after {_probeWait:0.#} s");
    }

    // Runs in the physics frame (rays are only reliable there).
    private void ProbeStep(double delta)
    {
        if (_probes is null)
            return;
        _probeWait -= delta;
        if (_probeWait > 0)
            return;
        foreach ((string name, float x, float y, float top) in _probes)
        {
            float? floor = FloorBelow(ToGodot(x, y, top));
            string what = _playerProbe?.GetCollider() is Node n ? n.Name : "-";
            Log.Print(floor is float g
                ? $"[probe] {name} {x:0} {y:0} {g / RegionMetresPerUnit:0} {what}"
                : $"[probe] {name} {x:0} {y:0} none -");
        }
        Log.Print("[probe] done");
        _probes = null;
    }
}
