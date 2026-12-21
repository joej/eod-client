// SPDX-License-Identifier: GPL-3.0-or-later
//
// Which room of a dungeon a point is in (daoc-re's dungeon note, 2026-11-10): the client casts a vertical ray against the
// rooms' hidden "Bounding" meshes, and the room whose volume it hits is the current one. The converter keeps those meshes
// as room volumes (GltfExporter.RoomVolumePrefix) and writes rooms.csv (zone.csv row → dungeon.place room). Ours: the ray
// goes down from the point, and up when nothing is below (the note gives no direction: inferred); the nearest hit wins.
// Coordinates are the caller's with Y up (Godot's).

using System.Globalization;
using System.Numerics;

namespace DaocAssets.Zone;

public sealed class DungeonRooms
{
    private readonly List<(int Room, Vector3 A, Vector3 B, Vector3 C, Vector3 Min, Vector3 Max)> _triangles = [];

    public int Count => _triangles.Count;

    /// <summary>Adds a room's volume triangles (Y up).</summary>
    public void Add(int room, IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> triangles)
    {
        foreach ((Vector3 a, Vector3 b, Vector3 c) in triangles)
            _triangles.Add((room, a, b, c, Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c))));
    }

    /// <summary>The room whose volume a vertical ray from <paramref name="p"/> hits first (down, else up), or null.</summary>
    public int? RoomAt(Vector3 p)
    {
        (int Room, float Distance)? below = null, above = null;
        foreach (var t in _triangles)
        {
            if (p.X < t.Min.X || p.X > t.Max.X || p.Z < t.Min.Z || p.Z > t.Max.Z)
                continue;
            if (HeightAt(t.A, t.B, t.C, p.X, p.Z) is not float y)
                continue;
            float d = p.Y - y;
            if (d >= 0 && (below is null || d < below.Value.Distance))
                below = (t.Room, d);
            else if (d < 0 && (above is null || -d < above.Value.Distance))
                above = (t.Room, -d);
        }
        return below?.Room ?? above?.Room;
    }

    // Where the vertical line through (x, z) crosses the triangle's plane, when it passes inside the triangle.
    private static float? HeightAt(Vector3 a, Vector3 b, Vector3 c, float x, float z)
    {
        float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
        if (MathF.Abs(det) < 1e-9f)
            return null;   // a vertical triangle: the line runs along it
        float u = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / det;
        float v = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / det;
        float w = 1 - u - v;
        const float Edge = -1e-5f;
        return u < Edge || v < Edge || w < Edge ? null : u * a.Y + v * b.Y + w * c.Y;
    }

    /// <summary>rooms.csv ("row,room"): each zone.csv row's room.</summary>
    public static Dictionary<int, int> ReadCsv(string csv)
    {
        var rows = new Dictionary<int, int>();
        foreach (string line in csv.Split('\n').Skip(1))
        {
            string[] f = line.Trim().Split(',');
            if (f.Length >= 2 && int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int row)
                && int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int room))
                rows[row] = room;
        }
        return rows;
    }
}
