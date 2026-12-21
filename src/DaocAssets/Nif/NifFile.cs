// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;

namespace DaocAssets.Nif;

/// <summary>
/// Parses a NIF file into its static meshes. Entry point: <see cref="Read(ReadOnlySpan{byte})"/>.
/// NetImmerse 4.x: unknown block types are skipped by walking to the next recognised block, so a
/// file we don't fully model still yields the geometry we do understand. Gamebryo 10.1.0.0 has no
/// block sizes, so a 10.1 file must decode block by block to the footer (<c>Gamebryo1010</c>); one
/// that stops at a type we don't decode is reported as unsupported.
/// </summary>
public static partial class NifFile
{
    private static readonly NifVersion V4000 = new(4, 0, 0, 2);
    private static readonly NifVersion V1010 = new(10, 1, 0, 0);
    private static readonly NifVersion V1020 = new(10, 2, 0, 0);
    private static readonly NifVersion V41012 = new(4, 1, 0, 12);   // TexDesc has Unknown1 up to here
    private static readonly NifVersion V4210 = new(4, 2, 1, 0);     // NiSkinData's Has Vertex Weights from here

    public static NifModel Read(ReadOnlySpan<byte> bytes) => Read(bytes, figure: false);

    /// <summary>
    /// Reads a creature or character figure: as <see cref="Read(ReadOnlySpan{byte})"/>, and a 4.x figure
    /// built from rigid parts hung under its bone nodes (giant.nif: no skin at all) also gets a skeleton,
    /// each part bound wholly to its node, so the figure's animation clips move it.
    /// </summary>
    public static NifModel ReadFigure(ReadOnlySpan<byte> bytes) => Read(bytes, figure: true);

