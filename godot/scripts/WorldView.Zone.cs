// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: One zone's static world — terrain, placed objects, water — plus the sky and view distance.
// A zone is built into its own detached root (ZoneParts) without touching the view, in steps, so a
// streamed zone is built a few milliseconds per frame and added when done (WorldView.Streaming).

using DaocProtocol.Net;
using DaocProtocol.Packets;
using DaocProtocol.Session;
using DaocProtocol.World;
using Godot;

namespace EodClient;

public partial class WorldView
{
    /// <summary>One zone's static world, under one root named zoneNNN.</summary>
    private sealed class ZoneParts
    {
        public required ushort Id;
        public required string Dir;           // the folder with zone.csv, sky.csv, water.* ("" for none)
        public required Node3D Root;
        public Node3D? Terrain, Objects, Water, JumpMarkers;
        public System.Collections.Generic.List<DaocAssets.Zone.ZoneJump> Jumps = [];
        public System.Collections.Generic.List<DaocAssets.Zone.BoundSegment> Bounds = [];   // edge walls
        public int Placed, Distinct, TexturedModels, TexturedSurfaces, WaterBodies;
        public ModelTexturing.DungeonFix? Fix;   // a dungeon's material fix-up (its sky.csv), applied to every model it loads
        // Its doors (doors.csv): id -> the placed model and the door's node name (its animation), WorldView.Doors.
        public System.Collections.Generic.Dictionary<uint, (Node3D Model, string Door)> Doors = new();
        // A dungeon's rooms (WorldView.Rooms): the placed room models, the lookup built from them, the player's room, and
        // each water plane's rooms.
        public System.Collections.Generic.List<(int Room, Node3D Model)> RoomModels = [];
        public DaocAssets.Zone.DungeonRooms? Rooms;
        public int? CurrentRoom;
        public System.Collections.Generic.List<(MeshInstance3D Plane, int[] Rooms)> WaterRooms = [];
        public double Seconds;                // how long the build took
    }

