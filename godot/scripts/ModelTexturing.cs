// SPDX-License-Identifier: GPL-3.0-or-later
//
// Applies the owner's extracted DAoC textures to a loaded model. Our glTF exporter names each
// material after its texture (e.g. "AmbientCreaturesTexture"); the asset pipeline
// (tools/pipeline.sh) gathers the matching <name>.dds beside the .glb. Here we load that .dds at
// runtime and set it as the material's albedo. The textures live in the owner's folder, never in
// this repo (see CLAUDE.md, "Game client and assets").
//
// Godot's generic Image.load() does not recognise .dds, but Image.load_dds_from_buffer() does, so
// we read the file ourselves and decode from the buffer (verified against real client textures).

using Godot;

namespace EodClient;

public static class ModelTexturing
{
    /// <summary>
    /// Loads a converted .glb at run time (not an imported res:// resource): its scene, with the extra
    /// texture layers tagged (<see cref="TagLayers"/>) and textured from <paramref name="textureDirs"/>
    /// in priority order (none: left untextured). Null, with an error logged, if it can't be loaded.
    /// </summary>
    public static Node3D? LoadGlb(string path, params string[] textureDirs) => LoadGlb(path, out _, textureDirs);

    // Empty models already logged (once each; models load on worker threads too).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> s_emptyNoted = new();

    [System.ThreadStatic] private static string? _loading;   // the glb being textured, for --fallbacks

