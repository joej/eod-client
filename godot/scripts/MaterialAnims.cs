// SPDX-License-Identifier: GPL-3.0-or-later
//
// A model's material animations (the converter's "<model>.anim.json", NifMaterialAnimJson): a flash fading out, a glow
// changing colour, a waterfall's texture flowing, a part blinking in and out. Each track drives one mesh (by its glTF node
// name): its material's alpha (albedo alpha), a colour (diffuse: albedo; self-illumination: emission), its texture's
// offset or tiling (uv1), or whether it is drawn. Keys are sampled linearly over the controller's cycle: looping, back
// and forth, or clamped (played once, then held).
// Scenery runs on one clock for every copy (they share their materials); an effect starts its own clock when it is shown
// (Restart, with its rate) and gets its own copies of the materials it animates.
// As retail: on scenery only the tracks under an "anim…" node run, the rest stay at rest; an effect runs all of its own
// (daoc-re's trail/distbld note, 2026-11-30, for fixtures). A dungeon's rooms (dungeon.place, not fixtures) run all of
// theirs until that's known for them (ours: Volcanus's lava and the sewers' water keep flowing; asked of daoc-re). A part hidden in the file and shown by its visibility controller starts hidden.
// A self-illumination track is the material's emissive, times the texture as retail lights it (Classic: the lit emissive).
// Ours: ambient and specular colour tracks and texture rotation aren't drawn; an opaque material's alpha has no effect.

using System.Text.Json;
using Godot;

namespace EodClient;

public static class MaterialAnims
{
    public const string Group = "material_anim";

    /// <summary>Meta on a model whose tracks all run as scenery (a dungeon room), not only its anim… ones.</summary>
    public static readonly StringName AllTracksMeta = "material_all_tracks";

    private sealed record Track(string Node, string Kind, int Target, float[] Times, float[][] Values, int Cycle, float Start, float Stop,
        bool InAnim, bool RestHidden, int Set = 0)
    {
        // loop: play as a loop whatever the stored cycle (scenery under anim… nodes, which retail switches to LOOP).
        public float[] At(float t, bool loop = false)
        {
            float span = Mathf.Max(Stop - Start, 0.001f);
            float local = (loop ? 0 : Cycle) switch
            {
                2 => Mathf.Clamp(t + Start, Start, Stop),                                         // clamp: once
                1 => Start + span - Mathf.Abs(Mathf.PosMod(t, 2 * span) - span),                 // reverse: back and forth
                _ => Start + Mathf.PosMod(t, span),                                               // loop
            };
            if (Times.Length == 1 || local <= Times[0])
                return Values[0];
            for (int i = 1; i < Times.Length; i++)
                if (local <= Times[i])
                {
                    float u = (local - Times[i - 1]) / Mathf.Max(Times[i] - Times[i - 1], 1e-5f);
                    var v = new float[Values[i].Length];
                    for (int k = 0; k < v.Length; k++)
                        v[k] = Mathf.Lerp(Values[i - 1][k], Values[i][k], u);
                    return v;
                }
            return Values[^1];
        }
    }

    // Each model's tracks; a node finds its own by its "material_anims" meta (copies of a template keep it).
    private static readonly List<Track[]> Models = [];

    // Each placed model's meshes, per track, found once.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node3D, MeshInstance3D?[]> Meshes = new();

