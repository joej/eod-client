// SPDX-License-Identifier: GPL-3.0-or-later
//
// Builds a zone's ground geometry from the client's own terrain data (terrain.pcx + offset.pcx +
// SECTOR.DAT, all inside the zone's dat<NNN>.mpk). The height at a cell is, verified byte-for-byte
// against a live spawn (Eodarms in Camelot Hills, Z=2896):
//     Z = terrain[cell] * scalefactor + offset[cell] * offsetfactor
// with scalefactor/offsetfactor from SECTOR.DAT ([terrain] section). The two maps are 256x256; a
// zone is 8192 region units per grid cell of the world map, so the heightmap spans sizex*8192 units.
//
// Owner-run; the terrain data is the owner's client content and, like the rest of the library,
// never enters the repo or a release (see CLAUDE.md, "Game client and assets").

using System.Globalization;
using DaocAssets.Mpk;

namespace DaocAssets.Zone;

/// <summary>A zone's heightmap, with the scale constants and the region-coordinate mapping.</summary>
public sealed class ZoneTerrain
{
    private readonly Pcx _terrain;
    private readonly Pcx _offset;
    private readonly int _scaleFactor;
    private readonly int _offsetFactor;

    /// <summary>Region-unit width/height the heightmap spans (sizex/sizey from SECTOR.DAT × 8192).</summary>
    public int RegionWidth { get; }
    public int RegionHeight { get; }
    public int Cells => _terrain.Width; // square, == Height

    /// <summary>
    /// Region units between adjacent heightmap cells: the zone's width over the cell count (256 for an
    /// 8-sector zone), so cell 0 is at the zone's corner and the 256th cell at 65,280, one cell short of
    /// the next zone. Measured 2026-11-05 (open question W20): over the 882 objects in 8 x 8 outdoor
    /// zones that store their own Z, 253 match this ground exactly against 128 with 65,536/255, and in
    /// the zone's far quarter the median gap is 3 units against 28. It also makes each 32-cell texture
    /// tile one 8,192-unit sector.
    /// </summary>
    public float CellSize => (float)RegionWidth / Cells;

    /// <summary>
    /// SECTOR.DAT [terrain] flip_x / flip_y: the zone's ground texture is mirrored as a whole, the heights are not (W16, W70).
    /// Any non-zero value flips (-1 as 1; blank or missing = 0), per daoc-re 2026-12-11: retail reads them with atol and
    /// tests != 0. A flip mirrors the UVs inside each tile (u → 1 − u, v → 1 − v, RE/69) and also takes the tiles in
    /// reverse column (row) order (sector c uses tile 7 − c; daoc-re: inferred, the draw side wasn't traced). Together a
    /// borrowed zone's ground runs on across the edge it shares with the zone it borrows from (the housing satellites lie
    /// mirrored around Caerwent, Erikstaad and Meath). Retail forces both to 0 when a client setting it has (unidentified)
    /// is on and the zone says ignore_use_texture=1 (zones 4, 116, 216); we keep them.
    /// </summary>
    public bool FlipX { get; init; }
    public bool FlipY { get; init; }

    /// <summary>
    /// SECTOR.DAT [terrain] use_texture: the zone whose ground tiles to use when this zone has none of its own (zones 157
    /// and 253 in the owner's install). Zones that have their own (4, 116, 216, 251, 252) keep them; three of those also
    /// say ignore_use_texture=1.
    /// </summary>
    public int? UseTexture { get; init; }

    private ZoneTerrain(Pcx terrain, Pcx offset, int scaleFactor, int offsetFactor, int sizeX, int sizeY)
    {
        if (terrain.Width != offset.Width || terrain.Height != offset.Height)
            throw new FormatException("terrain.pcx and offset.pcx differ in size.");
        _terrain = terrain;
        _offset = offset;
        _scaleFactor = scaleFactor;
        _offsetFactor = offsetFactor;
        RegionWidth = sizeX * 8192;
        RegionHeight = sizeY * 8192;
    }

