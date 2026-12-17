// SPDX-License-Identifier: GPL-3.0-or-later

using DaocAssets.Library;

namespace DaocAssets.Tests;

public sealed class StageTests
{
    private const string Albion = """
        # the retail Albion scene
        scene   charscreenalb
        realm   albion
        camera  full  10 -400 120  180 -5          # default fov
        camera  face  10 -80 150   180 0  35
        orbit   -60 60 0.6 1.4
        figure  10 0 0  0  idle
        light   rim 1 0.9 0.8 0.5 45 -30
        sound   wind.wav 0.4
        look    none
        """;

    [Fact]
    public void EveryDirectiveIsRead()
    {
        Stage s = Stage.Parse("retail-albion", Albion);

        Assert.Empty(s.Errors);
        Assert.Empty(s.Unknown);
        Assert.Equal("charscreenalb", s.Scene);
        Assert.True(s.Serves("Albion"));
        Assert.False(s.Serves("midgard"));
        Assert.Equal(new StagePose(10, -400, 120, 180, -5, Stage.DefaultFov), s.Camera("full"));
        Assert.Equal(new StagePose(10, -80, 150, 180, 0, 35), s.Camera("face"));
        Assert.Null(s.Camera("town"));
        Assert.Equal(new StageOrbit(-60, 60, 0.6f, 1.4f), s.Orbit);
        Assert.Equal(new StageFigure(10, 0, 0, 0, "idle"), s.Figure);
        Assert.Equal([new StageLight("rim", 1, 0.9f, 0.8f, 0.5f, 45, -30)], s.Lights);
        Assert.Equal([new StageSound("wind.wav", 0.4f)], s.Sounds);
        Assert.Equal("none", s.Look);
    }

    [Fact]
    public void UnknownDirectivesAreKeptNotFatal()
    {
        Stage s = Stage.Parse("future", "scene x\nrealm midgard\ntown jordheim\nweather snow\n");

        Assert.Empty(s.Errors);
        Assert.Equal(["future:3: town", "future:4: weather"], s.Unknown);
    }

    [Fact]
    public void BadValuesAreErrorsWithTheirLine()
    {
        Stage s = Stage.Parse("bad", "realm atlantis\ncamera full 1 2 x 4 5\nfigure 1 2\nsound a loud\n");

        Assert.Equal(
            ["bad:1: unknown realm 'atlantis'", "bad:2: camera: 'x' is not a number", "bad:3: figure needs 4 numbers",
             "bad:4: sound: 'loud' is not a number", "bad: no scene"],
            s.Errors);
        Assert.Null(s.Figure);
    }

    [Fact]
    public void ALaterSourceReplacesAStageOfTheSameNameAndBrokenStagesAreNotOffered()
    {
        var set = new StageSet();
        set.Add("retail-albion.stage", Albion);
        set.Add("Retail-Albion.stage", "scene packs/mine/tor\nrealm albion\n");   // an override, any case
        set.Add("broken.stage", "realm albion\n");                                 // no scene
        set.Add("retail-midgard.stage", "scene charscreenmid\nrealm midgard\n");

        Assert.Equal(["packs/mine/tor"], set.For("albion").Select(s => s.Scene));
        Assert.Equal(["charscreenmid"], set.For("midgard").Select(s => s.Scene));
        Assert.Empty(set.For("hibernia"));
    }

    [Fact]
    public void FoldersAddTheirStageFilesOnlyAndAMissingFolderIsNothing()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.stage"), "scene a\nrealm hibernia\n");
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "scene b\nrealm hibernia\n");
            var set = new StageSet();
            set.AddFolder(dir);
            set.AddFolder(Path.Combine(dir, "missing"));

            Assert.Equal(["a"], set.All.Select(s => s.Name));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("eodcollide_Editable Mesh", true)]      // the stage's floor pad
    [InlineData("eodcollide_climb_ladder01", true)]
    [InlineData("eodcollide_sclimb_wall", true)]
    [InlineData("terrain", false)]
    [InlineData("collide", false)]
    [InlineData("Body1:0", false)]
    public void CollisionAndClimbVolumesAreRecognisedByName(string node, bool volume) =>
        Assert.Equal(volume, DaocAssets.Nif.GltfExporter.IsVolume(node));
}