    private static NifModel Read(ReadOnlySpan<byte> bytes, bool figure)
    {
        var c = new NifCursor(bytes);
        string header = c.LineString();
        if (!header.Contains("File Format", StringComparison.Ordinal))
            throw new NifFormatException($"Not a NIF file (header: '{header}').");
        // NetImmerse 2.x/3.x have copyright lines after this one and no binary version field; reading
        // one as a version gave a garbage "newer than supported" error (open question W6).
        if (System.Text.RegularExpressions.Regex.IsMatch(header, @"Version [23]\."))
            throw new NifFormatException($"NetImmerse 2.x/3.x NIF is not supported ({header}).");

        // Version u32 follows the header line in both layouts. The layout after it differs:
        //  - 4.2.x: num-blocks u32, then each block is an inline sized type-name string + body.
        //  - 10.1.0.0 (Gamebryo): user-version u32, num-blocks u32, a block-type table (count +
        //    sized strings) and a per-block type index; block bodies carry NO inline type string.
        uint packed = c.U32();
        var version = new NifVersion((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
        if (version >= V1020)
            throw new NifFormatException($"NIF version {version} is newer than supported (4.2.x and 10.1.0.0 only).");
        if (version >= V1010)
            return ReadGamebryoTree(bytes, version);
        if (version <= V4000)
            throw new NifFormatException($"NIF version {version} is older than supported (4.1.0.1+).");

        int blockCount = checked((int)c.U32());
        return ReadNetImmerse4x(bytes, version, blockCount, figure);
    }

    // A rigid transform (rotation 3x3 + uniform scale + translation), applied to a point.
    private readonly struct Xform(float[] rot, float scale, Vector3 trans)
    {
        public static readonly Xform Identity = new([1, 0, 0, 0, 1, 0, 0, 0, 1], 1f, Vector3.Zero);
        public readonly float[] Rot = rot;
        public readonly float Scale = scale;
        public readonly Vector3 Trans = trans;

        public Vector3 Apply(Vector3 v)
        {
            float x = (Rot[0] * v.X + Rot[1] * v.Y + Rot[2] * v.Z) * Scale;
            float y = (Rot[3] * v.X + Rot[4] * v.Y + Rot[5] * v.Z) * Scale;
            float z = (Rot[6] * v.X + Rot[7] * v.Y + Rot[8] * v.Z) * Scale;
            return new Vector3(x + Trans.X, y + Trans.Y, z + Trans.Z);
        }

        // Rotate a direction (normals): rotation only, no translation, no scale.
        public Vector3 ApplyDir(Vector3 v) => new(
            Rot[0] * v.X + Rot[1] * v.Y + Rot[2] * v.Z,
            Rot[3] * v.X + Rot[4] * v.Y + Rot[5] * v.Z,
            Rot[6] * v.X + Rot[7] * v.Y + Rot[8] * v.Z);

        // world = parent ∘ local.
        public Xform Compose(Xform local)
        {
            float[] r = new float[9];
            for (int row = 0; row < 3; row++)
                for (int col = 0; col < 3; col++)
                    r[row * 3 + col] =
                        Rot[row * 3 + 0] * local.Rot[0 * 3 + col] +
                        Rot[row * 3 + 1] * local.Rot[1 * 3 + col] +
                        Rot[row * 3 + 2] * local.Rot[2 * 3 + col];
            return new Xform(r, Scale * local.Scale, Apply(local.Trans));
        }
    }

    // A parsed NiNode or NiTriShape: its local transform and either its children (node) or its
    // geometry-data block index (shape). Other block types are recorded by type only.
    private sealed class Block
    {
        public required string Type;
        public required int Offset;
        public string Name = "";      // NiObjectNET.Name — used to drop collidee/climb/shadow helpers
        public ushort Flags;          // NiAVObject.Flags; bit 0 = Hidden (app-culled, drop subtree)
        public Xform Local = Xform.Identity;
        public int[] Children = [];
        public float[] LodNear = [];  // NiLODNode -> each level's near extent (same order as Children)
        public int DataRef = -1;      // NiTriShape -> its NiTriShapeData/NiTriStripsData block
        public int SkinRef = -1;      // NiTriShape -> its NiSkinInstance (-1: rigid)
        public int SkinDataRef = -1;  // NiSkinInstance -> its NiSkinData
        public int[] Bones = [];      // NiSkinInstance -> the bone node per skin bone
        public NifTransform[] BoneBinds = [];          // NiSkinData -> each bone's bind transform
        public (ushort Vertex, float Weight)[][] BoneWeights = [];   // NiSkinData -> each bone's vertex weights
        public int[] Props = [];      // NiTriShape -> its property refs (one is a NiTexturingProperty)
        public int BaseTextureRef = -1; // NiTexturingProperty -> its base NiSourceTexture block
        public int DarkTextureRef = -1, DarkUvSet;     // NiTexturingProperty dark slot (baked shading)
        public int DetailTextureRef = -1, DetailUvSet; // NiTexturingProperty detail slot
        public int GlowTextureRef = -1, GlowUvSet;     // NiTexturingProperty glow slot (added light: effects)
        public int VertexMode = -1;   // NiVertexColorProperty: 0 ignore, 1 emissive, 2 ambient + diffuse
        public int LightingMode = -1; // NiVertexColorProperty: 0 emissive only, 1 emissive + ambient + diffuse
        public int ApplyMode = -1;    // NiTexturingProperty: 0 replace, 1 decal, 2 modulate
        public string? TextureFile;   // for NiSourceTexture blocks
        public int PixelDataRef = -1; // NiSourceTexture with its pixels in the file -> its NiPixelData
        public string? Embedded;      // NiSourceTexture -> the content name of its decoded pixels (NifPixels)
        public NifPixelData? Pixels;  // NiPixelData
        public NifPalette? Palette;   // NiPalette
        public Vector4? MaterialColor; // NiMaterialProperty -> diffuse RGB + alpha (0..1)
        public Vector3? MaterialEmissive; // NiMaterialProperty -> emissive RGB, when not black
        public ushort AlphaFlags;     // NiAlphaProperty -> flags (bit 0 blend, bits 5-8 dest, bit 9 test)
        public byte AlphaThreshold;   // NiAlphaProperty -> alpha-test reference value (0..255)
        public uint StencilDrawMode;  // NiStencilProperty -> face draw mode (3 = both sides)
        public ushort ZFlags = 3;     // NiZBufferProperty -> flags (bit 0 depth test, bit 1 depth write)
        public int ExtraRef = -1;     // NiObjectNET -> its first extra data (4.x: a chain through each one's next ref)
        public int Controller = -1;   // NiObjectNET -> its first time controller
        public int NextRef = -1;      // NiExtraData / NiTimeController -> the next in its chain
        public float StopTime;        // NiTimeController -> stop time (seconds)
        public string[] Strings = []; // NiStringExtraData -> its text
        public object? Particle;      // particle controller, modifier or colour data, as read (NifParticleReader)
    }

    // NetImmerse 4.x. Blocks reference each other by index and carry transforms in a NiNode/NiTriShape
    // hierarchy, so a multi-part model (a keep, a tree) only assembles correctly once each shape's
    // accumulated world transform is baked into its vertices. We index every block by scanning for
    // its type string (bodies aren't self-sized), parse the NiNode/NiTriShape transforms and refs,
    // walk from the scene root composing transforms, and bake them into the geometry each shape
    // points at. Verified against a 57-node/118-shape keep.
    private static NifModel ReadNetImmerse4x(ReadOnlySpan<byte> bytes, NifVersion version, int blockCount, bool figure = false) =>
        Build4x(bytes, version, Parse4x(bytes, version, blockCount), figure);

    // The blocks of a 4.x file, with the ones we model parsed (nodes, shapes, properties, source textures).
    private static Block[] Parse4x(ReadOnlySpan<byte> bytes, NifVersion version, int blockCount)
    {
        Block[] blocks = IndexBlocks4x(bytes, blockCount);

        // Parse the blocks we model (nodes, shapes, source textures). Geometry-data blocks are read
        // later, only for shapes that reference them.
        foreach (Block b in blocks)
        {
            var c = new NifCursor(bytes);
            c.SeekTo(b.Offset);
            try { c.SizedString(); } catch (NifFormatException) { continue; } // skip its type string
            switch (b.Type)
            {
                case "NiNode":
                case "NiLODNode":
                case "NiBillboardNode":   // a NiNode whose layout differs only after the children
                                          // (billboard mode); until 2026-11-03 unread, so the far-level
                                          // picture cards under it lay flat on the ground (BSpanMoss)
                    if (TryReadAvObject(ref c, out Xform nx, out int[] nprops, out string nname, out ushort nflags, out b.ExtraRef, out b.Controller))
                    {
                        b.Name = nname;
                        b.Flags = nflags;
                        b.Local = nx;
                        b.Props = nprops;   // a node's properties apply to its whole subtree
                        int nch = (int)c.U32();
                        var ch = new int[Math.Clamp(nch, 0, 100000)];
                        for (int k = 0; k < ch.Length; k++) ch[k] = c.I32();
                        b.Children = ch;
                        if (b.Type == "NiLODNode")
                            b.LodNear = ReadLodRanges(ref c);
                    }
                    break;
                case "NiTriShape":
                case "NiTriStrips":
                    if (TryReadAvObject(ref c, out Xform sx, out int[] props, out string sname, out ushort sflags, out _, out b.Controller))
                    {
                        b.Name = sname;
                        b.Flags = sflags;
                        b.Local = sx;
                        b.Props = props;
                        b.DataRef = c.I32();   // NiGeometry: Data ref (the geometry-data block)
                        b.SkinRef = c.I32();   // Skin Instance ref (-1 when rigid)
                    }
                    break;
                case "NiSkinInstance":
                    try
                    {
                        // 4.x (nif.xml): Data ref, Skeleton Root ptr, Num Bones, Bones ptrs; the Skin
                        // Partition ref only comes in 10.2.
                        b.SkinDataRef = c.I32();
                        c.I32();
                        uint nbones = c.U32();
                        if (nbones > 1000) break;
                        b.Bones = new int[nbones];
                        for (int k = 0; k < b.Bones.Length; k++) b.Bones[k] = c.I32();
                    }
                    catch (NifFormatException) { b.Bones = []; }
                    break;
                case "NiSkinData":
                    ReadSkinData4x(ref c, b, version);
                    break;
                case "NiTexturingProperty":
                    ReadTexturingProperty(ref c, b, version);
                    break;
                case "NiVertexColorProperty":
                    ReadVertexColorProperty(ref c, b);
                    break;
                case "NiSourceTexture":
                    (b.TextureFile, b.PixelDataRef) = ReadSourceTexture(ref c);
                    break;
                case "NiPixelData":
                    try { b.Pixels = NifPixels.ReadPixelData(ref c, gamebryo10: false); }
                    catch (NifFormatException) { }
                    break;
                case "NiPalette":
                    try { b.Palette = NifPixels.ReadPalette(ref c); }
                    catch (NifFormatException) { }
                    break;
                case "NiMaterialProperty":
                    {
                        // Its name: on shapes whose texture is embedded, the texture's file name.
                        var nc = c;
                        try
                        {
                            b.Name = nc.SizedString();
                            nc.I32();                       // extra data
                            b.Controller = nc.I32();        // its fade or colour controller (NifMaterialAnims)
                        }
                        catch (NifFormatException) { }
                        (b.MaterialColor, b.MaterialEmissive) = ReadMaterialPropertyColor(ref c);
                    }
                    break;
                case "NiKeyframeController":
                    try
                    {
                        // 4.x NiTimeController (nif.xml, as KfaClip reads it): Next Controller, Flags, Frequency, Phase,
                        // Start Time, Stop Time, Target; then the NiKeyframeData ref.
                        b.NextRef = c.I32();
                        c.U16(); c.F32(); c.F32(); c.F32();
                        b.StopTime = c.F32();
                        c.I32();
                        b.DataRef = c.I32();
                    }
                    catch (NifFormatException) { b.DataRef = -1; }
                    break;
                case "NiPathController":
                    try { b.NextRef = c.I32(); }   // its Next Controller, so the chain goes on past it (NifPath reads the rest)
                    catch (NifFormatException) { }
                    break;
                case "NiVisController":
                    // Its Next Controller, so a chain reaches a keyframe controller behind it (a keep gatehouse's vis1:
                    // NiVisController, then the NiKeyframeController that swings the leaf); and its keys' data, for a
                    // particle system it shows partway in (NifParticles).
                    try
                    {
                        b.Particle = NifParticleReader.Read(ref c, b.Type);
                        if (b.Particle is NifParticleReader.VisController vc)
                            b.NextRef = vc.Next;
                    }
                    catch (NifFormatException) { b.Particle = null; }
                    break;
                // Particle systems (NifParticles): the shape is a NiGeometry like a NiTriShape, with its controller.
                case "NiParticles":
                case "NiAutoNormalParticles":
                case "NiRotatingParticles":
                case "NiParticleMeshes":
                    if (TryReadAvObject(ref c, out Xform px, out int[] pprops, out string pname, out ushort pflags, out _, out b.Controller))
                        (b.Name, b.Flags, b.Local, b.Props) = (pname, pflags, px, pprops);
                    break;
                case "NiGeomMorpherController":
                    // An effect's shape blending between poses (NifMaterialAnims: its weights; Walk4x: the targets).
                    try
                    {
                        b.Particle = NifMaterialAnimReader.ReadMorpher4x(ref c);
                        b.NextRef = ((NifMaterialAnimReader.Controller)b.Particle).Next;
                    }
                    catch (NifFormatException) { b.Particle = null; }
                    break;
                case "NiMorphData":
                    try { b.Particle = NifMaterialAnimReader.ReadMorphData4x(ref c); }
                    catch (NifFormatException) { b.Particle = null; }
                    break;
                case "NiAlphaController":
                case "NiMaterialColorController":
                case "NiUVController":
                case "NiFloatData":
                case "NiPosData":
                case "NiUVData":
                    try
                    {
                        b.Particle = NifMaterialAnimReader.Read(ref c, b.Type, gamebryo10: false);
                        if (b.Particle is NifMaterialAnimReader.Controller mc)
                            b.NextRef = mc.Next;
                    }
                    catch (NifFormatException) { b.Particle = null; }
                    break;
                case "NiParticleSystemController":
                case "NiGravity":
                case "NiParticleColorModifier":
                case "NiParticleGrowFade":
                case "NiParticleRotation":
                case "NiParticleBomb":
                case "NiSphericalCollider":
                case "NiPlanarCollider":
                case "NiParticleMeshModifier":
                case "NiColorData":
                case "NiVisData":
                    try
                    {
                        b.Particle = NifParticleReader.Read(ref c, b.Type);
                        if (b.Particle is NifParticleReader.Controller pc)
                            b.NextRef = pc.Next;
                    }
                    catch (NifFormatException) { b.Particle = null; }
                    break;
                default:
                    // Any other time controller: its Next Controller, so a shape's chain reaches the one behind it.
                    if (b.Type.EndsWith("Controller", StringComparison.Ordinal))
                        try { b.NextRef = c.I32(); }
                        catch (NifFormatException) { }
                    break;
                case "NiStringExtraData":
                    try
                    {
                        // 4.x NiExtraData: Next Extra Data ref; NiStringExtraData: Bytes Remaining, String.
                        b.NextRef = c.I32();
                        c.U32();
                        b.Strings = [c.SizedString()];
                    }
                    catch (NifFormatException) { b.Strings = []; }
                    break;
                case "NiAlphaProperty":
                    ReadAlphaProperty(ref c, b);
                    break;
                case "NiStencilProperty":
                    ReadStencilProperty(ref c, b);
                    break;
                case "NiZBufferProperty":
                    try
                    {
                        // NiObjectNET (Name, Extra Data ref, Controller ref), Flags u16 (nif.xml; the 4.1+ Function
                        // field after it is the compare function, which retail leaves at its default).
                        c.SizedString();
                        c.I32(); c.I32();
                        b.ZFlags = c.U16();
                    }
                    catch (NifFormatException) { b.ZFlags = 3; }
                    break;
            }
        }

        // Textures whose pixels are in the file: decoded, named by their content (NifPixels).
        foreach (Block b in blocks)
            if (b is { Type: "NiSourceTexture", TextureFile: null, PixelDataRef: >= 0 } && b.PixelDataRef < blocks.Length
                && blocks[b.PixelDataRef].Pixels is { } pixels)
                b.Embedded = NifPixels.Decode(pixels,
                    pixels.PaletteRef >= 0 && pixels.PaletteRef < blocks.Length ? blocks[pixels.PaletteRef].Palette : null)?.Name;
        return blocks;
    }

    // The model from a 4.x file's parsed blocks. `detached`: nodes a patch took out of the tree (NifFile.Patches), which
    // the fallback below must not add back.
    private static NifModel Build4x(ReadOnlySpan<byte> bytes, NifVersion version, Block[] blocks, bool figure = false,
        IEnumerable<int>? detached = null)
    {
        // Walk from the scene root (block 0) composing transforms; bake each shape's world transform
        // into the geometry it references.
        var meshes = new List<NifMesh>();
        var seen = new HashSet<int>();
        // A figure or creature whose shapes are skinned to bones in this file: every node becomes a joint
        // and skinned shapes keep their vertices in skin space, as the 10.1 path does (open question W40).
        Skeleton4x? skeleton = figure || blocks.Any(x => x.Type is "NiTriShape" or "NiTriStrips" && SelfContained4x(blocks, x))
            ? new Skeleton4x { RigidToNodes = figure } : null;
        // Doors (NifFile.Doors): which nodes move, so the walk can tag the meshes under them. Not on a figure.
        DoorScan doors = !figure && MayMove(blocks.Select(x => x.Name), blocks.Select(x => x.Type))
            ? ScanDoors(new DoorNodes4x(bytes.ToArray(), blocks)) : DoorScan.None;
        var billboards = new List<NifBillboard>();
        Walk4x(bytes, blocks, 0, Xform.Identity, seen, meshes, skeleton: skeleton, movers: doors.MoverOf,
            billboards: skeleton is null ? billboards : null);
        skeleton?.Bind(blocks, meshes);

        // Fallback: bake any shape that is not in the root's hierarchy at all (a file whose root isn't
        // block 0, or a shape outside the hierarchy) at its own local transform, so we still get its
        // geometry. "In the hierarchy" counts every child, including the LOD levels the walk skips on
        // purpose: treating a skipped far level as unreached re-added it here without its parents'
        // transforms, which drew a second, shifted copy of Prydwen Keep's far model through the near
        // one (walls cutting through the inner keep, stairs into a wall).
        HashSet<int> inHierarchy = Descendants(blocks, 0);
        foreach (int d in detached ?? [])
            inHierarchy.UnionWith(Descendants(blocks, d));
        for (int i = 0; i < blocks.Length; i++)
        {
            Block b = blocks[i];
            if ((b.Type is "NiTriShape" or "NiTriStrips") && !seen.Contains(i) && !inHierarchy.Contains(i))
            {
                NifMesh? geom = ReadGeometryAt(bytes, blocks, b.DataRef);
                if (geom is not null)
                    NifUse.Mark(i, "shape outside the tree");
                if (geom is not null)
                    meshes.Add(WithSurface(BakeTransform(geom, b.Local, $"mesh{i}",
                        ShapeTexture(blocks, b), ShapeMaterialColor(blocks, b)), blocks, b, -1, -1)
                        with { Helper = IsHelperNodeName(b.Name) || IsHidden(b.Flags), Collision = IsCollisionName(b.Name), Climb = ClimbOf(b.Name) });
            }
        }

        List<NifParticleSystem> particles = figure ? [] : Particles4x(bytes, blocks);
        List<NifMaterialAnim> materialAnims = figure ? [] : MaterialAnims4x(blocks, meshes);
        if (meshes.Count == 0 && particles.Count == 0)
            throw new NifFormatException("No NiTriShapeData geometry found in NIF.");

        particles = WithMovers(particles, doors, i => i >= 0 && i < blocks.Length ? blocks[i].Children : []);
        return new NifModel { Version = version, Meshes = meshes, NodeWorlds = NodeWorlds4x(blocks), Particles = particles,
            Joints = skeleton is not null && meshes.Any(m => m.SkinJoints is { Length: > 0 }) ? skeleton.Joints : [],
            Doors = doors.Doors, Movers = doors.Movers, Animations = doors.Animations, MaterialAnims = materialAnims,
            Billboards = billboards };
    }

    // Every named node's world transform, walking every child from the root (LOD levels and helpers
    // included): row-vector matrices, p' = p * M, as the 10.1 path's ToMatrix.
    private static Dictionary<string, Matrix4x4> NodeWorlds4x(Block[] blocks)
    {
        var worlds = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        var stack = new Stack<(int, Xform)>();
        var seen = new HashSet<int>();
        stack.Push((0, Xform.Identity));
        while (stack.Count > 0)
        {
            (int i, Xform parent) = stack.Pop();
            if (i < 0 || i >= blocks.Length || !seen.Add(i))
                continue;
            Block b = blocks[i];
            if (b.Type is not ("NiNode" or "NiLODNode" or "NiBillboardNode" or "NiTriShape" or "NiTriStrips"))
                continue;
            Xform w = parent.Compose(b.Local);
            if (b.Type is not ("NiTriShape" or "NiTriStrips") && !string.IsNullOrEmpty(b.Name))
                NifUse.Mark(i, "node position");
            if (!string.IsNullOrEmpty(b.Name))
                worlds.TryAdd(b.Name.Trim().ToLowerInvariant(), new Matrix4x4(
                    w.Rot[0] * w.Scale, w.Rot[3] * w.Scale, w.Rot[6] * w.Scale, 0,
                    w.Rot[1] * w.Scale, w.Rot[4] * w.Scale, w.Rot[7] * w.Scale, 0,
                    w.Rot[2] * w.Scale, w.Rot[5] * w.Scale, w.Rot[8] * w.Scale, 0,
                    w.Trans.X, w.Trans.Y, w.Trans.Z, 1));
            foreach (int c in b.Children)
                stack.Push((c, w));
        }
        return worlds;
    }

    // The block audit: a subtree the converter leaves out, its shapes' data, properties and textures with it.
    private static void DropSubtree4x(Block[] blocks, int root, string why)
    {
        foreach (int i in Descendants(blocks, root))
        {
            Block b = blocks[i];
            NifUse.Drop(i, why);
            NifUse.Drop(b.DataRef, why);
            NifUse.Drop(b.SkinRef, why);
            foreach (int p in b.Props)
            {
                NifUse.Drop(p, why);
                if (p >= 0 && p < blocks.Length)
                    foreach (int t in new[] { blocks[p].BaseTextureRef, blocks[p].DarkTextureRef, blocks[p].DetailTextureRef, blocks[p].GlowTextureRef })
                        NifUse.Drop(t, why);
            }
        }
    }

    // Every block reachable from `root` through node children, regardless of LOD selection or
    // helper/hidden rules.
    private static HashSet<int> Descendants(Block[] blocks, int root)
    {
        var found = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            int i = stack.Pop();
            if (i < 0 || i >= blocks.Length || !found.Add(i))
                continue;
            foreach (int c in blocks[i].Children)
                stack.Push(c);
        }
        return found;
    }

    // Recursively walks the node hierarchy, composing transforms and baking each reached shape's
    // geometry at its world transform. A static method (not a local function) because `bytes` is a
    // ref-like span that can't be captured in a closure.
    // `alpha`/`stencil` are the NiAlphaProperty/NiStencilProperty block indices inherited from the
    // ancestors (-1 = none): a property on a node applies to its subtree unless a descendant carries
    // its own of the same type.
    private static void Walk4x(ReadOnlySpan<byte> bytes, Block[] blocks, int index, Xform world,
        HashSet<int> seen, List<NifMesh> meshes, bool helper = false, int alpha = -1, int stencil = -1, int zbuffer = -1,
        bool numberedHelper = false, int vertexColor = -1, Skeleton4x? skeleton = null, int parentJoint = -1, bool collision = false,
        bool keepsMaterial = false, IReadOnlyDictionary<int, int>? movers = null, int mover = -1, string? branches = null, byte climb = 0,
        List<NifBillboard>? billboards = null, int billboard = -1, bool restHidden = false, bool inAnim = false, bool bounding = false)
    {
        if (index < 0 || index >= blocks.Length || !seen.Add(index))
            return;
        Block b = blocks[index];
        if (b.Type is "NiNode" or "NiLODNode" or "NiBillboardNode")
            NifUse.Mark(index, "node");
        // The "!"-named nodes above a shape (a keep piece's !visible_damaged, !sclimb_visible_tier3_hib, ...): the client
        // shows one of them by the piece's state, so each mesh keeps the list.
        if (b.Name.StartsWith('!'))
            branches = branches is null ? b.Name.Trim() : branches + ";" + b.Name.Trim();
        Xform w = world.Compose(b.Local);
        int joint = -1;
        if (skeleton is not null && b.Type is "NiNode" or "NiLODNode" or "NiBillboardNode")
            joint = skeleton.Add(index, b.Name, parentJoint, ToMatrix(b.Local));
        // Hidden in the file: a helper, unless a visibility controller on it switches it on (RestHidden).
        bool shown = IsHidden(b.Flags) && NifParticleReader.FindVisController(b.Controller,
            i => i >= 0 && i < blocks.Length ? blocks[i].Particle : null, i => i >= 0 && i < blocks.Length ? blocks[i].NextRef : -1) >= 0;
        bool underHelper = helper || IsHelperNodeName(b.Name) || (IsHidden(b.Flags) && !shown);
        bool underRestHidden = restHidden || shown;
        bool underAnim = inAnim || IsAnimNode(b.Name);
        bool underNumbered = numberedHelper || IsNumberedHelperName(b.Name);
        bool underCollision = collision || IsCollisionName(b.Name);
        bool underBounding = bounding;
        bool keeps = keepsMaterial || KeepsMaterialName(b.Name);
        byte byExtra = ClimbByExtraData(blocks, index);   // read always, so the audit sees it read even where the name already says so
        byte climbs = climb != 0 ? climb : ClimbOf(b.Name) is var byName and not 0 ? byName : byExtra;
        int moves = movers is not null && movers.TryGetValue(index, out int m) ? m : mover;
        if (b.Type is "NiNode" or "NiLODNode" or "NiBillboardNode")
        {
            // A billboard node turns its subtree to the camera: its meshes are tagged with it (the exporter gives it a node
            // of its own, the client turns it each frame). 4.x keeps the mode in the flags, bits 10-12 (daoc-re's billboard
            // answer, 2026-11-30: the loader shifts the pre-5.0 flags so the mode lands in the billboard's own byte; camwall's
            // flame cards, flags 0x594, are mode 1, upright; its coronas, 0x1b4, mode 0). On a figure (a
            // skeleton) it stays a plain joint. In DAoC's trees it holds the far LOD level's picture card, which the LOD
            // selection leaves out.
            if (b.Type == "NiBillboardNode" && billboards is not null)
            {
                billboard = billboards.Count;
                billboards.Add(new NifBillboard(b.Name, (b.Flags >> 10) & 7, ToMatrix(w)));
            }
            // A NiLODNode holds alternative detail levels of the same object; the engine draws exactly
            // ONE child, by distance. We bake a single static mesh, so drawing every level stacks the
            // near and far geometry and they z-fight. Keep only the nearest level (SelectLodChildren:
            // by the node's distance ranges, by name when it has none).
            int[] children = b.Type == "NiLODNode" ? SelectLodChildren(blocks, b) : b.Children;
            if (b.Type == "NiLODNode" && NifUse.On)
                foreach (int far in b.Children.Except(children))
                    DropSubtree4x(blocks, far, "far LOD level");
            int nodeAlpha = FindProperty(blocks, b.Props, "NiAlphaProperty", alpha);
            int nodeStencil = FindProperty(blocks, b.Props, "NiStencilProperty", stencil);
            int nodeZ = FindProperty(blocks, b.Props, "NiZBufferProperty", zbuffer);
            int nodeVertexColor = FindProperty(blocks, b.Props, "NiVertexColorProperty", vertexColor);
            foreach (int child in children)
                Walk4x(bytes, blocks, child, w, seen, meshes,
                    underHelper || (child >= 0 && child < blocks.Length && IsDungeonHelper(b.Name, blocks[child].Name)),
                    nodeAlpha, nodeStencil, nodeZ, underNumbered,
                    nodeVertexColor, skeleton, joint, collision: underCollision, keepsMaterial: keeps, movers: movers, mover: moves,
                    branches: branches, climb: climbs, billboards: billboards, billboard: billboard,
                    restHidden: underRestHidden, inAnim: underAnim,
                    bounding: underBounding || (child >= 0 && child < blocks.Length && IsRoomBounding(b.Name, blocks[child].Name)));
        }
        else if (b.Type is "NiTriShape" or "NiTriStrips")
        {
            NifMesh? geom = ReadGeometryAt(bytes, blocks, b.DataRef);
            if (geom is not null)
            {
                NifUse.Mark(index, "shape");
                string? texture = ShapeTexture(blocks, b);
                // A skinned shape's vertices stay in skin space: the skin's bones place them.
                bool skinned = skeleton is not null && SelfContained4x(blocks, b);
                if (skinned)
                    skeleton!.Pending.Add((meshes.Count, index));
                else if (skeleton is { RigidToNodes: true } && parentJoint >= 0)
                    skeleton.Rigid.Add((meshes.Count, parentJoint, ToMatrix(world)));
                meshes.Add(WithSurface(BakeTransform(geom, skinned ? Xform.Identity : w, $"mesh{index}",
                    texture, ShapeMaterialColor(blocks, b)), blocks, b, alpha, stencil, vertexColor, zbuffer)
                    with
                    {
                        Helper = underHelper || (underNumbered && texture is null), Collision = underCollision, Climb = climbs,
                        Bounding = underBounding, Emissive = ShapeEmissive(blocks, b), KeepsMaterial = keeps, Mover = moves, Branches = branches,
                        KeepMaterial = ShapeKeepMaterial(blocks, b), Billboard = billboard,
                        RestHidden = underRestHidden, InAnim = underAnim,
                        MorphTargets = skeleton is null ? Morphs4x(blocks, b, geom.Vertices.Length, w) : null,
                    });
            }
        }
    }

    // A rigid shape's animated morph targets (its NiGeomMorpherController's NiMorphData: an effect's wave changing shape,
    // alb_grnpenta_gat), as offsets from the base pose in the baked (world) space; entry i is the file's morph i + 1. Null
    // when the shape has none, or none of its morphs after the base has weight keys.
    private static Vector3[][]? Morphs4x(Block[] blocks, Block shape, int vertexCount, Xform w)
    {
        for (int i = shape.Controller, seen = 0; i >= 0 && i < blocks.Length && seen++ < 32; i = blocks[i].NextRef)
        {
            if (blocks[i].Particle is not NifMaterialAnimReader.Controller { Kind: NifMaterialAnim.Morph } mc
                || mc.Data < 0 || mc.Data >= blocks.Length || blocks[mc.Data].Particle is not NifMaterialAnimReader.MorphData md)
                continue;
            if (md.Vectors.Length < 2 || md.Vectors.Any(v => v.Length != vertexCount) || md.Weights.Skip(1).All(k => k.Length == 0))
                return null;
            NifUse.Mark(i, "morph");
            NifUse.Mark(mc.Data, "morph");
            Vector3[] baseShape = md.Vectors[0];
            return md.Vectors.Skip(1).Select(target => target.Select((v, k) =>
                w.Apply(md.Relative ? v : v - baseShape[k]) - w.Trans).ToArray()).ToArray();
        }
        return null;
    }

    // DAoC NIFs carry helper geometry the retail client never draws as a visible surface: collision
    // hulls, pick/climb/ladder volumes and shadow-caster proxies. The client's visibility rule hides a
    // node and its whole subtree when its name is an EXACT, case-insensitive match for one of these — NOT a
    // prefix. So `collidee` is hidden but `collidee016`/`collideeH`/"coll tower low" are not (they hide
    // only under a `collidee` parent or via their own file Hidden flag); `climb`/`sclimb` are exact too,
    // and `climb001` is not hidden by its own name. Matching by prefix over-drops vs. retail — it was
    // what wrongly removed the keep's `collision tower`/`collision wall` tan stone. The separate Hidden
    // file flag (NiAVObject flags bit 0, Gamebryo app-culled) is handled in the walk, and is the more
    // likely source of the placeholder-coloured (purple/aqua) shapes.
    private static readonly string[] HiddenNodeNames =
        ["collidee", "pickee", "ladder", "climb", "sclimb", "shadowcaster"];

    // A helper word plus digits only ("climb001", "collidee01", "ladder2"): numbered collision and climb
    // volumes. The exact-name rule above doesn't hide them, and in retail a ladder shows its rungs, not
    // the flat green climb panel in front of them (owner, Llyn Barfog, 2026-11-03; open question W3f).
    // Untextured shapes under such a node are hidden; textured ones are kept, in case they are art.
    // Also footprints and colliders: a capital city's pieces carry "collisionswitch / footprints /
    // ext00 (footprint)" and "collider ..." nodes, untextured ground outlines and collision volumes
    // that drew as a lime-green and purple layer under the streets (owner, City of Camelot,
    // 2026-11-03: walking into a wall dropped him onto it). Textured shapes under such nodes stay:
    // Prydwen Keep's "collision tower" stone is real.
    internal static bool IsNumberedHelperName(string name) =>
        !string.IsNullOrEmpty(name) && (NumberedHelper.IsMatch(name)
            || name.Contains("footprint", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("collider", StringComparison.OrdinalIgnoreCase)
            // "collisionswitch" is not one: it holds a model's visible parts too (avpier's pier).
            || (name.StartsWith("collision", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("collisionswitch", StringComparison.OrdinalIgnoreCase)));

    // Collision volumes: what the character can't walk through. Under a node named "collidee" (also numbered or
    // suffixed: "collidee016", "collideeH"), "collider …", or "collision …" ("collision tower", "collision wall";
    // not "collisionswitch", which holds a model's visible parts too). A visible, textured shape there (Prydwen's
    // "collision tower" stone) is both drawn and solid.
    internal static bool IsCollisionName(string name) =>
        !string.IsNullOrEmpty(name)
        && (name.StartsWith("collidee", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("collider", StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith("collision", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("collisionswitch", StringComparison.OrdinalIgnoreCase)));

    /// <summary>A shape under a node named "climb…" (0x01: climbable) or "sclimb…" (0x02: a wall climb, which needs the Climb
    /// Walls ability or effect 7092), or neither (0). The client climbs a model's "climb"/"sclimb" nodes (any case) and a
    /// dungeon piece's "Climbs" and "climb001"… (daoc-re's climbing note); here any name starting so (inferred for the
    /// numbered ones outside dungeons: a tower's ladder volume is "climb001").</summary>
    internal static byte ClimbOf(string name) =>
        string.IsNullOrEmpty(name) ? (byte)0
        : name.StartsWith("sclimb", StringComparison.OrdinalIgnoreCase) ? NifMesh.WallClimb
        : name.StartsWith("climb", StringComparison.OrdinalIgnoreCase) ? NifMesh.PlainClimb : (byte)0;

    // A node whose string extra data contains "climb" is climbable exactly like a "climb" node (daoc-re 2026-12-06: the relic
    // keep and frontier keeps carry it). Only the 4.x chain is read here.
    private static byte ClimbByExtraData(Block[] blocks, int node)
    {
        for (int e = blocks[node].ExtraRef, guard = 0; e >= 0 && e < blocks.Length && guard < 64; e = blocks[e].NextRef, guard++)
            if (blocks[e].Type == "NiStringExtraData")
                foreach (string s in blocks[e].Strings)
                    if (s.Contains("climb", StringComparison.OrdinalIgnoreCase))
                    {
                        NifUse.Mark(e, "climb extra data");
                        return s.TrimStart().StartsWith("sclimb", StringComparison.OrdinalIgnoreCase) ? NifMesh.WallClimb : NifMesh.PlainClimb;
                    }
        return 0;
    }

    private static readonly System.Text.RegularExpressions.Regex NumberedHelper = new(
        "^(collidee|pickee|ladder|climb|sclimb|shadowcaster)[0-9]+$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool IsHelperNodeName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        foreach (string h in HiddenNodeNames)
            if (string.Equals(name, h, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    // A dungeon's material fix-up leaves a mesh alone when it is named "anim…" (7 characters or more: an animated part) or
    // "door???s" (daoc-re's dungeon note); here the shape's own name or any node's above it (inferred).
    internal static bool KeepsMaterialName(string name) =>
        !string.IsNullOrEmpty(name)
        && ((name.Length >= 7 && name.StartsWith("anim", StringComparison.OrdinalIgnoreCase))
            || (name.Length == 8 && name.StartsWith("door", StringComparison.OrdinalIgnoreCase)
                && (name[7] is 's' or 'S')));

    // A dungeon piece's nodes under "dungswitch" (daoc-re's dungeon note, 2026-11-10): "Bounding" is the room's volume for
    // finding which room a point is in, "Attachpoints" holds marker points, and "portal01"… are the polygons joining two
    // rooms; the client hides the first two. The portal polygons are a room's doorway quads (untextured placeholder
    // colours), read for room links and not drawn (inferred: the note lists no drawing use). "waterproxy" is the room's
    // water surface: an untextured grey outline of the pool at the waterline, drawn over by the dungeon's water planes
    // (dungeon.water; Midgard's Abandoned Mines' CMineRoom05_water drew a flat grey-white pool), so not drawn either
    // (inferred). "Visible", "Collidee", "pickee" and the doors and climbs are handled as anywhere else.
    // A dungeon piece's room volume: its "Bounding" node, directly under "dungswitch" (creatures have "bounding" nodes too,
    // which are not rooms).
    internal static bool IsRoomBounding(string parent, string name) =>
        string.Equals(parent, "dungswitch", StringComparison.OrdinalIgnoreCase) && string.Equals(name, "bounding", StringComparison.OrdinalIgnoreCase);

    internal static bool IsDungeonHelper(string parent, string name) =>
        string.Equals(parent, "dungswitch", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(name)
        && (name.Equals("bounding", StringComparison.OrdinalIgnoreCase)
            || name.Equals("attachpoints", StringComparison.OrdinalIgnoreCase)
            || name.Equals("waterproxy", StringComparison.OrdinalIgnoreCase)
            || DungeonPortal.IsMatch(name));

    private static readonly System.Text.RegularExpressions.Regex DungeonPortal = new(
        "^portal[0-9]+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // NiAVObject flags bit 0 = Hidden: Gamebryo app-culls the node and its subtree, so the client
    // never draws it. The likely source of the placeholder-coloured (purple/aqua) shapes that the
    // artists left in the file but flagged hidden. The name rule above sets this same bit.
    private static bool IsHidden(ushort flags) => (flags & 0x1) != 0;

    // Chooses which NiLODNode children to walk: the near / full-detail level only. The engine draws a
    // single level by camera distance; baking one static mesh means we pick the closest. DAoC names the
    // far level with "far" (BarnLODfar/keepFar/BTavernFar); the near level is "near"/"visible". Prefer a
    // child whose name marks it near; otherwise keep every child that is NOT a far level (so a model
    // without the naming convention is unchanged); if that leaves nothing, keep the first child.
    // NiLODNode after the children (4.x, as NifSurvey decodes it): effects list, NiSwitchNode's u32,
    // LOD Center, then each level's near/far extent. Empty if it doesn't read cleanly.
    private static float[] ReadLodRanges(ref NifCursor c)
    {
        try
        {
            uint effects = c.U32();
            if (effects > 1000) return [];
            for (int k = 0; k < effects; k++) c.I32();
            c.I32();
            c.Vec3();
            uint levels = c.U32();
            if (levels > 64) return [];
            var near = new float[levels];
            for (int l = 0; l < levels; l++) { near[l] = c.F32(); c.F32(); }
            return near;
        }
        catch (NifFormatException)
        {
            return [];
        }
    }

    // An LOD node draws one child at a time; we keep the nearest. With LOD ranges (every 4.x LOD node
    // in the install has them) that is the child with the smallest near extent. Until 2026-11-03 we
    // went by name only, and children named neither near nor far (HBirchsingle, HOldGrove: the tree
    // and a flat far-distance card picture of it) were all kept, drawing the card over the tree.
    private static int[] SelectLodChildren(Block[] blocks, Block lod)
    {
        int[] children = lod.Children;
        if (lod.LodNear.Length == children.Length && children.Length > 1)
        {
            int best = 0;
            for (int i = 1; i < children.Length; i++)
                if (lod.LodNear[i] < lod.LodNear[best]) best = i;
            return [children[best]];
        }
        return SelectLodChildrenByName(blocks, children);
    }

    private static int[] SelectLodChildrenByName(Block[] blocks, int[] children)
    {
        static bool IsFar(string n) => n.Contains("far", StringComparison.OrdinalIgnoreCase);
        static bool IsNear(string n) =>
            n.Contains("near", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("visible", StringComparison.OrdinalIgnoreCase);
        static string NameOf(Block[] bs, int i) => i >= 0 && i < bs.Length ? bs[i].Name : "";

        var near = children.Where(i => IsNear(NameOf(blocks, i))).ToArray();
        if (near.Length > 0)
            return near;
        var notFar = children.Where(i => !IsFar(NameOf(blocks, i))).ToArray();
        if (notFar.Length > 0)
            return notFar;
        return children.Length > 0 ? [children[0]] : children;
    }

    // Resolves a shape's own base texture: its property list holds a NiTexturingProperty whose base
    // TexDesc points at a NiSourceTexture. This is what makes a multi-material model (a keep uses ten
    // skins across its parts) wear the right texture on each shape, instead of one shared skin.
    // Returns null when the shape has no NiTexturingProperty — such shapes are NOT textured; they are
    // flat surfaces coloured by their NiMaterialProperty (open question W3a). We deliberately do NOT
    // fall back to the model's first texture: that mislabels every untextured shape with an unrelated
    // skin and, with no UVs, samples it at texel (0,0) — the "flat tan towers" bug. Verified across
    // keep.NIF + 34 other NIFs: a shape has either its own texturing property or none, so no shape
    // relies on an ancestor's property that this per-shape lookup would miss.
    private static string? ShapeTexture(Block[] blocks, Block shape)
    {
        foreach (int p in shape.Props)
        {
            if (p < 0 || p >= blocks.Length || blocks[p].Type != "NiTexturingProperty")
                continue;
            int src = blocks[p].BaseTextureRef;
            if (src >= 0 && src < blocks.Length && blocks[src].TextureFile is { } name)
            {
                MarkTexture(blocks, p, src);
                return name;
            }
            // An embedded texture (pixels in the file, no name; the capital cities' pieces): the
            // shape's material is named after the texture file, which the install also ships
            // (cam36's "bpalwall.tga" as bpalwall.dds). Owner, City of Camelot, 2026-11-03.
            if (src >= 0 && src < blocks.Length && blocks[src].Type == "NiSourceTexture")
                foreach (int m in shape.Props)
                    if (m >= 0 && m < blocks.Length && blocks[m].Type == "NiMaterialProperty"
                        && System.IO.Path.GetExtension(blocks[m].Name).ToLowerInvariant() is ".tga" or ".dds" or ".bmp")
                    {
                        MarkTexture(blocks, p, src);
                        NifUse.Mark(m, "material name");
                        return blocks[m].Name;
                    }
            // Else the pixels themselves (Darkness Falls' long tunnel, Tir na Nog's houses).
            if (src >= 0 && src < blocks.Length && blocks[src].Embedded is { } embedded)
            {
                MarkTexture(blocks, p, src);
                return embedded;
            }
        }
        return null;
    }

    // The block audit: a texturing property and the source texture it gives, and that texture's pixels and palette.
    private static void MarkTexture(Block[] blocks, int property, int source)
    {
        if (!NifUse.On)
            return;
        NifUse.Mark(property, "texturing");
        NifUse.Mark(source, "texture");
        int px = blocks[source].PixelDataRef;
        if (px >= 0 && px < blocks.Length && blocks[source].Embedded is not null)
        {
            NifUse.Mark(px, "embedded pixels");
            if (blocks[px].Pixels is { PaletteRef: >= 0 } pixels)
                NifUse.Mark(pixels.PaletteRef, "embedded palette");
        }
    }

    // A keep piece's surface names its material in its NiMaterialProperty's name ("!nf_main_wall", "!stone_trim"): the
    // client takes its textures from fr_materials.csv by that name (daoc-re RE/92). Null for any other name.
    private static string? ShapeKeepMaterial(Block[] blocks, Block shape)
    {
        foreach (int p in shape.Props)
            if (p >= 0 && p < blocks.Length && blocks[p].Type == "NiMaterialProperty" && blocks[p].Name.Trim().StartsWith('!'))
            {
                NifUse.Mark(p, "keep material");
                return blocks[p].Name.Trim();
            }
        return null;
    }

    // Resolves a shape's flat surface colour from its NiMaterialProperty (diffuse RGB + alpha). Used
    // on untextured shapes (no NiTexturingProperty) so they render in the right colour instead of a
    // mis-sampled texture; on a textured shape it tints the texture (DAoC's keep skins are white, so
    // no visible tint). Null when the shape names no material property.
    private static Vector4? ShapeMaterialColor(Block[] blocks, Block shape)
    {
        foreach (int p in shape.Props)
        {
            if (p >= 0 && p < blocks.Length && blocks[p].Type == "NiMaterialProperty"
                && blocks[p].MaterialColor is { } color)
            {
                NifUse.Mark(p, "material colour");
                return color;
            }
        }
        return null;
    }

    /// <summary>True when one of the shape's NiMaterialProperty blocks is see-through by itself: alpha under 1, or an
    /// NiAlphaController fading it (<see cref="AlphaMode"/>).</summary>
    private static bool TranslucentMaterial(Block[] blocks, int[] props)
    {
        foreach (int p in props)
            if (p >= 0 && p < blocks.Length && blocks[p].Type == "NiMaterialProperty"
                && (blocks[p].MaterialColor is { W: < 0.99f }
                    || blocks[p].Controller is int c && c >= 0 && c < blocks.Length && blocks[c].Type == "NiAlphaController"))
                return true;
        return false;
    }

    // The first property of `type` in `props`, else `inherited` (-1 = none).
    private static int FindProperty(Block[] blocks, int[] props, string type, int inherited)
    {
        foreach (int p in props)
            if (p >= 0 && p < blocks.Length && blocks[p].Type == type)
            {
                NifUse.Mark(p, "property");
                return p;
            }
        return inherited;
    }

    // Attaches the shape's transparency and sidedness, from its own NiAlphaProperty/NiStencilProperty
    // or the nearest ancestor's.
    // Also attaches the shape's dark and detail maps (its own NiTexturingProperty) and its vertex
    // colours, kept only when the shape's or an ancestor's NiVertexColorProperty uses them (vertex
    // mode 2: they give the ambient and diffuse colour).
    private static NifMesh WithSurface(NifMesh mesh, Block[] blocks, Block shape, int inheritedAlpha,
        int inheritedStencil, int inheritedVertexColor = -1, int inheritedZ = -1)
    {
        // Depth test and write from the shape's (or an ancestor's) NiZBufferProperty; none = both on.
        // Carried on the mesh, not drawn yet (full audit 2026-12-06): of the 4.x shapes with writes off, the 2,259 blended and
        // additive ones already draw without depth writes; the 3,814 cut-outs and 17 opaque shapes (temple flame shells, the apple
        // tree's trunk) still write depth, because Godot draws them in its unsorted opaque pass. No drawn shape turns the test off.
        int z = FindProperty(blocks, shape.Props, "NiZBufferProperty", inheritedZ);
        ushort zFlags = z >= 0 ? blocks[z].ZFlags : (ushort)3;
        int a = FindProperty(blocks, shape.Props, "NiAlphaProperty", inheritedAlpha);
        int st = FindProperty(blocks, shape.Props, "NiStencilProperty", inheritedStencil);
        (SurfaceAlpha mode, float cutoff) = a < 0
            ? (SurfaceAlpha.Opaque, 0.5f)
            : AlphaMode(blocks[a].AlphaFlags, blocks[a].AlphaThreshold, TranslucentMaterial(blocks, shape.Props));
        bool bothSides = mode != SurfaceAlpha.Opaque || (st >= 0 && blocks[st].StencilDrawMode == 3);

        int vc = FindProperty(blocks, shape.Props, "NiVertexColorProperty", inheritedVertexColor);
        Vector4[]? colors = vc >= 0 && blocks[vc].VertexMode == 2 ? mesh.VertexColors : null;
        bool baseSlot = shape.Props.Any(p => p >= 0 && p < blocks.Length && blocks[p].Type == "NiTexturingProperty"
            && blocks[p].BaseTextureRef >= 0 && blocks[p].BaseTextureRef < blocks.Length
            && blocks[blocks[p].BaseTextureRef].Type == "NiSourceTexture");

        int tp = FindProperty(blocks, shape.Props, "NiTexturingProperty", -1);
        (string? dark, Vector2[]? darkUv) = tp < 0 ? (null, null) : Slot(blocks, mesh, blocks[tp].DarkTextureRef, blocks[tp].DarkUvSet);
        (string? detail, Vector2[]? detailUv) = tp < 0 ? (null, null) : Slot(blocks, mesh, blocks[tp].DetailTextureRef, blocks[tp].DetailUvSet);
        // The glow is kept when it shares the base texture's coordinates (set 0), the case in the effects.
        string? glow = tp >= 0 && blocks[tp].GlowUvSet == 0 ? Slot(blocks, mesh, blocks[tp].GlowTextureRef, 0).Item1 : null;
        return mesh with
        {
            ApplyMode = tp >= 0 ? blocks[tp].ApplyMode : -1, LightingMode = vc >= 0 ? blocks[vc].LightingMode : -1,
            Alpha = mode, AlphaCutoff = cutoff, DoubleSided = bothSides, VertexColors = colors,
            TextureMissing = mesh.TextureFile is null && baseSlot,
            Additive = a >= 0 && Additive(blocks[a].AlphaFlags),
            BlendSource = a >= 0 ? (blocks[a].AlphaFlags >> 1) & 0xF : 6,
            DarkTextureFile = dark, DarkTexCoords = darkUv, DetailTextureFile = detail, DetailTexCoords = detailUv,
            GlowTextureFile = glow,
            NoDepthTest = (zFlags & 1) == 0, NoDepthWrite = (zFlags & 2) == 0,
        };
    }

    // A texture slot's file name and the UV set it uses, if both exist.
    private static (string?, Vector2[]?) Slot(Block[] blocks, NifMesh mesh, int sourceRef, int uvSet)
    {
        if (sourceRef < 0 || sourceRef >= blocks.Length || (blocks[sourceRef].TextureFile ?? blocks[sourceRef].Embedded) is not { } file)
            return (null, null);
        if (mesh.UvSets is not { } sets || uvSet < 0 || uvSet >= sets.Length)
            return (null, null);
        NifUse.Mark(sourceRef, "texture slot");
        return (file, sets[uvSet]);
    }

    /// <summary>
    /// How a NiAlphaProperty draws, as a glTF alpha mode and cut-off. Flags (nif.xml): bit 0 alpha
    /// blend, bits 5-8 destination blend factor, bit 9 alpha test, threshold = the test's reference
    /// (0..255). The rules follow OfflineDAoC's `alpha_mode` (rambodolphin13/OfflineDAoC,
    /// `pipeline/nif_static.py`, GPL-3.0): an alpha test is a cut-out at its threshold (DAoC's trees:
    /// flags 0x1221, test GREATER 75 → 0.29); a plain blend reads best as a cut-out at 0.5 for foliage
    /// and decals; a blend onto ONE/DESTALPHA (additive glow) or INVSRCCOLOR (screen) stays blended,
    /// the nearest glTF can express.
    /// </summary>
    /// <summary>
    /// True when a NiAlphaProperty adds the surface's light to what is behind it: blending onto ONE or
    /// DESTALPHA (an opaque frame buffer's alpha is 1, so the same). glTF can't say so; the exporter marks
    /// such a material and the client blends it additively (effects: the teleporter's ground ring,
    /// flags 0x110D = SRCALPHA onto DESTALPHA).
    /// </summary>
    public static bool Additive(ushort flags) => (flags & 0x1) != 0 && ((flags >> 5) & 0xF) is 0 or 8;

    /// <param name="translucentMaterial">The shape's material is see-through by itself (alpha under 1, or faded by an
    /// NiAlphaController): a plain blend then stays a blend. As a 0.5 cut-out such a surface drew nothing (an effect fading
    /// in from 0 that peaks at 0.5, a crit arrow at 0.25), though the file never asks for an alpha test.</param>
    public static (SurfaceAlpha Mode, float Cutoff) AlphaMode(ushort flags, byte threshold, bool translucentMaterial = false)
    {
        bool blend = (flags & 0x1) != 0;
        int dest = (flags >> 5) & 0xF;
        if (blend && dest is 0 or 8 or 3)
            return (SurfaceAlpha.Blend, 0.5f);
        if ((flags & 0x200) != 0)
            return (SurfaceAlpha.Cutout, Math.Max(threshold / 255f, 0.05f));
        if (blend && translucentMaterial)
            return (SurfaceAlpha.Blend, 0.5f);
        if (blend)
            return (SurfaceAlpha.Cutout, 0.5f);
        return (SurfaceAlpha.Opaque, 0.5f);
    }

    // Bakes a world transform into a mesh's vertices and normals, attaching the texture name and the
    // shape's material colour.
    private static NifMesh BakeTransform(NifMesh mesh, Xform w, string name, string? texture,
        Vector4? materialColor)
    {
        var verts = new Vector3[mesh.Vertices.Length];
        for (int i = 0; i < verts.Length; i++)
            verts[i] = w.Apply(mesh.Vertices[i]);
        Vector3[]? normals = null;
        if (mesh.Normals is not null)
        {
            normals = new Vector3[mesh.Normals.Length];
            for (int i = 0; i < normals.Length; i++)
                normals[i] = w.ApplyDir(mesh.Normals[i]);
        }
        return mesh with
        {
            Name = name,
            Vertices = verts,
            Normals = normals,
            TextureFile = mesh.TextureFile ?? texture,
            BaseColor = mesh.BaseColor ?? materialColor,
        };
    }

    // Reads the geometry-data block at `dataRef` (NiTriShapeData or NiTriStripsData), or null.
    private static NifMesh? ReadGeometryAt(ReadOnlySpan<byte> bytes, Block[] blocks, int dataRef)
    {
        if (dataRef < 0 || dataRef >= blocks.Length)
            return null;
        Block d = blocks[dataRef];
        var c = new NifCursor(bytes);
        c.SeekTo(d.Offset);
        try
        {
            c.SizedString(); // skip the type string
            NifMesh? geom = d.Type is "NiTriShapeData" or "NiTriStripsData" ? ReadGeometryData4x(ref c, d.Type, "geom") : null;
            if (geom is not null)
                NifUse.Mark(dataRef, "geometry");
            return geom;
        }
        catch (NifFormatException)
        {
            return null;
        }
    }

    /// <summary>The next sized "Ni…" type string at or after <paramref name="from"/>, or -1.</summary>
    internal static int NextTypeStringAt(ReadOnlySpan<byte> bytes, int from) => NextTypeString(bytes, from);

    /// <summary>The "Ni…" type string at <paramref name="q"/>, or null.</summary>
    internal static string? TypeStringAtOffset(ReadOnlySpan<byte> bytes, int q) => TypeStringAt(bytes, q);

    /// <summary>The 4.x block index as (type, offset of its type string), for <see cref="NifSurvey"/>.</summary>
    internal static (string Type, int Offset)[] IndexBlocks(ReadOnlySpan<byte> bytes, int blockCount) =>
        IndexBlocks4x(bytes, blockCount).Select(b => (b.Type, b.Offset)).ToArray();

    // Builds the block index by scanning for each block's type string: bodies aren't self-sized, so
    // a block ends where the next "Ni*" sized type string begins. Returns blocks[index] = (type,
    // offset-of-type-string). Verified to recover all blocks on real files.
    private static Block[] IndexBlocks4x(ReadOnlySpan<byte> bytes, int blockCount)
    {
        var list = new List<Block>(Math.Min(blockCount, 4096));
        int q = FindFirstTypeString(bytes);
        while (list.Count < blockCount && q >= 0 && q < bytes.Length)
        {
            string? type = TypeStringAt(bytes, q);
            if (type is null)
                break;
            list.Add(new Block { Type = type, Offset = q });
            int after = q + 4 + type.Length;
            q = NextTypeString(bytes, after);
        }
        return [.. list];
    }

    private static int FindFirstTypeString(ReadOnlySpan<byte> bytes)
    {
        // After the header line + version u32 + block-count u32, the first block's type string begins.
        int nl = bytes.IndexOf((byte)0x0A);
        if (nl < 0 || nl + 1 + 8 > bytes.Length)
            return -1;
        return nl + 1 + 8;
    }

    private static int NextTypeString(ReadOnlySpan<byte> bytes, int from)
    {
        for (int q = from; q + 6 <= bytes.Length; q++)
            if (TypeStringAt(bytes, q) is not null)
                return q;
        return -1;
    }

    // A valid block type string at q: u32 length in [3,40], then that many printable bytes starting "Ni".
    private static string? TypeStringAt(ReadOnlySpan<byte> bytes, int q)
    {
        if (q + 6 > bytes.Length)
            return null;
        uint len = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(q, 4));
        if (len is < 3 or > 40 || q + 4 + (int)len > bytes.Length)
            return null;
        if (bytes[q + 4] != (byte)'N' || bytes[q + 5] != (byte)'i')
            return null;
        // A class name is a plain identifier. Text inside a block body can also start with "Ni" — 3ds
        // Max's exporter writes "NiMAXPSysConverter flag" into string extra data, texture names like
        // "Nicicle.tga" occur — and accepting those split the real block, used up the header's block
        // count and dropped the file's last real block (496 files in the coverage audit).
        ReadOnlySpan<byte> s = bytes.Slice(q + 4, (int)len);
        foreach (byte ch in s)
            if (!(char.IsAsciiLetterOrDigit((char)ch) || ch == (byte)'_'))
                return null;
        // "NiHide" is the Max exporter's hide flag, written as a string extra data's text, and a plain identifier: taken
        // for a block it shifted every later index, so 8 Darkness Falls epic weapons and effects read as empty (full audit).
        if (s.SequenceEqual("NiHide"u8))
            return null;
        return System.Text.Encoding.Latin1.GetString(s);
    }

    // NiObjectNET + NiAVObject prefix shared by NiNode and NiTriShape at 4.x. Reads through the
    // transform and leaves the cursor at the first subclass field (children for NiNode, Data for
    // NiTriShape). Returns false if a bounding volume is present (we don't decode it) — the caller
    // then leaves the block's transform at identity rather than misparse.
    private static bool TryReadAvObject(ref NifCursor c, out Xform xform) =>
        TryReadAvObject(ref c, out xform, out _, out _, out _, out _, out _);

    private static bool TryReadAvObject(ref NifCursor c, out Xform xform, out string name, out ushort flags) =>
        TryReadAvObject(ref c, out xform, out _, out name, out flags, out _, out _);

    private static bool TryReadAvObject(ref NifCursor c, out Xform xform, out int[] props, out string name, out ushort flags) =>
        TryReadAvObject(ref c, out xform, out props, out name, out flags, out _, out _);

    // Reads NiObjectNET + NiAVObject, yielding the local transform, the block's property refs
    // (one of which, on a shape, is the NiTexturingProperty that names its base texture), the block's
    // Name (a node name like "collidee"/"shadowcaster" marks helper geometry) and its NiAVObject
    // Flags (bit 0 = Hidden / app-culled; the client drops a hidden node and its whole subtree).
    private static bool TryReadAvObject(ref NifCursor c, out Xform xform, out int[] props, out string name, out ushort flags,
        out int extra, out int controller)
    {
        xform = Xform.Identity;
        props = [];
        flags = 0;
        name = c.SizedString();    // NiObjectNET.Name
        extra = c.I32();           // Extra Data ref (single, until 4.2.2.0: a chain through each one's next ref)
        controller = c.I32();      // Controller ref
        flags = c.U16();           // NiAVObject.Flags (ushort at <= 4.2.2.0); bit 0 = Hidden
        Vector3 trans = c.Vec3();
        float[] rot = new float[9];
        for (int i = 0; i < 9; i++) rot[i] = c.F32();
        float scale = c.F32();
        c.Vec3();                  // Velocity (until 4.2.2.0)
        int numProps = (int)c.U32();
        int[] p = new int[Math.Clamp(numProps, 0, 100000)];
        for (int i = 0; i < p.Length; i++) p[i] = c.I32();   // Property refs
        if (c.Bool())              // Has Bounding Volume (until 4.2.2.0)
            return false;          // present only rarely; bail to identity rather than misparse
        (rot, scale, trans) = Sanitize(rot, scale, trans);
        xform = new Xform(rot, scale, trans);
        props = p;
        return true;
    }

    /// <summary>
    /// A node transform with NaN in it becomes "no transform" for the broken part: translation 0,
    /// rotation identity, scale 1. Some files carry such nodes (zones/Nifs Ncarcass.nif: every visible
    /// mesh under it came out NaN, and the glTF writer silently dropped all of it, leaving an empty
    /// model); OfflineDAoC reads NaN as 0 the same way (nif_character.py, node_trs).
    /// </summary>
    internal static (float[] Rot, float Scale, Vector3 Trans) Sanitize(float[] rot, float scale, Vector3 trans)
    {
        if (rot.Any(float.IsNaN)) rot = [1, 0, 0, 0, 1, 0, 0, 0, 1];
        if (float.IsNaN(scale) || scale == 0) scale = 1;
        trans = new Vector3(float.IsNaN(trans.X) ? 0 : trans.X, float.IsNaN(trans.Y) ? 0 : trans.Y, float.IsNaN(trans.Z) ? 0 : trans.Z);
        return (rot, scale, trans);
    }

    // NiTexturingProperty body (4.x), positioned just past the type string. Layout (verified by
    // decode against a real multi-material building, cross-checked with nif.xml): NiObjectNET
    // (Name + Extra Data ref + Controller ref), Flags u16, Apply Mode u32, Texture Count u32,
    // then Has Base Texture (1-byte bool); if set, a base TexDesc whose first field is the Source
    // ref (i32 -> a NiSourceTexture). We take only that base source ref (the shape's main skin).
    // NiTexturingProperty body (4.x, as NifSurvey decodes it): NiObjectNET, Flags u16, Apply Mode u32,
    // Texture Count u32, then the slots in order (base, dark, detail, ...), each a bool and, if set, a
    // TexDesc: Source ref, Clamp u32, Filter u32, UV Set u32, PS2 L/K u16, and Unknown1 u16 up to
    // 4.1.0.12. Base, dark and detail are kept; reading stops after detail.
    private static void ReadTexturingProperty(ref NifCursor c, Block b, NifVersion version)
    {
        try
        {
            c.SizedString();   // Name
            c.I32(); c.I32();  // Extra Data ref, Controller ref
            c.U16();           // Flags
            b.ApplyMode = (int)c.U32();
            uint count = c.U32(); // Texture Count: slots base, dark, detail, gloss, glow, bump, decal...
            for (int slot = 0; slot < Math.Min(count, 7u); slot++)
            {
                if (!c.Bool())
                    continue;
                int source = c.I32();
                c.U32(); c.U32();                       // Clamp, Filter
                int uvSet = (int)c.U32();
                c.U16(); c.U16();                       // PS2 L, PS2 K
                if (version <= V41012) c.U16();         // Unknown1
                if (slot == 5) for (int k = 0; k < 6; k++) c.U32();   // bump: luma scale, luma offset, 2x2 matrix
                switch (slot)
                {
                    case 0: b.BaseTextureRef = source; break;
                    case 1: (b.DarkTextureRef, b.DarkUvSet) = (source, uvSet); break;
                    case 2: (b.DetailTextureRef, b.DetailUvSet) = (source, uvSet); break;
                    case 4: (b.GlowTextureRef, b.GlowUvSet) = (source, uvSet); break;
                }
            }
        }
        catch (NifFormatException)
        {
            // Keep whatever slots were read; a truncated property still names its base texture.
        }
    }

    // NiVertexColorProperty body (4.x): NiObjectNET, Flags u16, Vertex Mode u32, Lighting Mode u32.
    private static void ReadVertexColorProperty(ref NifCursor c, Block b)
    {
        try
        {
            c.SizedString();
            c.I32(); c.I32();
            c.U16();
            b.VertexMode = (int)c.U32();
            b.LightingMode = (int)c.U32();
        }
        catch (NifFormatException) { b.VertexMode = -1; }
    }

    // NiAlphaProperty body (4.x, nif.xml): NiObjectNET (Name, Extra Data ref, Controller ref), Flags
    // u16, Threshold u8. Checked on elm1/bpinea/bwillow (4.2.1.0) and oak1 (4.1.0.12): 0x1221 / 75.
    private static void ReadAlphaProperty(ref NifCursor c, Block b)
    {
        try
        {
            c.SizedString();
            c.I32(); c.I32();
            b.AlphaFlags = c.U16();
            b.AlphaThreshold = c.U8();
        }
        catch (NifFormatException) { b.AlphaFlags = 0; }
    }

    // NiStencilProperty body (4.x, nif.xml for <= 10.0.1.2): NiObjectNET, Flags u16, Stencil Enabled
    // u8, then Function, Ref, Mask, Fail, Z Fail, Pass and Draw Mode, all u32. Draw Mode 3 = both
    // faces; DAoC's crossed-plane trees use it.
    private static void ReadStencilProperty(ref NifCursor c, Block b)
    {
        try
        {
            c.SizedString();
            c.I32(); c.I32();
            c.U16();
            c.U8();
            for (int i = 0; i < 6; i++) c.U32();
            b.StencilDrawMode = c.U32();
        }
        catch (NifFormatException) { b.StencilDrawMode = 0; }
    }

    // NiMaterialProperty body (4.x), positioned just past the type string. Layout (verified by byte
    // dump against keep.NIF and 34 other building/item NIFs, matches nif.xml): NiObjectNET (Name +
    // Extra Data ref + Controller ref), Flags u16, then four Color3s — Ambient, Diffuse, Specular,
    // Emissive — then Glossiness f32 and Alpha f32. We keep the Diffuse colour and Alpha; a shape
    // with no NiTexturingProperty renders flat in this colour (open question W3a). Returns null on a
    // short/garbled read rather than throwing, so one odd block doesn't fail the whole file.
    private static (Vector4? Color, Vector3? Emissive) ReadMaterialPropertyColor(ref NifCursor c)
    {
        try
        {
            c.SizedString();            // Name
            c.I32(); c.I32();           // Extra Data ref, Controller ref
            c.U16();                    // Flags
            c.Vec3();                   // Ambient (discarded)
            Vector3 diffuse = c.Vec3(); // Diffuse
            c.Vec3();                   // Specular (discarded)
            Vector3 emissive = c.Vec3(); // Emissive: a dungeon's material fix-up may keep it
            c.F32();                    // Glossiness
            float alpha = c.F32();      // Alpha
            return (new Vector4(diffuse, alpha), emissive == Vector3.Zero ? null : emissive);
        }
        catch (NifFormatException)
        {
            return (null, null);
        }
    }

    // The shape's material emissive colour (its NiMaterialProperty), or null.
    private static Vector3? ShapeEmissive(Block[] blocks, Block shape)
    {
        foreach (int p in shape.Props)
            if (p >= 0 && p < blocks.Length && blocks[p].Type == "NiMaterialProperty")
            {
                if (blocks[p].MaterialEmissive is not null)
                    NifUse.Mark(p, "material emissive");
                return blocks[p].MaterialEmissive;
            }
        return null;
    }

    // Converts one triangle strip to triangles: triangle i is (p[i], p[i+1], p[i+2]) with winding
    // flipped on odd i to keep consistent facing. Degenerate triangles (a repeated index, used to
    // stitch strips together, plus the 0xFFFF restart sentinel) are dropped.
    internal static void AppendStrip(ushort[] strip, List<(ushort, ushort, ushort)> into)
    {
        for (int i = 0; i + 2 < strip.Length; i++)
        {
            ushort a = strip[i], b = strip[i + 1], cc = strip[i + 2];
            if (a == b || b == cc || a == cc || a == 0xFFFF || b == 0xFFFF || cc == 0xFFFF)
                continue;
            into.Add((i & 1) == 0 ? (a, b, cc) : (b, a, cc));
        }
    }

    // NiTriShapeData / NiTriStripsData at 4.x, as a mesh (NifGeometry.Read).
    private static NifMesh ReadGeometryData4x(ref NifCursor c, string type, string name)
    {
        NifGeometryData g = NifGeometry.Read(ref c, type, gamebryo10: false, features: null);
        return new NifMesh
        {
            Name = name,
            Vertices = g.Vertices,
            Normals = g.Normals,
            TexCoords = g.UvSets.Length > 0 ? g.UvSets[0] : null,
            UvSets = g.UvSets,
            VertexColors = g.Colors,
            Triangles = g.Triangles,
        };
    }

    // NiSourceTexture body (4.x, nif.xml), from here positioned just past the type string: NiObjectNET (Name, Extra Data
    // ref, Controller ref), Use External (byte); then the File Name if external, else an unknown byte and the Pixel Data
    // ref. Returns the file name (null when embedded or implausible) and the pixel data ref (-1 when external).
    private static (string? File, int PixelData) ReadSourceTexture(ref NifCursor c)
    {
        try
        {
            c.SizedString();       // Name
            c.I32(); c.I32();      // Extra Data, Controller
            if (!c.Bool())         // Use External
            {
                c.U8();            // Unknown Byte
                return (null, c.I32());
            }
            string name = c.SizedString();
            // Sanity: an external texture name is a short Latin-1 file name, not arbitrary bytes.
            return (name.Length is > 0 and < 256 && name.All(ch => ch is >= ' ' and < (char)127) ? name : null, -1);
        }
        catch (NifFormatException)
        {
            return (null, -1);
        }
    }

    // Advances the cursor to the next position that begins a plausible sized type string naming a
    // "Ni*" block, so parsing can continue past a block body we don't model. Returns false if none.
    private static bool ResyncToNextTypeString(ref NifCursor c, ReadOnlySpan<byte> bytes)
    {
        for (int q = c.Pos; q + 6 <= bytes.Length; q++)
        {
            uint len = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(q, 4));
            if (len is >= 4 and <= 40 && q + 4 + (int)len <= bytes.Length
                && bytes[q + 4] == (byte)'N' && bytes[q + 5] == (byte)'i')
            {
                c.SeekTo(q);
                return true;
            }
        }
        return false;
    }

    // ----- 4.x skins (open question W40): classic creatures such as zombie.nif (4.1.0.12) and the ogres -----

    // An Xform as a row-vector matrix (p' = p * M), the 10.1 path's convention.
    private static Matrix4x4 ToMatrix(Xform x) => new(
        x.Rot[0] * x.Scale, x.Rot[3] * x.Scale, x.Rot[6] * x.Scale, 0,
        x.Rot[1] * x.Scale, x.Rot[4] * x.Scale, x.Rot[7] * x.Scale, 0,
        x.Rot[2] * x.Scale, x.Rot[5] * x.Scale, x.Rot[8] * x.Scale, 0,
        x.Trans.X, x.Trans.Y, x.Trans.Z, 1);

    // A shape skinned to distinct nodes of this file, with bind transforms for its bones.
    private static bool SelfContained4x(Block[] blocks, Block shape)
    {
        if (shape.SkinRef < 0 || shape.SkinRef >= blocks.Length || blocks[shape.SkinRef] is not { Type: "NiSkinInstance" } skin)
            return false;
        return skin.Bones.Length > 0
            && skin.Bones.All(i => i >= 0 && i < blocks.Length && blocks[i].Type == "NiNode")
            && skin.Bones.Distinct().Count() == skin.Bones.Length
            && skin.SkinDataRef >= 0 && skin.SkinDataRef < blocks.Length
            && blocks[skin.SkinDataRef].BoneBinds.Length == skin.Bones.Length;
    }

    // NiSkinData (4.x, nif.xml): Skin Transform, Num Bones, Skin Partition ref, Has Vertex Weights (from
    // 4.2.1.0; before it every bone lists its weights), then per bone: its bind transform, a bounding
    // sphere, and its vertex weights (u16 vertex, f32 weight).
    private static void ReadSkinData4x(ref NifCursor c, Block b, NifVersion version)
    {
        try
        {
            Gamebryo1010.SkinTransform(ref c);
            uint bones = c.U32();
            if (bones > 1000) return;
            c.I32();
            bool hasWeights = version < V4210 || c.U8() != 0;
            var binds = new NifTransform[bones];
            var weights = new (ushort, float)[bones][];
            for (int i = 0; i < bones; i++)
            {
                binds[i] = Gamebryo1010.SkinTransform(ref c);
                for (int k = 0; k < 4; k++) c.F32();   // bounding sphere
                int nv = c.U16();
                var list = new (ushort, float)[hasWeights ? nv : 0];
                for (int v = 0; v < list.Length; v++)
                    list[v] = (c.U16(), c.F32());
                weights[i] = list;
            }
            (b.BoneBinds, b.BoneWeights) = (binds, weights);
        }
        catch (NifFormatException) { b.BoneBinds = []; b.BoneWeights = []; }
    }

    // The joints of a 4.x file (every node walked, parents first) and the skinned shapes waiting to be
    // bound to them once the walk has seen every bone.
    private sealed class Skeleton4x
    {
        public readonly List<NifJoint> Joints = [];
        public readonly List<(int Mesh, int Shape)> Pending = [];
        // A figure's rigid parts: (mesh, its parent node's joint, that node's world transform).
        public readonly List<(int Mesh, int Joint, Matrix4x4 NodeWorld)> Rigid = [];
        public bool RigidToNodes { get; init; }
        private readonly Dictionary<int, int> _jointOf = [];

        public int Add(int block, string name, int parent, Matrix4x4 local)
        {
            _jointOf[block] = Joints.Count;
            Joints.Add(new NifJoint { Name = name, Parent = parent, Local = local });
            return Joints.Count - 1;
        }

        // As the 10.1 builder: a vertex v is placed at v * BoneBind_i * BoneWorld_i, so bone i's inverse
        // bind matrix is its NiSkinData bind transform; four strongest influences per vertex, renormalised.
        public void Bind(Block[] blocks, List<NifMesh> meshes)
        {
            foreach ((int meshIndex, int shapeIndex) in Pending)
            {
                Block skin = blocks[blocks[shapeIndex].SkinRef];
                Block data = blocks[skin.SkinDataRef];
                NifUse.Mark(blocks[shapeIndex].SkinRef, "skin");
                NifUse.Mark(skin.SkinDataRef, "skin data");
                NifMesh mesh = meshes[meshIndex];
                var bones = new List<(int Joint, Matrix4x4 InverseBind)>();
                var influences = new List<(int Bone, float Weight)>[mesh.Vertices.Length];
                for (int i = 0; i < skin.Bones.Length; i++)
                {
                    if (!_jointOf.TryGetValue(skin.Bones[i], out int joint))
                        continue;
                    int bone = bones.Count;
                    bones.Add((joint, NifFile.ToMatrix(data.BoneBinds[i])));
                    foreach ((ushort v, float w) in data.BoneWeights[i])
                        if (v < influences.Length && w > 0)
                            (influences[v] ??= []).Add((bone, w));
                }
                var weights = new (int, float)[mesh.Vertices.Length][];
                for (int v = 0; v < weights.Length; v++)
                {
                    var top = (influences[v] ?? []).OrderByDescending(x => x.Weight).Take(4).ToArray();
                    float sum = top.Sum(x => x.Weight);
                    weights[v] = top.Select(x => (x.Bone, x.Weight / sum)).ToArray();
                }
                meshes[meshIndex] = mesh with { SkinJoints = [.. bones], Skin = weights };
            }
            // A rigid part, baked to world, follows its node: one bone, weight 1, whose inverse bind is the
            // node's world inverse (so in the bind pose the part stays where it was baked).
            foreach ((int meshIndex, int joint, Matrix4x4 nodeWorld) in Rigid)
            {
                if (!Matrix4x4.Invert(nodeWorld, out Matrix4x4 inverse))
                    continue;
                NifMesh mesh = meshes[meshIndex];
                var weights = new (int, float)[mesh.Vertices.Length][];
                for (int v = 0; v < weights.Length; v++)
                    weights[v] = [(0, 1f)];
                meshes[meshIndex] = mesh with { SkinJoints = [(joint, inverse)], Skin = weights };
            }
        }
    }
}
