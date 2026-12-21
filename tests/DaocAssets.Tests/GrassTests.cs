// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using DaocAssets.Zone;
using Xunit;

namespace DaocAssets.Tests;

public class GrassTests
{
    private const string Csv = ",,0,1,2\nID,name,Group,Chance,Shape,Height,Delta Height,Length,Delta Length,Width,Delta Width,Delta Scale,x1,x2,y1,y2,R,G,B,\n" +
        "1,clump,0,30,0,15,0,12,0,3,0,0,0,62,0,87,,,,\n" +
        "2,cup,0,10,1,10,5,8,0,0,0,0,63,147,0,87,200,0,100,\n" +
        "3,nif,1,10,13,10,0,8,0,0,0,0,0,10,0,10,,,,\n" +
        "500,too high,0,10,0,1,0,1,0,0,0,0,0,1,0,1,,,,\n" +
        "4,bad group,26,10,0,1,0,1,0,0,0,0,0,1,0,1,,,,\n";

    [Fact]
    public void TableKeepsRetailsRowsAndColours()
    {
        var rows = GrassTable.Parse(Csv);
        Assert.Equal([1, 2, 3], rows.Select(r => r.Id));
        Assert.Equal((byte)255, rows[0].R);           // blank = 255
        Assert.Equal((byte)255, rows[1].G);           // 0 = 255
        Assert.Equal((byte)200, rows[1].R);
        Assert.Equal(62f, rows[0].X2);
    }

    private static GrassField Flat(byte dense, byte kind, float tilt = 0)
    {
        const int map = 256, cells = 256;
        var heights = new float[cells * cells];
        for (int y = 0; y < cells; y++)
            for (int x = 0; x < cells; x++)
                heights[y * cells + x] = x * 256 * tilt;
        return new GrassField
        {
            MapSize = map, Kinds = Enumerable.Repeat(kind, map * map).ToArray(), Density = Enumerable.Repeat(dense, map * map).ToArray(),
            ShadeSize = map, Shade = Enumerable.Repeat((byte)255, map * map * 3).ToArray(), Cells = cells, CellSize = 256, Heights = heights,
        };
    }

    private static readonly GrassSet Set = new("g.csv", "g.dds", 32, 32);

    [Fact]
    public void CountIsDensityTimesGrassDensityOver256PerSample()
    {
        // densemap 80 x 32 / 256 = 10 per sample; a block holds 4 x 4 samples of 256 units.
        var mesh = GrassBlocks.Build(Flat(80, 0), GrassTable.Parse(Csv), Set, 256, 128, 3, 4, 1);
        Assert.Equal(160, mesh.Tufts + mesh.Skipped);
        Assert.Equal(0, mesh.Skipped);
        Assert.All(mesh.Positions, p => Assert.InRange(p.X, 3 * 1024 - 300, 4 * 1024 + 300));
    }

    [Fact]
    public void NifShapesAreLeftOutAndCounted()
    {
        var mesh = GrassBlocks.Build(Flat(80, 10), GrassTable.Parse(Csv), Set, 256, 128, 0, 0, 1);   // group 1: only the NIF row
        Assert.Equal(0, mesh.Tufts);
        Assert.Equal(160, mesh.Skipped);
    }

    [Fact]
    public void SteepGroundHasNoGrass()
    {
        // tilt 2: rise 2 per unit, up component 1/sqrt(5) = 0.45: thinned; tilt 3: 0.32: none.
        Assert.Equal(0, GrassBlocks.Build(Flat(80, 0, 3), GrassTable.Parse(Csv), Set, 256, 128, 1, 1, 1).Tufts);
        int thinned = GrassBlocks.Build(Flat(80, 0, 2), GrassTable.Parse(Csv), Set, 256, 128, 1, 1, 1).Tufts;
        Assert.InRange(thinned, 1, 159);
    }

    [Fact]
    public void ABlockIsTheSameEachTimeItIsBuilt()
    {
        var a = GrassBlocks.Build(Flat(80, 0), GrassTable.Parse(Csv), Set, 256, 128, 2, 2, GrassBlocks.Seed(9, 2, 2));
        var b = GrassBlocks.Build(Flat(80, 0), GrassTable.Parse(Csv), Set, 256, 128, 2, 2, GrassBlocks.Seed(9, 2, 2));
        Assert.Equal(a.Positions, b.Positions);
    }

    [Fact]
    public void FieldRoundTripsThroughItsFile()
    {
        GrassField f = Flat(7, 20, 0.5f);
        GrassField g = GrassField.Read(f.ToBytes());
        Assert.Equal(f.Density, g.Density);
        Assert.Equal(f.Heights, g.Heights);
        Assert.Equal(f.Ground(1000, 300).Z, g.Ground(1000, 300).Z);
    }

    [Fact]
    public void ASecondSetReadsTheKeysWithSuffixOne()
    {
        var ini = IniFile.Parse("[zone087]\nregion=73\n[region073]\ngrass_defs=2\ngrasscsv=grass_toa.csv\ngrasscsv1=grass_toa1.csv\n" +
            "grassmap1=grass_toa1.dds\n[zone001]\nregion=1\n[region001]\n[zone002]\nregion=1\ngrass_defs=2\n");
        Assert.Equal(2, GrassSet.Count(ini, 87));    // in the region's section (the OpenDAoC install)
        Assert.Equal(2, GrassSet.Count(ini, 2));     // in the zone's (RE/114)
        Assert.Equal(1, GrassSet.Count(ini, 1));
        Assert.Equal("grass_toa.csv", GrassSet.ForZone(ini, 87).Csv);
        Assert.Equal(new GrassSet("grass_toa1.csv", "grass_toa1.dds", 32, 32), GrassSet.ForZone(ini, 87, 1));
    }

    [Fact]
    public void ZonesDatGivesTheRegionsSetWithRetailsDefaults()
    {
        var ini = IniFile.Parse("[zone009]\nregion=1\n[region001]\ngrasscsv=grass_alb.csv\ngrassmap=grass_alb.dds\nGRASSDENSITY=28\n");
        Assert.Equal(new GrassSet("grass_alb.csv", "grass_alb.dds", 28, 32), GrassSet.ForZone(ini, 9));
        Assert.Equal(new GrassSet("grass.csv", "grass.tga", 32, 32), GrassSet.ForZone(IniFile.Parse("[zone001]\nregion=5\n"), 1));
    }
}
