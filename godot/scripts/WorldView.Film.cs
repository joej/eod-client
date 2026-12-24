using Godot;

namespace EodClient;

// Scripted camera flights, for recorded clips (Godot's movie maker: godot-mono --path godot --write-movie out.avi --fixed-fps 60
// -- --offline ... --campath FILE). Offline only, no input: the free camera follows the path and the character is hidden.
//
// --campath FILE: key lines "T X Y Z YAW PITCH [FOV]" (T seconds from the path's start; position in region units; yaw degrees
//   clockwise from north, pitch degrees, negative = down, as in --campose; FOV degrees, default retail's). A Catmull-Rom curve runs
//   through the positions and the angles, so the camera glides through each key without stopping. Comment lines start with '#';
//   "# start: S" waits S seconds after the world opens (the zone, city and objects load), default 10; "# quit" ends the run one
//   second after the last key (the movie maker writes its file on quit). The frame the path starts on is printed
//   ("[campath] start frame N"), so a recording can be cut there.
// --display FILE: places scenes made of server objects and NPCs, through the same paths a server's 0xD9 / 0xDA take, at given
//   spots. Line "midwinter REALM X Y Z HEADING" puts OpenDAoC-seasonal's Midwinter display there (tree, two presents, Yule fire,
//   two banners, Jack Frost) with that script's offsets (Midwinter.cs Place(): right/forward turned to the tree's heading, every
//   piece at the tree's z), REALM alb, mid or hib. Line "object MODEL X Y Z HEADING [NAME]" and "npc MODEL X Y Z HEADING [NAME]"
//   place one each.
// --film OPTIONS: a look for recordings only, applied when the path starts (the saved settings and normal play are untouched).
//   Comma-separated: tonemap=agx|filmic|aces|linear, exposure=E, white=W, ssao[=INTENSITY], glow[=INTENSITY], fog=DENSITY (volumetric
//   haze per metre), dof=METRES (far blur from there, a soft fall-off), sat=S, contrast=C. All ours: retail has none of these.
public partial class WorldView
{
    private readonly record struct CamKey(double T, Vector3 Pos, float Yaw, float Pitch, float Fov);
    private System.Collections.Generic.List<CamKey>? _camPath;
    private double _camPathWait = 10, _camPathAt = -1;
    private bool _camPathQuit;

    private void LoadFilm()
    {
        string[] args = OS.GetCmdlineUserArgs();
        // --smoothing off|fxaa|msaa2x|msaa4x: edge smoothing for this run only (the saved setting is untouched), e.g. 4x for a recording.
        int sm = System.Array.IndexOf(args, "--smoothing");
        if (sm >= 0 && sm + 1 < args.Length && System.Enum.TryParse(args[sm + 1], true, out ClientSettings.SmoothingKind kind))
            ClientSettings.ApplySmoothing(GetTree().Root, kind);
        int d = System.Array.IndexOf(args, "--display");
        if (d >= 0 && d + 1 < args.Length)
        {
            string[] lines = System.IO.File.ReadAllLines(ResolveArgPath(args[d + 1]));
            GetTree().CreateTimer(1).Timeout += () => PlaceDisplay(lines);
        }
        int p = System.Array.IndexOf(args, "--campath");
        if (p < 0 || p + 1 >= args.Length)
            return;
        _camPath = new();
        foreach (string raw in System.IO.File.ReadAllLines(ResolveArgPath(args[p + 1])))
        {
            string line = raw.Trim();
            if (line.StartsWith('#'))
            {
                string c = line.TrimStart('#').Trim();
                if (c.StartsWith("start:", System.StringComparison.Ordinal)
                    && double.TryParse(c["start:".Length..], System.Globalization.CultureInfo.InvariantCulture, out double s))
                    _camPathWait = s;
                else if (c == "quit")
                    _camPathQuit = true;
                continue;
            }
            if (Floats(line) is not { Length: >= 6 } k)
                continue;
            _camPath.Add(new CamKey(k[0], ToGodot(k[1], k[2], k[3]), -Mathf.DegToRad(k[4]), Mathf.DegToRad(k[5]),
                k.Length > 6 ? k[6] : ClientSettings.RetailFieldOfView));
        }
        _camPath.Sort((a, b) => a.T.CompareTo(b.T));
        // Unwrap the yaws, so a turn through north goes the short way and a full circle keeps turning.
        for (int i = 1; i < _camPath.Count; i++)
        {
            float y = _camPath[i].Yaw, prev = _camPath[i - 1].Yaw;
            while (y - prev > Mathf.Pi) y -= Mathf.Tau;
            while (y - prev < -Mathf.Pi) y += Mathf.Tau;
            _camPath[i] = _camPath[i] with { Yaw = y };
        }
        if (_camPath.Count < 2)
        {
            Log.Print("[campath] needs two keys or more");
            _camPath = null;
            return;
        }
        SetChase(false);
        ShowNames(false);
        Log.Print($"[campath] {_camPath.Count} keys, {_camPath[^1].T:0.#} s, starts {_camPathWait:0.#} s after the world opens");
    }

