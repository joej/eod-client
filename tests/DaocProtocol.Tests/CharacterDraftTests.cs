// SPDX-License-Identifier: GPL-3.0-or-later

using DaocProtocol.Characters;
using DaocProtocol.Packets;

namespace DaocProtocol.Tests;

public class CharacterDraftTests
{
    private static CharacterDraft Warrior() =>
        new CharacterDraft { Realm = Realm.Midgard, ClassId = 22, Name = "Testwar" }.WithRace(5) with
        {
            Stats = new CharacterStats(80, 60, 80, 50, 60, 60, 60, 60),   // Norseman +10 STR, +10 DEX, +10 CON
        };

    private static CharacterSummary Listed(string name, int slot, byte classId) =>
        new(slot, 1, name, "", "", "", 503, 0, classId, Realm.Midgard, 5, false);

    [Fact]
    public void ACompleteDraftBecomesTheCreateRequest()
    {
        CharacterDraft draft = Warrior();

        Assert.Empty(draft.Problems());
        Assert.Equal(0, draft.PointsLeft);
        NewCharacter c = draft.ToNewCharacter(slot: 3);
        Assert.Equal(new NewCharacter("Testwar", Realm.Midgard, 3, 22, 5, false, 503, draft.Stats!.Value), c with { });
        Assert.Equal(CharacterLook.CreatorDefault, c.Look);
    }

    [Fact]
    public void ProblemsSayWhatIsMissingInScreenOrder()
    {
        Assert.Equal(["Choose a race.", "Choose a class.", "Set the stats.", "A name is 3 or more letters, the first a capital."],
            new CharacterDraft().Problems());
        // A Kobold Healer (Healers are Norsemen or Dwarves), its stats complete.
        CharacterDraft koboldHealer = (Warrior() with { ClassId = 26 }).WithRace(8) with
        {
            Stats = new CharacterStats(60, 80, 60, 70, 60, 60, 60, 60),
        };
        Assert.Equal(["That race can't be that class."], koboldHealer.Problems());
        Assert.Equal(["Spend all 30 points (30 left)."], Warrior().WithRace(5).Problems());
        Assert.Equal(["A name is 3 or more letters, the first a capital."], (Warrior() with { Name = "testwar" }).Problems());
        Assert.Throws<InvalidOperationException>(() => new CharacterDraft().ToNewCharacter(0));
    }

    [Fact]
    public void ChangingRaceResetsTheStatsToItsStart()
    {
        CharacterDraft troll = Warrior().WithRace(6);
        Assert.Equal(CharacterRules.Race(6)!.Base, troll.Stats);
        Assert.Equal(30, troll.PointsLeft);
    }

    [Fact]
    public void TheFirstFreeSlotIsUsed()
    {
        Assert.Equal(0, CharacterDraft.FreeSlot(new CharacterOverview(0, [])));
        Assert.Equal(2, CharacterDraft.FreeSlot(new CharacterOverview(0, [Listed("A", 0, 22), Listed("B", 1, 22), Listed("C", 3, 22)])));
        Assert.Null(CharacterDraft.FreeSlot(new CharacterOverview(0, Enumerable.Range(0, 10).Select(i => Listed("X", i, 22)).ToList())));
    }

    [Fact]
    public void TheOutcomeLearnsTheStartRuleFromTheListAfterwards()
    {
        NewCharacter sent = Warrior().ToNewCharacter(1);

        CreateOutcome asBase = CharacterCreation.Outcome(sent, new CharacterOverview(0, [Listed("Other", 0, 22), Listed("Testwar", 1, 35)]));
        Assert.Equal(StartRule.BaseClass, asBase.Rule);
        Assert.Equal("Begins as a Viking; becomes a Warrior at level 5.", asBase.Notice);

        CreateOutcome asFinal = CharacterCreation.Outcome(sent, new CharacterOverview(0, [Listed("Testwar", 1, 22)]));
        Assert.Equal(StartRule.FinalClass, asFinal.Rule);
        Assert.Null(asFinal.Notice);

        // A refused create looks like success on the wire; the list shows nothing new.
        CreateOutcome refused = CharacterCreation.Outcome(sent, new CharacterOverview(0, [Listed("Other", 0, 22)]));
        Assert.Null(refused.Created);
        Assert.Equal(StartRule.Unknown, refused.Rule);
    }
}
