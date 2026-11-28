// SPDX-License-Identifier: GPL-3.0-or-later

using DaocAssets.Figures;

namespace DaocAssets.Tests;

/// <summary>emotes.csv: rows shaped like the install's (two header lines, then id, description, anims.csv slot, spell).</summary>
public sealed class EmotesTests
{
    private const string Csv = "ID,Description,column,Spell\r\ndata,data,data,Overlay\r\n1,beckon,53,0\r\n10,dance,61,0\r\n" +
        "18,Midgard Frenzy,72,8001\r\n42,Level Up,0,8007\r\n43,Pray,0,8005\r\n90,Emote despair      ,180,0\r\n";

    [Fact]
    public void EachRowGivesItsClipSlotAndSpell()
    {
        Dictionary<int, Emote> emotes = Emotes.Parse(Csv);
        Assert.Equal(6, emotes.Count);
        Assert.Equal(new Emote(10, "dance", 61, 0), emotes[10]);
        Assert.Equal(new Emote(18, "Midgard Frenzy", 72, 8001), emotes[18]);
        Assert.Equal(new Emote(42, "Level Up", 0, 8007), emotes[42]);   // an overlay only, no clip
        Assert.Equal("Emote despair", emotes[90].Name);
    }

    [Fact]
    public void TheClipSlotsLeaveOutNone()
    {
        Assert.Equal([53, 61, 72, 180], Emotes.Slots(Emotes.Parse(Csv).Values));
    }
}