    // Builds a zone's terrain, objects and water at once into a new root that is not in the tree.
    private static ZoneParts BuildZoneParts(ushort id, string? zoneCsv, string? terrainGlb, string? libraryPath, ModelCache models)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        ZoneParts parts = NewZoneParts(id, zoneCsv, terrainGlb);
        foreach (bool _ in ZoneSteps(parts, zoneCsv, terrainGlb, libraryPath, models)) { }
        parts.Seconds = watch.Elapsed.TotalSeconds;
        return parts;
    }

    private static ZoneParts NewZoneParts(ushort id, string? zoneCsv, string? terrainGlb)
    {
        string dir = System.IO.Path.GetDirectoryName(zoneCsv ?? terrainGlb ?? "") ?? "";
        return new() { Id = id, Dir = dir, Root = new Node3D { Name = $"zone{id:D3}" }, Fix = ReadDungeonFix(dir) };
    }

    // A dungeon's [dungeonfix] settings from its sky.csv ("kind,dungeon" and the two dungeonfix keys), or null outside one.
    private static ModelTexturing.DungeonFix? ReadDungeonFix(string dir)
    {
        string csv = dir.PathJoin("sky.csv");
        if (dir.Length == 0 || !Godot.FileAccess.FileExists(csv))
            return null;
        var kv = new System.Collections.Generic.Dictionary<string, string>();
        foreach (string line in TextFiles.Read(csv).Split('\n'))
            if (line.IndexOf(',') is int comma and > 0)
                kv[line[..comma]] = line[(comma + 1)..].Trim();
        if (kv.GetValueOrDefault("kind") != "dungeon")
            return null;
        return new ModelTexturing.DungeonFix(kv.GetValueOrDefault("dungeonfix.material_emittance") == "1",
            kv.GetValueOrDefault("dungeonfix.usevertex_emittance") == "1");
    }

    // The build in small steps (each yield is a point where the caller may wait for the next frame). Built
    // on the main thread: from a worker thread most mesh and collider calls wait for the render thread,
    // which made a zone take 20-40 times as long (measured 2026-11-07: 18-40 s against 1-2 s). Touches no
    // view state. Any file that is absent just leaves its part out.
    private static System.Collections.Generic.IEnumerable<bool> ZoneSteps(ZoneParts parts, string? zoneCsv, string? terrainGlb, string? libraryPath, ModelCache models)
    {
        string lib = string.IsNullOrEmpty(libraryPath) ? parts.Dir : libraryPath;
        foreach (bool step in TerrainSteps(parts, terrainGlb, lib)) yield return step;
        foreach (bool step in ObjectSteps(parts, zoneCsv, lib, models)) yield return step;
        foreach (bool step in WaterSteps(parts, lib)) yield return step;
        foreach (bool step in JumpSteps(parts)) yield return step;
        foreach (bool step in BoundSteps(parts)) yield return step;
        foreach (bool step in LightSteps(parts)) yield return step;
    }

    // The zone's night lamps (lights.csv, from the zone's lights.csv and LIGHTDEF.CSV: torches, fires, lamps). Retail lights
    // each as a fixed-function point light of its colour, no specular, attenuated 1/(d/r)^2 (LIGHTDEF's last column; every
    // row of it has that set) with no range cut-off, capped at 1 like all its vertex lighting: min(1, (r/d)^2) (daoc-re
    // RE/82). Godot's omni falloff can't make that curve alone, so each lamp is two lights with no distance decay whose range
    // windows add up to it: within 0.04 of retail out to 4 radii, 0 beyond 4.5 (ours, a least-squares fit). They are off
    // by day: WorldView.Lamps fades them by the game clock.
    private const float LampInnerRange = 1.8f, LampInnerEnergy = 0.79f, LampOuterRange = 4.5f, LampOuterEnergy = 0.236f;
    private const string LampGroup = "lamps";

    private static System.Collections.Generic.IEnumerable<bool> LightSteps(ZoneParts parts)
    {
        string csv = parts.Dir.Length == 0 ? "" : parts.Dir.PathJoin("lights.csv");
        if (csv.Length == 0 || !Godot.FileAccess.FileExists(csv))
            yield break;
        var lights = DaocAssets.Zone.ZoneLights.ReadCsv(TextFiles.Read(csv));
        if (lights.Count == 0)
            yield break;
        var root = new Node3D { Name = "Lights" };
        foreach (DaocAssets.Zone.ZoneLight l in lights)
            foreach ((float range, float energy) in new[] { (LampInnerRange, LampInnerEnergy), (LampOuterRange, LampOuterEnergy) })
            {
                var lamp = new OmniLight3D
                {
                    Position = ToGodot(l.X, l.Y, l.Z),
                    LightColor = new Color(l.R / 255f, l.G / 255f, l.B / 255f),
                    OmniRange = l.Range * range * RegionMetresPerUnit,
                    OmniAttenuation = 0f,
                    LightEnergy = 0f,
                    LightSpecular = 0f,
                    ShadowEnabled = false,
                    Visible = false,   // until WorldView.Lamps says it is night
                };
                lamp.SetMeta("energy", energy);
                lamp.AddToGroup(LampGroup);
                root.AddChild(lamp);
            }
        parts.Root.AddChild(root);
        Log.Print($"[world] zone {parts.Id}: {lights.Count} lamp(s)");
        yield return true;
    }

    // The zone terrain .glb. The exporter already baked region units → metres (× 0.025) into its vertices
    // in absolute region-global position, so it drops in at the origin with NO extra scale — matching
    // models, which are also metres. ToGodot converts the raw live/placement coords by the same 0.025, so
    // the terrain and everything placed on it share one frame.
    private static System.Collections.Generic.IEnumerable<bool> TerrainSteps(ZoneParts parts, string? terrainGlb, string libraryDir)
    {
        if (string.IsNullOrEmpty(terrainGlb) || !Godot.FileAccess.FileExists(terrainGlb))
            yield break;

        // Untextured here: each ground tile is textured below.
        if (ModelTexturing.LoadGlb(terrainGlb) is not Node3D terrain)
            yield break;
        yield return true;
        // No scale: the .glb is already in metres (GltfExporter baked × 0.025). Scaling again here was
        // the double-scale that shrank the terrain to 1/40th and divorced it from the player position.
        terrain.Scale = Vector3.One;

        // Texture each ground tile (texRR-CC) from the library, like any model. A tile that doesn't
        // resolve keeps a plain green fallback so the ground is never a hole.
        // One tile per step: all 64 at once was the longest step of a zone build (61 ms).
        int textured = 0;
        foreach (MeshInstance3D tileMesh in FindMeshes(terrain).ToList())
        {
            // The zone's own tiles first (textures/terrain/zoneNNN: every zone names its 64 tiles alike, so the shared
            // folder's copy is only one zone's, kept as a fallback for an old library).
            textured += ModelTexturing.Apply(tileMesh, libraryDir.PathJoin("overrides"),
                libraryDir.PathJoin("textures").PathJoin("terrain").PathJoin($"zone{parts.Id:000}"),
                libraryDir.PathJoin("textures"), libraryDir);
            yield return true;
        }
        // Retail's default ground, layered detail textures, over the tiles (Settings → Classic terrain: the tiles).
        foreach (bool step in AtlantisSteps(parts, terrain, libraryDir)) yield return step;

        var green = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.33f, 0.46f, 0.28f),
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        foreach (MeshInstance3D mi in FindMeshes(terrain))
        {
            Mesh? mesh = mi.Mesh;
            if (mesh is null)
                continue;
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                // Both sides: a camera that dips under a slope still sees ground (the exported
                // triangles face up, with normals from the heightmap, since 2026-11-03). Green only
                // where no tile was applied.
                Material? over = mi.GetSurfaceOverrideMaterial(s);
                if (over is ShaderMaterial && ClassicLighting.Source(over) is null)
                    continue;   // an Atlantis patch
                if (ClassicLighting.Source(over) is BaseMaterial3D tile)
                {
                    tile.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                    // Each tile's UVs run exactly 0..1, edge to edge. With the default repeat, filtering
                    // and mipmaps at a tile's edge blend in the texture's OPPOSITE edge: thin lines
                    // along every tile border, clearest at low angles (W21). Clamp instead.
                    tile.TextureRepeat = false;
                    mi.SetSurfaceOverrideMaterial(s, ClassicLighting.Rewrap(tile));
                }
                else
                    mi.SetSurfaceOverrideMaterial(s, green);
            }
        }
        // Trimesh static collision on every terrain surface, so the ground raycast finds the real
        // heightmap and the player walks on it (M4). BackfaceCollision: the ray hits either winding (terrain
        // converted before 2026-11-03 faced down). Every terrain body is on its OWN collision layer so the
        // ground ray can target terrain alone — otherwise a ray from high above hits a tall placed object
        // (tree/keep) first and snaps the player onto its roof ("spawned very high in the air").
        terrain.Name = "Terrain";
        parts.Root.AddChild(terrain);
        parts.Terrain = terrain;
        int built = 0;
        foreach (MeshInstance3D mi in FindMeshes(terrain))
        {
            if (mi.Mesh is null)
                continue;
            ConcavePolygonShape3D shape = mi.Mesh.CreateTrimeshShape();
            shape.BackfaceCollision = true;
            // Not in the tree yet, so no GlobalTransform: the mesh's transform relative to the zone root.
            var sb = new StaticBody3D { CollisionLayer = TerrainLayer, Transform = RelativeTransform(mi, parts.Root) };
            sb.SetMeta("terrain_mesh", mi);   // so an inspect pick can name the tile it hit
            sb.AddChild(new CollisionShape3D { Shape = shape });
            parts.Root.AddChild(sb);
            built++;
            yield return true;
        }
        Log.Print($"[world] zone {parts.Id}: terrain ({textured} ground tile(s) textured, {built} collider(s))");
    }

    // A node's transform relative to an ancestor, from the local transforms (works outside the tree).
    private static Transform3D RelativeTransform(Node3D node, Node ancestor)
    {
        Transform3D t = node.Transform;
        for (Node? p = node.GetParent(); p is not null && p != ancestor; p = p.GetParent())
            if (p is Node3D p3)
                t = p3.Transform * t;
        return t;
    }

    /// <summary>Zone models by .glb name, loaded and textured once for all the zones a view shows: a
    /// neighbouring zone reuses the trees and buildings already loaded (null: the model didn't load). The
    /// templates are never in the tree; the view frees them when it leaves (copies keep the meshes).</summary>
    private sealed class ModelCache : System.Collections.Generic.Dictionary<string, Node3D?>
    {
        public void FreeAll()
        {
            foreach (Node3D? m in Values)
                m?.Free();
            Clear();
        }
    }

    // The zone's static objects from a zone.csv manifest (from `mpk zone`): each row is
    // "glb,x,y,z,angle,scale" in region-global coordinates. Each distinct .glb is loaded and textured
    // once (for every zone of the view: <paramref name="loaded"/>), then instanced per placement.
    private static System.Collections.Generic.IEnumerable<bool> ObjectSteps(ZoneParts parts, string? zoneCsv, string libraryDir, ModelCache loaded)
    {
        if (string.IsNullOrEmpty(zoneCsv) || !Godot.FileAccess.FileExists(zoneCsv))
            yield break;

        var placements = DaocAssets.Zone.ZoneCheck.ReadManifest(TextFiles.Read(zoneCsv));
        var zoneRoot = new Node3D { Name = "Objects" };
        var used = new System.Collections.Generic.HashSet<string>();
        var placedRows = new Node3D?[placements.Count];   // each zone.csv row's placed model (doors.csv names rows)
        int row = -1;

        foreach (DaocAssets.Zone.ZonePlacement placement in placements)
        {
            row++;
            (string glb, float x, float y, float z, float angleDeg, float scale) =
                (placement.Glb, placement.X, placement.Y, placement.Z, placement.AngleDeg, placement.Scale);
            bool fresh = !loaded.ContainsKey(glb);
            Node3D? template = LoadZoneModel(parts, glb, libraryDir, loaded);
            if (fresh)
                yield return true;   // a model load is the biggest single step
            if (template is null)
                continue;
            used.Add(glb);

            var inst = (Node3D)template.Duplicate();
            inst.Position = ToGodot(x, y, z);
            // DAoC angle is degrees about the vertical axis, negated for Godot's handedness (as heading); a tilted
            // placement turns about its own axis instead (ZonePlacement.Rotation: fixtures.csv's 3D Angle and Axis).
            System.Numerics.Quaternion turn = placement.Rotation;
            inst.Quaternion = new Quaternion(turn.X, turn.Y, turn.Z, turn.W);
            // The model .glb is already in metres; the manifest's scale is the per-fixture art ratio.
            inst.Scale = new Vector3(scale, scale, scale);
            // What the inspect readout reports for this placement (raw zone.csv values).
            inst.SetMeta("glb", glb);
            inst.SetMeta("placement", $"x {x:0} y {y:0} z {z:0}  angle {angleDeg:0}°  scale {scale:0.##}" +
                (placement.Tilt != 0 ? $"  tilt {Mathf.RadToDeg(placement.Tilt):0}° about ({placement.AxisX:0.##}, {placement.AxisY:0.##}, {placement.AxisZ:0.##})" : "") +
                (placement.Collide == 0 ? "  not solid" : ""));
            zoneRoot.AddChild(inst);
            placedRows[row] = inst;
            // Trimesh collision per placed object: the chase camera pulls in off buildings and the
            // character stands on floors. ~1,500 static bodies for a full zone. Not solid (fixtures.csv's Collide 0:
            // trees, campfire logs): no walls and nothing to stand on, as retail makes an object solid only when the
            // column is set (daoc-re RE/69).
            MakeSolid(inst, placement.Collide != 0);
            if (TreeModels(libraryDir).Contains(System.IO.Path.GetFileNameWithoutExtension(glb).ToLowerInvariant()))
            {
                if (placement.Collide != 0)
                    MarkTree(inst);
                inst.AddToGroup(TreeGroup);
                SetTreeRange(inst, ClientSettings.TreeDistances[ClientSettings.TreeDistance].Metres);
            }
            parts.Placed++;
            yield return true;
        }

        TagDoors(parts, placedRows);
        TagRooms(parts, placedRows);

        if (parts.Placed > 0)
        {
            parts.Root.AddChild(zoneRoot);
            parts.Objects = zoneRoot;
        }
        else
            zoneRoot.Free();
        parts.Distinct = used.Count;
        Log.Print($"[world] zone {parts.Id}: {parts.Placed} object(s), {parts.Distinct} distinct model(s), " +
            $"{parts.TexturedModels} textured ({parts.TexturedSurfaces} surface(s))");
    }

    // The zone's rivers, lakes and swamps: water.glb (one waterNN mesh per body, already in region-global
    // metres like the terrain) and water.csv (texture, flow, type per body), both written by `mpk water`
    // beside zone.csv. Each surface gets the water shader with its texture and flow.
    private static System.Collections.Generic.IEnumerable<bool> WaterSteps(ZoneParts parts, string libraryDir)
    {
        if (parts.Dir.Length == 0)
            yield break;
        string glb = parts.Dir.PathJoin("water.glb"), csv = parts.Dir.PathJoin("water.csv");
        if (!Godot.FileAccess.FileExists(glb) || !Godot.FileAccess.FileExists(csv))
            yield break;

        var rows = DaocAssets.Zone.ZoneWater.ReadCsv(TextFiles.Read(csv));
        if (ModelTexturing.LoadGlb(glb) is not Node3D water)   // the water shader textures it below
            yield break;
        yield return true;
        var shader = GD.Load<Shader>("res://shaders/water.gdshader");
        var lavaShader = GD.Load<Shader>("res://shaders/lava.gdshader");
        foreach (MeshInstance3D mi in FindMeshes(water))
        {
            // The node is named after the body (waterNN); the mesh instance may be it or its child.
            string name = rows.ContainsKey(mi.Name) ? mi.Name : mi.GetParent()?.Name ?? "";
            if (!rows.TryGetValue(name, out DaocAssets.Zone.WaterRow? row))
                continue;
            // Lava: opaque with its own orange glow, never water's alpha (retail's lava material).
            bool lava = DaocAssets.Zone.WaterBody.Classify(row.Type) == DaocAssets.Zone.WaterKind.Lava;
            var mat = new ShaderMaterial { Shader = lava ? lavaShader : shader };
            Texture2D? Tex(string name) => ModelTexturing.Load(name, libraryDir.PathJoin("overrides"), libraryDir.PathJoin("textures"), libraryDir);
            // Lava: retail's own material, the install's water/lavabase, lavadetail and lavaglow, whatever the body names
            // (lava.gdshader); a library converted before those were gathered keeps the body's texture.
            if (lava && Tex("lavabase") is { } lavaBase)
            {
                mat.SetShaderParameter("albedo_tex", lavaBase);
                if (Tex("lavadetail") is { } detail)
                {
                    mat.SetShaderParameter("detail_tex", detail);
                    mat.SetShaderParameter("has_detail", true);
                }
                if (Tex("lavaglow") is { } glowTex)
                    mat.SetShaderParameter("glow_tex", glowTex);
            }
            else if (Tex(row.Texture) is { } tex)
                mat.SetShaderParameter("albedo_tex", tex);
            // DAoC's flow is about -50..50; as texture repeats per second, /1000 reads as a slow drift.
            mat.SetShaderParameter("flow", row.Flow / 1000f);
            // Water is retail's Classic-mode 0.85 alpha above the surface, outdoors and in dungeons alike (daoc-re 2026-12-05;
            // the shader's default). A dungeon's water (dungeon.water planes) has no sun to glint on it.
            if (parts.Fix is not null && !lava)
                mat.SetShaderParameter("specular", 0f);
            mi.MaterialOverride = mat;
            parts.WaterBodies++;
            // A dungeon plane shows only in its rooms (WorldView.Rooms).
            if (DaocAssets.Zone.DungeonWater.RoomsOf(row.Name) is { Count: > 0 } planeRooms)
                parts.WaterRooms.Add((mi, planeRooms.ToArray()));
            // Its surface, for the swim check (WaterLayer only: nothing stands on it). Lava too: retail puts LAVA bodies in
            // the same water-height grid, so players swim, wade and dive in it as in water and report swimming in 0xA9;
            // the burn is the server's (OpenDAoC: an IsLava zone and the swim state). The client has no lava damage.
            if (mi.Mesh is not null)
            {
                var body = new StaticBody3D { CollisionLayer = WaterLayer, CollisionMask = 0, Transform = RelativeTransform(mi, water) };
                body.AddChild(new CollisionShape3D { Shape = mi.Mesh.CreateTrimeshShape() });
                water.AddChild(body);
            }
        }
        water.Name = "Water";
        parts.Root.AddChild(water);
        parts.Water = water;
        Log.Print($"[world] zone {parts.Id}: water {parts.WaterBodies} bod{(parts.WaterBodies == 1 ? "y" : "ies")}");
    }

    // Applies a zone's sky from sky.csv (written by `mpk sky` beside zone.csv) for one weather condition: the sky shader's
    // cloud layers and sun disk, then everything that changes with the time of day (ApplySkyTime): the canopy and cloud
    // gradients, ambient and sun light, and the depth fog's colour. Fog distances come from SECTOR.DAT's [fog]: clip is
    // the client's far plane (view distance) and amount the percentage of that distance, measured back from it, that is
    // fogged (Camelot Hills: 15% of 16000 units → fog from 340 to 400 m); amount 0 turns fog off. Light energies are
    // scaled by eye. Returns the sky's name, or null (the current sky stays) when the zone has no sky.csv.
    // The sky values of the region's first zone (lowest id), converted next to this one, or null if it isn't converted.
    private System.Collections.Generic.Dictionary<string, string>? RegionFogValues(string dir)
    {
        ushort region = _world.Position.RegionId;
        Zone? first = Zones.All.Where(z => z.RegionId == region).OrderBy(z => z.Id).FirstOrDefault();
        string? parent = System.IO.Path.GetDirectoryName(dir.TrimEnd('/'));
        if (first is null || parent is null)
            return null;
        string csv = parent.PathJoin($"zone{first.Id:000}").PathJoin("sky.csv");
        if (!Godot.FileAccess.FileExists(csv))
            return null;
        var kv = new System.Collections.Generic.Dictionary<string, string>();
        foreach (string line in TextFiles.Read(csv).Split('\n').Skip(1))
        {
            int comma = line.IndexOf(',');
            if (comma > 0)
                kv[line[..comma]] = line[(comma + 1)..].Trim();
        }
        return kv;
    }

    private string? ApplySky(string dir, string condition)
    {
        if (string.IsNullOrEmpty(dir))
            return null;
        string csv = dir.PathJoin("sky.csv");
        if (!Godot.FileAccess.FileExists(csv))
            return null;
        var kv = new System.Collections.Generic.Dictionary<string, string>();
        foreach (string line in TextFiles.Read(csv).Split('\n').Skip(1))
        {
            int comma = line.IndexOf(',');
            if (comma > 0)
                kv[line[..comma]] = line[(comma + 1)..].Trim();
        }
        (_skyValues, _skyCondition) = (kv, condition);

        string lib = string.IsNullOrEmpty(_libraryPath) ? dir : _libraryPath;
        string[] texDirs = [lib.PathJoin("overrides"), lib.PathJoin("textures"), lib];
        var mat = _skyMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/sky.gdshader") };
        // cloud0 = top, cloud1 = bottom (the first two layers; the "2" layers are weather variants).
        foreach (var (key, uniform) in new[] { ("cloud0", "top"), ("cloud1", "bottom") })
        {
            if (!kv.TryGetValue(key, out string? layer))
                continue;
            string[] p = layer.Split(' ');
            if (ModelTexturing.Load(p[0], texDirs) is not { } tex)
                continue;
            mat.SetShaderParameter($"cloud_{uniform}", tex);
            mat.SetShaderParameter($"{uniform}_tile", Floats(p[1])[0]);
            mat.SetShaderParameter($"{uniform}_speed", Floats(p[2])[0]);
            mat.SetShaderParameter("has_clouds", true);
        }
        if (kv.TryGetValue("sun", out string? sun) && ModelTexturing.Load(sun.Split(' ')[0], texDirs) is { } disk)
        {
            mat.SetShaderParameter("sun_disk", disk);
            mat.SetShaderParameter("has_sun", true);
            mat.SetShaderParameter("sun_color", SkyColour("sun.noon_color"));
        }
        // The sun's path tilts by the sky file's ecliptic_angle (the third field of sky.csv's sun line; 15 or 30).
        _skyEcliptic = kv.TryGetValue("sun", out string? sunLine) && sunLine.Split(' ') is { Length: >= 3 } sp
            && Floats(sp[2]) is { Length: 1 } ecl ? ecl[0] : 0f;
        // A dungeon (sky.csv "kind,dungeon"): no sky, black beyond the rooms and black fog (daoc-re's dungeon note, corrected
        // 2026-11-11). Its lights still come from the sky file; the sun casts no shadows there, as retail's fixed-function
        // lights don't, or the rooms' ceilings would put every floor in the dark (ours: retail's dungeon lighting is the
        // default material fix-up: ModelTexturing.ApplyDungeonFix).
        _inDungeon = kv.GetValueOrDefault("kind") == "dungeon";
        if (_inDungeon)
        {
            _environment.BackgroundMode = Godot.Environment.BGMode.Color;
            _environment.BackgroundColor = Colors.Black;
            _environment.Sky = null;
        }
        else
        {
            _environment.BackgroundMode = Godot.Environment.BGMode.Sky;
            // The sky's reflection map is rebuilt every frame (its clouds move with TIME): 1.6 ms at Godot's 256 px. Classic
            // lighting never reads it (no ambient or specular light; shots at 256 and 32 px match), so it gets the smallest.
            _environment.Sky = new Sky
            {
                SkyMaterial = mat,
                RadianceSize = ClassicLighting.On ? Sky.RadianceSizeEnum.Size32 : Sky.RadianceSizeEnum.Size256,
            };
        }
        _sun.ShadowEnabled = SunShadowsOn;
        _environment.AmbientLightSource = Godot.Environment.AmbientSource.Color;
        ApplySkyTime();

        // Fog is the REGION's (W17 note): read from the region's first zone's [fog], other zones' ignored; amount 0 is no fog.
        var fogValues = RegionFogValues(dir) ?? kv;
        float FogNumber(string key) => fogValues.TryGetValue(key, out string? v) && Floats(v) is { Length: >= 1 } f ? f[0] : 0;
        _zoneClip = FogNumber("fog.clip") * RegionMetresPerUnit;
        _fogShare = Mathf.Clamp(FogNumber("fog.amount") / 100f, 0f, 1f);
        float clip = _zoneClip, amount = _fogShare;
        string name = kv.GetValueOrDefault("sky", "?");
        Log.Print($"[world] sky: sky_{name} {condition}, zone view {clip:0} m, fogged share {amount:0.00}" +
            (SkyOverride is uint fixedTime ? $", fixed time {GameClock.Format(fixedTime)}" : ""));
        return name;
    }

    private System.Collections.Generic.Dictionary<string, string>? _skyValues;
    private ShaderMaterial? _skyMaterial;
    private bool _inDungeon;   // the zone's sky.csv says "kind,dungeon": no sky, black fog
    private string _skyCondition = "clear";
    private float _skyEcliptic;   // degrees: how far the sun's path leans from overhead
    private float _ambientEnergy = 1.15f, _sunEnergy = 1.85f;   // the fit below; --light overrides them (WorldView.Shots)

    private Color SkyColour(string key) => _skyValues is not null && _skyValues.TryGetValue(key, out string? v) && Floats(v) is { Length: >= 3 } f
        ? new Color(f[0], f[1], f[2], f.Length > 3 ? f[3] : 1f) : Colors.White;

    private float SkyNumber(string key, float fallback) =>
        _skyValues is not null && _skyValues.TryGetValue(key, out string? v) && Floats(v) is { Length: >= 1 } f ? f[0] : fallback;

    // Everything in the sky that follows the clock (SkyCycle): the two canopies around the time of day blended, and the sun
    // (by day) or moon (by night) on its arc. Without a game time yet (offline views, before the server's 0x7E) the sky
    // is the file's day and the sun stays where it was set up.
    private void ApplySkyTime()
    {
        if (_skyValues is null || _skyMaterial is null)
            return;
        uint? now = SkyMillisOfDay();
        (string from, string to, float t) = now is uint ms ? DaocAssets.Zone.SkyCycle.Blend(ms) : ("day", "day", 0f);
        // A storm blends the sky file's clear and stormy states by the weather's sky weight (WorldView.Weather): canopy,
        // clouds, lights and fog colour (daoc-re's weather note).
        float storm = _inDungeon ? 0f : _weatherSky;
        Color Cond(string cond, string key) => SkyColour($"{cond}.{from}.{key}").Lerp(SkyColour($"{cond}.{to}.{key}"), t);
        float CondNum(string cond, string key, float fallback) =>
            Mathf.Lerp(SkyNumber($"{cond}.{from}.{key}", fallback), SkyNumber($"{cond}.{to}.{key}", fallback), t);
        Color Col(string key) => storm > 0 ? Cond(_skyCondition, key).Lerp(Cond("stormy", key), storm) : Cond(_skyCondition, key);
        float Num(string key, float fallback) => storm > 0
            ? Mathf.Lerp(CondNum(_skyCondition, key, fallback), CondNum("stormy", key, fallback), storm)
            : CondNum(_skyCondition, key, fallback);

        foreach (string band in new[] { "zenith", "east1", "east2", "east3", "east4", "west1", "west2", "west3", "west4", "nadir" })
        {
            _skyMaterial.SetShaderParameter(band, Col($"canopy.{band}"));
            if (band != "nadir")
                _skyMaterial.SetShaderParameter("c_" + band, Col($"clouds.{band}"));
        }
        // Retail's fixed-function lights (daoc-re RE/82): ambient = ambient_light × ambient_light_amount, sun = dynamic_light ×
        // dynamic_light_amount, added and multiplied with the texture in display (gamma) space. Godot adds lights in linear
        // space, which kept far more of the blue ambient than retail shows (owner, 2026-11-11: our daylight greyer and colder
        // than retail's). So each colour is dimmed by its amount before Godot linearises it, as retail does, and the two
        // strengths are the best fit of Godot's sum to retail's over the sky file's dawn, day, dusk and night and every sun
        // angle (Camelot Hills; error 0.010 against 0.221 for the old colour-then-energy lighting).
        Color ambient = Col("ambient"), sun = Col("sun");
        float ambientAmount = Num("ambient_amount", 0.5f), sunAmount = Num("sun_amount", 0.6f);
        _environment.AmbientLightColor = new Color(ambient.R * ambientAmount, ambient.G * ambientAmount, ambient.B * ambientAmount);
        _environment.AmbientLightEnergy = _ambientEnergy;
        _sun.LightColor = new Color(sun.R * sunAmount, sun.G * sunAmount, sun.B * sunAmount);
        _sun.LightEnergy = _sunEnergy;
        _environment.FogLightColor = _inDungeon ? Colors.Black : Col("fog");
        if (now is uint time)
        {
            // East = +X, up = +Y, south = +Z (DAoC's y). The light comes from the sun disk, as retail's does (RE/79 §2),
            // and keeps moving below the horizon at night (the night's light colour comes from the same lights section);
            // the disk is drawn while up. The light shines along its -Z, away from where it comes from.
            var (east, up, south) = DaocAssets.Zone.SkyCycle.Light(time, _skyEcliptic);
            var toward = new Vector3(east, up, south);
            _sun.Basis = Basis.LookingAt(-toward, Mathf.Abs(toward.Y) > 0.99f ? Vector3.Forward : Vector3.Up);
            var (de, du, ds) = DaocAssets.Zone.SkyCycle.Disk(time, _skyEcliptic);
            _skyMaterial.SetShaderParameter("sun_dir", new Vector3(de, du, ds));
            // The disk's colour: sundisk_color near the horizon (below 11.25°), sundisk_color_noon higher, blended over
            // the next 11.25° (daoc-re's time-of-day note; the storm blend isn't built: no weather yet).
            float elevation = Mathf.RadToDeg(Mathf.Asin(Mathf.Clamp(du, -1f, 1f)));
            Color horizon = _skyValues?.ContainsKey("sun.color") == true ? SkyColour("sun.color") : SkyColour("sun.noon_color");
            _skyMaterial.SetShaderParameter("sun_color",
                horizon.Lerp(SkyColour("sun.noon_color"), Mathf.Clamp((elevation - 11.25f) / 11.25f, 0f, 1f)));
            _skyMaterial.SetShaderParameter("sun_up", DaocAssets.Zone.SkyCycle.SunUp(time));
        }
        // Classic lighting takes the same colours in display space, summed per vertex as retail does: the light shines
        // along the sun's -Z, so +Z points toward it.
        PushClassicLight(new Color(ambient.R * ambientAmount, ambient.G * ambientAmount, ambient.B * ambientAmount),
            new Color(sun.R * sunAmount, sun.G * sunAmount, sun.B * sunAmount), _sun.Basis.Z);
    }
    // View distance: the zone's own (classic) times the player's setting. The camera's far plane and the
    // fog scale together, keeping the zone's fogged share, so a longer view still fades out the way the
    // zone does. Zones without sky.csv keep a long fixed far plane and no fog.
    // A storm pulls the distance in toward 4000 units and the fogged share toward all of it (daoc-re's weather note); ours:
    // applied after the player's view setting, so a long view still closes in. quiet: no log line (the weather's updates).
    private void ApplyViewDistance(int setting, bool quiet = false)
    {
        if (_zoneClip <= 0)
            return;
        float view = _zoneClip * ClientSettings.ViewDistances[setting].Multiple, share = _fogShare;
        if (!_inDungeon && _weatherSky > 0)
        {
            var (clip, amount) = DaocProtocol.Session.Storm.Fog(view / RegionMetresPerUnit, share * 100, _weatherSky);
            (view, share) = (clip * RegionMetresPerUnit, Mathf.Clamp(amount / 100f, 0f, 1f));
        }
        _camera.Far = view * 1.02f;
        _environment.FogEnabled = share > 0;
        _environment.FogMode = Godot.Environment.FogModeEnum.Depth;
        _environment.FogDensity = 1f;
        _environment.FogSkyAffect = 0f;
        _environment.FogDepthEnd = view;
        _environment.FogDepthBegin = view * (1f - share);
        if (!quiet)
            Log.Print($"[world] view distance {ClientSettings.ViewDistances[setting].Label}: {view:0} m" +
                (share > 0 ? $", fog {_environment.FogDepthBegin:0}-{view:0} m" : "") + (_weatherSky > 0 ? $" (storm {_weatherSky:0.00})" : ""));
    }

    private const string TreeGroup = "eod_trees";

    // Tree draw distance (Settings → Trees): each tree's meshes stop drawing beyond it, by Godot's per-instance
    // visibility range (0 = no limit). The 10 m margin keeps a tree at the edge from flickering in and out.
    private static void SetTreeRange(Node node, float metres)
    {
        if (node is GeometryInstance3D g)
        {
            g.VisibilityRangeEnd = metres;
            g.VisibilityRangeEndMargin = metres > 0 ? 10f : 0f;
        }
        foreach (Node c in node.GetChildren())
            SetTreeRange(c, metres);
    }

    private void ApplyTreeDistance()
    {
        float metres = ClientSettings.TreeDistances[ClientSettings.TreeDistance].Metres;
        foreach (Node tree in GetTree().GetNodesInGroup(TreeGroup))
            SetTreeRange(tree, metres);
    }

    private static float[] Floats(string s) => s.Split(' ', System.StringSplitOptions.RemoveEmptyEntries)
        .Select(x => float.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f) ? f : 0f)
        .ToArray();

    // Loads a zone .glb once (cached). Resolves the library layout: an overrides/<glb>
    // wins, else models/<glb>; a flat <lib>/<glb> is also accepted (manifest-folder fallback). Textures are
    // applied from the same layers (overrides win over textures/). Null if it can't load.
    private static Node3D? LoadZoneModel(ZoneParts parts, string glb, string libraryDir, System.Collections.Generic.Dictionary<string, Node3D?> cache)
    {
        if (cache.TryGetValue(glb, out Node3D? cached))
            return cached;

        string? path = FirstExisting(
            libraryDir.PathJoin("overrides").PathJoin(glb),
            libraryDir.PathJoin("models").PathJoin(glb),
            libraryDir.PathJoin(glb));

        // A scope's own copy ("tutorial/ochpier.glb": the tutorial's version of a same-name model) takes its
        // textures from that scope's folder first (textures/tutorial/).
        string scope = glb.Contains('/') ? glb[..glb.LastIndexOf('/')] : "";
        string[] textureDirs = scope.Length > 0
            ? [libraryDir.PathJoin("overrides"), libraryDir.PathJoin("textures").PathJoin(scope), libraryDir.PathJoin("textures"), libraryDir]
            : [libraryDir.PathJoin("overrides"), libraryDir.PathJoin("textures"), libraryDir];
        Node3D? model = null;
        if (path is not null
            && ModelTexturing.LoadGlb(path, out int t, textureDirs) is Node3D m)
        {
            if (parts.Fix is { } fix)
            {
                ModelTexturing.ApplyDungeonFix(m, fix);
                m.SetMeta(MaterialAnims.AllTracksMeta, true);   // a dungeon room: every track runs (MaterialAnims)
            }
            NifParticles.AddFireLight(m);   // a fire among the zone's objects lights its surroundings (Modern particles)
            Billboards.AddGlowLights(m);   // sconce and lamp glows light the wall round them (Modern particles)
            parts.TexturedModels += t > 0 ? 1 : 0;
            parts.TexturedSurfaces += t;
            model = m;
        }
        if (path is null)
            Fallbacks.Note("zone model not in the library", glb);
        cache[glb] = model;
        return model;
    }

    // First of the given paths that exists, or null.
    private static string? FirstExisting(params string[] paths)
    {
        foreach (string p in paths)
            if (Godot.FileAccess.FileExists(p))
                return p;
        return null;
    }
}