    /// <summary>As <see cref="LoadGlb(string, string[])"/>, also giving how many surfaces were textured.</summary>
    public static Node3D? LoadGlb(string path, out int textured, params string[] textureDirs)
    {
        textured = 0;
        var doc = new GltfDocument();
        var state = new GltfState();
        Error err = doc.AppendFromFile(path, state);
        // A model with no nodes (most are particle effects, whose systems come from the file beside it) gets an empty
        // node of its own: Godot would build the same, with a warning and a stack trace for each load.
        bool empty = err == Error.Ok && state.GetNodes().Count == 0;
        Node3D? built = empty ? new Node3D { Name = path.GetFile().GetBaseName() } : err == Error.Ok ? doc.GenerateScene(state) as Node3D : null;
        if (built is not Node3D scene)
        {
            GD.PrintErr($"[models] could not load {path} ({err})");
            Fallbacks.Note("model won't load", path.GetFile());
            return null;
        }
        TagLayers(state);
        // Collision and climb volumes are never drawn, whatever loads the model (zone, keep, figure, gear, effect, stage):
        // shown, they are flat white sheets. WorldView.MakeSolid makes walls of them, and draws them only with --show-walls.
        foreach (var mi in scene.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
            if (DaocAssets.Nif.GltfExporter.IsVolume(mi.Name.ToString()))
                mi.Visible = false;
        TakeRoomVolumes(scene);
        _loading = path.GetFile();
        textured = Apply(scene, textureDirs);
        _loading = null;
        // Its particle systems (fire, smoke, glows), when the converter wrote any beside it: part of the loaded model, so
        // every copy of it has them (zone objects, ground objects, keeps, monster effects, quest glyphs).
        int particles = NifParticles.Attach(scene, path, textureDirs);
        if (empty && particles == 0 && s_emptyNoted.TryAdd(path, 0))
            Log.Info($"[models] {path.GetFile()} has nothing to draw (no meshes, no particles): an empty node in its place");
        MaterialAnims.Attach(scene, path);
        Billboards.Attach(scene);
        PrepareOwnAnimations(scene);
        FarAnims.Register(scene, state);   // world objects' moving parts pause beyond their far distance
        ClipHits.Register(scene, state);   // figures' swing and reaction hit times
        return scene;
    }

    /// <summary>The metadata a dungeon piece keeps its room volume in: its triangles' corners, three per triangle, in the
    /// model's own space (WorldView.Rooms casts the point → room ray against them).</summary>
    public static readonly StringName RoomFacesMeta = "room_faces";

    // A dungeon piece's room volumes (GltfExporter.RoomVolumePrefix): taken out of the model, never drawn or collided with,
    // and kept as triangles in its metadata, which every copy of it shares.
    private static void TakeRoomVolumes(Node3D scene)
    {
        var faces = new System.Collections.Generic.List<Vector3>();
        foreach (var mi in scene.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>().ToList())
        {
            if (!DaocAssets.Nif.GltfExporter.IsRoomVolume(mi.Name.ToString()))
                continue;
            Transform3D toScene = Transform3D.Identity;
            for (Node? n = mi; n is not null && n != scene; n = n.GetParent())
                if (n is Node3D n3)
                    toScene = n3.Transform * toScene;
            if (mi.Mesh is not null)
                foreach (Vector3 v in mi.Mesh.GetFaces())
                    faces.Add(toScene * v);
            mi.GetParent()?.RemoveChild(mi);
            mi.Free();
        }
        if (faces.Count > 0)
            scene.SetMeta(RoomFacesMeta, faces.ToArray());
    }

    /// <summary>
    /// A model's own animations outside doors (NifAnimation): "anims", the "anim…" nodes of a world object (a windmill's
    /// sails, a banner), loops from when the model enters the world (every placed copy, as retail plays them continuously);
    /// "all", every moving node, loops too and is what an effect plays (<see cref="PlayOwnAnimation"/>). Beyond their far
    /// distance (8000 units by default) "anim…" nodes pause, as retail's do (<see cref="FarAnims"/>).
    /// </summary>
    private static void PrepareOwnAnimations(Node3D scene)
    {
        if (scene.FindChildren("*", "AnimationPlayer", true, false).FirstOrDefault() is not AnimationPlayer player)
            return;
        foreach (string name in new[] { DaocAssets.Nif.NifAnimation.Anims, DaocAssets.Nif.NifAnimation.All })
            if (player.HasAnimation(name))
                player.GetAnimation(name).LoopMode = Animation.LoopModeEnum.Linear;
        if (player.HasAnimation(DaocAssets.Nif.NifAnimation.Anims))
            player.Autoplay = DaocAssets.Nif.NifAnimation.Anims;
    }

    /// <summary>Plays a model's whole own animation ("all": an effect's, a monster effect's) and its material animations
    /// from their start, at <paramref name="speed"/>; nothing when it has none.</summary>
    public static void PlayOwnAnimation(Node model, float speed = 1)
    {
        if (model is Node3D m3)
            MaterialAnims.Restart(m3, speed);   // its fades and scrolling from its start too
        if (model.FindChildren("*", "AnimationPlayer", true, false).FirstOrDefault() is AnimationPlayer player
            && player.HasAnimation(DaocAssets.Nif.NifAnimation.All))
        {
            player.SpeedScale = speed;
            player.Play(DaocAssets.Nif.NifAnimation.All);
        }
    }

    /// <summary>
    /// Walks <paramref name="modelRoot"/> for mesh surfaces and, for each material, loads
    /// &lt;material-name&gt;.dds from <paramref name="textureDir"/> and assigns it as the albedo.
    /// Materials whose texture is absent are left as-is. Returns how many surfaces were textured.
    /// Missing directory or a non-DDS file is tolerated (the model simply stays untextured).
    /// </summary>
    public static int Apply(Node modelRoot, params string[] textureDirs)
    {
        // Keep only the dirs that exist, in the given priority order (e.g. overrides before models).
        var dirs = new System.Collections.Generic.List<string>();
        foreach (string d in textureDirs)
            if (!string.IsNullOrEmpty(d) && DirAccess.DirExistsAbsolute(d))
                dirs.Add(d);
        if (dirs.Count == 0)
            return 0;

        var cache = new System.Collections.Generic.Dictionary<string, ImageTexture?>();
        int textured = 0;
        foreach (MeshInstance3D mi in Meshes(modelRoot))
        {
            Mesh? mesh = mi.Mesh;
            if (mesh is null)
                continue;
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                // The active material is the glTF-imported one; its resource name is the texture stem.
                if (ClassicLighting.Source(mi.GetActiveMaterial(s)) is not BaseMaterial3D material)
                    continue;
                string stem = material.ResourceName;
                if (string.IsNullOrEmpty(stem))
                    continue;

                ImageTexture? tex = LoadTexture(dirs, stem, cache);
                if (tex is null)
                    continue;

                // Duplicate so we don't mutate a material shared across surfaces/instances.
                var copy = (BaseMaterial3D)material.Duplicate();
                if (material.HasMeta(LayersMeta))
                    copy.SetMeta(LayersMeta, material.GetMeta(LayersMeta));
                copy.AlbedoTexture = tex;
                // Sharp at shallow angles (the ground under a chase camera) rather than blurred.
                copy.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
                // Cut-out foliage: with MSAA, alpha to coverage smooths the leaves' cut edges instead
                // of leaving them stair-stepped and shimmering (only with MSAA, not with the Manuscript look: ManuscriptLook.SetCutOutEdges).
                if (copy.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor)
                    ManuscriptLook.SetCutOutEdges(copy, fresh: true);
                ApplyLayers(copy, material, dirs, cache);
                // An additive surface (the exporter's "additive" mark: the NIF blends onto ONE/DESTALPHA) adds its
                // light to what is behind it, unlit, as glows and effects do (the teleporter's ground ring).
                if (material.HasMeta(LayersMeta)
                    && material.GetMeta(LayersMeta).AsGodotDictionary() is { } marks
                    && marks.TryGetValue("additive", out Variant add) && add.AsBool())
                {
                    mi.SetSurfaceOverrideMaterial(s, EffectMaterial(tex, material.AlbedoColor, marks,
                        name => LoadTexture(dirs, name, cache)));
                    textured++;
                    continue;
                }
                mi.SetSurfaceOverrideMaterial(s, ClassicLighting.Wrap(copy));
                textured++;
            }
        }
        return textured;
    }

