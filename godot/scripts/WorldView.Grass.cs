// SPDX-License-Identifier: GPL-3.0-or-later
//
// Grass tufts on the outdoor ground (daoc-re RE/114; DaocAssets.Zone.Grass builds them): as the client does, a 5 x 5
// ring of 1024-unit blocks around the camera, at most one missing block built per frame, nearest first, and blocks
// outside the ring dropped. No fade at the ring's edge (retail has none; the fog hides it). Drawn as the zone's other
// cut-outs: alpha test at the region's grassalphatest, both sides, the tuft colour as the vertex colour, lit by the
// ambient and sun (ClassicLighting: Classic's vertex light, or Godot's with Modern). Retail also blends the cards; ours
// stay cut-outs, as the trees do. --no-grass turns them off for a run.

using System.Collections.Generic;
using System.Linq;
using DaocAssets.Zone;
using DaocProtocol.World;
using Godot;
using FileAccess = Godot.FileAccess;

namespace EodClient;

public partial class WorldView
{
    private sealed class GrassZone
    {
        public required Zone Zone;
        public required int SetIndex;   // 0, or 1 for a zone's second set (grass_defs = 2)
        public required GrassField Field;
        public required GrassSet Set;
        public required List<GrassTuft> Tufts;
        public required Material Material;
        public required int TextureWidth, TextureHeight;
        public required Node3D Root;
        public readonly Dictionary<(int X, int Y), MeshInstance3D> Blocks = new();
    }

    private const int GrassRing = 2;   // blocks each side of the camera's (5 x 5)
    private readonly Dictionary<(ushort Zone, int Set), GrassZone> _grass = new();
    private readonly Dictionary<string, (Texture2D Texture, int W, int H)> _grassTextures = new();
    private bool _grassOff;

    // Called as a zone joins the view: its grass sets (one, or two drawn on top of each other), when the converter wrote
    // them (outdoor zones with grass maps).
    private void AddGrass(ZoneParts parts)
    {
        if (_grassOff || parts.Dir.Length == 0 || string.IsNullOrEmpty(_libraryPath)
            || Zones.All.FirstOrDefault(z => z.Id == parts.Id) is not Zone zone)
            return;
        for (int n = 0; n < 2; n++)
        {
            string bin = parts.Dir.PathJoin(n == 0 ? "grass.bin" : $"grass{n}.bin"), txt = parts.Dir.PathJoin(n == 0 ? "grass.txt" : $"grass{n}.txt");
            if (!FileAccess.FileExists(bin) || !FileAccess.FileExists(txt) || GrassSet.FromText(TextFiles.Read(txt)) is not GrassSet set)
                continue;
            string dir = _libraryPath.PathJoin("grass");
            string csv = dir.PathJoin(set.Csv), tex = dir.PathJoin(set.Texture);
            if (!FileAccess.FileExists(csv) || GrassTexture(tex) is not var (texture, w, h))
                continue;
            var material = new StandardMaterial3D
            {
                ResourceName = "grass", AlbedoTexture = texture, VertexColorUseAsAlbedo = true, VertexColorIsSrgb = true,
                Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor, AlphaScissorThreshold = set.AlphaTest / 255f,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled, TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
            };
            var root = new Node3D { Name = n == 0 ? "Grass" : $"Grass{n}" };
            parts.Root.AddChild(root);
            _grass[(parts.Id, n)] = new GrassZone
            {
                Zone = zone, SetIndex = n, Field = GrassField.Read(FileAccess.GetFileAsBytes(bin)), Set = set,
                Tufts = GrassTable.Parse(TextFiles.Read(csv)), Material = ClassicLighting.Wrap(material)!,
                TextureWidth = w, TextureHeight = h, Root = root,
            };
        }
    }

    private void DropGrass(ushort zone)   // its blocks go with the zone's root
    {
        _grass.Remove((zone, 0));
        _grass.Remove((zone, 1));
    }

    private (Texture2D, int, int)? GrassTexture(string path)
    {
        if (_grassTextures.TryGetValue(path, out var made))
            return made;
        if (!FileAccess.FileExists(path))
            return null;
        var img = new Image();
        if (img.LoadDdsFromBuffer(FileAccess.GetFileAsBytes(path)) != Error.Ok && img.LoadTgaFromBuffer(FileAccess.GetFileAsBytes(path)) != Error.Ok)
            return null;
        int w = img.GetWidth(), h = img.GetHeight();
        if (img.IsCompressed())
            img.Decompress();
        if (!img.HasMipmaps())
            img.GenerateMipmaps();
        var entry = ((Texture2D)ImageTexture.CreateFromImage(img), w, h);
        _grassTextures[path] = entry;
        return entry;
    }

    // Each frame: the blocks around the camera wanted, the nearest missing one built, those outside the ring dropped.
    private void UpdateGrass()
    {
        if (_grass.Count == 0)
            return;
        (float cx, float cy, _) = ToRegion(_camera.GlobalPosition);
        int bx = Mathf.FloorToInt(cx / GrassBlocks.BlockSize), by = Mathf.FloorToInt(cy / GrassBlocks.BlockSize);
        (GrassZone Zone, int X, int Y)? next = null;
        int nearest = int.MaxValue;
        foreach (GrassZone g in _grass.Values)
        {
            int zx = g.Zone.X / GrassBlocks.BlockSize, zy = g.Zone.Y / GrassBlocks.BlockSize;
            int zw = g.Zone.Width / GrassBlocks.BlockSize, zh = g.Zone.Height / GrassBlocks.BlockSize;
            foreach ((int X, int Y) key in g.Blocks.Keys.ToList())
                if (System.Math.Abs(zx + key.X - bx) > GrassRing || System.Math.Abs(zy + key.Y - by) > GrassRing)
                {
                    g.Blocks.Remove(key, out MeshInstance3D? gone);
                    gone?.QueueFree();
                }
            for (int dy = -GrassRing; dy <= GrassRing; dy++)
                for (int dx = -GrassRing; dx <= GrassRing; dx++)
                {
                    int lx = bx + dx - zx, ly = by + dy - zy, d = dx * dx + dy * dy;
                    if (lx < 0 || ly < 0 || lx >= zw || ly >= zh || g.Blocks.ContainsKey((lx, ly)) || d >= nearest)
                        continue;
                    (next, nearest) = ((g, lx, ly), d);
                }
        }
        if (next is var (zoneGrass, x, y))
            zoneGrass.Blocks[(x, y)] = BuildGrassBlock(zoneGrass, x, y);
    }

    private static MeshInstance3D BuildGrassBlock(GrassZone g, int x, int y)
    {
        GrassMesh m = GrassBlocks.Build(g.Field, g.Tufts, g.Set, g.TextureWidth, g.TextureHeight, x, y, GrassBlocks.Seed(g.Zone.Id + g.SetIndex * 1000, x, y));
        var mi = new MeshInstance3D { Name = $"block_{x}_{y}", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        if (m.Indices.Count > 0)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = m.Positions.Select(p => ToGodot(g.Zone.X + p.X, g.Zone.Y + p.Y, p.Z)).ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = Enumerable.Repeat(Vector3.Up, m.Positions.Count).ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = m.Uvs.Select(u => new Vector2(u.X, u.Y)).ToArray();
            arrays[(int)Mesh.ArrayType.Color] = m.Colours.Select(c => new Color(c.X, c.Y, c.Z)).ToArray();
            arrays[(int)Mesh.ArrayType.Index] = m.Indices.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            mesh.SurfaceSetMaterial(0, g.Material);
            mi.Mesh = mesh;
        }
        g.Root.AddChild(mi);
        return mi;
    }
}
