// SPDX-License-Identifier: GPL-3.0-or-later
//
// Batch thumbnails of converted models, for a model catalog: one picture per model, rendered offscreen.
//
//   Godot --path godot --scene res://scenes/CatalogRenderer.tscn -- --jobs JOBS.tsv --out DIR [--library DIR]
//         [--size 512] [--turntable]
//
// JOBS.tsv (written by tools/catalog_jobs.py): one model per line, "name<TAB>glb path<TAB>texture scope", e.g.
// "npc-1<TAB>models/model1.glb<TAB>figures"; a relative path is under --library. Each model is drawn at a 3/4 view under
// a neutral studio light on a transparent background, framed on the pixels it actually draws (a figure as the world
// shows it, holding its idle clip; an effect at the moment its material animations show it most, its particles a second
// in), and saved as DIR/<name>.webp; an effect that only tints what is behind it (a multiply blend) is shown on a grey
// card instead of the transparent background; a model that draws nothing on either is a failure. --turntable also writes DIR/<name>-turn.webp: eight
// views 45° apart side by side.
// Resumable: a name whose picture exists is skipped. Failures are written to DIR/failures.tsv (name, reason); the run
// ends with the counts. It reads the library only; nothing is copied.
// Godot's headless mode draws nothing, so this needs a window: it renders into its own SubViewport, so the window can
// stay small and in the background (open -g), and it never takes focus.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace EodClient;

public partial class CatalogRenderer : Node
{
    private SubViewport _view = null!;
    private Node3D _stage = null!;
    private Camera3D _camera = null!;
    private Godot.Environment _env = null!;

    // The grey card an effect that only darkens or tints what is behind it (a multiply blend) is shown on; elsewhere the
    // background is transparent.
    private static readonly Color Card = new(0.5f, 0.5f, 0.5f, 1);
    private bool _onCard;
    private Color32 _cardPixel;   // the card as it comes out of the renderer (tonemapped), measured on an empty stage

