// SPDX-License-Identifier: GPL-3.0-or-later
//
// Turns the static meshes read from a NIF into a glTF binary (.glb) that Godot imports natively.
// Uses SharpGLTF (MIT). The only non-trivial part is the coordinate conversion: NIF is Z-up and
// left-handed-ish for DAoC's data; glTF/Godot are Y-up, right-handed, metres. We map
// (x, y, z) -> (x, z, -y), which is the standard Z-up -> Y-up rotation, and keep the NIF's own
// triangle winding: the real normals go through the same map, and measured against them the NIF
// winding faces out (see the comment in the triangle loop). We also scale by UNITS_TO_METRES so the
// model comes out in metres, Godot's unit (open question W1): one DAoC world unit = 0.025 m. That
// figure is from OfflineDAoC's pipeline and we confirmed it against our own data — a Gamebryo
// humanoid fixture (sample-strips-1010) measures 71.8 NIF units tall = 1.79 m at 0.025, and the
// keep comes out ~16 m, a plausible 3-4 storey tower.

using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;

namespace DaocAssets.Nif;

public static class GltfExporter
{
    /// <summary>Writes the model's meshes to a .glb file at <paramref name="path"/>.</summary>
    public static void SaveGlb(NifModel model, string path, IReadOnlyDictionary<string, KfaClip>? clips = null)
    {
        SceneBuilder scene = BuildScene(model, clips);
        var root = scene.ToGltf2();
        // The world object's "anims" carries its far distance (region units): retail advances anim… nodes only while the
        // player is within it (the -D suffix or faranim extra data, else 8000).
        foreach (NifAnimation a in model.Animations)
            if (a.Name == NifAnimation.Anims && root.LogicalAnimations.FirstOrDefault(x => x.Name == a.Name) is { } anim)
                anim.Extras = new System.Text.Json.Nodes.JsonObject { ["far_units"] = a.FarUnits };
        // A clip's hit time (the swing lands then; 0 = none, the client uses 400 ms).
        if (clips is not null)
            foreach ((string name, KfaClip clip) in clips)
                if (clip.HitMs > 0 && root.LogicalAnimations.FirstOrDefault(x => x.Name == name) is { } anim)
                    anim.Extras = new System.Text.Json.Nodes.JsonObject { ["hit_ms"] = clip.HitMs };
        root.SaveGLB(path);
    }