    /// <summary>
    /// Reads the terrain for the zone whose data archive is <paramref name="zoneDatMpk"/>. The heightmap
    /// spans the zone's size from the zone table (<paramref name="sizeX"/> x <paramref name="sizeY"/>
    /// sectors of 8192 units; every zone in the table is 8 x 8), NOT SECTOR.DAT's [sectorsize]: that
    /// says 4 in Snowdonia and one other zone and 0 in nine, and only the table's 8 makes the stored Z
    /// of Snowdonia's objects match the ground (median gap 58 units, against 6,016 with 4). What
    /// sizex means is open question W14.
    /// </summary>
    public static ZoneTerrain Read(string zoneDatMpk, int sizeX = 8, int sizeY = 8)
    {
        using ZoneArchive zone = ZoneArchive.Open(zoneDatMpk);
        Pcx terrain = Pcx.Read(ReadMember(zone.Dat, "terrain.pcx"));
        Pcx offset = Pcx.Read(ReadMember(zone.Dat, "offset.pcx"));
        // SECTOR.DAT as the client reads it (the csv archive's copy first; ZoneArchive).
        string sector = zone.Text("SECTOR.DAT") ?? throw new MpkFormatException("Zone archive has no member 'SECTOR.DAT'.");

        // Only the [terrain] section: seven dungeons comment its header out (";[terrain]"), leaving scalefactor and
        // offsetfactor under [fog]; they have no heightmap, so nothing reads them there.
        IniFile ini = IniFile.Parse(sector);
        return new ZoneTerrain(terrain, offset, Ini(ini, "scalefactor") ?? 1, Ini(ini, "offsetfactor") ?? 0, sizeX, sizeY)
        {
            FlipX = (Ini(ini, "flip_x") ?? 0) != 0, FlipY = (Ini(ini, "flip_y") ?? 0) != 0, UseTexture = Ini(ini, "use_texture"),
        };
    }

    /// <summary>
    /// Ground height (region Z) at a zone-local position (region units from the zone's corner),
    /// interpolated between the four surrounding heightmap cells; past the last cell (the zone's last
    /// 256 units) and outside the map, the nearest edge.
    /// </summary>
    public float HeightAt(float localX, float localY)
    {
        int n = Cells;
        float step = CellSize;
        float fx = Math.Clamp(localX / step, 0, n - 1), fy = Math.Clamp(localY / step, 0, n - 1);
        int x0 = Math.Min((int)fx, n - 2), y0 = Math.Min((int)fy, n - 2);
        float tx = fx - x0, ty = fy - y0;
        float top = HeightAtCell(x0, y0) * (1 - tx) + HeightAtCell(x0 + 1, y0) * tx;
        float bottom = HeightAtCell(x0, y0 + 1) * (1 - tx) + HeightAtCell(x0 + 1, y0 + 1) * tx;
        return top * (1 - ty) + bottom * ty;
    }

    /// <summary>Height (region Z) at heightmap cell (cx, cy).</summary>
    public float HeightAtCell(int cx, int cy) =>
        _terrain.At(cx, cy) * _scaleFactor + _offset.At(cx, cy) * _offsetFactor;

