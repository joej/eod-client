// SPDX-License-Identifier: GPL-3.0-or-later
//
// Grass tufts on the outdoor ground, as the client scatters them (daoc-re RE/114, 2026-12-20, answers G1-G7; RE/65 for
// the shademap tint). Nothing of it is placed in the zone files: the client builds 1024 x 1024-unit blocks around the
// camera from three of the zone's maps (dat<NNN>.mpk):
// - grassmap.pcx: per sample, the tuft group (value / 10);
// - densemap.pcx: per sample, how many tufts (value x grassdensity / 256);
// - shademap.pcx: per sample, a tint from its palette (min(1, 0.35 + c / 255) per channel);
// and the region's grass set from zones.dat ([regionNNN] grasscsv, grassmap, grassdensity, grassalphatest): a table of
// tuft kinds (zones/textures/grass_*.csv) cut from one texture.
//
// GrassField is a zone's maps and ground heights in one file (grass.bin, written by `mpk grass`); GrassBlocks.Build
// makes one block's tufts by the rules below. Where retail's code isn't traced, the choice is marked (ours) or
// [inferred]. Retail calls rand() unseeded, so a rebuilt block looks different; ours seeds each block from its place
// (ours), so the grass stays put.

using System.Globalization;
using System.Numerics;

namespace DaocAssets.Zone;

/// <summary>One row of a grass CSV: a kind of tuft (RE/114 "The CSV").</summary>
public sealed record GrassTuft(
    int Id, int Group, int Chance, int Shape,
    int Height, int DeltaHeight, int Length, int DeltaLength, int Width, int DeltaWidth, int DeltaScale,
    float X1, float X2, float Y1, float Y2, byte R, byte G, byte B);

public static class GrassTable
{
    /// <summary>
    /// The rows of a grass CSV: two header rows, then ID, name, Group, Chance, Shape, Height, Delta Height, Length,
    /// Delta Length, Width, Delta Width, Delta Scale, x1, x2, y1, y2, R, G, B. Kept as retail keeps them: ID 1-499,
    /// Group 0-25; a blank or 0 colour is 255.
    /// </summary>
    public static List<GrassTuft> Parse(string csv)
    {
        var rows = new List<GrassTuft>();
        string[] lines = csv.Replace("\r", "").Split('\n');
        for (int n = 2; n < lines.Length; n++)
        {
            string[] f = lines[n].Split(',');
            if (f.Length < 16 || Int(f, 0) is not (>= 1 and < 500) || Int(f, 2) is not (>= 0 and <= 25))
                continue;
            rows.Add(new GrassTuft(
                Int(f, 0), Int(f, 2), Int(f, 3), Int(f, 4),
                Int(f, 5), Int(f, 6), Int(f, 7), Int(f, 8), Int(f, 9), Int(f, 10), Int(f, 11),
                Float(f, 12), Float(f, 13), Float(f, 14), Float(f, 15),
                Colour(f, 16), Colour(f, 17), Colour(f, 18)));
        }
        return rows;
    }