    // Called each frame before the free camera applies its yaw and pitch.
    private void CamPathStep(double delta)
    {
        if (_camPath is null)
            return;
        _body.Visible = false;
        if (_camPathAt < 0)
        {
            _camPathWait -= delta;
            ApplyCamKey(_camPath[0].Pos, _camPath[0].Yaw, _camPath[0].Pitch, _camPath[0].Fov);   // hold the first view
            if (_camPathWait > 0)
                return;
            _camPathAt = 0;
            ApplyFilmLook();
            Log.Print($"[campath] start frame {Engine.GetFramesDrawn()}");
        }
        else
            _camPathAt += delta;
        var keys = _camPath;
        double t = System.Math.Min(_camPathAt, keys[^1].T);
        int i = 0;
        while (i < keys.Count - 2 && keys[i + 1].T <= t)
            i++;
        CamKey k0 = keys[System.Math.Max(i - 1, 0)], k1 = keys[i], k2 = keys[i + 1], k3 = keys[System.Math.Min(i + 2, keys.Count - 1)];
        float u = (float)((t - k1.T) / System.Math.Max(k2.T - k1.T, 1e-6));
        ApplyCamKey(CatmullRom(k0.Pos, k1.Pos, k2.Pos, k3.Pos, u),
            CatmullRom(k0.Yaw, k1.Yaw, k2.Yaw, k3.Yaw, u), CatmullRom(k0.Pitch, k1.Pitch, k2.Pitch, k3.Pitch, u),
            CatmullRom(k0.Fov, k1.Fov, k2.Fov, k3.Fov, u));
        if (_camPathAt >= keys[^1].T + 1 && _camPathQuit)
        {
            Log.Print($"[campath] end frame {Engine.GetFramesDrawn()}");
            _camPath = null;
            GetTree().Quit();
        }
    }