    internal const string LayersMeta = "eod_layers";

    /// <summary>A dungeon's material settings (SECTOR.DAT <c>[dungeonfix]</c>, carried in its sky.csv).</summary>
    public sealed record DungeonFix(bool KeepEmissive, bool KeepVertexColours);

    /// <summary>The faint glow every dungeon surface gets unless the zone keeps the models' own (daoc-re's dungeon note).</summary>
    private static readonly Color DungeonGlow = new(0.0625f, 0.0625f, 0.0625f);

    /// <summary>
    /// The client's material fix-up for a dungeon's models (daoc-re's dungeon note): every surface's diffuse becomes white,
    /// its emissive the faint 1/16 grey (or, with <see cref="DungeonFix.KeepEmissive"/>, the model's own), and its vertex
    /// colours are dropped (kept with <see cref="DungeonFix.KeepVertexColours"/>). Retail's fixed-function lighting
    /// multiplies the texture by ambient + diffuse light + emissive, so the glow here is the texture times that colour.
    /// Surfaces under an "anim…" or "door???s" node keep their material (the converter's keepsMaterial mark). Not built:
    /// gb11alpha and applyfix (4 and 2 dungeons).
    /// </summary>
    public static void ApplyDungeonFix(Node modelRoot, DungeonFix fix)
    {
        foreach (MeshInstance3D mi in Meshes(modelRoot))
        {
            if (mi.Mesh is not { } mesh)
                continue;
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                if (ClassicLighting.Source(mi.GetActiveMaterial(s)) is not BaseMaterial3D material)
                    continue;   // a shader material: an additive effect, left as it is
                Godot.Collections.Dictionary? marks = material.HasMeta(LayersMeta) ? material.GetMeta(LayersMeta).AsGodotDictionary() : null;
                if (marks is not null && marks.TryGetValue("keepsMaterial", out Variant keep) && keep.AsBool())
                    continue;
                var m = (BaseMaterial3D)material.Duplicate();
                // White diffuse, still doubled where a detail map is applied (Detail2X).
                m.AlbedoColor = HasDetailMap(marks) && m.DetailEnabled ? new Color(2, 2, 2, material.AlbedoColor.A)
                    : new Color(1, 1, 1, material.AlbedoColor.A);
                Color glow = DungeonGlow;
                if (fix.KeepEmissive)
                    glow = marks is not null && marks.TryGetValue("emissive", out Variant e) && ParseColor(e.AsString()) is { } ec
                        ? ec : Colors.Black;
                m.EmissionEnabled = glow.R + glow.G + glow.B > 0;
                m.Emission = glow;
                m.EmissionEnergyMultiplier = 1f;
                if (m.AlbedoTexture is { } tex)
                {
                    m.EmissionTexture = tex;
                    m.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
                }
                m.VertexColorUseAsAlbedo = fix.KeepVertexColours && marks is not null && marks.ContainsKey("vertexColors");
                mi.SetSurfaceOverrideMaterial(s, ClassicLighting.Wrap(m));
            }
        }
    }

    // An additive effect surface drawn as the original's fixed-function stages did (daoc-re RE/100 §2-3), added to what is
    // behind it (onto ONE) by its source factor (SourceMode; SRCALPHA for most), unlit by Godot:
    // - colour: the texturing property's apply mode "replace" (the converter's "apply" mark; ~185 surfaces in the install,
    //   the teleporter's ground ring) takes the base texture alone; "modulate" (nearly all the others) multiplies it by the
    //   lit colour and its alpha by the material's (which the alpha tracks animate). The lit colour is the material's
    //   emissive (the colour tracks animate it) when the vertex colour property's lighting mode is "emissive" (the Acid Puff
    //   waves: green), plus the material colour (or the vertex colours) times the scene's ambient, sun and player light
    //   when it is "emissive + ambient + diffuse", the Classic light's formula (classic_light.gdshaderinc), per vertex,
    //   clamped. Without either mark the surface is drawn as replace (older libraries, a shape without the properties).
    // - then the dark map times (on the second UV set), the detail map twice over (colour and alpha, clamped: MODULATE2X;
    //   on the second UV set, or the third when there is a dark map too), and the glow map added (base coordinates).
    // The base and glow textures take the material animations' offset and tiling (uv1_offset, uv1_scale: flames scroll),
    // the second set its own (uv2_*: the Acid Puff's detail scrolls separately; which set a controller moves is inferred).
    // Ours: with Modern lighting the scene light is the Classic globals' defaults (WorldView sets them only for Classic).
    private static Shader? _effectShader;
    private static Shader? _effectScreenShader;   // the same, reading the screen: the background-dependent source factors

    /// <summary>Whether a surface is an additive glow (<see cref="EffectMaterial"/>): a flame's or lamp's light, a spell's.</summary>
    public static bool IsGlow(Material? m) => m is ShaderMaterial sm && sm.Shader is not null
        && (sm.Shader == _effectShader || sm.Shader == _effectScreenShader || _premultiplied.ContainsValue(sm.Shader));

    // The additive source factor (the converter's "source" mark, from the NiAlphaProperty): how much of the surface's colour
    // is added. SRC_ALPHA (the default): colour x alpha; ONE (and DEST_ALPHA, 1 on an opaque frame): the colour; SRC_COLOR:
    // colour x colour, alpha unused; INV_SRC_ALPHA: colour x (1 - alpha); DEST_COLOR / INV_DEST_COLOR: colour x the
    // background (or 1 - it), read from the screen (the opaque pass), so those get their own shader.
    private static int SourceMode(string mark) => mark switch
    {
        "one" => 1, "srcColor" => 2, "invSrcAlpha" => 3, "destColor" => 4, "invDestColor" => 5, _ => 0,
    };

    private static ShaderMaterial EffectMaterial(Texture2D baseTex, Color materialColor, Godot.Collections.Dictionary marks,
        Func<string, Texture2D?> load)
    {
        int sourceMode = SourceMode(marks.TryGetValue("source", out Variant src) ? src.AsString() : "");
        bool screen = sourceMode is 4 or 5;
        if (screen)
            _effectScreenShader ??= new Shader { Code = EffectCode.Replace("// SCREEN", "#define SCREEN") };
        else
            _effectShader ??= new Shader { Code = EffectCode };
        return EffectMaterial(screen ? _effectScreenShader! : _effectShader!, sourceMode, baseTex, materialColor, marks, load);
    }

    private static ShaderMaterial EffectMaterial(Shader shader, int sourceMode, Texture2D baseTex, Color materialColor,
        Godot.Collections.Dictionary marks, Func<string, Texture2D?> load)
    {
        var m = new ShaderMaterial { Shader = shader };
        m.SetShaderParameter("source_mode", sourceMode);
        return FillEffect(m, baseTex, materialColor, marks, load);
    }

    private const string EffectCode = """
                shader_type spatial;
                render_mode blend_add, unshaded, cull_disabled, depth_draw_never, shadows_disabled;
                // SCREEN
                #ifdef SCREEN
                uniform sampler2D screen_tex : hint_screen_texture, filter_linear_mipmap;
                #endif
                uniform int source_mode = 0;   // SourceMode: 0 SRC_ALPHA, 1 ONE, 2 SRC_COLOR, 3 INV_SRC_ALPHA, 4 DEST_COLOR, 5 INV_DEST_COLOR
                global uniform vec3 classic_ambient;
                global uniform vec3 classic_sun;
                global uniform vec3 classic_sun_dir;
                global uniform vec3 classic_player;
                global uniform float classic_units_per_metre;
                uniform sampler2D base_tex : source_color, filter_linear_mipmap, repeat_enable;
                uniform sampler2D dark_tex : source_color, hint_default_white, filter_linear_mipmap, repeat_enable;
                uniform sampler2D detail_tex : source_color, hint_default_white, filter_linear_mipmap, repeat_enable;
                uniform sampler2D glow_tex : source_color, hint_default_black, filter_linear_mipmap, repeat_enable;
                uniform bool modulate = false;       // apply mode modulate: times the lit colour; else replace
                uniform bool scene_light = false;    // lighting emissive + ambient + diffuse; else emissive only
                uniform bool vertex_colors = false;  // the vertex colours stand in for the material colour
                uniform bool has_detail = false;
                uniform bool detail_on_third = false;  // the detail map's coordinates are the third set (a dark map has the second)
                // The material: colour and alpha (alpha and colour tracks), emissive (self-illumination tracks).
                uniform vec4 albedo_color = vec4(1.0);
                uniform vec4 emission = vec4(0.0, 0.0, 0.0, 1.0);
                // Texture offset and tiling, which material animations scroll (MaterialAnims: a sconce's flame).
                uniform vec3 uv1_offset = vec3(0.0);
                uniform vec3 uv1_scale = vec3(1.0);
                uniform vec3 uv2_offset = vec3(0.0);
                uniform vec3 uv2_scale = vec3(1.0);
                varying vec3 lit;
                varying vec2 detail_uv;
                void vertex() {
                    vec3 e = emission.rgb;
                    if (scene_light) {
                        vec3 n = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
                        vec3 to_player = classic_player - (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
                        float metres = max(length(to_player), 0.001);
                        float player = 2.0 / max(0.006 * metres * classic_units_per_metre, 0.001) * max(dot(n, to_player / metres), 0.0);
                        vec3 sum = classic_ambient + classic_sun * max(dot(n, classic_sun_dir), 0.0) + vec3(player);
                        vec3 m = vertex_colors ? COLOR.rgb : albedo_color.rgb;
                        e += m * sum;
                    }
                    lit = clamp(e, vec3(0.0), vec3(1.0));
                    detail_uv = (detail_on_third ? CUSTOM0.xy : UV2) * uv2_scale.xy + uv2_offset.xy;
                }
                void fragment() {
                    vec2 uv = UV * uv1_scale.xy + uv1_offset.xy;
                    vec4 b = texture(base_tex, uv);
                    vec3 c = b.rgb;
                    float a = b.a;
                    if (modulate) {
                        c *= lit;
                        a *= clamp(albedo_color.a, 0.0, 1.0);
                    }
                    c *= texture(dark_tex, UV2 * uv2_scale.xy + uv2_offset.xy).rgb;
                    if (has_detail) {
                        vec4 d = texture(detail_tex, detail_uv);
                        c = clamp(c * d.rgb * 2.0, vec3(0.0), vec3(1.0));
                        a = clamp(a * d.a * 2.0, 0.0, 1.0);
                    }
                    c += texture(glow_tex, uv).rgb;
                    // Godot adds colour x ALPHA; each source factor is that product.
                    if (source_mode == 1) {
                        a = 1.0;
                    } else if (source_mode == 2) {
                        c *= c;
                        a = 1.0;
                    } else if (source_mode == 3) {
                        a = 1.0 - a;
                    }
                    #ifdef SCREEN
                    vec3 behind = texture(screen_tex, SCREEN_UV).rgb;
                    c *= source_mode == 4 ? behind : vec3(1.0) - behind;
                    a = 1.0;
                    #endif
                    #ifdef PREMUL
                    c *= a;
                    a = clamp(max(c.r, max(c.g, c.b)), 0.0, 1.0);
                    #endif
                    ALBEDO = c;
                    ALPHA = a;
                }
                """;

    private static readonly Dictionary<Shader, Shader> _premultiplied = [];

    /// <summary>The effect shader drawn premultiplied (the colour it would add, with alpha = its brightness), for a
    /// transparent background where adding has nothing to add to (the model catalog's pictures). Null for any other shader.</summary>
    public static Shader? PremultipliedGlow(Shader shader)
    {
        if (shader != _effectShader && shader != _effectScreenShader)
            return null;
        if (!_premultiplied.TryGetValue(shader, out Shader? premul))
            _premultiplied[shader] = premul = new Shader
            {
                Code = shader.Code.Replace("blend_add,", "blend_premul_alpha,").Replace("shadows_disabled;", "shadows_disabled;\n#define PREMUL"),
            };
        return premul;
    }

    private static ShaderMaterial FillEffect(ShaderMaterial m, Texture2D baseTex, Color materialColor,
        Godot.Collections.Dictionary marks, Func<string, Texture2D?> load)
    {
        Texture2D? Layer(string key) => marks.TryGetValue(key, out Variant v) ? load(v.AsString()) : null;
        string Mark(string key) => marks.TryGetValue(key, out Variant v) ? v.AsString() : "";
        m.SetShaderParameter("base_tex", baseTex);
        Texture2D? dark = Layer("dark"), detail = Layer("detail");
        if (dark is not null) m.SetShaderParameter("dark_tex", dark);
        if (Layer("glow") is { } glow) m.SetShaderParameter("glow_tex", glow);
        if (detail is not null)
        {
            m.SetShaderParameter("detail_tex", detail);
            m.SetShaderParameter("has_detail", true);
            m.SetShaderParameter("detail_on_third", marks.ContainsKey("dark"));
        }
        m.SetShaderParameter("modulate", Mark("apply") == "modulate");
        m.SetShaderParameter("scene_light", Mark("lighting") != "emissive");
        m.SetShaderParameter("vertex_colors", marks.ContainsKey("vertexColors"));
        // Every value the material animations read back is set here, so a track changing one part keeps the rest.
        // As Vector4, the plain vec4 uniforms' own type: a Color stored there is dropped when the material is copied (each
        // effect copy gets its own, MaterialAnims.Restart), which left the emissive black.
        m.SetShaderParameter("albedo_color", ToVector4(materialColor));
        m.SetShaderParameter("emission", ToVector4(ParseColor(Mark("emissive")) ?? Colors.Black));
        m.SetShaderParameter("uv1_offset", Vector3.Zero);
        m.SetShaderParameter("uv1_scale", Vector3.One);
        m.SetShaderParameter("uv2_offset", Vector3.Zero);
        m.SetShaderParameter("uv2_scale", Vector3.One);
        return m;
    }

    internal static Vector4 ToVector4(Color c) => new(c.R, c.G, c.B, c.A);

    /// <summary>An "r g b" colour as the converter writes it (the emissive mark), or null.</summary>
    private static Color? ParseColor(string text)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        const System.Globalization.NumberStyles f = System.Globalization.NumberStyles.Float;
        return text.Split(' ') is { Length: 3 } rgb && float.TryParse(rgb[0], f, inv, out float r)
            && float.TryParse(rgb[1], f, inv, out float g) && float.TryParse(rgb[2], f, inv, out float b)
            ? new Color(r, g, b) : null;
    }

    /// <summary>
    /// Copies each material's glTF <c>extras</c> (the converter's extra layers: dark and detail map
    /// names, vertex colours) onto the Godot material as metadata, read straight from the file's JSON.
    /// Call after <c>GenerateScene</c>, before <see cref="Apply"/>.
    /// </summary>
    public static void TagLayers(GltfState state)
    {
        if (!state.Json.TryGetValue("materials", out Variant mats) || mats.VariantType != Variant.Type.Array)
            return;
        Godot.Collections.Array list = mats.AsGodotArray();
        Godot.Collections.Array<Material> materials = state.GetMaterials();
        for (int i = 0; i < list.Count && i < materials.Count; i++)
            if (list[i].AsGodotDictionary().TryGetValue("extras", out Variant extras)
                && extras.VariantType == Variant.Type.Dictionary)
                materials[i].SetMeta(LayersMeta, extras);
    }

    // DAoC's extra texture layers, as Godot's material detail layer (its own UV set, multiplied):
    // the dark map (mostly baked shading; the moss and rock of Domnann's standing stones), else the
    // detail map. Vertex colours, where the model says to use them, tint the base colour.
    // The retail client multiplies a dark map plainly (MODULATE) but a detail map twice over (MODULATE2X: colour =
    // lit x base x detail x 2, alpha likewise; daoc-re RE/100), so a neutral detail map is mid grey (elm1's elmdetail
    // averages 126): multiplied once it halved every detail-mapped model (the trees were near black). Godot's detail
    // layer multiplies once, so the material colour doubles, alpha too (a cut-out leaf keeps half the alpha it needs).

    /// <summary>A detail-mapped material's colour, doubled as retail's MODULATE2X stage does.</summary>
    private static Color Detail2X(Color c) => new(c.R * 2, c.G * 2, c.B * 2, c.A * 2);

    private static bool HasDetailMap(Godot.Collections.Dictionary? layers) =>
        layers is not null && layers.ContainsKey("detail") && !layers.ContainsKey("dark");
    private static void ApplyLayers(BaseMaterial3D copy, Material original, System.Collections.Generic.List<string> dirs,
        System.Collections.Generic.Dictionary<string, ImageTexture?> cache)
    {
        if (!original.HasMeta(LayersMeta))
            return;
        Godot.Collections.Dictionary layers = original.GetMeta(LayersMeta).AsGodotDictionary();
        bool dark = layers.TryGetValue("dark", out Variant d);
        string? layer = dark ? d.AsString()
            : layers.TryGetValue("detail", out Variant t) ? t.AsString() : null;
        if (layer is not null && LoadTexture(dirs, layer, cache) is { } tex)
        {
            copy.DetailEnabled = true;
            copy.DetailAlbedo = tex;
            copy.DetailUVLayer = BaseMaterial3D.DetailUV.UV2;
            copy.DetailBlendMode = BaseMaterial3D.BlendModeEnum.Mul;
            if (!dark)
                copy.AlbedoColor = Detail2X(copy.AlbedoColor);
        }
        // A decal (a figure's face over its hair skin): mixed over the base by the decal's own alpha.
        else if (layers.TryGetValue("decal", out Variant dc) && LoadTexture(dirs, dc.AsString(), cache) is { } decal)
        {
            copy.DetailEnabled = true;
            copy.DetailAlbedo = decal;
            copy.DetailUVLayer = BaseMaterial3D.DetailUV.UV2;
            copy.DetailBlendMode = BaseMaterial3D.BlendModeEnum.Mix;
        }
        if (layers.ContainsKey("vertexColors"))
            copy.VertexColorUseAsAlbedo = true;
    }

    /// <summary>A layer's texture name from an imported material's glTF extras ("dark", "detail", "decal"), or null.</summary>
    public static string? Layer(Material? material, string layer) =>
        material is not null && material.HasMeta(LayersMeta)
        && material.GetMeta(LayersMeta).AsGodotDictionary().TryGetValue(layer, out Variant v) ? v.AsString() : null;

    /// <summary>Loads one texture by stem (e.g. "watery") from the first dir that has it, or null.</summary>
    public static ImageTexture? Load(string stem, params string[] dirs)
    {
        var existing = new System.Collections.Generic.List<string>();
        foreach (string d in dirs)
            if (!string.IsNullOrEmpty(d) && DirAccess.DirExistsAbsolute(d))
                existing.Add(d);
        return existing.Count == 0 ? null
            : LoadTexture(existing, stem, new System.Collections.Generic.Dictionary<string, ImageTexture?>());
    }

    // Loads <stem>.dds (then .tga/.bmp/.png) into an ImageTexture, searching the dirs in order (so an
    // overrides dir wins). Cached by stem. Returns null when no readable texture file is found.
    private static ImageTexture? LoadTexture(
        System.Collections.Generic.List<string> dirs, string stem,
        System.Collections.Generic.Dictionary<string, ImageTexture?> cache)
    {
        if (cache.TryGetValue(stem, out ImageTexture? cached))
            return cached;

        // The library stores textures under a lower-cased name (so the stem the glTF material carries
        // resolves on case-sensitive filesystems, where the NIF's casing and the on-disk file differ).
        string key = stem.ToLowerInvariant();
        ImageTexture? result = null;
        foreach (string dir in dirs)
        {
            foreach (string ext in new[] { ".dds", ".tga", ".bmp", ".png" })
            {
                string path = dir.PathJoin(key + ext);
                if (!Godot.FileAccess.FileExists(path))
                    continue;

                byte[] bytes = Godot.FileAccess.GetFileAsBytes(path);
                if (bytes.Length == 0)
                    continue;

                var img = new Image();
                Error err = ext switch
                {
                    // A partial mipmap chain is cut to its top level, which Godot loads (DdsMipmaps).
                    ".dds" => img.LoadDdsFromBuffer(DaocAssets.DdsMipmaps.TopLevelIfPartial(bytes)),
                    ".tga" => img.LoadTgaFromBuffer(bytes),
                    ".bmp" => img.LoadBmpFromBuffer(bytes),
                    _ => img.LoadPngFromBuffer(bytes),
                };
                if (err == Error.Ok)
                {
                    // TGA and BMP (and the odd DDS) come without mipmaps, so they shimmered at a distance.
                    if (!img.HasMipmaps())
                    {
                        if (img.IsCompressed())
                            img.Decompress();
                        img.GenerateMipmaps();
                    }
                    result = ImageTexture.CreateFromImage(img);
                    break;
                }
                GD.PrintErr($"[texture] {stem}{ext} failed to decode ({err}).");
            }
            if (result is not null)
                break;
        }
        cache[stem] = result;
        // Not noted: eod… (collision volumes, never drawn) and meshN / meshN_M (a surface with a material and no texture name:
        // the converter names it after its mesh, and it draws the material colour, W3; full audit item 6, explained), and
        // cloakpattern… (an emblem item's pattern slot: ItemPaint draws the emblem there, FigureLook.Gear).
        if (result is null && !stem.StartsWith("eod", System.StringComparison.Ordinal) && !MeshNamed.IsMatch(stem)
            && !stem.StartsWith("cloakpattern", System.StringComparison.OrdinalIgnoreCase))
            Fallbacks.Note("texture not found", $"{stem} ({_loading ?? "?"})");
        return result;
    }

    private static readonly System.Text.RegularExpressions.Regex MeshNamed = new(@"^mesh\d+(_\d+)?$");

    private static readonly System.Collections.Generic.Dictionary<string, ImageTexture?> KeepTextureCache = [];

    /// <summary>
    /// A keep piece's textures (daoc-re RE/92 §4): each surface whose material the converter tagged with a keep material
    /// name ("!nf_main_wall") takes the base texture <paramref name="pick"/> gives for that name, its dark map multiplied
    /// over it on the second UV set when the surface has one, and the material's grey glow. Others keep their own.
    /// Returns how many surfaces were retextured.
    /// </summary>
    public static int ApplyKeepTextures(Node modelRoot, System.Func<string, (string? Base, string? Dark, float Glow, string? Overlay)?> pick,
        params string[] textureDirs)
    {
        var dirs = new System.Collections.Generic.List<string>(textureDirs);
        int done = 0;
        foreach (MeshInstance3D mi in Meshes(modelRoot))
        {
            if (mi.Mesh is not { } mesh)
                continue;
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                if (ClassicLighting.Source(mi.GetActiveMaterial(s)) is not BaseMaterial3D material || !material.HasMeta(LayersMeta)
                    || !material.GetMeta(LayersMeta).AsGodotDictionary().TryGetValue("keepMaterial", out Variant name)
                    || pick(name.AsString()) is not var (baseName, dark, glow, overlay)
                    || baseName is null || LoadTexture(dirs, baseName, KeepTextureCache) is not { } tex)
                    continue;
                var copy = (BaseMaterial3D)material.Duplicate();
                copy.AlbedoTexture = tex;
                copy.AlbedoColor = new Color(1, 1, 1, material.AlbedoColor.A);
                bool uv2 = mesh is ArrayMesh am && (am.SurfaceGetFormat(s) & Mesh.ArrayFormat.FormatTexUV2) != 0;
                // A damaged piece's overlay (cracks, scorch) multiplied over the base on its own UV set: retail adds it in
                // texture slot 4 (daoc-re RE/92 §4); the blend and UV set are ours. Godot has one detail layer, so it
                // takes the dark map's place.
                if (overlay is not null && LoadTexture(dirs, overlay, KeepTextureCache) is { } overlayTex)
                {
                    copy.DetailEnabled = true;
                    copy.DetailAlbedo = overlayTex;
                    copy.DetailUVLayer = BaseMaterial3D.DetailUV.UV1;
                    copy.DetailBlendMode = BaseMaterial3D.BlendModeEnum.Mul;
                }
                else if (dark is not null && uv2 && LoadTexture(dirs, dark, KeepTextureCache) is { } darkTex)
                {
                    copy.DetailEnabled = true;
                    copy.DetailAlbedo = darkTex;
                    copy.DetailUVLayer = BaseMaterial3D.DetailUV.UV2;
                    copy.DetailBlendMode = BaseMaterial3D.BlendModeEnum.Mul;
                }
                // Retail's fixed-function lighting multiplies the texture by ambient + diffuse + emissive, so the glow is the
                // texture times that grey, as the dungeon fix-up draws it.
                copy.EmissionEnabled = glow > 0;
                copy.Emission = new Color(glow, glow, glow);
                copy.EmissionEnergyMultiplier = 1f;
                copy.EmissionTexture = tex;
                copy.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
                mi.SetSurfaceOverrideMaterial(s, ClassicLighting.Wrap(copy));
                done++;
            }
        }
        return done;
    }

    private static System.Collections.Generic.IEnumerable<MeshInstance3D> Meshes(Node node)
    {
        if (node is MeshInstance3D mi)
            yield return mi;
        foreach (Node child in node.GetChildren())
            foreach (MeshInstance3D m in Meshes(child))
                yield return m;
    }
}
