// SPDX-License-Identifier: GPL-3.0-or-later
//
// What a server will accept for a new character, as OpenDAoC-Core 2026.09.36 (f0aaa1e) checks it
// (CharacterCreateRequestHandler.IsCharacterValid, CharacterStatValidator): the realm's creatable classes, each class's
// eligible races, race and class gender limits, and race starting stats plus exactly 30 points. Data: races.tsv and
// classes.tsv (tools/gen_character_tables.py; see their headers). A server may disable classes or races on top
// (DISABLED_CLASSES/RACES); the client can't see that and learns it from a refused create.
//
// Base and final classes: the class picker shows the tree (a base class and the final classes it leads to). We send
// the final class, as the retail client does; a server with start_as_base_class (OpenDAoC's default) stores the base
// class instead, which the overview shows after the create (StartRule).

using System.Globalization;
using DaocProtocol.Packets;

namespace DaocProtocol.Characters;

public sealed record RaceInfo(
    byte Id, string Name, string MaleName, string FemaleName, Realm Realm, ushort MaleModel, ushort FemaleModel,
    bool? OnlyFemale, bool Creatable, CharacterStats Base)
{
    public string DisplayName(bool female) => female ? FemaleName : MaleName;
    public ushort Model(bool female) => female ? FemaleModel : MaleModel;
    public bool AllowsGender(bool female) => OnlyFemale is null || OnlyFemale == female;
}

public sealed record ClassInfo(
    byte Id, string Name, string FemaleName, byte BaseId, Realm Realm, bool Creatable, bool? OnlyFemale,
    IReadOnlyList<byte> Races)
{
    public bool IsBase => BaseId == 0;
    public string DisplayName(bool female) => female && FemaleName.Length > 0 ? FemaleName : Name;
    public bool AllowsGender(bool female) => OnlyFemale is null || OnlyFemale == female;
}

/// <summary>A base class and the final classes it leads to, for the class tree.</summary>
public sealed record ClassBranch(ClassInfo Base, IReadOnlyList<ClassInfo> Finals);

/// <summary>Whether the server stored the class sent or its base class (OpenDAoC's start_as_base_class).</summary>
public enum StartRule { Unknown, FinalClass, BaseClass }

public static class CharacterRules
{
    /// <summary>Bonus points to spend on top of the race's starting stats (CharacterStatValidator).</summary>
    public const int PointBudget = 30;

    /// <summary>The level at which a base class picks its final class (1.65 rules; shown to the player).</summary>
    public const int AdvanceLevel = 5;

    private static readonly Lazy<IReadOnlyDictionary<byte, RaceInfo>> RaceTable = new(LoadRaces);
    private static readonly Lazy<IReadOnlyDictionary<byte, ClassInfo>> ClassTable = new(LoadClasses);

    public static IReadOnlyDictionary<byte, RaceInfo> AllRaces => RaceTable.Value;
    public static IReadOnlyDictionary<byte, ClassInfo> AllClasses => ClassTable.Value;

    public static RaceInfo? Race(byte id) => RaceTable.Value.GetValueOrDefault(id);
    public static ClassInfo? Class(byte id) => ClassTable.Value.GetValueOrDefault(id);

    /// <summary>The races a realm can create, in table order.</summary>
    public static IReadOnlyList<RaceInfo> Races(Realm realm) =>
        RaceTable.Value.Values.Where(r => r.Realm == realm && r.Creatable).ToList();

