// SPDX-License-Identifier: GPL-3.0-or-later
//
// The character being made on the creation screen, and the create itself. The draft holds every choice, so a screen
// (or a look switch) can be rebuilt from it at any step; it lists what still stops it from being sent, by the same
// rules the server applies (CharacterRules). Submitting asks the server whether the name is free (0xCB), creates (0xFF)
// and reads the realm's list again: the server answers an accepted and a silently refused create alike, so the new
// character in that list is the only confirmation, and the class it shows tells which start rule the server uses.

using DaocProtocol.Packets;
using DaocProtocol.Session;

namespace DaocProtocol.Characters;

public sealed record CharacterDraft
{
    public Realm Realm { get; init; } = Realm.Albion;
    public byte Race { get; init; }
    public bool Female { get; init; }
    /// <summary>The class to send: a final class (as retail sends), or a base class.</summary>
    public byte ClassId { get; init; }
    public CharacterLook Look { get; init; } = CharacterLook.CreatorDefault;
    /// <summary>1 short, 2 average, 3 tall.</summary>
    public int Size { get; init; } = 2;
    /// <summary>Null until the race is chosen; then the race's starting stats plus whatever was spent.</summary>
    public CharacterStats? Stats { get; init; }
    public string Name { get; init; } = "";

    /// <summary>A new race resets the stats to its own start (another race's numbers would not add up to 30).</summary>
    public CharacterDraft WithRace(byte race) =>
        this with { Race = race, Stats = CharacterRules.Race(race)?.Base };

    public int PointsLeft =>
        Stats is { } s && CharacterRules.PointsSpent(Race, s) is int spent ? CharacterRules.PointBudget - spent : CharacterRules.PointBudget;

    /// <summary>What still stops the create, in screen order; empty when it can be sent.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (CharacterRules.Race(Race) is not { Creatable: true } race || race.Realm != Realm)
            problems.Add("Choose a race.");
        else if (!race.AllowsGender(Female))
            problems.Add($"{race.Name} characters are {(race.OnlyFemale == true ? "female" : "male")} only.");
        if (CharacterRules.Class(ClassId) is null)
            problems.Add("Choose a class.");
        else if (!CharacterRules.CanBe(ClassId, Race, Female))
            problems.Add("That race can't be that class.");
        if (Stats is not { } stats || CharacterRules.PointsSpent(Race, stats) is not int spent)
            problems.Add("Set the stats.");
        else if (spent != CharacterRules.PointBudget)
            problems.Add(spent < CharacterRules.PointBudget
                ? $"Spend all {CharacterRules.PointBudget} points ({CharacterRules.PointBudget - spent} left)."
                : $"Too many points spent ({spent - CharacterRules.PointBudget} over).");
        if (!NameAllowed(Name))
            problems.Add("A name is 3 or more letters, the first a capital.");
        return problems;
    }

    /// <summary>The name rule the server enforces on players (shorter, or not ^[A-Z][a-zA-Z], disconnects and may ban);
    /// letters only, as our packet builder demands.</summary>
    public static bool NameAllowed(string name) =>
        name.Length >= 3 && char.IsAsciiLetterUpper(name[0]) && name.All(char.IsAsciiLetter);

    public NewCharacter ToNewCharacter(int slot)
    {
        if (Problems() is { Count: > 0 } problems)
            throw new InvalidOperationException(string.Join(" ", problems));
        return new NewCharacter(Name, Realm, slot, ClassId, Race, Female, CharacterRules.Race(Race)!.Model(Female), Stats!.Value)
        {
            Look = Look,
            Size = Size,
        };
    }

    /// <summary>The first empty slot on a realm's page, or null when all 10 are taken.</summary>
    public static int? FreeSlot(CharacterOverview overview)
    {
        for (int slot = 0; slot < 10; slot++)
            if (overview.Characters.All(c => c.Slot != slot))
                return slot;
        return null;
    }
}

/// <param name="Name">The server's name check; anything but Free means nothing was sent.</param>
/// <param name="Created">The new character as the server listed it; null when the server refused the create.</param>
/// <param name="Rule">What the server did with the class (learned only when created).</param>
/// <param name="Notice">The line to show the player, e.g. "Begins as a Viking; becomes a Warrior at level 5."</param>
public sealed record CreateOutcome(
    NameCheckResult Name, CharacterSummary? Created, StartRule Rule, string? Notice, CharacterOverview? Overview);

public static class CharacterCreation
{
    /// <summary>Checks the name, creates, and reads the result back.</summary>
    public static async Task<CreateOutcome> SubmitAsync(ClientSession session, NewCharacter character,
        CancellationToken cancellationToken = default)
    {
        NameCheckResult name = await session.CheckNameAsync(character.Name, cancellationToken).ConfigureAwait(false);
        if (name != NameCheckResult.Free)
            return new CreateOutcome(name, null, StartRule.Unknown, null, null);
        CharacterOverview overview = await session.CreateCharacterAsync(character, cancellationToken).ConfigureAwait(false);
        return Outcome(character, overview);
    }

    /// <summary>The result of a create, from the realm's list read right after it.</summary>
    public static CreateOutcome Outcome(NewCharacter sent, CharacterOverview after)
    {
        CharacterSummary? created = after.Characters.FirstOrDefault(c =>
            c.Slot == sent.Slot && string.Equals(c.Name, sent.Name, StringComparison.Ordinal));
        if (created is null)
            return new CreateOutcome(NameCheckResult.Free, null, StartRule.Unknown, null, after);
        return new CreateOutcome(NameCheckResult.Free, created, CharacterRules.Learn(sent.ClassId, created.ClassId),
            CharacterRules.StartNotice(sent.ClassId, created.ClassId, sent.Female), after);
    }
}