    public override void _Ready()
    {
        // A small window kept above the others: on macOS Godot draws no frames while its window is covered, and every shot
        // waits for a drawn frame, so a covered window stalled a long run without an error (twice, 2026-12-12).
        Window window = GetWindow();
        window.SetFlag(Window.Flags.NoFocus, true);
        window.Mode = Window.ModeEnum.Windowed;
        window.Size = new Vector2I(320, 180);
        window.SetFlag(Window.Flags.AlwaysOnTop, true);
        GetViewport().GuiDisableInput = true;
        int size = int.TryParse(Arg("--size"), out int s) ? s : 512;
        _view = new SubViewport
        {
            Size = new Vector2I(size, size),
            TransparentBg = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            Msaa3D = Viewport.Msaa.Msaa4X,
            OwnWorld3D = true,
        };
        AddChild(_view);
        _view.AddChild(new WorldEnvironment
        {
            Environment = _env = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.ClearColor,
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.36f, 0.36f, 0.375f),
                TonemapMode = Godot.Environment.ToneMapper.Filmic,
            },
        });
        // Key, fill and rim: a plain studio setup that shows shape without a strong colour cast.
        _view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-40, 30, 0), LightEnergy = 0.85f });
        _view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-15, -110, 0), LightEnergy = 0.38f });
        _view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-20, 180, 0), LightEnergy = 0.3f });
        _stage = new Node3D();
        _view.AddChild(_stage);
        _camera = new Camera3D { Fov = 30, Current = true };
        _view.AddChild(_camera);
        _ = Run();
    }

    private async Task Run()
    {
        string? jobs = Resolve(Arg("--jobs")), outDir = Resolve(Arg("--out"));
        string library = Resolve(Arg("--library")) ?? Resolve("private/library")!;
        if (jobs is null || outDir is null || !File.Exists(jobs))
        {
            GD.PrintErr("[catalog] usage: --jobs JOBS.tsv --out DIR [--library DIR] [--size 512] [--turntable]");
            CleanQuit.Quit(GetTree(), 2);
            return;
        }
        Directory.CreateDirectory(outDir);
        bool turntable = OS.GetCmdlineUserArgs().Contains("--turntable");
        string failuresPath = Path.Combine(outDir, "failures.tsv");
        var failed = File.Exists(failuresPath)
            ? File.ReadAllLines(failuresPath).Select(l => l.Split('\t')[0]).ToHashSet() : new HashSet<string>();
        using var failures = new StreamWriter(failuresPath, append: true);
        int rendered = 0, skipped = 0, failedNow = 0, done = 0;
        string[] lines = File.ReadAllLines(jobs).Where(l => l.Length > 0 && !l.StartsWith('#')).ToArray();
        var started = DateTime.UtcNow;
        foreach (string line in lines)
        {
            string[] f = line.Split('\t');
            string name = f[0], glb = Path.IsPathRooted(f[1]) ? f[1] : Path.Combine(library, f[1]);
            string scope = f.Length > 2 ? f[2] : "";
            string? dress = f.Length > 3 && f[3].Length > 0 ? f[3] : null;
            string target = Path.Combine(outDir, name + ".webp");
            done++;
            if (File.Exists(target) || failed.Contains(name))
            {
                skipped++;
                continue;
            }
            string? reason = await Render(glb, scope, library, target, turntable ? Path.Combine(outDir, name + "-turn.webp") : null, dress);
            if (reason is null)
                rendered++;
            else
            {
                failedNow++;
                failures.WriteLine($"{name}\t{reason}");
                failures.Flush();
            }
            if (done % 100 == 0)
                GD.Print($"[catalog] {done}/{lines.Length}: {rendered} rendered, {skipped} already there, {failedNow} failed " +
                         $"({(DateTime.UtcNow - started).TotalSeconds:0} s)");
        }
        GD.Print($"[catalog] done: {lines.Length} jobs, {rendered} rendered, {skipped} skipped (already there or failed before), " +
                 $"{failedNow} failed (see {failuresPath})");
        CleanQuit.Quit(GetTree(), 0);
    }

    // --debug: each framing pass is logged (bounds, aim, distance, drawn box).
    private static readonly bool _debug = Arg("--debug-frame") is not null || System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--debug") >= 0;

    // Renders one model; returns null, or why it couldn't.
    private async Task<string?> Render(string glb, string scope, string library, string target, string? turnTarget, string? dress = null)
    {
        if (!File.Exists(glb))
            return "no file";
        string tex = Path.Combine(library, "textures");
        string[] dirs = scope switch
        {
            "items" => [Path.Combine(library, "overrides"), Path.Combine(tex, "items"), Path.Combine(tex, "figures"), tex, library, Path.GetDirectoryName(glb)!],
            "" => [Path.Combine(library, "overrides"), tex, library, Path.GetDirectoryName(glb)!],
            _ => [Path.Combine(library, "overrides"), Path.Combine(tex, scope), tex, library, Path.GetDirectoryName(glb)!],
        };
        if (ModelTexturing.LoadGlb(glb, dirs) is not Node3D model)
            return "load failed";
        try
        {
            _stage.AddChild(model);
            if (dress is not null && dress.StartsWith("dress=", StringComparison.Ordinal) && Dress(model, glb, library, dress) is { } why)
                return why;
            if (dress is not null && dress.StartsWith("skin=", StringComparison.Ordinal))
                Reskin(model, dress[5..], dirs);
            // Collision and climb volumes (the converter's eodcollide_/climb nodes) are walls the world walks into, never
            // drawn: here they would cover the model with a white box.
            foreach (var mi in model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
                if (mi.Name.ToString() is var n && (n.StartsWith(DaocAssets.Nif.GltfExporter.CollisionPrefix, StringComparison.Ordinal)
                    || n.StartsWith(DaocAssets.Nif.GltfExporter.ClimbPrefix, StringComparison.Ordinal)
                    || n.StartsWith(DaocAssets.Nif.GltfExporter.WallClimbPrefix, StringComparison.Ordinal)))
                    mi.Visible = false;
            TransparentGlows(model);
            // Shown as the world shows it: a figure file holds the parts it was converted with, in its idle pose.
            ModelViewer.PlayClip(model, "idle", "0.5");
            // An effect as it shows most: many fade in from nothing, so their first frame is empty.
            MaterialAnims.PoseBrightest(model);
            foreach (var p in model.FindChildren("*", "GPUParticles3D", true, false).OfType<GpuParticles3D>())
                p.Preprocess = Math.Max(p.Preprocess, 1.0);   // a representative moment of an effect, not its first frame
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            // A dressed piece is framed on itself (its slot's meshes, 70% of the picture, so a little of the figure
            // shows round it): the rest of the figure is hidden while framing and shown again for the pictures.
            var hidden = new List<MeshInstance3D>();
            if (dress is not null && dress.StartsWith("dress=", StringComparison.Ordinal) && Focus(dress) is { } focus)
                foreach (var mi in model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
                    if (mi.Visible && !focus(mi))
                    {
                        mi.Visible = false;
                        hidden.Add(mi);
                    }
            float want = hidden.Count > 0 ? 0.7f : 0.85f;
            Aabb bounds = PosedBounds(model);
            // A skinned figure's mesh bounds are its rest pose, not where the posed figure stands, and an effect's are
            // its emitter: the first view is only a start. Each pass finds the drawn pixels and re-aims and zooms on
            // them (90% of the picture), so the framing follows what is actually on screen.
            // Nothing drawn on the transparent background: once more on the grey card, for an effect that only tints.
            Vector3 look = Vector3.Zero;
            float distance = 0;
            bool seen = false;
            (Vector3, float)? framed = null;
            Vector3 dir = Direction(35);
            for (int attempt = 0; attempt < 2 && !seen; attempt++)
            {
                await UseCard(attempt == 1);
                look = bounds.GetCenter();
                float radius = Math.Max(bounds.Size.Length() * 0.5f, 0.05f);
                distance = radius / Mathf.Sin(Mathf.DegToRad(_camera.Fov * 0.5f));
                for (int pass = 0; pass < 8; pass++)
                {
                    Image probe = await Shot(look, dir, distance);
                    if (_debug)
                        GD.Print($"[catalog] {Path.GetFileName(glb)} pass {pass}: bounds {bounds}, look {look}, distance {distance}, drawn {Drawn(probe)?.ToString() ?? "none"}");
                    if (Drawn(probe) is not Rect2I box)
                    {
                        if (seen || pass >= 3)
                            break;
                        distance *= 4;   // nothing in view yet: step back
                        continue;
                    }
                    seen = true;
                    int size = probe.GetWidth();
                    float perPixel = 2 * distance * Mathf.Tan(Mathf.DegToRad(_camera.Fov * 0.5f)) / size;
                    Vector2 off = box.GetCenter() - new Vector2(size, size) / 2;
                    Basis b = _camera.GlobalTransform.Basis;
                    float fill = Math.Max(box.Size.X, box.Size.Y) / (float)size;
                    bool touches = box.Position.X <= 0 || box.Position.Y <= 0 || box.End.X >= size || box.End.Y >= size;
                    if (!touches)
                        framed = (look, distance);   // this view holds the whole model: the fallback if the next ones don't settle
                    if (!touches && Math.Abs(fill - want) < 0.04f && off.Length() < size * 0.02f)
                        break;
                    look += b.X * off.X * perPixel - b.Y * off.Y * perPixel;
                    distance *= touches ? 1.6f : Math.Clamp(fill / want, 0.2f, 5f);
                }
            }
            foreach (var mi in hidden)
                mi.Visible = true;
            if (!seen)
                return "nothing drawn";
            if (framed is { } f)
                (look, distance) = f;
            Image? front = null;
            var turn = new List<Image>();
            for (int i = 0; i < (turnTarget is null ? 1 : 8); i++)
            {
                Image img = await Shot(look, Direction(35 + i * 45), distance);
                front ??= img;
                turn.Add(img);
            }
            if (front is null || front.SaveWebp(target, true, 0.85f) != Error.Ok)
                return "save failed";
            if (turnTarget is not null)
            {
                int w = front.GetWidth() / 2, h = front.GetHeight() / 2;
                var strip = Image.CreateEmpty(w * turn.Count, h, false, Image.Format.Rgba8);
                for (int i = 0; i < turn.Count; i++)
                {
                    turn[i].Resize(w, h, Image.Interpolation.Lanczos);
                    turn[i].Convert(Image.Format.Rgba8);
                    strip.BlitRect(turn[i], new Rect2I(0, 0, w, h), new Vector2I(i * w, 0));
                }
                strip.SaveWebp(turnTarget, true, 0.8f);
            }
            return null;
        }
        catch (Exception e)
        {
            return $"error: {e.GetType().Name}: {e.Message.Replace('\t', ' ').Replace('\n', ' ')}";
        }
        finally
        {
            _ = UseCard(false);
            _stage.RemoveChild(model);
            model.QueueFree();
        }
    }

    // The model's bounds as posed. A skinned mesh's own bounds are its rest pose, which can sit far from where the
    // skeleton puts it (a snow golem's body a metre off), so for skinned meshes the posed bones stand in, padded by a
    // tenth of their spread for the flesh around them; other meshes keep their own bounds.
    private static Aabb PosedBounds(Node3D model)
    {
        Aabb? total = null;
        void Add(Aabb a) => total = total is Aabb t ? t.Merge(a) : a;
        foreach (var mi in model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
        {
            if (!mi.IsVisibleInTree() || mi.Mesh is null)
                continue;
            if (mi.Skin is Skin skin && mi.GetNodeOrNull<Skeleton3D>(mi.Skeleton) is Skeleton3D skeleton && skeleton.GetBoneCount() > 1)
            {
                // Only the bones the mesh is weighted to: some figure files give unweighted leaf bones ("nub"s) a junk bind
                // pose (the ambient snakes', 1e12 units away), which would put the camera out of sight of everything.
                var weighted = new HashSet<int>();
                if (mi.Mesh is ArrayMesh am)
                    for (int sfc = 0; sfc < am.GetSurfaceCount(); sfc++)
                    {
                        var arrays = am.SurfaceGetArrays(sfc);
                        if (arrays[(int)Mesh.ArrayType.Bones].Obj is not int[] bi || arrays[(int)Mesh.ArrayType.Weights].Obj is not float[] bw)
                            continue;
                        for (int k = 0; k < Math.Min(bi.Length, bw.Length); k++)
                            if (bw[k] > 0)
                                weighted.Add(bi[k]);
                    }
                Aabb? bones = null;
                foreach (int bind in weighted)
                {
                    if (bind >= skin.GetBindCount())
                        continue;
                    int bone = skin.GetBindBone(bind);
                    if (bone < 0)
                        bone = skeleton.FindBone(skin.GetBindName(bind));
                    if (bone < 0)
                        continue;
                    Vector3 at = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(bone).Origin;
                    bones = bones is Aabb b ? b.Expand(at) : new Aabb(at, Vector3.Zero);
                }
                if (bones is Aabb box)
                    Add(box.Grow(Math.Max(box.Size.Length() * 0.1f, 0.05f)));
                else
                    Add(mi.GlobalTransform * mi.GetAabb());
            }
            else
                Add(mi.GlobalTransform * mi.GetAabb());
        }
        return total ?? new Aabb(new Vector3(-0.5f, -0.5f, -0.5f), Vector3.One);
    }

    // An additive glow (ModelTexturing's effect material) adds its colour but leaves its own alpha opaque, so on the
    // transparent background a lamp's halo card came out as a black square. Here it is drawn premultiplied instead:
    // the same colour, with alpha = its brightness, which over the background is what adding it would give.
    private static Shader? _glowShader;

    private static void TransparentGlows(Node3D model)
    {
        foreach (var mi in model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
        {
            if (mi.Mesh is null)
                continue;
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                if (mi.GetActiveMaterial(s) is not ShaderMaterial glow || !ModelTexturing.IsGlow(glow))
                    continue;
                _glowShader ??= new Shader
                {
                    Code = """
                        shader_type spatial;
                        render_mode blend_premul_alpha, unshaded, cull_disabled, depth_draw_never, shadows_disabled;
                        uniform sampler2D base_tex : source_color, filter_linear_mipmap, repeat_enable;
                        uniform sampler2D dark_tex : source_color, hint_default_white, filter_linear_mipmap, repeat_enable;
                        uniform sampler2D glow_tex : source_color, hint_default_black, filter_linear_mipmap, repeat_enable;
                        uniform vec3 uv1_offset = vec3(0.0);
                        uniform vec3 uv1_scale = vec3(1.0);
                        void fragment() {
                            vec2 uv = UV * uv1_scale.xy + uv1_offset.xy;
                            vec4 b = texture(base_tex, uv);
                            vec3 c = (b.rgb * texture(dark_tex, UV2).rgb + texture(glow_tex, uv).rgb) * b.a;
                            ALBEDO = c;
                            ALPHA = clamp(max(c.r, max(c.g, c.b)), 0.0, 1.0);
                        }
                        """,
                };
                var m = new ShaderMaterial { Shader = _glowShader };
                foreach (string p in new[] { "base_tex", "dark_tex", "glow_tex", "uv1_offset", "uv1_scale" })
                    if (glow.GetShaderParameter(p).VariantType != Variant.Type.Nil)
                        m.SetShaderParameter(p, glow.GetShaderParameter(p));
                mi.SetSurfaceOverrideMaterial(s, m);
            }
        }
    }

    // A worn item on a plain figure (job column 4, "dress=<model id>:<slot>:<item>"): a Catacombs race figure,
    // models/cata_fig<N>.glb, in model <model id>'s default look, wearing objects.csv item <item> in worn slot <slot>
    // (WornSlot: 21 helm, 22 hands, 23 feet, 25 torso, 26 cloak, 27 legs, 28 arms), dressed as the world dresses a
    // player (FigureLook: cata_items.json for armour and cloaks, cata_gear.json for helms). Null when dressed, else why not.
    private static string? Dress(Node3D figure, string glb, string library, string dress)
    {
        string[] d = dress.StartsWith("dress=", StringComparison.Ordinal) ? dress[6..].Split(':') : [];
        string name = Path.GetFileNameWithoutExtension(glb);
        if (d.Length != 3 || !int.TryParse(d[0], out int row) || !byte.TryParse(d[1], out byte slot) || !ushort.TryParse(d[2], out ushort item)
            || !name.StartsWith("cata_fig", StringComparison.Ordinal) || !int.TryParse(name[8..], out int fig3))
            return $"bad dress column {dress}";
        string models = Path.Combine(library, "models"), options = Path.Combine(models, $"fig3_{fig3}.json");
        string[] dirs = [Path.Combine(library, "overrides"), Path.Combine(library, "textures", "items"), Path.Combine(library, "textures", "figures"),
            Path.Combine(library, "textures"), library];
        var look = new DaocProtocol.Packets.CharacterLook(0, 0, 0, 0, 0, 0, 0);
        var worn = new List<DaocProtocol.Packets.WornItem> { new(slot, item, 0, 0, 0, false) };
        FigureLook.Apply(figure, options, look, dirs);
        string dressed = FigureLook.Dress(figure, options, Path.Combine(models, "cata_items.json"), Path.Combine(models, "cata_models.json"),
            Path.Combine(models, "colours.json"), row, look, worn, false, false, dirs);
        FigureLook.Gear(figure, options, Path.Combine(models, "cata_gear.json"), Path.Combine(models, "colours.json"), models, worn, 0xFF,
            false, false, false, dirs);
        if (_debug)
            GD.Print($"[catalog] dress {dress}: {dressed}");
        return null;
    }

    // An item whose NIF names a placeholder texture (a helm's "toa_helms_plate01", a hat's "n_hat06b": no such file) wears
    // its object's skin in the world (objects.csv "Cata Helm Texture" or "Texture", FigureLook.Gear); job column 4
    // "skin=<texture>" carries the first such object's, swapped in as Gear does.
    private static void Reskin(Node3D model, string texture, string[] dirs)
    {
        if (ModelTexturing.Load(Path.GetFileNameWithoutExtension(texture), dirs) is not Texture2D swap)
        {
            GD.PrintErr($"[catalog] skin {texture} not found");
            return;
        }
        foreach (var mi in model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
            if (mi.Mesh?.SurfaceGetMaterial(0) is BaseMaterial3D imported
                && !imported.ResourceName.StartsWith("cloakpattern", StringComparison.OrdinalIgnoreCase)
                && ClassicLighting.Source(mi.GetActiveMaterial(0))?.Duplicate() is BaseMaterial3D mat)
            {
                mat.AlbedoTexture = swap;
                mi.MaterialOverride = ClassicLighting.Wrap(mat);
            }
    }

    // Which meshes are the dressed piece (job column 4's slot): a helm is the gear hung on the head (FigureLook's
    // Gear_21 attachment) or the figure's full helm (fullhelm<i>); armour is its slot's meshes, "<part><n>[_<k>]" (FigureLook.WornMesh), a torso both body and lbody.
    private static Func<MeshInstance3D, bool>? Focus(string dress)
    {
        string[] d = dress.StartsWith("dress=", StringComparison.Ordinal) ? dress[6..].Split(':') : [];
        if (d.Length != 3 || !byte.TryParse(d[1], out byte slot))
            return null;
        if (slot == DaocProtocol.Packets.WornSlot.Helm)
            return mi => UnderGear(mi, $"Gear_{slot}") || mi.Name.ToString().StartsWith("fullhelm", StringComparison.Ordinal);
        string[] parts = slot switch
        {
            DaocProtocol.Packets.WornSlot.Torso => ["body", "lbody"],
            DaocProtocol.Packets.WornSlot.Legs => ["legs"],
            DaocProtocol.Packets.WornSlot.Arms => ["arms"],
            DaocProtocol.Packets.WornSlot.Hands => ["gloves"],
            DaocProtocol.Packets.WornSlot.Feet => ["boots"],
            DaocProtocol.Packets.WornSlot.Cloak => ["cloak"],
            _ => [],
        };
        var re = new System.Text.RegularExpressions.Regex($"^({string.Join('|', parts)})\\d+(_\\d+)?$");
        return parts.Length == 0 ? null : mi => re.IsMatch(mi.Name.ToString());
    }

    private static bool UnderGear(Node node, string gear)
    {
        for (Node? n = node; n is not null; n = n.GetParent())
            if (n.Name.ToString() == gear)
                return true;
        return false;
    }

    // The 3/4 view: yaw degrees around, 20 degrees above.
    private static Vector3 Direction(float yawDegrees)
    {
        float yaw = Mathf.DegToRad(yawDegrees), pitch = Mathf.DegToRad(20);
        return new Vector3(Mathf.Cos(pitch) * Mathf.Sin(yaw), Mathf.Sin(pitch), Mathf.Cos(pitch) * Mathf.Cos(yaw));
    }

    private async Task<Image> Shot(Vector3 look, Vector3 dir, float distance)
    {
        _camera.Position = look + dir * distance;
        _camera.Near = Math.Max(distance * 0.01f, 0.005f);
        _camera.Far = distance * 10;
        _camera.LookAt(look);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return _view.GetTexture().GetImage();
    }

    private async Task UseCard(bool on)
    {
        if (_onCard == on)
            return;
        _onCard = on;
        _view.TransparentBg = !on;
        _env.BackgroundMode = on ? Godot.Environment.BGMode.Color : Godot.Environment.BGMode.ClearColor;
        _env.BackgroundColor = Card;
        if (on && _cardPixel == default)
        {
            _stage.Visible = false;
            Image empty = await Shot(Vector3.Zero, Vector3.Back, 1);
            _stage.Visible = true;
            Color c = empty.GetPixel(empty.GetWidth() / 2, empty.GetHeight() / 2);
            _cardPixel = new Color32(c.R8, c.G8, c.B8);
        }
    }

    // The box around the pixels that were drawn (alpha above 24 of 255: the faintest haze around a glow does not count;
    // on the grey card, a channel 12 of 255 off the card's grey), or null when none were.
    private Rect2I? Drawn(Image img)
    {
        if (img.GetFormat() != Image.Format.Rgba8)
            img.Convert(Image.Format.Rgba8);
        byte[] data = img.GetData();
        int w = img.GetWidth(), h = img.GetHeight(), x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (_onCard ? Off(data, (y * w + x) * 4, _cardPixel) : data[(y * w + x) * 4 + 3] > 24)
                {
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (y < y0) y0 = y;
                    if (y > y1) y1 = y;
                }
        return x1 < 0 ? null : new Rect2I(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    private static bool Off(byte[] data, int i, Color32 card) =>
        Math.Abs(data[i] - card.R) > 12 || Math.Abs(data[i + 1] - card.G) > 12 || Math.Abs(data[i + 2] - card.B) > 12;

    private readonly record struct Color32(int R, int G, int B);

    private static string? Arg(string name)
    {
        string[] args = OS.GetCmdlineUserArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    // Relative paths are taken from the shell's directory at launch (Godot's own is the project folder).
    private static string? Resolve(string? path)
    {
        if (string.IsNullOrEmpty(path) || Path.IsPathRooted(path))
            return path;
        string cwd = OS.GetEnvironment("PWD");
        return Path.GetFullPath(Path.Combine(string.IsNullOrEmpty(cwd) ? Directory.GetCurrentDirectory() : cwd, path));
    }
}