    private static int Int(string[] f, int i) =>
        i < f.Length && int.TryParse(f[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private static float Float(string[] f, int i) =>
        i < f.Length && float.TryParse(f[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0;

    private static byte Colour(string[] f, int i) => Int(f, i) is int v and > 0 and <= 255 ? (byte)v : (byte)255;
}

/// <summary>A region's grass set (zones.dat; RE/114 "Settings").</summary>
public sealed record GrassSet(string Csv, string Texture, int Density, int AlphaTest)
{
    /// <summary>
    /// Grass set <paramref name="set"/> (0 or 1) of a zone: its region's grasscsv / grassmap (texture) / grassdensity /
    /// grassalphatest, with suffix 1 for the second set, defaulting to grass.csv, grass.tga, 32 and 32 as retail does.
    /// </summary>
    public static GrassSet ForZone(IniFile zonesDat, int zone, int set = 0)
    {
        string section = RegionSection(zonesDat, zone), suffix = set == 0 ? "" : set.ToString(CultureInfo.InvariantCulture);
        string Key(string key, string fallback) => zonesDat.Get(section, key + suffix)?.Trim() is { Length: > 0 } v ? v : fallback;
        int Number(string key, int fallback) => int.TryParse(Key(key, ""), out int v) && v > 0 ? v : fallback;
        return new GrassSet(Key("grasscsv", "grass.csv"), Key("grassmap", "grass.tga"), Number("grassdensity", 32), Number("grassalphatest", 32));
    }

    /// <summary>
    /// How many grass sets a zone draws: grass_defs, 2 = a second set on top (grassmap1.pcx, densemap1.pcx, keys with
    /// suffix 1), else 1. RE/114 reads it as a zone key; the OpenDAoC install writes it in the region's section, so both.
    /// </summary>
    public static int Count(IniFile zonesDat, int zone)
    {
        string? v = zonesDat.Get($"zone{zone:000}", "grass_defs") ?? zonesDat.Get(RegionSection(zonesDat, zone), "grass_defs");
        return v?.Trim() == "2" ? 2 : 1;
    }

    private static string RegionSection(IniFile zonesDat, int zone) =>
        int.TryParse(zonesDat.Get($"zone{zone:000}", "region")?.Trim(), out int region) ? $"region{region:000}" : $"zone{zone:000}";

    /// <summary>The set as the zone's grass.txt ("key=value" lines).</summary>
    public string ToText() => string.Create(CultureInfo.InvariantCulture,
        $"csv={Csv}\ntexture={Texture}\ndensity={Density}\nalphatest={AlphaTest}\n");

    public static GrassSet? FromText(string text)
    {
        var d = text.Replace("\r", "").Split('\n').Select(l => l.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
        return d.TryGetValue("csv", out string? csv) && d.TryGetValue("texture", out string? tex)
            ? new GrassSet(csv, tex, d.TryGetValue("density", out string? n) && int.TryParse(n, out int dn) ? dn : 32,
                d.TryGetValue("alphatest", out string? a) && int.TryParse(a, out int at) ? at : 32)
            : null;
    }
}

/// <summary>A zone's grass maps and its ground heights (grass.bin).</summary>
public sealed class GrassField
{
    private const uint Magic = 0x31535247;   // "GRS1"

    /// <summary>Side of the grass and density maps (256 or 512 samples across the zone).</summary>
    public required int MapSize { get; init; }
    public required byte[] Kinds { get; init; }      // grassmap: group x 10
    public required byte[] Density { get; init; }    // densemap
    public required int ShadeSize { get; init; }
    public required byte[] Shade { get; init; }      // shademap's palette colour per sample: r, g, b
    /// <summary>Heightmap cells across (the terrain's), each <see cref="CellSize"/> units.</summary>
    public required int Cells { get; init; }
    public required float CellSize { get; init; }
    public required float[] Heights { get; init; }   // region Z per cell corner, row-major

    public float ZoneSize => Cells * CellSize;

    /// <summary>
    /// Set <paramref name="set"/>'s maps (grassmap.pcx / densemap.pcx, or grassmap1 / densemap1 for set 1; the shademap is
    /// shared) and the zone's terrain; null when the zone lacks one of them: retail then draws nothing for that set.
    /// </summary>
    public static GrassField? From(ZoneArchive zone, ZoneTerrain terrain, int set = 0)
    {
        string suffix = set == 0 ? "" : set.ToString(CultureInfo.InvariantCulture);
        if (zone.Read($"grassmap{suffix}.pcx") is not byte[] g || zone.Read($"densemap{suffix}.pcx") is not byte[] d || zone.Read("shademap.pcx") is not byte[] s)
            return null;
        Pcx kinds = Pcx.Read(g), dense = Pcx.Read(d), shade = Pcx.Read(s);
        if (kinds.Width != kinds.Height || dense.Width != kinds.Width || dense.Height != kinds.Height || shade.Width != shade.Height)
            throw new FormatException($"grass maps differ in size ({kinds.Width}x{kinds.Height}, {dense.Width}x{dense.Height}, {shade.Width}x{shade.Height})");
        byte[] rgb = new byte[shade.Pixels.Length * 3];
        for (int i = 0; i < shade.Pixels.Length; i++)
        {
            int c = shade.Pixels[i];
            for (int k = 0; k < 3; k++)
                rgb[i * 3 + k] = shade.Palette is { } pal ? pal[c * 3 + k] : (byte)c;
        }
        int n = terrain.Cells;
        float[] heights = new float[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                heights[y * n + x] = terrain.HeightAtCell(x, y);
        return new GrassField
        {
            MapSize = kinds.Width, Kinds = kinds.Pixels, Density = dense.Pixels, ShadeSize = shade.Width, Shade = rgb,
            Cells = n, CellSize = terrain.CellSize, Heights = heights,
        };
    }

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(Magic);
        w.Write(MapSize); w.Write(Kinds); w.Write(Density);
        w.Write(ShadeSize); w.Write(Shade);
        w.Write(Cells); w.Write(CellSize);
        foreach (float h in Heights)
            w.Write(h);
        w.Flush();
        return ms.ToArray();
    }

    public static GrassField Read(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        if (bytes.Length < 4 || r.ReadUInt32() != Magic)
            throw new FormatException("not a grass.bin");
        int map = r.ReadInt32();
        byte[] kinds = r.ReadBytes(map * map), dense = r.ReadBytes(map * map);
        int shade = r.ReadInt32();
        byte[] rgb = r.ReadBytes(shade * shade * 3);
        int cells = r.ReadInt32();
        float cellSize = r.ReadSingle();
        float[] heights = new float[cells * cells];
        for (int i = 0; i < heights.Length; i++)
            heights[i] = r.ReadSingle();
        return new GrassField
        {
            MapSize = map, Kinds = kinds, Density = dense, ShadeSize = shade, Shade = rgb, Cells = cells, CellSize = cellSize, Heights = heights,
        };
    }

    private float H(int x, int y) => Heights[Math.Clamp(y, 0, Cells - 1) * Cells + Math.Clamp(x, 0, Cells - 1)];

    /// <summary>
    /// Ground height and unit normal (Z up) at a zone-local point, as retail's grass reads the terrain (RE/114): on the
    /// height grid, split along the cell diagonal (fx + fy &lt; 1 is the first triangle), linear across the triangle.
    /// </summary>
    public (float Z, Vector3 Normal) Ground(float x, float y)
    {
        float gx = Math.Clamp(x / CellSize, 0, Cells - 1.001f), gy = Math.Clamp(y / CellSize, 0, Cells - 1.001f);
        int cx = (int)gx, cy = (int)gy;
        float fx = gx - cx, fy = gy - cy;
        float h00 = H(cx, cy), h10 = H(cx + 1, cy), h01 = H(cx, cy + 1), h11 = H(cx + 1, cy + 1);
        float z, dzdx, dzdy;
        if (fx + fy < 1)
        {
            dzdx = h10 - h00; dzdy = h01 - h00;
            z = h00 + dzdx * fx + dzdy * fy;
        }
        else
        {
            dzdx = h11 - h01; dzdy = h11 - h10;
            z = h11 - dzdx * (1 - fx) - dzdy * (1 - fy);
        }
        var normal = Vector3.Normalize(new Vector3(-dzdx / CellSize, -dzdy / CellSize, 1));
        return (z, normal);
    }
}

/// <summary>One block's tufts: positions zone-local (region units, Z up), texture UVs, colours 0-1 (display space).</summary>
public sealed class GrassMesh
{
    public List<Vector3> Positions { get; } = [];
    public List<Vector2> Uvs { get; } = [];
    public List<Vector3> Colours { get; } = [];
    public List<int> Indices { get; } = [];
    public int Tufts { get; set; }
    /// <summary>Tufts of a shape not built yet (3 and 4: layout not traced; 10-19: the grass NIFs), left out.</summary>
    public int Skipped { get; set; }
}

public static class GrassBlocks
{
    /// <summary>A block's side in region units (RE/114 "Placement").</summary>
    public const int BlockSize = 1024;

    /// <summary>
    /// Builds block (<paramref name="bx"/>, <paramref name="by"/>) of a zone (zone-local x from bx x 1024): every
    /// sample of the grass maps inside it, densemap x density / 256 tufts each, at random points of the sample's
    /// square; a tuft on ground steeper than about 57 degrees is thinned out, over 70 degrees none. The kind is a
    /// weighted pick from the sample's group; size, yaw and colour as RE/114 gives them.
    /// </summary>
    public static GrassMesh Build(GrassField field, IReadOnlyList<GrassTuft> tufts, GrassSet set, int textureWidth, int textureHeight,
        int bx, int by, int seed)
    {
        var mesh = new GrassMesh();
        var groups = tufts.GroupBy(t => t.Group).ToDictionary(g => g.Key, g => g.Take(20).ToList());
        GrassTuft? fallback = tufts.FirstOrDefault(t => t.Id == 1);
        var rand = new Random(seed);
        int Rand() => rand.Next(0, 32768);   // as the C runtime's rand(): 0..32767

        float sample = field.ZoneSize / field.MapSize;
        int perBlock = Math.Max(1, (int)(BlockSize / sample));
        int s0x = (int)(bx * BlockSize / sample), s0y = (int)(by * BlockSize / sample);
        for (int sy = s0y; sy < s0y + perBlock && sy < field.MapSize; sy++)
            for (int sx = s0x; sx < s0x + perBlock && sx < field.MapSize; sx++)
            {
                int count = field.Density[sy * field.MapSize + sx] * set.Density / 256;
                if (count <= 0)
                    continue;
                int group = field.Kinds[sy * field.MapSize + sx] / 10;
                int shadeAt = (sy * field.ShadeSize / field.MapSize) * field.ShadeSize + sx * field.ShadeSize / field.MapSize;
                var tint = new Vector3(
                    Math.Min(1, 0.35f + field.Shade[shadeAt * 3] / 255f),
                    Math.Min(1, 0.35f + field.Shade[shadeAt * 3 + 1] / 255f),
                    Math.Min(1, 0.35f + field.Shade[shadeAt * 3 + 2] / 255f));
                int step = (int)sample;
                for (int n = 0; n < count; n++)
                {
                    float x = sx * sample + Rand() % step, y = sy * sample + Rand() % step;
                    (float z, Vector3 normal) = field.Ground(x, y);
                    // The slope test: up component 0.55 or more places, 0.35 or less skips, a linear ramp between.
                    float up = normal.Z;
                    if (up <= 0.35f || (up < 0.55f && Rand() % 100 < (0.55f - up) * 500))
                        continue;
                    GrassTuft? kind = Pick(groups, group, Rand) ?? fallback;
                    if (kind is null)
                        continue;
                    if (kind.Shape is not (0 or 1 or 2))
                    {
                        mesh.Skipped++;
                        continue;
                    }
                    float h = kind.Height, l = kind.Length;
                    if (kind.DeltaScale != 0)
                    {
                        float s = 1 + Rand() % kind.DeltaScale * 0.01f;
                        h *= s;
                        l *= s;
                    }
                    else
                    {
                        if (kind.DeltaHeight != 0) h += Rand() % kind.DeltaHeight;
                        if (kind.DeltaLength != 0) l += Rand() % kind.DeltaLength;
                    }
                    float yaw = Rand() % 360 * MathF.PI / 180;
                    var colour = new Vector3(kind.R / 255f * tint.X, kind.G / 255f * tint.Y, kind.B / 255f * tint.Z);
                    AddShape(mesh, field, kind, new Vector2(x, y), z, yaw, h, l / 2, colour, textureWidth, textureHeight);
                    mesh.Tufts++;
                }
            }
        return mesh;
    }

    /// <summary>A block's seed from its place (ours: retail doesn't seed, so its grass changes when a block is rebuilt).</summary>
    public static int Seed(int zone, int bx, int by) => HashCode.Combine(zone * 7919, bx * 104729, by * 1299709) & 0x7FFFFFFF;

    // The kind: the group's Chance values summed, r = rand % sum, the first row whose running sum exceeds r.
    private static GrassTuft? Pick(Dictionary<int, List<GrassTuft>> groups, int group, Func<int> rand)
    {
        if (!groups.TryGetValue(group, out List<GrassTuft>? rows) || rows.Count == 0)
            return null;
        int sum = rows.Sum(r => r.Chance);
        if (sum <= 0)
            return rows[0];
        int r = rand() % sum, run = 0;
        foreach (GrassTuft row in rows)
        {
            run += row.Chance;
            if (run > r)
                return row;
        }
        return rows[^1];
    }

    // Shapes 0-2 (RE/114 "The shapes"): bottoms on the ground at each vertex's own point. A card's UV runs x1 -> x2
    // across and y2 (bottom) -> y1 (top), in texture pixels.
    private static void AddShape(GrassMesh m, GrassField field, GrassTuft k, Vector2 at, float groundZ, float yaw, float h, float r,
        Vector3 colour, int texW, int texH)
    {
        Vector2 Uv(float px, float py) => new(px / texW, py / texH);
        int Vertex(Vector3 p, Vector2 uv)
        {
            m.Positions.Add(p);
            m.Uvs.Add(uv);
            m.Colours.Add(colour);
            return m.Positions.Count - 1;
        }
        Vector3 OnGround(Vector2 p, float lift = 0) => new(p.X, p.Y, field.Ground(p.X, p.Y).Z + lift);
        Vector2 Dir(float a) => new(MathF.Cos(a), MathF.Sin(a));
        switch (k.Shape)
        {
            case 0:   // two upright cards crossing at 90 degrees
                foreach (float a in new[] { yaw, yaw + MathF.PI / 2 })
                {
                    Vector2 p1 = at + Dir(a) * r, p2 = at - Dir(a) * r;
                    Vector3 b1 = OnGround(p1), b2 = OnGround(p2);
                    int i0 = Vertex(b1, Uv(k.X1, k.Y2)), i1 = Vertex(b2, Uv(k.X2, k.Y2));
                    int i2 = Vertex(b2 + new Vector3(0, 0, h), Uv(k.X2, k.Y1)), i3 = Vertex(b1 + new Vector3(0, 0, h), Uv(k.X1, k.Y1));
                    m.Indices.AddRange([i0, i1, i2, i0, i2, i3]);
                }
                break;
            case 1:   // a cup: centre on the ground, the rim h above the centre's ground
            case 2:   // a mound: apex h above the centre's ground, the rim on the ground (sunk 1 unit)
            {
                Vector2 mid = new((k.X1 + k.X2) / 2, (k.Y1 + k.Y2) / 2);
                int c = Vertex(new Vector3(at.X, at.Y, groundZ + (k.Shape == 2 ? h : 0)), Uv(mid.X, mid.Y));
                // The rim's UVs: the rectangle's corners [inferred: RE/114 gives only the centre's].
                Vector2[] corners = [new(k.X1, k.Y1), new(k.X2, k.Y1), new(k.X2, k.Y2), new(k.X1, k.Y2)];
                int first = m.Positions.Count;
                for (int q = 0; q < 4; q++)
                {
                    Vector2 p = at + Dir(yaw + q * MathF.PI / 2) * r;
                    Vector3 v = k.Shape == 1 ? new Vector3(p.X, p.Y, groundZ + h) : OnGround(p, -1);
                    Vertex(v, Uv(corners[q].X, corners[q].Y));
                }
                for (int q = 0; q < 4; q++)
                    m.Indices.AddRange([c, first + q, first + (q + 1) % 4]);
                break;
            }
        }
    }
}
