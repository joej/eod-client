// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;
using DaocAssets.Zone;
using Xunit;

namespace DaocAssets.Tests;

public class DungeonRoomTests
{
    // A room's volume as a flat square floor at height y, x and z from lo to hi.
    private static (Vector3, Vector3, Vector3)[] Floor(float lo, float hi, float y) =>
    [
        (new(lo, y, lo), new(hi, y, lo), new(hi, y, hi)),
        (new(lo, y, lo), new(hi, y, hi), new(lo, y, hi)),
    ];

    [Fact]
    public void APointIsInTheRoomTheVerticalRayHitsFirst()
    {
        var rooms = new DungeonRooms();
        rooms.Add(3, Floor(0, 10, 0));     // a lower room
        rooms.Add(7, Floor(0, 10, 20));    // a room stacked above it
        rooms.Add(9, Floor(20, 30, 0));    // a room beside them
        Assert.Equal(3, rooms.RoomAt(new Vector3(5, 5, 5)));     // down: the lower floor
        Assert.Equal(7, rooms.RoomAt(new Vector3(5, 25, 5)));    // down: the upper floor first
        Assert.Equal(3, rooms.RoomAt(new Vector3(5, -2, 5)));    // nothing below: up, the nearest
        Assert.Equal(9, rooms.RoomAt(new Vector3(25, 1, 25)));
        Assert.Null(rooms.RoomAt(new Vector3(15, 1, 15)));       // between the rooms: none
    }

    [Fact]
    public void RoomsCsvAndWaterNamesGiveRooms()
    {
        Assert.Equal(new Dictionary<int, int> { [0] = 0, [1] = 2 }, DungeonRooms.ReadCsv("row,room\n0,0\n1,2\n"));
        Assert.Equal([53, 54, 55], DungeonWater.RoomsOf("plane 0 rooms 53 54 55"));
        Assert.Empty(DungeonWater.RoomsOf("plane 4"));
    }
}