    /// <summary>The realm's class tree: each base class with the creatable final classes under it. A final class no
    /// race can be (OpenDAoC's Valkyrie, Bainshee) is left out, as the server refuses every create for it.</summary>
    public static IReadOnlyList<ClassBranch> Tree(Realm realm)
    {
        var classes = ClassTable.Value.Values.Where(c => c.Realm == realm && c.Creatable && c.Races.Count > 0).ToList();
        return classes.Where(c => c.IsBase)
            .Select(b => new ClassBranch(b, classes.Where(f => f.BaseId == b.Id).OrderBy(f => f.Name, StringComparer.Ordinal).ToList()))
            .OrderBy(b => b.Base.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Whether the server accepts this class, race and gender together (stats aside).</summary>
    public static bool CanBe(byte classId, byte raceId, bool female) =>
        Class(classId) is { Creatable: true } c && Race(raceId) is { Creatable: true } r
        && c.Realm == r.Realm && c.Races.Contains(raceId) && c.AllowsGender(female) && r.AllowsGender(female);

    /// <summary>The cost of raising one stat <paramref name="above"/> points over its start: 1 a point, 2 above +10,
    /// 3 above +15 (CharacterStatValidator).</summary>
    public static int Cost(int above) => above + Math.Max(0, above - 10) + Math.Max(0, above - 15);

    /// <summary>Points spent by <paramref name="stats"/> on top of the race's starting stats, or null if any stat is
    /// below its start.</summary>
    public static int? PointsSpent(byte raceId, CharacterStats stats)
    {
        if (Race(raceId) is not { } race)
            return null;
        byte[] start = Values(race.Base), now = Values(stats);
        int spent = 0;
        for (int i = 0; i < start.Length; i++)
        {
            if (now[i] < start[i])
                return null;
            spent += Cost(now[i] - start[i]);
        }
        return spent;
    }

    /// <summary>Whether the server's stats check passes: every stat at or above its start and exactly 30 spent.</summary>
    public static bool StatsValid(byte raceId, CharacterStats stats) => PointsSpent(raceId, stats) == PointBudget;

    /// <summary>The stats in the create packet's order (str dex con qui int pie emp cha).</summary>
    public static byte[] Values(CharacterStats s) =>
        [s.Strength, s.Dexterity, s.Constitution, s.Quickness, s.Intelligence, s.Piety, s.Empathy, s.Charisma];

    public static CharacterStats FromValues(IReadOnlyList<byte> v) => new(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7]);

    /// <summary>What the server did with the class sent, from the class the overview shows afterwards.</summary>
    public static StartRule Learn(byte sentClass, byte storedClass) =>
        storedClass == sentClass ? StartRule.FinalClass
        : Class(sentClass)?.BaseId == storedClass && storedClass != 0 ? StartRule.BaseClass
        : StartRule.Unknown;

    /// <summary>The line telling the player how their character starts, e.g. "Begins as a Viking; becomes a Warrior at
    /// level 5." Null when the class was stored as sent (nothing to explain).</summary>
    public static string? StartNotice(byte sentClass, byte storedClass, bool female)
    {
        if (Learn(sentClass, storedClass) != StartRule.BaseClass || Class(sentClass) is not { } final
            || Class(storedClass) is not { } start)
            return null;
        return $"Begins as {Article(start.DisplayName(female))}; becomes {Article(final.DisplayName(female))} at level {AdvanceLevel}.";
    }

    private static string Article(string noun) =>
        ("AEIOU".Contains(char.ToUpperInvariant(noun[0])) ? "an " : "a ") + noun;

    private static IEnumerable<string[]> Rows(string resource)
    {
        using Stream stream = typeof(CharacterRules).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"{resource} is not embedded.");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is string line)
            if (line.Length > 0 && line[0] != '#')
                yield return line.Split('\t');
    }

    private static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);

    private static bool? Gender(string s) => s switch { "Female" => true, "Male" => false, _ => null };

    private static IReadOnlyDictionary<byte, RaceInfo> LoadRaces()
    {
        var races = new Dictionary<byte, RaceInfo>();
        foreach (string[] f in Rows("DaocProtocol.Characters.races.tsv"))
        {
            // The table's stats are in RaceStats' order: str con dex qui int pie emp cha.
            byte S(int i) => (byte)Int(f[9 + i]);
            var stats = new CharacterStats(S(0), S(2), S(1), S(3), S(4), S(5), S(6), S(7));
            races[(byte)Int(f[0])] = new RaceInfo((byte)Int(f[0]), f[1], f[2], f[3], (Realm)Int(f[4]),
                (ushort)Int(f[5]), (ushort)Int(f[6]), Gender(f[7]), f[8] == "1", stats);
        }
        return races;
    }

    private static IReadOnlyDictionary<byte, ClassInfo> LoadClasses()
    {
        var classes = new Dictionary<byte, ClassInfo>();
        foreach (string[] f in Rows("DaocProtocol.Characters.classes.tsv"))
        {
            byte[] races = f.Length > 7 && f[7].Length > 0 ? f[7].Split(',').Select(r => (byte)Int(r)).ToArray() : [];
            classes[(byte)Int(f[0])] = new ClassInfo((byte)Int(f[0]), f[1], f[2], (byte)Int(f[3]), (Realm)Int(f[4]),
                f[5] == "1", Gender(f[6]), races);
        }
        return classes;
    }
}