    private void ApplyFilmLook()
    {
        string[] args = OS.GetCmdlineUserArgs();
        int f = System.Array.IndexOf(args, "--film");
        if (f < 0 || f + 1 >= args.Length)
            return;
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        Godot.Environment e = _environment;
        foreach (string opt in args[f + 1].Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries))
        {
            string[] kv = opt.Split('=', 2);
            string key = kv[0];
            float v = kv.Length > 1 && float.TryParse(kv[1], ci, out float n) ? n : float.NaN;
            float Or(float d) => float.IsNaN(v) ? d : v;
            switch (key)
            {
                case "tonemap":
                    e.TonemapMode = kv.Length > 1 ? kv[1] switch
                    {
                        "agx" => Godot.Environment.ToneMapper.Agx,
                        "filmic" => Godot.Environment.ToneMapper.Filmic,
                        "aces" => Godot.Environment.ToneMapper.Aces,
                        _ => Godot.Environment.ToneMapper.Linear,
                    } : Godot.Environment.ToneMapper.Filmic;
                    break;
                case "exposure": e.TonemapExposure = Or(1); break;
                case "white": e.TonemapWhite = Or(1); e.TonemapAgxWhite = Or(1); break;
                case "ssao": e.SsaoEnabled = true; e.SsaoRadius = 1.2f; e.SsaoIntensity = Or(1.5f); e.SsaoDetail = 0.5f; break;
                case "glow":
                    e.GlowEnabled = true; e.GlowIntensity = Or(0.8f); e.GlowBloom = 0.03f; e.GlowHdrThreshold = 0.85f;
                    e.GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Softlight;
                    break;
                case "fog":
                    e.VolumetricFogEnabled = true; e.VolumetricFogDensity = Or(0.01f); e.VolumetricFogAlbedo = new Color(0.75f, 0.78f, 0.9f);
                    e.VolumetricFogLength = 160; e.VolumetricFogGIInject = 0.5f;
                    break;
                case "dof":
                    _camera.Attributes = new CameraAttributesPractical
                    {
                        DofBlurFarEnabled = true, DofBlurFarDistance = Or(30), DofBlurFarTransition = Or(30), DofBlurAmount = 0.06f,
                    };
                    break;
                case "sat": e.AdjustmentEnabled = true; e.AdjustmentSaturation = Or(1); break;
                case "contrast": e.AdjustmentEnabled = true; e.AdjustmentContrast = Or(1); break;
                default: Log.Print($"[film] unknown option {opt}"); break;
            }
        }
        Log.Print($"[film] {args[f + 1]}");
    }

    private void ApplyCamKey(Vector3 pos, float yaw, float pitch, float fov)
    {
        _camera.GlobalPosition = pos;
        (_camYaw, _camPitch) = (yaw, pitch);
        _camera.Fov = fov;
    }

    private static float CatmullRom(float p0, float p1, float p2, float p3, float u) =>
        0.5f * (2 * p1 + (-p0 + p2) * u + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u + (-p0 + 3 * p1 - 3 * p2 + p3) * u * u * u);

    private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float u) =>
        new(CatmullRom(p0.X, p1.X, p2.X, p3.X, u), CatmullRom(p0.Y, p1.Y, p2.Y, p3.Y, u), CatmullRom(p0.Z, p1.Z, p2.Z, p3.Z, u));

    // Midwinter.cs (opendaoc-seasonal) models and offsets: (name, model, right, forward); Jack Frost is model 2349 at (150, 160).
    private static readonly (string Name, int Model, int Right, int Forward)[] MidwinterPieces =
    [
        ("Midwinter Tree", -1, 0, 0), ("Midwinter Presents", 4119, -90, 70), ("Midwinter Presents", 4120, 80, 90),
        ("Yule Fire", 4135, 0, 320), ("Midwinter Banner", -2, -260, 0), ("Midwinter Banner", -2, 260, 0),
    ];

    private void PlaceDisplay(string[] lines)
    {
        ushort oid = 61000;
        foreach (string raw in lines)
        {
            string[] f = raw.Split('#')[0].Split((char[]?) null, System.StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 6)
                continue;
            if (f[0] == "midwinter" && Floats(string.Join(' ', f[2..6])) is { Length: 4 } m)
            {
                (int tree, int banner) = f[1] switch { "alb" => (4116, 4122), "hib" => (4118, 4123), _ => (4117, 4124) };
                ushort heading = (ushort)m[3];
                foreach ((string name, int model, int right, int forward) in MidwinterPieces)
                {
                    (uint x, uint y) = Turned(m[0], m[1], heading, right, forward);
                    OnWorldObject(new DaocProtocol.Packets.ObjectCreate(oid++, heading, (ushort)m[2], x, y, (ushort)(model == -1 ? tree : model == -2 ? banner : model), name));
                }
                (uint jx, uint jy) = Turned(m[0], m[1], heading, 150, 160);
                OnNpcSpawned(new DaocProtocol.Packets.NpcCreate(oid++, 0, heading, (ushort)m[2], jx, jy, 2349, 50, 50, 0x10, "Jack Frost", "Midwinter"));
                Log.Print($"[display] midwinter {f[1]} at {m[0]:0} {m[1]:0} {m[2]:0} heading {heading}");
            }
            else if ((f[0] == "object" || f[0] == "npc") && Floats(string.Join(' ', f[1..6])) is { Length: 5 } o)
            {
                string name = f.Length > 6 ? string.Join(' ', f[6..]) : $"{f[0]} {o[0]:0}";
                if (f[0] == "object")
                    OnWorldObject(new DaocProtocol.Packets.ObjectCreate(oid++, (ushort)o[4], (ushort)o[3], (uint)o[1], (uint)o[2], (ushort)o[0], name));
                else
                    OnNpcSpawned(new DaocProtocol.Packets.NpcCreate(oid++, 0, (ushort)o[4], (ushort)o[3], (uint)o[1], (uint)o[2], (ushort)o[0], 50, 50, 0x10, name, ""));
            }
        }
    }

    // Midwinter.cs Place(): OpenDAoC headings, 0 = +Y, 4096 = a full turn; forward (-sin, cos), right = (-forward.y, forward.x).
    private static (uint X, uint Y) Turned(float x, float y, ushort heading, int right, int forward)
    {
        double a = heading * 2 * System.Math.PI / 4096.0;
        double fx = -System.Math.Sin(a), fy = System.Math.Cos(a), rx = -fy, ry = fx;
        return ((uint)System.Math.Round(x + fx * forward + rx * right), (uint)System.Math.Round(y + fy * forward + ry * right));
    }
}