    /// <summary>Builds a glTF scene from the model (exposed for tests that inspect it in memory).
    /// <paramref name="clips"/> (a skinned model only) become glTF animations of that name, each
    /// driving the joints its tracks name.</summary>
    public static SceneBuilder BuildScene(NifModel model, IReadOnlyDictionary<string, KfaClip>? clips = null)
    {
        // A NaN vertex would be dropped silently by the glTF writer, leaving an empty or holed model
        // that looks like a successful conversion. Fail loudly instead (the library reports it).
        foreach (NifMesh mesh in model.Meshes)
            if (!mesh.Helper && mesh.Vertices.Any(v => float.IsNaN(v.X) || float.IsNaN(v.Y) || float.IsNaN(v.Z)))
                throw new InvalidOperationException($"{mesh.Name} ({mesh.ShapeName}) has NaN vertex positions.");
        if (model.Joints.Count > 0)
            return BuildSkinnedScene(model, clips);
        var scene = new SceneBuilder();
        NodeBuilder[] movers = DoorNodes(model);
        var animated = new HashSet<string>(model.MaterialAnims.Select(a => a.Mesh), StringComparer.Ordinal);
        // Names under a moving part must differ (the glTF writer refuses repeats in a node tree); a repeat gets "#2", "#3".
        var underMovers = new HashSet<string>(StringComparer.Ordinal);
        string Unique(string name)
        {
            string u = name;
            for (int k = 2; !underMovers.Add(u); k++)
                u = $"{name}#{k}";
            return u;
        }
        // Camera-facing nodes, one per (moving part, billboard) pair: under the part when it moves, so it moves too.
        var facers = new Dictionary<(int Mover, int Billboard), (NodeBuilder Node, Matrix4x4 ToNode)>();
        foreach (NifMesh mesh in model.Meshes)
        {
            NodeBuilder? mover = mesh.Mover >= 0 && mesh.Mover < movers.Length ? movers[mesh.Mover] : null;
            if (!mesh.Helper && mesh.Billboard >= 0 && mesh.Billboard < model.Billboards.Count)
            {
                if (!facers.TryGetValue((mesh.Mover, mesh.Billboard), out var facer))
                {
                    facer = BillboardNode(model, mesh.Billboard, mover, Unique);
                    facers[(mesh.Mover, mesh.Billboard)] = facer;
                }
                // The mesh in the facing node's frame: NIF space through glTF, the node's inverse, and back.
                Matrix4x4.Invert(NifToGltf, out Matrix4x4 toNifSpace);
                NifMesh local = Transformed(mesh, NifToGltf * facer.ToNode * toNifSpace);
                string bnode = Unique(animated.Contains(mesh.Name) ? AnimatedNodeName(mesh) : NodeName(mesh));
                scene.AddRigidMesh(BuildMesh(local, nifSpace: false), facer.Node.CreateNode(bnode)).WithName(bnode);
                continue;
            }
            if (mesh.Helper)
            {
                // A collision volume (under "collidee", "collider", "collision …") is kept as never-drawn geometry
                // the client collides with (CollisionPrefix), and so is a climb volume (ClimbPrefix, WallClimbPrefix).
                // Other helpers (pick, shadow) are left out.
                if (mesh.Bounding && mesh.Triangles.Length > 0)
                {
                    // Under a moving node (a door part) it hangs on that node, as collision volumes do.
                    string room = Unique(RoomVolumePrefix + NodeName(mesh));
                    (mover is null ? scene.AddRigidMesh(BuildCollisionMesh(mesh), Matrix4x4.Identity)
                        : scene.AddRigidMesh(BuildCollisionMesh(mesh), mover.CreateNode(room))).WithName(room);
                    continue;
                }
                if ((mesh.Collision || mesh.Climb != 0) && mesh.Triangles.Length > 0)
                {
                    string name = VolumePrefix(mesh) + NodeName(mesh);
                    if (mover is not null)
                        name = Unique(name);
                    (mover is null ? scene.AddRigidMesh(BuildCollisionMesh(mesh), Matrix4x4.Identity)
                        : scene.AddRigidMesh(BuildCollisionMesh(mesh), mover.CreateNode(name)))
                        .WithName(name);
                }
                continue;
            }
            // Name the node after the mesh, so the client can tell meshes apart (water surfaces are
            // matched to their water.csv row by it; the inspect readout shows it).
            // A door part's meshes each hang on a node of their own under the part's node, which keeps its name and motion.
            // A mesh with material animations gets a name of its own, which its tracks name (NifMaterialAnimJson).
            string node = animated.Contains(mesh.Name) ? AnimatedNodeName(mesh) : NodeName(mesh);
            if (mover is not null)
                node = Unique(node);
            (mover is null ? scene.AddRigidMesh(BuildMesh(mesh, nifSpace: false), Matrix4x4.Identity)
                : scene.AddRigidMesh(BuildMesh(mesh, nifSpace: false), mover.CreateNode(node)))
                .WithName(node);
        }
        // A moving node that only particles ride on (an effect's orbiting sparks) or that carries only an emitter (a trail):
        // in the scene anyway, with its motion, for the client to hang the particles on or follow. One whose meshes already
        // brought its tree in isn't added twice.
        var inScene = new HashSet<NodeBuilder>(model.Meshes.Where(m => m.Mover >= 0 && m.Mover < movers.Length && (!m.Helper || m.Collision || m.Climb != 0))
            .Select(m => movers[m.Mover].Root));
        foreach (NifParticleSystem p in model.Particles)
            foreach (int m in new[] { p.Mover, p.EmitterMover })
                if (m >= 0 && m < movers.Length && inScene.Add(movers[m].Root))
                    scene.AddNode(movers[m].Root);
        // A door that keeps colliding while it closes: an empty marker node "<door>__alwayscollide" beside its parts.
        foreach (NifDoor door in model.Doors.Where(d => d.AlwaysCollide))
            scene.AddNode(new NodeBuilder(door.Name + DoorPartSeparator + AlwaysCollideMarker));
        return scene;
    }

    /// <summary>The prefix of a camera-facing node: "bb", the mode (NifBillboard), the separator, the NIF node ("bb1__!corona03").
    /// The node's frame is the NIF node's own axes at rest (in glTF space): the client turns it so +Z faces the viewer and +Y
    /// is up, as Gamebryo builds a billboard's rotation from scratch each frame (the stored rotation isn't used).</summary>
    public const string BillboardPrefix = "bb";

    // A billboard's glTF node: at the NIF node's origin, with the NIF node's X, Y and Z axes at rest (unit length) as its own,
    // so its meshes sit in the node's frame. Camelot's wall coronas, flat in the node's XY plane, then face the camera once
    // their +Z is turned to it. Returns the node and glTF space -> node space.
    private static (NodeBuilder Node, Matrix4x4 ToNode) BillboardNode(NifModel model, int index, NodeBuilder? mover, Func<string, string> unique)
    {
        NifBillboard bb = model.Billboards[index];
        Matrix4x4 r = bb.RestWorld;
        Vector3 Axis(float x, float y, float z) =>
            Vector3.TransformNormal(new Vector3(x, y, z), NifToGltf) is var g && g.Length() > 1e-9f ? Vector3.Normalize(g) : Vector3.Zero;
        Vector3 face = Axis(r.M31, r.M32, r.M33), up = Axis(r.M21, r.M22, r.M23);
        if (face == Vector3.Zero)
            face = Vector3.UnitY;
        up -= Vector3.Dot(up, face) * face;
        if (up.Length() < 1e-4f)
        {
            up = MathF.Abs(face.Z) < 0.9f ? -Vector3.UnitZ : Vector3.UnitX;
            up -= Vector3.Dot(up, face) * face;
        }
        up = Vector3.Normalize(up);
        Vector3 right = Vector3.Cross(up, face);
        Vector3 pivot = Vector3.Transform(r.Translation, NifToGltf);
        // Row vectors: the node's axes as rows, then its position.
        var frame = new Matrix4x4(
            right.X, right.Y, right.Z, 0,
            up.X, up.Y, up.Z, 0,
            face.X, face.Y, face.Z, 0,
            pivot.X, pivot.Y, pivot.Z, 1);
        string name = unique(BillboardPrefix + Math.Clamp(bb.Mode, 0, 9) + DoorPartSeparator + (bb.Name.Length > 0 ? bb.Name.Trim() : "billboard"));
        NodeBuilder node = mover is null ? new NodeBuilder(name) : mover.CreateNode(name);
        node.LocalMatrix = frame;
        Matrix4x4.Invert(frame, out Matrix4x4 toNode);
        return (node, toNode);
    }

