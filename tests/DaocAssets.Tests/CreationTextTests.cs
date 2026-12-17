// SPDX-License-Identifier: GPL-3.0-or-later

using DaocAssets.Library;

namespace DaocAssets.Tests;

public class CreationTextTests
{
    // The layout of the install's files, with our own words.
    private const string Summary =
        "[BRIT-FIGH]\r\nBriton Fighter\r\n\r\nFirst line.\r\nSecond line.\r\n\r\n[NORS-WARR]\r\nNorse Viking\r\n\r\nAxes.\r\n";

    [Fact]
    public void TitledSectionsKeepTheirBodyWithoutTheTitle()
    {
        CreationText text = CreationText.Parse(Summary, titled: true);
        Assert.Equal(2, text.Count);
        Assert.Equal("First line.\nSecond line.", text.Body("BRIT-FIGH"));
        Assert.Equal("Axes.", text.Body("nors-warr"));
        Assert.Null(text.Body("CELT-ARMS"));
    }

    [Fact]
    public void UntitledSectionsAreAllBody()
    {
        CreationText text = CreationText.Parse("[ALBION]\nThe land of Arthur.\n\n[MIDGARD]\nSnow.", titled: false);
        Assert.Equal("The land of Arthur.", text.Body("ALBION"));
        Assert.Equal("Snow.", text.Body("MIDGARD"));
    }

    [Theory]
    [InlineData(1, 14, "BRIT-FIGH")]
    [InlineData(11, 54, "ELF-STEA")]
    [InlineData(16, 18, "HALF-MAGE")]
    [InlineData(5, 38, "NORS-NROG")]
    [InlineData(1, 17, "BRIT-ROGU")]
    [InlineData(4, 20, "SARE-ARAW")]
    public void KeysFollowTheInstallsNaming(byte race, byte baseClass, string key) =>
        Assert.Equal(key, CreationText.SummaryKey(race, baseClass));

    [Fact]
    public void AClassOrRaceWithoutACodeHasNoKey()
    {
        Assert.Null(CreationText.SummaryKey(1, 2));
        Assert.Null(CreationText.SummaryKey(19, 14));
    }
}
