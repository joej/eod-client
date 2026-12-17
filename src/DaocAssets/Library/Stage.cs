// SPDX-License-Identifier: GPL-3.0-or-later
//
// A stage: a small text file that turns a scene into a character-screen backdrop. The retail client hardcodes its
// three scenes (pregame/charScreenAlb/Mid/Hib) and places the camera and figure in code; their NIFs hold scenery only.
// A stage names the scene and adds what it lacks, so a new backdrop (a pack, a commissioned scene) is new files under
// the library's overrides/stages, not new code. Format: docs/stages.md. One directive per line, '#' starts a comment:
//
//   scene   charscreenalb                       the model, by its library name (no extension)
//   realm   albion                              albion | midgard | hibernia; repeat for several
//   camera  full  X Y Z YAW PITCH [FOV]         the whole-figure view; the scene's own space (about a metre a unit, Y up),
//                                               degrees (yaw 0 looks along -Z, positive turns left; pitch positive looks up)
//   camera  face  X Y Z YAW PITCH [FOV]         the face close-up
//   orbit   YAWMIN YAWMAX ZOOMMIN ZOOMMAX        how far the player may turn and zoom the camera (degrees, factors)
//   figure  X Y Z HEADING [IDLE]                where the character stands, its heading in degrees, its idle clip
//   light   NAME R G B ENERGY YAW PITCH         an extra directional light for this stage only (key, fill, rim ...)
//   sound   NAME [VOLUME]                       an ambient sound file, volume 0-1
//   look    NAME                                a post effect (none | manuscript)
//
// Unknown directives are kept (a newer stage on an older client) and reported, never fatal; bad numbers are errors.

using System.Globalization;

namespace DaocAssets.Library;

public readonly record struct StagePose(float X, float Y, float Z, float Yaw, float Pitch, float Fov);

public readonly record struct StageFigure(float X, float Y, float Z, float Heading, string? Idle);

public readonly record struct StageOrbit(float YawMin, float YawMax, float ZoomMin, float ZoomMax);

public readonly record struct StageLight(string Name, float R, float G, float B, float Energy, float Yaw, float Pitch);

public readonly record struct StageSound(string Name, float Volume);

public sealed record Stage(
    string Name,
    string? Scene,
    IReadOnlyList<string> Realms,
    IReadOnlyDictionary<string, StagePose> Cameras,
    StageOrbit Orbit,
    StageFigure? Figure,
    IReadOnlyList<StageLight> Lights,
    IReadOnlyList<StageSound> Sounds,
    string Look,
    IReadOnlyList<string> Unknown,
    IReadOnlyList<string> Errors)
{
    public const float DefaultFov = 60f;
    public static readonly StageOrbit DefaultOrbit = new(-180f, 180f, 0.5f, 1.5f);

    public bool Serves(string realm) => Realms.Contains(realm, StringComparer.OrdinalIgnoreCase);

    public StagePose? Camera(string name) => Cameras.TryGetValue(name, out StagePose p) ? p : null;

    public static Stage Parse(string name, string text)
    {
        string? scene = null;
        string look = "none";
        var realms = new List<string>();
        var cameras = new Dictionary<string, StagePose>(StringComparer.OrdinalIgnoreCase);
        StageOrbit orbit = DefaultOrbit;
        StageFigure? figure = null;
        var lights = new List<StageLight>();
        var sounds = new List<StageSound>();
        var unknown = new List<string>();
        var errors = new List<string>();

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            int hash = line.IndexOf('#');
            if (hash >= 0)
                line = line[..hash];
            string[] w = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (w.Length == 0)
                continue;
            int at = i + 1;
            string key = w[0].ToLowerInvariant();

            void Error(string why) => errors.Add($"{name}:{at}: {why}");

            bool Numbers(int from, int count, out float[] v)
            {
                v = new float[count];
                if (w.Length < from + count)
                {
                    Error($"{key} needs {count} numbers");
                    return false;
                }
                for (int k = 0; k < count; k++)
                    if (!float.TryParse(w[from + k], NumberStyles.Float, CultureInfo.InvariantCulture, out v[k]))
                    {
                        Error($"{key}: '{w[from + k]}' is not a number");
                        return false;
                    }
                return true;
            }

            switch (key)
            {
                case "scene" when w.Length >= 2:
                    scene = w[1];
                    break;
                case "realm" when w.Length >= 2:
                    foreach (string r in w.Skip(1))
                        if (r.ToLowerInvariant() is "albion" or "midgard" or "hibernia")
                            realms.Add(r.ToLowerInvariant());
                        else
                            Error($"unknown realm '{r}'");
                    break;
                case "camera" when w.Length >= 2:
                    if (Numbers(2, 5, out float[] c))
                    {
                        float fov = DefaultFov;
                        if (w.Length > 7 && !float.TryParse(w[7], NumberStyles.Float, CultureInfo.InvariantCulture, out fov))
                        {
                            Error($"camera: '{w[7]}' is not a number");
                            break;
                        }
                        cameras[w[1]] = new StagePose(c[0], c[1], c[2], c[3], c[4], fov);
                    }
                    break;
                case "orbit":
                    if (Numbers(1, 4, out float[] o))
                        orbit = new StageOrbit(o[0], o[1], o[2], o[3]);
                    break;
                case "figure":
                    if (Numbers(1, 4, out float[] f))
                        figure = new StageFigure(f[0], f[1], f[2], f[3], w.Length > 5 ? w[5] : null);
                    break;
                case "light" when w.Length >= 2:
                    if (Numbers(2, 6, out float[] l))
                        lights.Add(new StageLight(w[1], l[0], l[1], l[2], l[3], l[4], l[5]));
                    break;
                case "sound" when w.Length >= 2:
                    float volume = 1f;
                    if (w.Length > 2 && !float.TryParse(w[2], NumberStyles.Float, CultureInfo.InvariantCulture, out volume))
                        Error($"sound: '{w[2]}' is not a number");
                    else
                        sounds.Add(new StageSound(w[1], volume));
                    break;
                case "look" when w.Length >= 2:
                    look = w[1].ToLowerInvariant();
                    break;
                case "scene" or "realm" or "camera" or "light" or "sound" or "look":
                    Error($"{key} needs a value");
                    break;
                default:
                    unknown.Add($"{name}:{at}: {w[0]}");
                    break;
            }
        }

        if (scene is null)
            errors.Add($"{name}: no scene");
        return new Stage(name, scene, realms, cameras, orbit, figure, lights, sounds, look, unknown, errors);
    }
}

/// <summary>
/// Every stage the client knows, from several sources in order (the client's own, then the library's, then the
/// library's overrides): a later source's stage replaces an earlier one of the same name.
/// </summary>
public sealed class StageSet
{
    private readonly Dictionary<string, Stage> _stages = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<Stage> All => _stages.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds (or replaces) a stage from a file's name (extension dropped) and text.</summary>
    public Stage Add(string fileName, string text)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        Stage stage = Stage.Parse(name, text);
        _stages[name] = stage;
        return stage;
    }

    /// <summary>Adds every *.stage file in a folder; a missing folder adds nothing.</summary>
    public void AddFolder(string dir)
    {
        if (!Directory.Exists(dir))
            return;
        foreach (string file in Directory.EnumerateFiles(dir, "*.stage").Order(StringComparer.Ordinal))
            Add(file, File.ReadAllText(file));
    }

    /// <summary>The usable stages (a scene, no errors) for a realm, by name.</summary>
    public IReadOnlyList<Stage> For(string realm) =>
        All.Where(s => s.Errors.Count == 0 && s.Serves(realm)).ToList();
}