    // A mesh's vertices and normals through a row-vector matrix (rotation and translation, no scale between the spaces).
    private static NifMesh Transformed(NifMesh m, Matrix4x4 t) => m with
    {
        Vertices = m.Vertices.Select(v => Vector3.Transform(v, t)).ToArray(),
        Normals = m.Normals?.Select(n => Vector3.Normalize(Vector3.TransformNormal(n, t))).ToArray(),
    };

    /// <summary>The glTF node name of a mesh with material animations: its usual name, "-anim", its block ("mesh12").</summary>
    public static string AnimatedNodeName(NifMesh mesh) => NodeName(mesh) + "-anim-" + mesh.Name;

    /// <summary>Each mover's glTF node name (<see cref="NifModel.Movers"/> order): "&lt;door&gt;__&lt;node&gt;", or "all__&lt;node&gt;"
    /// outside doors; a repeat gets "#2", "#3". A particle system riding on a mover names it (NifParticleJson).</summary>
    public static string[] MoverNodeNames(NifModel model)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var names = new string[model.Movers.Count];
        for (int i = 0; i < names.Length; i++)
        {
            NifMover m = model.Movers[i];
            string group = m.Door.Length > 0 ? m.Door : NifAnimation.All;
            string name = group + DoorPartSeparator + m.Node;
            for (int k = 2; !used.Add(name); k++)
                name = $"{group}{DoorPartSeparator}{m.Node}#{k}";
            names[i] = name;
        }
        return names;
    }

    /// <summary>The separator in a door part's node name: "door001__door" (the door, then the moving NIF node).</summary>
    public const string DoorPartSeparator = "__";
    /// <summary>The marker node after a door's name and the separator: the door keeps colliding while it closes.</summary>
    public const string AlwaysCollideMarker = "alwayscollide";

    // A static model's doors (NifFile.Doors): each moving part becomes a node, at rest where the meshes are baked
    // (identity), named "<door>__<node>" ("all__<node>" outside doors), and each door a glTF animation of its name
    // ("door001") that moves its parts from rest (t = 0) to open (its duration), sampled at the doors' 30 frames per second.
    // A part's motion is its NIF delta (rest world⁻¹ × local(t) × parent world) carried into glTF space: N⁻¹ × delta × N.
    // A door without keyframes has its part node ("door002__door002") and no animation.
    private static NodeBuilder[] DoorNodes(NifModel model)
    {
        if (model.Movers.Count == 0)
            return [];
        Matrix4x4.Invert(NifToGltf, out Matrix4x4 toNif);
        // A door whose parts are all still (no keyframes) gets no animation: its part node alone names it.
        var moving = new HashSet<string>(model.Movers.Where(m => m.Door.Length > 0 && !m.Still).Select(m => m.Door), StringComparer.Ordinal);
        string[] names = MoverNodeNames(model);
        var nodes = new NodeBuilder[model.Movers.Count];
        for (int i = 0; i < nodes.Length; i++)
        {
            NifMover m = model.Movers[i];
            var node = new NodeBuilder(names[i]);
            if (m.Door.Length > 0)
            {
                if (!moving.Contains(m.Door))
                {
                    nodes[i] = node;
                    continue;
                }
                NifDoor? door = model.Doors.FirstOrDefault(d => d.Name == m.Door);
                Track(node, m, m.Door, door?.Duration ?? NifFile.DefaultDoorFrames / NifFile.SimpleDoorFramesPerSecond);
            }
            else
                foreach (NifAnimation a in model.Animations)
                    if (a.Name == NifAnimation.All || m.InAnim)
                        Track(node, m, a.Name, a.Duration);
            nodes[i] = node;
        }
        return nodes;

        // One animation's track of a part: its motion from 0 to the duration, at 30 frames per second.
        void Track(NodeBuilder node, NifMover m, string animation, float duration)
        {
            int frames = Math.Max(1, (int)MathF.Round(duration * NifFile.DoorFramesPerSecond));
            var translation = node.UseTranslation(animation);
            var rotation = node.UseRotation(animation);
            var scale = node.UseScale(animation);
            for (int f = 0; f <= frames; f++)
            {
                float t = duration * f / frames;
                Matrix4x4 g = toNif * m.Delta(t) * NifToGltf;
                if (!Matrix4x4.Decompose(g, out Vector3 sc, out Quaternion rot, out Vector3 tr))
                    (sc, rot, tr) = (Vector3.One, Quaternion.Identity, g.Translation);
                translation.SetPoint(t, tr);
                rotation.SetPoint(t, Quaternion.Normalize(rot));
                scale.SetPoint(t, sc);
            }
        }
    }

    // A model with a skeleton (a 10.1 figure or creature). The skeleton stays in NIF space under one
    // root node that turns NIF (Z-up, NIF units) into glTF (Y-up, metres): (x, y, z) -> (x, z, -y)
    // scaled by UnitsToMetres. Every NIF node becomes a glTF node with its own local transform;
    // skinned shapes keep their skin-space vertices and bind to their bones with the inverse bind
    // matrices from NiSkinData (glTF ignores a skinned mesh's own node transform, and the root's
    // conversion reaches the vertices through the joints' world transforms). Rigid shapes in such a
    // file are already baked to NIF world space and hang off the root.
    private static SceneBuilder BuildSkinnedScene(NifModel model, IReadOnlyDictionary<string, KfaClip>? clips)
    {
        var scene = new SceneBuilder();
        var root = new NodeBuilder("nif_root") { LocalMatrix = NifToGltf };
        var nodes = new NodeBuilder[model.Joints.Count];
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int j = 0; j < nodes.Length; j++)
        {
            NifJoint joint = model.Joints[j];
            NodeBuilder parent = joint.Parent < 0 ? root : nodes[joint.Parent];
            // glTF tolerates repeated node names but SharpGLTF refuses them among joints; NIF files
            // repeat helper names (several "collidee" nodes), so keep the first and number the rest.
            string name = joint.Name;
            for (int k = 2; !used.Add(name); k++)
                name = $"{joint.Name}#{k}";
            nodes[j] = parent.CreateNode(name);
            nodes[j].LocalMatrix = joint.Local;
        }
        foreach (NifMesh mesh in model.Meshes)
        {
            if (mesh.Helper)
            {
                // Collision and climb volumes, as in a static model: a rigged model can have them too (dungeon room
                // STONERoom06's walls and floor beside its swinging chains; the boiling-oil siege pot's box).
                if (mesh.Bounding && mesh.Triangles.Length > 0)
                    scene.AddRigidMesh(BuildCollisionMesh(mesh), Matrix4x4.Identity).WithName(RoomVolumePrefix + NodeName(mesh));
                else if ((mesh.Collision || mesh.Climb != 0) && mesh.Triangles.Length > 0)
                    scene.AddRigidMesh(BuildCollisionMesh(mesh), Matrix4x4.Identity).WithName(VolumePrefix(mesh) + NodeName(mesh));
                continue;
            }
            if (mesh.SkinJoints is { Length: > 0 } bones && mesh.Skin is not null)
            {
                // The skin's own bones (the vertices' joint indices count these), then every other node of the skeleton
                // with no weight, so the joints form one whole tree. With only the weighted bones, a skeleton whose bones
                // hang under unweighted nodes (the boar's tusk bones under "Dummy head") reached Godot as several roots,
                // and the boar was drawn turned a quarter against its own skeleton (it walked sideways).
                var joints = bones.Select(b => (nodes[b.Joint], b.InverseBind))
                    .Concat(nodes.Except(bones.Select(b => nodes[b.Joint])).Select(n =>
                        (n, Matrix4x4.Invert(n.WorldMatrix, out Matrix4x4 inv) ? inv : Matrix4x4.Identity)))
                    .ToArray();
                scene.AddSkinnedMesh(BuildSkinnedMesh(mesh), joints).WithName(NodeName(mesh));
            }
            else
            {
                scene.AddRigidMesh(BuildMesh(mesh, nifSpace: true), root).WithName(NodeName(mesh));
            }
        }
        if (model.Meshes.All(m => m.Helper || m.SkinJoints is not { Length: > 0 }))
            scene.AddNode(root);   // no skin pulled the skeleton in; keep it in the scene anyway

        // Animation clips: keys are bone-local in NIF space, like the joints' own transforms, so each
        // track drives its joint directly (the root's NIF -> glTF conversion applies above them).
        var byName = new Dictionary<string, NodeBuilder>(StringComparer.OrdinalIgnoreCase);
        for (int j = 0; j < nodes.Length; j++)
            byName.TryAdd(model.Joints[j].Name, nodes[j]);
        // The model's own keys (a 4.x siege engine or ship rigged on Bip01 bones: the catapult's throw, the longship's
        // oars), as its "all" animation (and "anims" for nodes under an anim… node), like a static model's.
        foreach (NifAnimation a in model.Animations)
            foreach (NifMover m in model.Movers)
                if (m.Door.Length == 0 && !m.Still && (a.Name == NifAnimation.All || m.InAnim)
                    && byName.TryGetValue(m.Node, out NodeBuilder? node))
                    Keys(node, a.Name, m.Keys);
        if (clips is not null)
            foreach ((string clip, KfaClip kfa) in clips)
                foreach (KfaTrack track in kfa.Tracks)
                    if (byName.TryGetValue(track.Bone, out NodeBuilder? node))
                        Keys(node, clip, track);
        return scene;

        static void Keys(NodeBuilder node, string clip, KfaTrack track)
        {
            if (track.Rotations.Length > 0)
            {
                var curve = node.UseRotation(clip);
                foreach ((float t, Quaternion q) in track.Rotations) curve.SetPoint(t, q);
            }
            if (track.Translations.Length > 0)
            {
                var curve = node.UseTranslation(clip);
                foreach ((float t, Vector3 v) in track.Translations) curve.SetPoint(t, v);
            }
            if (track.Scales.Length > 0)
            {
                var curve = node.UseScale(clip);
                foreach ((float t, float v) in track.Scales) curve.SetPoint(t, new Vector3(v));
            }
        }
    }

    // NIF (Z-up, NIF units) -> glTF (Y-up, metres), as a row-vector matrix: p' = p * M.
    /// <summary>NIF space (Z up, NIF units) to glTF (Y up, metres), row vectors: what static models are
    /// exported in, and what a figure's skeleton root applies.</summary>
    public static Matrix4x4 NifToGltfMatrix => NifToGltf;

    private static readonly Matrix4x4 NifToGltf = new(
        UnitsToMetres, 0, 0, 0,
        0, 0, -UnitsToMetres, 0,
        0, UnitsToMetres, 0, 0,
        0, 0, 0, 1);

    // The glTF node name: the NIF shape's own name when it has one (a figure's part variants, e.g.
    // "Body1:0", are chosen by it), else the mesh name (water00, mesh12).
    private static string NodeName(NifMesh m) => string.IsNullOrEmpty(m.ShapeName) ? m.Name : m.ShapeName;

    /// <summary>The name prefix of a model's collision volumes: never drawn, only collided with (roadmap M9, solid
    /// world). Also their material's name.</summary>
    public const string CollisionPrefix = "eodcollide_";

    /// <summary>A climb volume's name prefix (under a "climb…" node): a collision volume that is also climbed.</summary>
    public const string ClimbPrefix = CollisionPrefix + "climb_";

    /// <summary>A wall-climb volume's name prefix (under "sclimb…"): climbed only with the Climb Walls ability or effect 7092,
    /// otherwise a plain wall; on a keep piece solid only while the server marks the piece climbable.</summary>
    public const string WallClimbPrefix = CollisionPrefix + "sclimb_";

    /// <summary>Whether a converted node is a collision or climb volume: never drawn, by any loader (a white sheet if it
    /// were). Godot keeps the name as written; a node that copies of it were numbered from ("eodcollide_wall2") counts.</summary>
    public static bool IsVolume(string nodeName) => nodeName.StartsWith(CollisionPrefix, StringComparison.Ordinal);

    /// <summary>A dungeon room's volume (its piece's "Bounding" meshes): never drawn, not solid; the client finds which room
    /// a point is in by a vertical ray against them.</summary>
    public const string RoomVolumePrefix = "eodroom_";

    public static bool IsRoomVolume(string nodeName) => nodeName.StartsWith(RoomVolumePrefix, StringComparison.Ordinal);

    private static string VolumePrefix(NifMesh m) =>
        m.Climb == NifMesh.WallClimb ? WallClimbPrefix : m.Climb == NifMesh.PlainClimb ? ClimbPrefix : CollisionPrefix;

    // A collision volume: positions only (no normals, UVs or colours), one plain material named for what it is.
    private static IMeshBuilder<MaterialBuilder> BuildCollisionMesh(NifMesh m)
    {
        var material = new MaterialBuilder(CollisionPrefix + "volume").WithUnlitShader();
        var mesh = new MeshBuilder<VertexPosition>(CollisionPrefix + m.Name);
        var prim = mesh.UsePrimitive(material);
        VertexBuilder<VertexPosition, VertexEmpty, VertexEmpty> V(int i) => new(new VertexPosition(Vertex(m, i, false, false, nifSpace: false).Geometry.Position));
        foreach (var (a, b, c) in m.Triangles)
            prim.AddTriangle(V(a), V(b), V(c));
        return mesh;
    }

    // The UV sets past the layer one (TEXCOORD_2 and 3; Godot's CUSTOM0.xy and .zw): the detail map's when the
    // dark map holds TEXCOORD_1 (an emblem shield: pattern, logo and surface on three sets), then the mesh's
    // own extra sets (a cloak's emblem pattern and logo). Empty for nearly every mesh.
    private static Vector2[][] MoreUvs(NifMesh m)
    {
        var more = new List<Vector2[]>();
        if (m.DarkTexCoords is not null && m.DetailTexCoords is { } detail)
            more.Add(detail);
        if (m.ExtraTexCoords is { } extra)
            more.AddRange(extra);
        return more.Where(u => u.Length == m.Vertices.Length).Take(2).ToArray();
    }

    private static Vector2 At(Vector2[][] sets, int s, int i) => s < sets.Length ? sets[s][i] : Vector2.Zero;

    private static IMeshBuilder<MaterialBuilder> BuildSkinnedMesh(NifMesh m)
    {
        MaterialBuilder material = Material(m);
        bool hasNormals = m.Normals is not null && m.Normals.Length == m.Vertices.Length;
        bool hasUv = m.TexCoords is not null && m.TexCoords.Length == m.Vertices.Length;
        Vector2[][] more = MoreUvs(m);
        if (more.Length > 0)
        {
            Vector2[]? layer = m.DarkTexCoords ?? m.DetailTexCoords ?? m.DecalTexCoords;
            var four = new MeshBuilder<VertexPositionNormal, VertexTexture4, VertexJoints4>(m.Name);
            var fp = four.UsePrimitive(material);
            VertexBuilder<VertexPositionNormal, VertexTexture4, VertexJoints4> FV(int i) => new(
                new VertexPositionNormal(m.Vertices[i], hasNormals ? m.Normals![i] : Vector3.UnitZ),
                new VertexTexture4(hasUv ? m.TexCoords![i] : Vector2.Zero,
                    layer is not null && layer.Length == m.Vertices.Length ? layer[i] : Vector2.Zero, At(more, 0, i), At(more, 1, i)),
                new VertexJoints4(m.Skin![i].Length > 0 ? m.Skin[i] : [(0, 1f)]));
            foreach (var (a, b, c) in m.Triangles)
                fp.AddTriangle(FV(a), FV(b), FV(c));
            AddMorphs(four, m);
            return four;
        }
        // A second texture layer (a figure's face decal) rides on TEXCOORD_1, as on unskinned meshes.
        Vector2[]? uv2 = m.DarkTexCoords ?? m.DetailTexCoords ?? m.DecalTexCoords;
        if (uv2 is not null && uv2.Length == m.Vertices.Length)
        {
            var layered = new MeshBuilder<VertexPositionNormal, VertexTexture2, VertexJoints4>(m.Name);
            var lp = layered.UsePrimitive(material);
            VertexBuilder<VertexPositionNormal, VertexTexture2, VertexJoints4> LV(int i) => new(
                new VertexPositionNormal(m.Vertices[i], hasNormals ? m.Normals![i] : Vector3.UnitZ),
                new VertexTexture2(hasUv ? m.TexCoords![i] : Vector2.Zero, uv2[i]),
                new VertexJoints4(m.Skin![i].Length > 0 ? m.Skin[i] : [(0, 1f)]));
            foreach (var (a, b, c) in m.Triangles)
                lp.AddTriangle(LV(a), LV(b), LV(c));
            AddMorphs(layered, m);
            return layered;
        }
        var builder = new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4>(m.Name);
        var prim = builder.UsePrimitive(material);
        VertexBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4> V(int i)
        {
            Vector3 nrm = hasNormals ? m.Normals![i] : Vector3.UnitZ;
            Vector2 uv = hasUv ? m.TexCoords![i] : Vector2.Zero;
            (int, float)[] w = m.Skin![i].Length > 0 ? m.Skin[i] : [(0, 1f)];
            return new VertexBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4>(
                new VertexPositionNormal(m.Vertices[i], nrm), new VertexTexture1(uv), new VertexJoints4(w));
        }
        foreach (var (a, b, c) in m.Triangles)
            prim.AddTriangle(V(a), V(b), V(c));
        AddMorphs(builder, m);
        return builder;
    }

    // The shape's morph targets (a Catacombs head's face sliders and moods), in file order: target i is
    // the file's morph i + 1. SharpGLTF keys a delta by the base vertex's position, so vertices sharing a
    // position share a delta (the file gives them the same one: seam copies of one point).
    // A rigid mesh's are in the glTF (Y-up, metre) space unless it is written in NIF space (an animated effect's wave).
    private static void AddMorphs(IMeshBuilder<MaterialBuilder> builder, NifMesh m, bool nifSpace = true)
    {
        if (m.MorphTargets is null)
            return;
        for (int t = 0; t < m.MorphTargets.Length; t++)
        {
            Vector3[] deltas = m.MorphTargets[t];
            var target = builder.UseMorphTarget(t);
            for (int i = 0; i < m.Vertices.Length && i < deltas.Length; i++)
                target.SetVertexDelta(nifSpace ? m.Vertices[i] : ToYUp(m.Vertices[i]),
                    new VertexGeometryDelta(nifSpace ? deltas[i] : ToYUp(deltas[i]), Vector3.Zero, Vector3.Zero));
        }
    }

    private static IMeshBuilder<MaterialBuilder> BuildMesh(NifMesh m, bool nifSpace)
    {
        MaterialBuilder material = Material(m);
        bool hasNormals = m.Normals is not null && m.Normals.Length == m.Vertices.Length;
        bool hasUv = m.TexCoords is not null && m.TexCoords.Length == m.Vertices.Length;

        // A second texture layer (the dark map, else the detail map) rides on TEXCOORD_1, and vertex
        // colours the NIF says to use on COLOR_0; a plain shape keeps the smaller vertex format.
        Vector2[]? uv2 = m.DarkTexCoords ?? m.DetailTexCoords ?? m.DecalTexCoords;
        bool hasUv2 = uv2 is not null && uv2.Length == m.Vertices.Length;
        bool hasColors = m.VertexColors is not null && m.VertexColors.Length == m.Vertices.Length;
        Vector2[][] more = MoreUvs(m);
        if (more.Length == 1)
        {
            var three = new MeshBuilder<VertexPositionNormal, VertexColor1Texture3>(m.Name);
            var tp = three.UsePrimitive(material);
            VertexBuilder<VertexPositionNormal, VertexColor1Texture3, VertexEmpty> TV(int i) => new(
                Vertex(m, i, hasNormals, hasUv, nifSpace).Geometry,
                new VertexColor1Texture3(hasColors ? m.VertexColors![i] : Vector4.One,
                    hasUv ? m.TexCoords![i] : Vector2.Zero, hasUv2 ? uv2![i] : Vector2.Zero, more[0][i]));
            foreach (var (a, b, c) in m.Triangles)
                tp.AddTriangle(TV(a), TV(b), TV(c));
            AddMorphs(three, m, nifSpace);
            return three;
        }
        if (more.Length > 0)
        {
            var four = new MeshBuilder<VertexPositionNormal, VertexColor1Texture4>(m.Name);
            var fp = four.UsePrimitive(material);
            VertexBuilder<VertexPositionNormal, VertexColor1Texture4, VertexEmpty> FV(int i) => new(
                Vertex(m, i, hasNormals, hasUv, nifSpace).Geometry,
                new VertexColor1Texture4(hasColors ? m.VertexColors![i] : Vector4.One,
                    hasUv ? m.TexCoords![i] : Vector2.Zero, hasUv2 ? uv2![i] : Vector2.Zero, At(more, 0, i), At(more, 1, i)));
            foreach (var (a, b, c) in m.Triangles)
                fp.AddTriangle(FV(a), FV(b), FV(c));
            AddMorphs(four, m, nifSpace);
            return four;
        }
        if (hasUv2 || hasColors)
        {
            var layered = new MeshBuilder<VertexPositionNormal, VertexColor1Texture2>(m.Name);
            var lp = layered.UsePrimitive(material);
            VertexBuilder<VertexPositionNormal, VertexColor1Texture2, VertexEmpty> LV(int i) => new(
                Vertex(m, i, hasNormals, hasUv, nifSpace).Geometry,
                new VertexColor1Texture2(hasColors ? m.VertexColors![i] : Vector4.One,
                    hasUv ? m.TexCoords![i] : Vector2.Zero, hasUv2 ? uv2![i] : Vector2.Zero));
            foreach (var (a, b, c) in m.Triangles)
                lp.AddTriangle(LV(a), LV(b), LV(c));
            AddMorphs(layered, m, nifSpace);
            return layered;
        }

        var builder = new MeshBuilder<VertexPositionNormal, VertexTexture1>(m.Name);
        var prim = builder.UsePrimitive(material);

        for (int t = 0; t < m.Triangles.Length; t++)
        {
            var (a, b, c) = m.Triangles[t];
            // Keep the NIF's own winding (a, b, c). Although the Z-up→Y-up map (x,z,-y) is a
            // handedness change that would normally invert front/back, the exporter also carries the
            // NIF's real per-vertex normals through the same map, and we bind them as the glTF NORMAL
            // attribute. Measured against those normals on the keep, the NIF winding is the one that
            // faces OUT (an extra flip to (a,c,b) left ~99% of faces inverted, so back-face culling
            // removed the outside and the model read inside-out — see-through tower walls). So we do
            // not flip here; winding agrees with the normals and front faces point outward.
            prim.AddTriangle(
                Vertex(m, a, hasNormals, hasUv, nifSpace),
                Vertex(m, b, hasNormals, hasUv, nifSpace),
                Vertex(m, c, hasNormals, hasUv, nifSpace));
        }
        AddMorphs(builder, m, nifSpace);
        return builder;
    }

    private static MaterialBuilder Material(NifMesh m)
    {
        // Name the glTF material after the NIF's texture file (without extension) when there is one,
        // so the Godot side can resolve it to <name>.dds in the owner's extracted-texture folder and
        // bind it at load time. No texture bytes go into the .glb — it stays a distributable,
        // geometry-only artifact; the client's pixels never leave the owner's machine.
        string materialName = string.IsNullOrEmpty(m.TextureFile)
            ? m.Name
            : System.IO.Path.GetFileNameWithoutExtension(m.TextureFile);
        var material = new MaterialBuilder(materialName).WithMetallicRoughnessShader();
        material.WithMetallicRoughness(0f, 1f); // items read as diffuse; no PBR metalness

        // Apply the shape's NiMaterialProperty colour as the glTF base-colour factor. On an untextured
        // shape (no TextureFile) this IS the surface colour — the keep's tan stone bodies and other
        // flat material-coloured surfaces (open question W3a). On a textured shape it tints the texture
        // (DAoC keep skins are white, so no visible tint).
        //
        // The subtlety that caused the in-world MAGENTA: an UNtextured shape whose colour is the
        // glTF default white (1,1,1,1) — either because it carries no NiMaterialProperty, or carries
        // one that IS white — writes NO baseColorFactor at all, because SharpGLTF omits a factor equal
        // to the default. A glTF material with neither a texture nor any factor is what Godot's importer
        // paints with its magenta "no material" placeholder (seen on keep towers, house walls, bridge,
        // forge, ruins). So for an untextured shape we force an EXPLICIT factor: the real colour if it
        // is non-white, else a neutral grey, so a factor is always serialised and the surface never
        // falls through to magenta. A textured shape is left alone (default-white correctly shows the
        // texture unmodulated).
        if (!string.IsNullOrEmpty(m.TextureFile))
        {
            if (m.BaseColor is { } tint)
                material.WithBaseColor(Vector4.Clamp(tint, Vector4.Zero, Vector4.One));
        }
        else
        {
            Vector4 colour = m.BaseColor ?? new Vector4(1f, 1f, 1f, 1f);
            if (IsDefaultWhite(colour))
                colour = new Vector4(0.6f, 0.6f, 0.6f, 1f); // neutral stone-grey, never magenta
            material.WithBaseColor(Vector4.Clamp(colour, Vector4.Zero, Vector4.One));
        }

        // Transparency and sidedness from the NIF's NiAlphaProperty/NiStencilProperty: DAoC's trees are
        // crossed planes with alpha-tested leaf textures, which only read as foliage when the
        // transparent pixels are cut out and both faces draw.
        switch (m.Alpha)
        {
            case SurfaceAlpha.Cutout:
                material.WithAlpha(SharpGLTF.Materials.AlphaMode.MASK, m.AlphaCutoff);
                break;
            case SurfaceAlpha.Blend:
                material.WithAlpha(SharpGLTF.Materials.AlphaMode.BLEND);
                break;
        }
        if (m.DoubleSided)
            material.WithDoubleSide(true);

        // The extra layers, by texture name (no image goes into the file): the client binds the dark
        // map (else the detail map) on the second UV set, and multiplies in the vertex colours.
        var extras = new System.Text.Json.Nodes.JsonObject();
        if (!string.IsNullOrEmpty(m.DarkTextureFile))
            extras["dark"] = System.IO.Path.GetFileNameWithoutExtension(m.DarkTextureFile);
        if (!string.IsNullOrEmpty(m.DetailTextureFile))
            extras["detail"] = System.IO.Path.GetFileNameWithoutExtension(m.DetailTextureFile);
        if (!string.IsNullOrEmpty(m.DecalTextureFile))
            extras["decal"] = System.IO.Path.GetFileNameWithoutExtension(m.DecalTextureFile);
        if (m.VertexColors is not null)
            extras["vertexColors"] = true;
        if (!string.IsNullOrEmpty(m.GlowTextureFile))
            extras["glow"] = System.IO.Path.GetFileNameWithoutExtension(m.GlowTextureFile);
        if (m.Additive && m.Alpha == SurfaceAlpha.Blend)
        {
            extras["additive"] = true;
            // How the effect is coloured (ModelTexturing.EffectMaterial): the texture alone (replace) or times the lit colour
            // (modulate), lit by the emissive only or also by the scene's ambient and diffuse light.
            if (m.ApplyMode is >= 0 and <= 2)
                extras["apply"] = m.ApplyMode switch { 0 => "replace", 1 => "decal", _ => "modulate" };
            if (m.LightingMode is 0 or 1)
                extras["lighting"] = m.LightingMode == 0 ? "emissive" : "emissiveAmbientDiffuse";
            // Its source blend factor when not SRC_ALPHA: the Dragonslayer weapon glows add colour x colour (SRC_COLOR) and
            // ignore their texture's alpha, which as SRC_ALPHA left them all but invisible.
            if (m.BlendSource != 6)
                extras["source"] = m.BlendSource switch
                {
                    0 or 8 => "one", 2 => "srcColor", 4 => "destColor", 5 => "invDestColor", 7 => "invSrcAlpha",
                    int other => other.ToString(System.Globalization.CultureInfo.InvariantCulture),
                };
        }
        // For a dungeon's material fix-up (the client applies it per zone): the NIF's emissive colour, and the meshes it
        // leaves alone.
        if (m.Emissive is { } e)
            extras["emissive"] = FormattableString.Invariant($"{e.X:0.###} {e.Y:0.###} {e.Z:0.###}");
        if (m.KeepsMaterial)
            extras["keepsMaterial"] = true;
        if (m.TextureMissing)
            extras["textureMissing"] = true;
        if (m.Branches is not null)
            extras["branches"] = m.Branches;
        if (m.KeepMaterial is not null)
            extras["keepMaterial"] = m.KeepMaterial;
        if (extras.Count > 0)
            material.Extras = extras;
        return material;
    }

    private static VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty> Vertex(
        NifMesh m, int i, bool hasNormals, bool hasUv, bool nifSpace)
    {
        Vector3 pos = nifSpace ? m.Vertices[i] : ToYUp(m.Vertices[i]);
        Vector3 nrm = hasNormals ? (nifSpace ? m.Normals![i] : DirToYUp(m.Normals![i])) : (nifSpace ? Vector3.UnitZ : Vector3.UnitY);
        Vector2 uv = hasUv ? m.TexCoords![i] : Vector2.Zero;
        return new VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>(
            new VertexPositionNormal(pos, nrm), new VertexTexture1(uv));
    }

    // One DAoC world unit in metres (open question W1). Measured: a Gamebryo humanoid is ~72 units
    // tall = ~1.8 m, matching OfflineDAoC's own constant. Positions are scaled by this; normals are
    // directions, so they are mapped by ToYUp but NOT scaled.
    private const float UnitsToMetres = 0.025f;

    // A base colour that equals glTF's default white, which SharpGLTF omits from the output (so it
    // would leave an untextured surface with no factor at all -> Godot's magenta placeholder).
    private static bool IsDefaultWhite(Vector4 c) =>
        c.X >= 0.999f && c.Y >= 0.999f && c.Z >= 0.999f && c.W >= 0.999f;

    // NIF (Z-up) -> glTF/Godot (Y-up): (x, y, z) -> (x, z, -y), scaled to metres. For positions.
    private static Vector3 ToYUp(Vector3 v) => new(v.X * UnitsToMetres, v.Z * UnitsToMetres, -v.Y * UnitsToMetres);

    // Same axis swap for a direction (normal), WITHOUT the metre scale, so it stays unit length.
    private static Vector3 DirToYUp(Vector3 v) => new(v.X, v.Z, -v.Y);
}
