// SPDX-License-Identifier: GPL-3.0-or-later

using DaocProtocol.Characters;
using DaocProtocol.Packets;

namespace DaocProtocol.Tests;

public class CharacterRulesTests
{
    [Fact]
    public void TheRealmsOfferTheClassicAndShroudedIslesRacesOnly()
    {
        Assert.Equal(["Briton", "Avalonian", "Highlander", "Saracen", "Inconnu"],
            CharacterRules.Races(Realm.Albion).Select(r => r.Name));
        Assert.Equal(["Norseman", "Troll", "Dwarf", "Kobold", "Valkyn"], CharacterRules.Races(Realm.Midgard).Select(r => r.Name));
        Assert.Equal(["Celt", "Firbolg", "Elf", "Lurikeen", "Sylvan"], CharacterRules.Races(Realm.Hibernia).Select(r => r.Name));
        // In the tables but not offered: the server's stats table has no row for them, so every create fails.
        Assert.False(CharacterRules.Race(16)!.Creatable);   // Half Ogre
        Assert.Equal("Half Ogre", CharacterRules.Race(16)!.MaleName);
    }

    [Fact]
    public void RacesCarryTheirModelsAndStartingStatsInPacketOrder()
    {
        RaceInfo troll = CharacterRules.Race(6)!;
        Assert.Equal((ushort)137, troll.Model(female: false));
        Assert.Equal((ushort)145, troll.Model(female: true));
        // STARTING_STATS_DICT: STR 100, CON 70, DEX 35, QUI 35; CharacterStats is str dex con qui ...
        Assert.Equal(new CharacterStats(100, 35, 70, 35, 60, 60, 60, 60), troll.Base);
    }

    [Fact]
    public void TheTreeHangsEachFinalClassUnderItsBase()
    {
        IReadOnlyList<ClassBranch> mid = CharacterRules.Tree(Realm.Midgard);

        Assert.Equal(["Mystic", "Rogue", "Seer", "Viking"], mid.Select(b => b.Base.Name));
        Assert.Equal(["Hunter", "Shadowblade"], mid.Single(b => b.Base.Id == 38).Finals.Select(f => f.Name));
        // Valkyrie is creatable on paper but no race may be one; Warlock isn't creatable (1.65 rules).
        Assert.Equal(["Berserker", "Savage", "Skald", "Thane", "Warrior"], mid.Single(b => b.Base.Id == 35).Finals.Select(f => f.Name));
        Assert.Equal(["Bonedancer", "Runemaster", "Spiritmaster"], mid.Single(b => b.Base.Id == 36).Finals.Select(f => f.Name));
        // Albion's rogue classes lead from its own Rogue (17), not Midgard's (38).
        Assert.Equal(["Infiltrator", "Minstrel", "Scout"],
            CharacterRules.Tree(Realm.Albion).Single(b => b.Base.Id == 17).Finals.Select(f => f.Name));
    }

    [Theory]
    [InlineData(2, 1, false, true)]      // Briton Armsman (verified live 2026-10-14)
    [InlineData(10, 2, false, false)]    // Friar: Britons only
    [InlineData(2, 5, false, false)]     // Armsman is Albion's; Norseman is Midgard's
    [InlineData(39, 11, true, false)]    // Bainshee: no eligible race on OpenDAoC
    [InlineData(2, 16, false, false)]    // Half Ogre: not creatable
    [InlineData(33, 1, false, false)]    // Heretic: commented out of the starting classes
    [InlineData(14, 1, true, true)]      // a base class may be sent as it is
    public void CanBeFollowsTheServersChecks(byte classId, byte race, bool female, bool ok) =>
        Assert.Equal(ok, CharacterRules.CanBe(classId, race, female));

    [Fact]
    public void ThirtyPointsExactlyWithTheDearerTiers()
    {
        Assert.Equal(10, CharacterRules.Cost(10));
        Assert.Equal(12, CharacterRules.Cost(11));   // +11: the 11th point costs 2
        Assert.Equal(20, CharacterRules.Cost(15));   // 10 + 5 x 2
        Assert.Equal(23, CharacterRules.Cost(16));   // +16: the 16th point costs 3

        // DaocCli's Briton Armsman: STR, DEX, CON +10 each.
        Assert.True(CharacterRules.StatsValid(1, new CharacterStats(70, 70, 70, 60, 60, 60, 60, 60)));
        Assert.Equal(29, CharacterRules.PointsSpent(1, new CharacterStats(70, 70, 69, 60, 60, 60, 60, 60)));
        Assert.False(CharacterRules.StatsValid(1, new CharacterStats(70, 70, 69, 60, 60, 60, 60, 60)));
        Assert.Null(CharacterRules.PointsSpent(1, new CharacterStats(90, 59, 70, 60, 60, 60, 60, 60)));
        // +15 STR (20) + 10 DEX on a Troll.
        Assert.True(CharacterRules.StatsValid(6, new CharacterStats(115, 45, 70, 35, 60, 60, 60, 60)));
    }

    [Fact]
    public void TheStartRuleIsLearnedFromTheStoredClass()
    {
        Assert.Equal(StartRule.BaseClass, CharacterRules.Learn(sentClass: 2, storedClass: 14));   // live: Armsman → Fighter
        Assert.Equal(StartRule.FinalClass, CharacterRules.Learn(2, 2));
        Assert.Equal(StartRule.Unknown, CharacterRules.Learn(2, 35));

        Assert.Equal("Begins as a Viking; becomes a Warrior at level 5.", CharacterRules.StartNotice(22, 35, female: false));
        Assert.Equal("Begins as an Acolyte; becomes a Cleric at level 5.", CharacterRules.StartNotice(6, 16, female: true));
        Assert.Equal("Begins as a Rogue; becomes a Huntress at level 5.", CharacterRules.StartNotice(25, 38, female: true));
        Assert.Null(CharacterRules.StartNotice(22, 22, female: false));
    }
}
