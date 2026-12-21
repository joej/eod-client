// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: which dungeon room the player is in (DaocAssets.Zone.DungeonRooms: a vertical ray against the rooms' Bounding
// volumes, daoc-re's dungeon note), and what follows from it: only the current room's water planes are shown, as retail
// shows them (dungeon.water.csv names each plane's rooms). Outside every room volume (a gap between them, or a room whose
// piece has no Bounding node) every plane is shown (ours). Swimming is unaffected: every plane's surface stays in the
// water check. Checked four times a second.

using Godot;

namespace EodClient;

public partial class WorldView
{
    private double _roomCheckAt;

    // rooms.csv rows → the placed room models, remembered until they are in the tree (their transforms are known then).
    private static void TagRooms(ZoneParts parts, Node3D?[] placedRows)
    {
        string csv = parts.Dir.Length == 0 ? "" : parts.Dir.PathJoin("rooms.csv");
        if (csv.Length == 0 || !Godot.FileAccess.FileExists(csv))
            return;
        foreach ((int row, int room) in DaocAssets.Zone.DungeonRooms.ReadCsv(TextFiles.Read(csv)))
            if (row >= 0 && row < placedRows.Length && placedRows[row] is Node3D model && model.HasMeta(ModelTexturing.RoomFacesMeta))
                parts.RoomModels.Add((room, model));
    }

    private void UpdateDungeonRooms()
    {
        if (_seconds < _roomCheckAt || _body is null)
            return;
        _roomCheckAt = _seconds + 0.25;
        Vector3 p = _body.GlobalPosition + Vector3.Up * (1 * RegionMetresPerUnit);
        foreach (ZoneParts z in _zones.Values)
        {
            if (z.WaterRooms.Count == 0 || z.RoomModels.Count == 0)
                continue;
            if (z.Rooms is null)
            {
                if (!z.RoomModels.TrueForAll(r => IsInstanceValid(r.Model) && r.Model.IsInsideTree()))
                    continue;
                z.Rooms = BuildRooms(z);
            }
            int? room = z.Rooms.RoomAt(new System.Numerics.Vector3(p.X, p.Y, p.Z));
            if (room == z.CurrentRoom)
                continue;
            z.CurrentRoom = room;
            Log.Print($"[world] zone {z.Id}: room {(room is int r0 ? r0.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none")}");
            foreach ((MeshInstance3D plane, int[] rooms) in z.WaterRooms)
                if (IsInstanceValid(plane))
                    plane.Visible = room is not int r || System.Array.IndexOf(rooms, r) >= 0;
        }
    }

    private static DaocAssets.Zone.DungeonRooms BuildRooms(ZoneParts z)
    {
        var rooms = new DaocAssets.Zone.DungeonRooms();
        foreach ((int room, Node3D model) in z.RoomModels)
        {
            Vector3[] faces = model.GetMeta(ModelTexturing.RoomFacesMeta).AsVector3Array();
            Transform3D t = model.GlobalTransform;
            var triangles = new System.Collections.Generic.List<(System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3)>();
            for (int i = 0; i + 2 < faces.Length; i += 3)
                triangles.Add((N(t * faces[i]), N(t * faces[i + 1]), N(t * faces[i + 2])));
            rooms.Add(room, triangles);
        }
        return rooms;

        static System.Numerics.Vector3 N(Vector3 v) => new(v.X, v.Y, v.Z);
    }
}
