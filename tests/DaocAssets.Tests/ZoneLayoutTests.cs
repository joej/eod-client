// SPDX-License-Identifier: GPL-3.0-or-later

using DaocAssets.Zone;

namespace DaocAssets.Tests;

/// <summary>
/// Zone layout parsing: join fixtures.csv to nifs.csv by NIF index, apply the zone's region offset
/// to each position, and carry angle/scale. Uses small in-test CSV text (the real files are the
/// same shape, verified by hand against Camelot Hills).
/// </summary>
public sealed class ZoneLayoutTests
{
    private const string Nifs =
        "Grid Nifs,,,Ambient,Merlin Data\n" +
        "NIF,Textual Name,Filename,Only,Shadow\n" +
        "407,Keep,keep.nif,0,0\n" +
        "403,Pine,bpinea.nif,1,1\n";

    private const string Fixtures =
        "Fixtures,,,,,,,\n" +
        "ID,NIF #,Textual Name,X,Y,Z,A,Scale\n" +
        "1,407,Keep,25344,47104,2880,90,100\n" +
        "2,403,Pine,1000,2000,300,0,50\n" +
        "3,999,Unknown,5,5,5,0,100\n";   // NIF index not in nifs.csv -> skipped

    [Fact]
    public void JoinsFixturesToModelsAndAppliesOffset()
    {
        // Camelot Hills offset: 67 * 8192, 59 * 8192.
        ZoneLayout layout = ZoneLayout.Parse(Nifs, Fixtures, 67 * 8192, 59 * 8192);

        Assert.Equal(2, layout.Fixtures.Count); // the unknown-NIF row is dropped

        ZoneFixture keep = layout.Fixtures[0];
        Assert.Equal("keep.nif", keep.NifName);
        Assert.Equal("Keep", keep.Label);
        Assert.Equal(25344 + 67 * 8192, keep.X);   // 574208 — matches the verified region-global value
        Assert.Equal(47104 + 59 * 8192, keep.Y);   // 530432
        Assert.Equal(2880f, keep.Z);
        Assert.Equal(90, keep.AngleDeg);
        Assert.Equal(1f, keep.Scale);              // 100% -> 1.0
    }

    [Fact]
    public void UniqueIdComesFromColumn14()
    {
        // Rows as in Camelot Hills' fixtures.csv: Cotswold's tavern (ID 5, Unique Id 5) and a bind stone whose Unique Id
        // differs from its ID; a short row has none.
        const string rows = "Fixtures,,,,,,,\n" +
            "ID,NIF #,Textual Name,X,Y,Z,A,Scale,Collide,Radius,Animate,Ground,Flip,Cave, Unique Id\n" +
            "5,407,Tavern,10529,27545,2360,180,100,1,0,0,0,0,0,5\n" +
            "1494,407,Bindstone,11545,28287,0,315,100,1,0,0,0,0,0,1511\n" +
            "7,407,Short,1,1,1,0,100\n";
        ZoneLayout layout = ZoneLayout.Parse(Nifs, rows, 0, 0);
        Assert.Equal(new[] { 5, 1511, -1 }, layout.Fixtures.Select(f => f.UniqueId));
        Assert.Equal(501u, DungeonDoors.Id(0, layout.Fixtures[0].UniqueId, "door001"));   // retail's click on the tavern door
    }

    [Fact]
    public void ScaleIsPerCentConvertedToRatio()
    {
        ZoneLayout layout = ZoneLayout.Parse(Nifs, Fixtures, 0, 0);
        Assert.Equal(0.5f, layout.Fixtures[1].Scale); // 50 -> 0.5
    }

    [Fact]
    public void ModelsListsDistinctReferencedFiles()
    {
        ZoneLayout layout = ZoneLayout.Parse(Nifs, Fixtures, 0, 0);
        Assert.Equal(new[] { "keep.nif", "bpinea.nif" }, layout.Models);
    }

    [Fact]
    public void SkipsHeaderAndMalformedRows()
    {
        // Only the two well-formed data rows survive; headers and the bad-index row do not.
        ZoneLayout layout = ZoneLayout.Parse(Nifs, Fixtures, 0, 0);
        Assert.All(layout.Fixtures, f => Assert.False(string.IsNullOrEmpty(f.NifName)));
        Assert.DoesNotContain(layout.Fixtures, f => f.Label == "Unknown");
    }