    /// <summary>
    /// The ground's unit normal at cell (cx, cy) in region axes (X east, Y south, Z up), from the
    /// slope to the neighbouring cells (central differences; one-sided at the map's edge). It comes
    /// from the whole heightmap, not one tile, so a vertex on a tile seam gets the same normal in
    /// both tiles and the lighting runs on across the seam.
    /// </summary>
    public System.Numerics.Vector3 NormalAtCell(int cx, int cy)
    {
        int n = Cells;
        float step = CellSize;
        // The tiled mesh's last row and column sit at the zone's edge, one cell past the map (heights clamp to the edge);
        // without clamping here their differences would be 0/0.
        cx = Math.Clamp(cx, 0, n - 1);
        cy = Math.Clamp(cy, 0, n - 1);
        int x0 = Math.Max(cx - 1, 0), x1 = Math.Min(cx + 1, n - 1);
        int y0 = Math.Max(cy - 1, 0), y1 = Math.Min(cy + 1, n - 1);
        float dzdx = (HeightAtCell(x1, cy) - HeightAtCell(x0, cy)) / ((x1 - x0) * step);
        float dzdy = (HeightAtCell(cx, y1) - HeightAtCell(cx, y0)) / ((y1 - y0) * step);
        return System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(-dzdx, -dzdy, 1));
    }

    /// <summary>
    /// Builds the terrain as a grid of per-tile sub-meshes in region-global coordinates: the zone's
    /// painted ground is an <paramref name="tiles"/>×<paramref name="tiles"/> grid of texture tiles
    /// (<c>texXX-YY.dds</c> in the zone's tex archive: XX the tile column, i.e. the cell-X block, and YY
    /// the row; within a tile the image's columns run along +X and its rows along +Y), so each
    /// sub-mesh covers one tile's block of
    /// cells, carries local UVs 0..1 and names its tile as its <see cref="Nif.NifMesh.TextureFile"/>.
    /// The glTF exporter then emits one material per tile and the client textures each from the
    /// gathered <c>texXX-YY.dds</c> — the same per-shape texturing path buildings use. Tiles share
    /// their seam cells (vertices duplicated along tile edges) so each tile's UVs stay 0..1.
    ///
    /// Unlike a model (whose local vertices are meaningless until the client places it via its
    /// region→Godot map), terrain vertices are already region-global, so they must land in the exact
    /// frame the client uses for the player and placed objects: ToGodot = (X, Z, Y)/100. The shared
    /// exporter instead applies the model convention (x,y,z)→(x,z,-y), which would reflect the ground
    /// across the X axis (north↔south) and drop it thousands of units away from the player. We
    /// pre-negate the region Y here so the exporter's -Y cancels to +Y and terrain lands under the
    /// player. Normals get the same treatment (Y negated), and the triangles are wound so they face
    /// up in the exported file: measured on the glTF, since the axis maps make winding easy to get
    /// backwards (until 2026-11-03 every terrain triangle faced down and every normal was the
    /// exporter's default straight up, so the ground was lit as if facing away from the sun).
    ///
    /// The mesh's last row and column lie on the zone's south and east edges, one cell past the heightmap.
    /// With <paramref name="neighbours"/> (the zones that border it there, at their region offsets) they take
    /// the neighbour's first row or column, so the two zones' ground meets; without one they repeat the
    /// last cell (flat), as at the edge of the world. Before 2026-11-07 they always repeated it, which
    /// left a step along every zone border, showing the sky through it once both zones were drawn.
    /// </summary>
    public IReadOnlyList<Nif.NifMesh> BuildTiledMesh(int offsetX, int offsetY, int tiles,
        IReadOnlyList<TerrainNeighbour>? neighbours = null)
    {
        int n = _terrain.Width;                  // cells per side (square), e.g. 256
        if (tiles < 1 || n % tiles != 0)
            // Fall back to a single mesh if the grid doesn't divide evenly (keeps a ground either way).
            return [BuildMesh(offsetX, offsetY)];

        int cellsPerTile = n / tiles;            // 256 / 8 = 32 cells (quads) per tile
        float step = CellSize;                   // region units between adjacent cells
        var meshes = new List<Nif.NifMesh>(tiles * tiles);

        for (int tr = 0; tr < tiles; tr++)       // tile row  (cell-Y block)
        for (int tc = 0; tc < tiles; tc++)       // tile col  (cell-X block)
        {
            int cx0 = tc * cellsPerTile, cy0 = tr * cellsPerTile;
            int side = cellsPerTile + 1;          // vertices per side of this tile (shares seam cells)
            var verts = new System.Numerics.Vector3[side * side];
            var normals = new System.Numerics.Vector3[side * side];
            var uvs = new System.Numerics.Vector2[side * side];
            for (int ly = 0; ly < side; ly++)
            for (int lx = 0; lx < side; lx++)
            {
                int cx = cx0 + lx, cy = cy0 + ly;
                int i = ly * side + lx;
                // Pre-negate region Y (see summary): exporter's -Y then yields the client's +Y.
                float px = offsetX + cx * step, py = offsetY + cy * step;
                float z = cx >= n || cy >= n ? NeighbourHeight(neighbours, px, py) ?? HeightAtCell(cx, cy) : HeightAtCell(cx, cy);
                verts[i] = new System.Numerics.Vector3(px, -py, z);
                System.Numerics.Vector3 nrm = NormalAtCell(cx, cy);
                normals[i] = nrm with { Y = -nrm.Y };
                float u = lx / (float)cellsPerTile, v = ly / (float)cellsPerTile;
                uvs[i] = new System.Numerics.Vector2(FlipX ? 1 - u : u, FlipY ? 1 - v : v);
            }

            var tris = new (ushort, ushort, ushort)[cellsPerTile * cellsPerTile * 2];
            int t = 0;
            for (int ly = 0; ly < cellsPerTile; ly++)
            for (int lx = 0; lx < cellsPerTile; lx++)
            {
                ushort a = (ushort)(ly * side + lx);
                ushort b = (ushort)(ly * side + lx + 1);
                ushort c = (ushort)((ly + 1) * side + lx);
                ushort d = (ushort)((ly + 1) * side + lx + 1);
                // Faces up in the exported glTF (TerrainTests checks the file itself).
                tris[t++] = (a, c, b);
                tris[t++] = (b, c, d);
            }

            // The mesh keeps its place's name (the Atlantis layers bind by place); a flipped zone takes the mirrored tile.
            int sc = FlipX ? tiles - 1 - tc : tc, sr = FlipY ? tiles - 1 - tr : tr;
            meshes.Add(new Nif.NifMesh
            {
                Name = $"tex{tc:00}-{tr:00}",
                Vertices = verts,
                Normals = normals,
                TexCoords = uvs,
                Triangles = tris,
                TextureFile = $"tex{sc:00}-{sr:00}.dds",
            });
        }
        return meshes;
    }

    // The ground height at region point (px, py) from the neighbouring zone that contains it, at its nearest
    // heightmap cell; null when no neighbour does.
    private static float? NeighbourHeight(IReadOnlyList<TerrainNeighbour>? neighbours, float px, float py)
    {
        if (neighbours is null)
            return null;
        foreach (TerrainNeighbour nb in neighbours)
        {
            ZoneTerrain t = nb.Terrain;
            // The far edges count too: a corner shared with the neighbour's own last row is drawn at its
            // height there (its mesh repeats its last cell).
            if (px < nb.X || py < nb.Y || px > nb.X + t.RegionWidth || py > nb.Y + t.RegionHeight)
                continue;
            int cx = Math.Clamp((int)MathF.Round((px - nb.X) / t.CellSize), 0, t.Cells - 1);
            int cy = Math.Clamp((int)MathF.Round((py - nb.Y) / t.CellSize), 0, t.Cells - 1);
            return t.HeightAtCell(cx, cy);
        }
        return null;
    }

    /// <summary>
    /// The archive holding a zone's ground tiles (texRR-CC.dds): its own texNNN.mpk beside its dat archive, or, when it has
    /// none, the texMMM.mpk of the zone its SECTOR.DAT names in use_texture (a sibling zone folder). Null if neither exists.
    /// Each zone has its own tiles under the same 64 names, so they must never be looked up by name across zones.
    /// </summary>
    public static string? TileArchive(string zoneDatMpk, int? useTexture)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(zoneDatMpk))!;
        string digits = new(Path.GetFileNameWithoutExtension(zoneDatMpk).Where(char.IsDigit).ToArray());
        if (FileIn(dir, $"tex{digits}.mpk") is string own)
            return own;
        if (useTexture is not int other || Path.GetDirectoryName(dir) is not string zones)
            return null;
        string name = $"zone{other:000}";
        string? sibling = Directory.EnumerateDirectories(zones).FirstOrDefault(d => Path.GetFileName(d).Equals(name, StringComparison.OrdinalIgnoreCase));
        return sibling is null ? null : FileIn(sibling, $"tex{other:000}.mpk");

        static string? FileIn(string d, string file) => Directory.Exists(d)
            ? Directory.EnumerateFiles(d).FirstOrDefault(f => Path.GetFileName(f).Equals(file, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    /// <summary>The tile names this terrain references (<c>texXX-YY.dds</c>), for a gather step.</summary>
    public static IEnumerable<string> TileNames(int tiles)
    {
        for (int tr = 0; tr < tiles; tr++)
        for (int tc = 0; tc < tiles; tc++)
            yield return $"tex{tc:00}-{tr:00}.dds";
    }

    /// <summary>
    /// Builds the terrain as a grid mesh in region-global coordinates (the zone's offset added), so
    /// it sits in the same space as placed objects and the player. One vertex per heightmap cell,
    /// two triangles per cell quad, so it stops one cell short of the far edges (the tiled mesh doesn't).
    /// UVs span 0..1 across the zone (for a future terrain texture).
    /// Coordinates are region units; the Godot side applies the usual region→Godot scale and axis map.
    /// </summary>
    public Nif.NifMesh BuildMesh(int offsetX, int offsetY)
    {
        int n = _terrain.Width;                 // cells per side (square)
        float step = CellSize;                  // region units between adjacent cells
        var verts = new System.Numerics.Vector3[n * n];
        var uvs = new System.Numerics.Vector2[n * n];

        for (int cy = 0; cy < n; cy++)
        for (int cx = 0; cx < n; cx++)
        {
            int i = cy * n + cx;
            float x = offsetX + cx * step;
            float y = offsetY + cy * step;
            float z = HeightAtCell(cx, cy);
            verts[i] = new System.Numerics.Vector3(x, y, z);
            uvs[i] = new System.Numerics.Vector2(cx / (float)n, cy / (float)n);
        }

        // Two triangles per cell. Winding is chosen so the exporter's Z-up→Y-up flip yields an
        // upward-facing surface; the Godot side renders both sides anyway for terrain.
        var tris = new (ushort, ushort, ushort)[(n - 1) * (n - 1) * 2];
        int t = 0;
        for (int cy = 0; cy < n - 1; cy++)
        for (int cx = 0; cx < n - 1; cx++)
        {
            ushort a = (ushort)(cy * n + cx);
            ushort b = (ushort)(cy * n + cx + 1);
            ushort c = (ushort)((cy + 1) * n + cx);
            ushort d = (ushort)((cy + 1) * n + cx + 1);
            tris[t++] = (a, c, b);
            tris[t++] = (b, c, d);
        }

        return new Nif.NifMesh
        {
            Name = "terrain",
            Vertices = verts,
            Normals = null,         // the exporter/Godot can shade flat; normals optional
            TexCoords = uvs,
            Triangles = tris,
        };
    }

    // A [terrain] key as an int, or null when absent or not a number.
    private static int? Ini(IniFile ini, string key) =>
        int.TryParse(ini.Get("terrain", key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    private static byte[] ReadMember(MpkArchive mpk, string name)
    {
        if (!mpk.TryGetEntry(name, out MpkEntry entry))
            throw new MpkFormatException($"Zone archive has no member '{name}'.");
        return mpk.Extract(entry);
    }
}

/// <summary>A zone bordering another one's south or east edge: its terrain and its region offset.</summary>
public sealed record TerrainNeighbour(ZoneTerrain Terrain, int X, int Y);