    /// <summary>Reads the model's material animations, when it has any, and puts it in the group the world view updates.</summary>
    public static void Attach(Node3D model, string glbPath)
    {
        string path = DaocAssets.Nif.NifMaterialAnimJson.PathFor(glbPath);
        if (!Godot.FileAccess.FileExists(path))
            return;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(TextFiles.Read(path));
            var tracks = new List<Track>();
            foreach (JsonElement t in doc.RootElement.GetProperty("tracks").EnumerateArray())
            {
                float[][] keys = t.GetProperty("keys").EnumerateArray().Select(k => k.EnumerateArray().Select(x => x.GetSingle()).ToArray()).ToArray();
                if (keys.Length == 0)
                    continue;
                tracks.Add(new Track(t.GetProperty("node").GetString() ?? "", t.GetProperty("kind").GetString() ?? "",
                    t.GetProperty("target").GetInt32(), keys.Select(k => k[0]).ToArray(), keys.Select(k => k[1..]).ToArray(),
                    (t.GetProperty("flags").GetInt32() >> 1) & 3, t.GetProperty("start").GetSingle(), t.GetProperty("stop").GetSingle(),
                    // Older files have neither: every track ran, nothing started hidden.
                    !t.TryGetProperty("anim", out JsonElement a) || a.GetBoolean(),
                    t.TryGetProperty("restHidden", out JsonElement h) && h.GetBoolean(),
                    t.TryGetProperty("set", out JsonElement s) ? s.GetInt32() : 0));
            }
            if (tracks.Count == 0)
                return;
            Models.Add([.. tracks]);
            model.SetMeta(MetaNames.MaterialAnims, Models.Count - 1);
            foreach (Track t in tracks.Where(t => t.RestHidden))
                if (model.FindChild(t.Node, true, false) is MeshInstance3D hidden)
                    hidden.Visible = false;   // until its controller shows it (from the first frame on)
            model.AddToGroup(Group, persistent: true);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            GD.PushWarning($"material animations: {path}: {e.Message}");
        }
    }

    /// <summary>Starts a model's material animations from their beginning (an effect being shown), at <paramref name="rate"/>,
    /// on materials of its own.</summary>
    public static void Restart(Node3D model, float rate = 1)
    {
        if (!model.HasMeta(MetaNames.MaterialAnims))
            return;
        model.SetMeta(MetaNames.AnimBorn, Time.GetTicksMsec() / 1000.0);
        model.SetMeta(MetaNames.AnimRate, rate);
        Track[] tracks = Models[(int)model.GetMeta(MetaNames.MaterialAnims)];
        foreach (string name in tracks.Select(t => t.Node).Distinct())
            if (model.FindChild(name, true, false) is MeshInstance3D mi && mi.Mesh is { } mesh)
                for (int s = 0; s < mesh.GetSurfaceCount(); s++)
                    if (mi.GetActiveMaterial(s)?.Duplicate() is Material own)
                        mi.SetSurfaceOverrideMaterial(s, own);
    }

    /// <summary>
    /// Holds an effect's material animations still at the moment it shows most (all its tracks, as an effect runs them;
    /// on materials of its own): for a picture of a flash that fades in from nothing, its alpha peak rather than its first
    /// frame. The moment is the earliest one, in 64 steps over its longest track, where its alpha keys and shown parts add
    /// up highest. Returns that time, or null when the model has no material animations.
    /// </summary>
    public static float? PoseBrightest(Node3D model)
    {
        if (!model.HasMeta(MetaNames.MaterialAnims))
            return null;
        Restart(model);
        Track[] tracks = Models[(int)model.GetMeta(MetaNames.MaterialAnims)];
        float end = tracks.Max(t => t.Cycle == 1 ? 2 * (t.Stop - t.Start) : t.Stop - t.Start);
        float best = 0, bestScore = float.MinValue;
        for (int i = 0; i <= 64; i++)
        {
            float t = end * i / 64f, score = 0;
            foreach (Track tr in tracks)
                if (tr.Kind is "alpha" or "vis")
                    score += tr.At(t)[0];
            if (score > bestScore + 1e-4f)
                (best, bestScore) = (t, score);
        }
        foreach (Track tr in tracks)
            if (model.FindChild(tr.Node, true, false) is MeshInstance3D mi)
                Apply(mi, tr, tr.At(best));
        return best;
    }

    /// <summary>Every animated model in the tree, at its time.</summary>
    public static void Update(SceneTree tree)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        foreach (Node n in tree.GetNodesInGroup(Group))
        {
            if (n is not Node3D model || !model.HasMeta(MetaNames.MaterialAnims) || !model.IsVisibleInTree())
                continue;
            int i = (int)model.GetMeta(MetaNames.MaterialAnims);
            if (i < 0 || i >= Models.Count)
                continue;
            float t = model.HasMeta(MetaNames.AnimBorn)
                ? (float)(now - model.GetMeta(MetaNames.AnimBorn).AsDouble()) * (float)model.GetMeta(MetaNames.AnimRate).AsDouble()
                : (float)now;
            Track[] tracks = Models[i];
            bool effect = model.HasMeta(MetaNames.AnimBorn) || model.HasMeta(AllTracksMeta);
            if (!effect && model.GetMeta(FarAnims.FrozenMeta, false).AsBool())
                continue;   // scenery beyond its far distance (FarAnims): its tracks don't advance
            if (!Meshes.TryGetValue(model, out MeshInstance3D?[]? meshes))
            {
                meshes = tracks.Select(tr => model.FindChild(tr.Node, true, false) as MeshInstance3D).ToArray();
                Meshes.Add(model, meshes);
            }
            for (int k = 0; k < tracks.Length; k++)
                if (meshes[k] is { } mi && GodotObject.IsInstanceValid(mi))
                    if (effect || tracks[k].InAnim)   // otherwise its controller never runs: it stays as stored
                        // Scenery under anim… nodes loops whatever the NIF's cycle (retail sets every controller of a
                        // placed model to CLAMP, then its anim… subtrees to LOOP: daoc-re 2026-11-30, 2026-12-07; the
                        // camwall flames' 0 → 1 UV scroll, stored CLAMP, froze at its end). Effects and dungeon rooms keep
                        // the stored cycles.
                        Apply(mi, tracks[k], tracks[k].At(t, loop: !effect));
        }
    }

    private static void Apply(MeshInstance3D mi, Track track, float[] v)
    {
        if (track.Kind == "vis")
        {
            mi.Visible = v[0] >= 0.5f;
            return;
        }
        if (track.Kind == "morph")
        {
            // A morph target's weight (an effect's wave changing shape); the converter writes the targets as blend shapes.
            if (track.Target < mi.GetBlendShapeCount())
                mi.SetBlendShapeValue(track.Target, Mathf.Clamp(v[0], 0, 1));
            return;
        }
        if (mi.Mesh is not { } mesh)
            return;
        for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            switch (mi.GetActiveMaterial(s))
            {
                case ShaderMaterial m: ApplyShader(m, track, v); break;
                case BaseMaterial3D m: ApplyStandard(m, track, v); break;
            }
    }

    private static void ApplyShader(ShaderMaterial m, Track track, float[] v)
    {
        switch (track.Kind)
        {
            case "alpha":
            {
                Color c = ShaderColor(m, "albedo_color");
                SetShaderColor(m, "albedo_color", c with { A = Mathf.Clamp(v[0], 0, 1) });
                break;
            }
            case "color" when track.Target == 1 && v.Length >= 3:
            {
                Color c = ShaderColor(m, "albedo_color");
                SetShaderColor(m, "albedo_color", new Color(v[0], v[1], v[2], c.A));
                break;
            }
            case "color" when track.Target == 3 && v.Length >= 3:
                // Self-illumination is the material's emissive, which retail's lighting adds before the texture
                // multiplies in: a Classic-lit surface takes it as its lit emissive (a black texel stays black); an
                // effect's own shader keeps its glow colour.
                if (ClassicLighting.Source(m) is not null)
                    m.SetShaderParameter("lit_emissive", new Vector3(v[0], v[1], v[2]));
                else
                    SetShaderColor(m, "emission", new Color(v[0], v[1], v[2]));
                break;
            case "uv" or "texture":
            {
                (int axis, bool scale) = Uv(track);
                if (axis < 0)
                    break;
                // The second layer's coordinates (UV set 1: an effect's detail map) scroll on their own.
                string key = (track.Kind == "uv" && track.Set == 1 ? "uv2" : "uv1") + (scale ? "_scale" : "_offset");
                Vector3 u = m.GetShaderParameter(key).AsVector3();
                u[axis] = v[0];
                m.SetShaderParameter(key, u);
                break;
            }
        }
    }

    // A colour parameter in its uniform's own type: Color for a source_color vec4 (the Classic-lit materials), Vector4 for a
    // plain vec4 (the additive effect shader, ModelTexturing.EffectMaterial), whose copies drop a Color stored there.
    private static Color ShaderColor(ShaderMaterial m, string key)
    {
        Variant v = m.GetShaderParameter(key);
        return v.VariantType == Variant.Type.Vector4 ? new Color(v.AsVector4().X, v.AsVector4().Y, v.AsVector4().Z, v.AsVector4().W)
            : v.VariantType == Variant.Type.Color ? v.AsColor() : Colors.White;
    }

    private static void SetShaderColor(ShaderMaterial m, string key, Color c)
    {
        if (ModelTexturing.IsGlow(m))
            m.SetShaderParameter(key, ModelTexturing.ToVector4(c));
        else
            m.SetShaderParameter(key, c);
    }

    private static void ApplyStandard(BaseMaterial3D m, Track track, float[] v)
    {
        switch (track.Kind)
        {
            case "alpha":
                m.AlbedoColor = m.AlbedoColor with { A = Mathf.Clamp(v[0], 0, 1) };
                break;
            case "color" when track.Target == 1 && v.Length >= 3:
                m.AlbedoColor = new Color(v[0], v[1], v[2], m.AlbedoColor.A);
                break;
            case "color" when track.Target == 3 && v.Length >= 3:
                // Times the texture, as retail's emissive is (added to the light, then the texture multiplies in), not
                // added flat over it: a trap rune's red pulse lights its glyph, not the whole disc.
                m.EmissionEnabled = true;
                m.Emission = new Color(v[0], v[1], v[2]);
                m.EmissionEnergyMultiplier = 1;
                if (m.AlbedoTexture is { } tex)
                {
                    m.EmissionTexture = tex;
                    m.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
                }
                break;
            case "uv" or "texture":
            {
                (int axis, bool scale) = Uv(track);
                if (axis < 0)
                    break;
                if (track.Kind == "uv" && track.Set == 1)
                {
                    // The second layer's coordinates (the detail layer's UV2).
                    string key2 = scale ? "uv2_scale" : "uv2_offset";
                    Vector3 u2 = m.Get(key2).AsVector3();
                    u2[axis] = v[0];
                    m.Set(key2, u2);
                    break;
                }
                Vector3 u = scale ? m.Uv1Scale : m.Uv1Offset;
                u[axis] = v[0];
                if (scale) m.Uv1Scale = u; else m.Uv1Offset = u;
                break;
            }
        }
    }

    // uv: key groups 0 U offset, 1 V offset, 2 U tiling, 3 V tiling; texture: operations 0 U offset, 1 V offset, 2 rotation
    // (not drawn), 3 U tiling, 4 V tiling.
    private static (int Axis, bool Scale) Uv(Track track) => track.Kind == "uv"
        ? (track.Target % 2, track.Target >= 2)
        : track.Target switch { 0 => (0, false), 1 => (1, false), 3 => (0, true), 4 => (1, true), _ => (-1, false) };
}