    [Fact]
    public void ACitysPiecesGoToTheCityOriginTurnedHalfway()
    {
        // city.csv: a count line, then "index,piece.nif" rows; no positions. The city's pieces are laid
        // out in city coordinates and placed together at region (32000, 32000, 8000), turned 180°: the
        // placement under which each capital's streets hold where the server stands its NPCs.
        ZoneLayout city = ZoneLayout.ParseCity("40,\n1,cam01.nif\n2,cam02.nif\n\n", 8192, 8192);
        Assert.Equal(["cam01.nif", "cam02.nif"], city.Fixtures.Select(f => f.NifName));
        Assert.All(city.Fixtures, f => Assert.Equal((32000f, 32000f, 8000f, 180, 1f, false),
            (f.X, f.Y, f.Z, f.AngleDeg, f.Scale, f.OnGround)));
        // The zone's own placement rules leave a city piece where it is (not at the zone origin, Z set).
        Assert.Equal(8000f, ZoneExport.PlacementZ(city.Fixtures[0], 8192, 8192, (_, _) => 123f));
    }

    [Fact]
    public void ACitysLandingSpotIsTheMiddleOfItsFirstGateJustAboveTheFloor()
    {
        // Camelot's ZONEJUMP.csv: id, target, x1, y1, x2, y2, z1 (floor), z2 (top), zone.
        string gates = "1,CamHills,24438,24220,24438,24369,8000,8160,5\n2,CamHills,24438,24369,24438,24220,8000,8160,5\n";
        Assert.Equal((32630f, 32486.5f, 8040f), ZoneExport.CityLanding(gates, 8192, 8192));
        Assert.Null(ZoneExport.CityLanding("not,a,gate\n", 8192, 8192));
    }

    [Fact]
    public void ACitysLandingStepsOffTheGateTowardTheInside()
    {
        // On the gate line any step zoned out (Camelot, 2026-12-02): 200 units in, toward the city's origin (west here),
        // whichever way the doorway's ends are listed.
        string gates = "1,CamHills,24438,24220,24438,24369,8000,8160,5\n";
        string reversed = "1,CamHills,24438,24369,24438,24220,8000,8160,5\n";
        foreach (string g in new[] { gates, reversed })
            Assert.Equal((32430f, 32486.5f, 8040f), ZoneExport.CityLanding(g, 8192, 8192, (32000f, 32000f)));
    }

    [Fact]
    public void PiecesAtTheZoneOriginKeepTheirHeightOthersAtZeroStandOnTheGround()
    {
        // Zone offset (8192, 16384); the ground is 500 everywhere. Cothrom Gorge's cliff pieces are
        // stored at the zone's origin with Z = 0: they are modelled in zone coordinates. Treated like a
        // Z = 0 tree they were lifted onto the ground at the zone's corner and floated in the air.
        static float Ground(float x, float y) => 500f;
        var flagged = new ZoneFixture("keep.nif", "keep", 9000, 17000, 1234, 0, 1, OnGround: true);
        var zeroTree = new ZoneFixture("tree.nif", "tree", 9000, 17000, 0, 0, 1);
        var placed = new ZoneFixture("bridge.nif", "bridge", 9000, 17000, 777, 0, 1);
        var originPiece = new ZoneFixture("cothpiece1.nif", "cothpiece1", 8192, 16384, 0, 0, 1);

        Assert.Equal(500f, ZoneExport.PlacementZ(flagged, 8192, 16384, Ground));
        Assert.Equal(500f, ZoneExport.PlacementZ(zeroTree, 8192, 16384, Ground));
        Assert.Equal(777f, ZoneExport.PlacementZ(placed, 8192, 16384, Ground));
        Assert.Equal(0f, ZoneExport.PlacementZ(originPiece, 8192, 16384, Ground));
        Assert.Equal(0f, ZoneExport.PlacementZ(zeroTree, 8192, 16384, null));   // no terrain: as stored
    }

    [Fact]
    public void ReadsTheOnGroundColumn()
    {
        // The real header: ..., Scale, Collide, Collide Radius, Animate, On Ground, Flip, Cave, Unique Id.
        const string fixtures =
            "Fixtures,,,,,,,,NIF,Collide,,On.\n" +
            "ID,NIF #,Textual Name,X,Y,Z,A,Scale,Collide,Radius,Animate,Ground,Flip,Cave, Unique Id\n" +
            "1,407,Keep,25344,47104,2880,0,100,5120,0,0,1,0,0,1\n" +
            "2,403,Pine,1000,2000,0,0,90,0,8,0,1,0,0,2\n" +
            "3,403,Pine,1000,2000,700,0,90,0,8,0,0,0,0,3\n";
        ZoneLayout layout = ZoneLayout.Parse(Nifs, fixtures, 0, 0);
        Assert.Equal([true, true, false], layout.Fixtures.Select(f => f.OnGround));
        // Short rows (no such column) are not on the ground.
        Assert.All(ZoneLayout.Parse(Nifs, Fixtures, 0, 0).Fixtures, f => Assert.False(f.OnGround));
    }
}
