// SPDX-License-Identifier: GPL-3.0-or-later
//
// Classic figures (roadmap M7b): a character or creature as the client draws one for a server model id.
// The tables are in the install's gamedata.mpk:
//   monsters.csv  model id -> figure number (column "#") and a skin id per body slot
//                 (Body, Head, Arms, Gloves, Lbody, Legs, Boots, Cloak, Helm), then a scale
//   monnifs.csv   figure number -> NIF name (bcommonm = Briton male) and figure version
//                 (0/1 classic, 3 Catacombs)
//   skins.csv     skin id -> texture file (m1_bodym.tga), found in figures/skins/skinNNN.mpk
// A classic figure file holds every part variant as its own skinned shape, named "<Slot><n>[b]:<id>"
// (Body1:0, LBody1:6, HeadA1:19, Lod1a:…). The figure shows one variant per slot, each wearing its
// slot's skin; the rest are hidden. Which variant number a model uses isn't known yet (the monsters.csv
// "Multi" columns are the likely source): variant 1 is used. Owner-run: reads the owner's install.

using System.Globalization;
using System.Numerics;
using DaocAssets.Mpk;
using DaocAssets.Nif;

namespace DaocAssets.Figures;

/// <summary>A server model id resolved to its figure file and per-slot skins.</summary>
public sealed record FigureSpec(int ModelId, string Name, string Nif, int Version,
    IReadOnlyDictionary<string, string> Skins, float Scale, int Face = 0)
{
    /// <summary>Clip name (idle, walk, run, back) -> .kfa file in anims/, from the figure's animation set.</summary>
    public IReadOnlyDictionary<string, string> Clips { get; init; } = new Dictionary<string, string>();
}

/// <summary>A figure's strides (monnifs.csv): how far it moves per loop of its run, walk, back and strafe clips, in
/// units at size 100; 0 = none given.</summary>
public sealed record Strides(int Run, int Walk, int Back, int Strafe);

/// <summary>An effect the client attaches to a model (monsters.csv "Mon Effect"): the effect's NIF, the figure
/// node or bone it hangs on, and the distance (region units) within which it is drawn.</summary>
public sealed record MonsterEffect(string Nif, string Attach, int VisibleRange);

public sealed class MonsterTables
{
    // monsters.csv slot columns, in file order (after ID, name, #).
    private static readonly string[] Slots = ["Body", "Head", "Arms", "Gloves", "LBody", "Legs", "Boots", "Cloak", "Helm"];

    private readonly Dictionary<int, string[]> _monsters;
    private readonly Dictionary<int, string[]> _monnifs;
    private readonly Dictionary<int, string> _skins;
    private readonly Dictionary<int, string[]> _anims;
    private readonly Dictionary<int, string[]> _animnifs;
    private readonly Dictionary<(int, int), string[]> _fig3map = [];
    private readonly Dictionary<int, string[]> _fig3parts = [];
    private readonly Dictionary<(int, int), string[]> _hairColours = [];
    private readonly Dictionary<int, string[]> _faceMap = [], _eyeMap = [], _skinMap = [], _tints = [];
    private readonly Dictionary<int, string[]> _canims = [];
    private (string Clip, int Column)[] _emoteColumns = [];
    private readonly Dictionary<int, string[]> _effectSets = [], _effects = [], _effectNifs = [];

    // monsters.csv column 40 ("Mon Effect"): the model's effect set, 0 = none.
    private const int EffectSetColumn = 40;

    // anims.csv columns of the clips the client view uses (ID, name, then the client's clip slots from 0: Walk, Back, Run,
    // ..., Jump and Land at 7-8, Idle at 10, Death at 11, Ladder at 12, Strafe Left / Right at 13-14, Sit Down and Sit Idle
    // at 21-22, Crawl at 30: a creature's swim, e.g. the human Sw_h.kfa).
    private static readonly (string Clip, int Column)[] ClipColumns = [("walk", 2), ("back", 3), ("run", 4), ("idle", 10),
        ("death", 11), ("sit_down", 21), ("sit_idle", 22), ("jump", 7), ("land", 8), ("ladder", 12),
        ("strafe_left", 13), ("strafe_right", 14), ("crawl", 30)];

    // The swimming clips: the Swim Alt of the idle, run and walk-backward clips.
    private static readonly (string Clip, int Column)[] SwimColumns = [("swim_idle", 10), ("swim", 4), ("swim_back", 3)];
    private const int SwimAltColumn = 14;

    // canims.csv (the combat set, same id as the animation set) columns of the combat idles, one per weapon
    // stance (objects.csv "Combat Stance"; the Godot client picks by it): C-Idle, C-Idle 2H, C-Idle Pole,
    // C-Idle Bow, C-Idle Staff, Xbow Idle, H2H Cidle, Scy C-Idle.
    private static readonly (string Clip, int Column)[] CombatColumns = [("combat_idle", 6), ("combat_idle_2h", 7),
        ("combat_idle_pole", 8), ("combat_idle_bow", 9), ("combat_idle_staff", 16), ("combat_idle_xbow", 23),
        ("combat_idle_h2h", 106), ("combat_idle_scy", 115)];

    // canims.csv slots (column = slot + 2) that 0xBC plays, as clips named "c<slot>" (daoc-re RE/75): the swings by weapon
    // stance (one-handed 0-2, two-handed 8-10, polearm 11-13, staff 18-20, left hand 25-27, dual 28-30, thrust 57-59,
    // flexible 91-93, flail 94-96, whip 97-99, claws 105-107, scythe 114-116), Flinch (3), and the defender's parries,
    // evades and blocks (31-41, flexible/flail/whip parries 100-103), and the styles' own swings (styles.csv Animation:
    // 42-140, which take in some of the above; not 104 and 113, the hand-to-hand and scythe combat idles).
    // A creature (classic figure) carries the one-handed swings and the reactions only: its weapon, if any, has no
    // other clips in its set, and the client falls back to slot 0 as retail does.
    internal static readonly int[] CombatSlots = new[] { 0, 1, 2, 3, 8, 9, 10, 11, 12, 13, 18, 19, 20, 25, 26, 27, 28, 29, 30,
        31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41 }.Concat(Enumerable.Range(42, 140 - 42 + 1).Where(s => s is not (104 or 113))).ToArray();
    internal static readonly int[] CreatureCombatSlots = [0, 1, 2, 3, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41];
    private static readonly (string Clip, int Column)[] CombatSlotColumns = SlotColumns(CombatSlots);
    private static readonly (string Clip, int Column)[] CreatureCombatSlotColumns = SlotColumns(CreatureCombatSlots);
    private static (string, int)[] SlotColumns(int[] slots) => slots.Select(slot => ($"c{slot}", slot + 2)).ToArray();

    // anims.csv slots that spells.csv's Anim1/2/3 name (daoc-re RE/78: Anim1 when the cast starts, Anim2 and Anim3 queued
    // after it), played as clips named "a<slot>": Cast Start/Mid/End (16-18), the instrument and gesture sets (22-52), and
    // the later casting sets (117-125, 154-163), plus the few single ones (67, 73, 77, 147). Measured 2026-11-24: every
    // non-zero Anim1-3 value in the 1.127 spells.csv except idle (8) and the 543-546 ids past anims.csv's 186 slots.
    // An empty cell gives no clip here: the client falls back to the walk, as retail does (column 0 of the row).
    internal static readonly int[] CastSlots = [16, 17, 18, 22, 23, 24, 25, 26, 27, 29, 30, 31, 32, 33, 34, 35, 36, 37,
        38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 67, 73, 77, 117, 118, 119, 120, 121, 122, 123, 124,
        125, 147, 154, 155, 156, 157, 158, 159, 160, 161, 162, 163];
    private static readonly (string Clip, int Column)[] CastSlotColumns =
        CastSlots.Select(slot => ($"a{slot}", slot + 2)).ToArray();

    // anims.csv slots a rider plays (daoc-re RE/80 "Mounts"), as clips "a<slot>": 71 Ride Horse (also the default when
    // the steed's monnifs "Ride Anims" is empty), 110 Boat Ride, 111-116 the gryphon, amphitere, dragonfly, harpy,
    // knockback and mine-cart rides. (186/187, the broom, are past this anims.csv's last slot.)
    internal static readonly int[] RideSlots = [71, 110, 111, 112, 113, 114, 115, 116];
    private static readonly (string Clip, int Column)[] RideSlotColumns =
        RideSlots.Select(slot => ($"a{slot}", slot + 2)).ToArray();

    // anims.csv slot 76 (column 78) "Run Flinch": the flinch of a defender on the run.
    private const int RunFlinchColumn = 78;

    private MonsterTables(Dictionary<int, string[]> monsters, Dictionary<int, string[]> monnifs, Dictionary<int, string> skins,
        Dictionary<int, string[]> anims, Dictionary<int, string[]> animnifs) =>
        (_monsters, _monnifs, _skins, _anims, _animnifs) = (monsters, monnifs, skins, anims, animnifs);

    /// <summary>Reads the three tables from the install's <c>gamedata.mpk</c>.</summary>
    public static MonsterTables Read(string gamedataMpk)
    {
        using MpkArchive mpk = MpkArchive.Open(gamedataMpk);
        string Text(string name) => mpk.TryGetEntry(name, out MpkEntry e)
            ? System.Text.Encoding.Latin1.GetString(mpk.Extract(e))
            : throw new MpkFormatException($"gamedata.mpk has no {name}.");
        // skins.csv and pskins.csv are one id space (daoc-re, W27): a figure's skin id missing from skins.csv is a pskins row
        // (the BardRA and Dragonsworn Spy rows' 301–307, 835, ...). skins.csv wins where both have an id.
        string skins = Text("skins.csv") + "\n" + (mpk.TryGetEntry("pskins.csv", out MpkEntry ps)
            ? System.Text.Encoding.Latin1.GetString(mpk.Extract(ps)) : "");
        return Parse(Text("monsters.csv"), Text("monnifs.csv"), skins, Text("anims.csv"), Text("animnifs.csv"))
            .WithFig3(Text("fig3map.csv"), Text("fig3parts.csv"), Text("fig3haircolormap.csv"))
            .WithFig3Looks(Text("fig3facemap.csv"), Text("fig3eyecolormap.csv"), Text("fig3skincolormap.csv"), Text("fig3tints.csv"))
            .WithCombatClips(Text("canims.csv"))
            .WithEmotes(Text("emotes.csv"))
            .WithEffects(Text("moneffectsets.csv"), Text("moneffects.csv"), Text("moneffectnifs.csv"));
    }

    /// <summary>Adds the emote clips: every anims.csv slot emotes.csv names, as clips "a&lt;slot&gt;" (column slot + 2), the
    /// cast clips' naming; a slot both use is one clip.</summary>
    public MonsterTables WithEmotes(string emotesCsv)
    {
        _emoteColumns = Emotes.Slots(Emotes.Parse(emotesCsv).Values)
            .Where(slot => !CastSlots.Contains(slot)).Select(slot => ($"a{slot}", slot + 2)).ToArray();
        return this;
    }

    /// <summary>Adds the effect tables: <c>moneffectsets.csv</c> (set -> up to six effect ids, columns 2-7),
    /// <c>moneffects.csv</c> (effect -> NIF number, attach node, visible range; then rate, track angle,
    /// auto-scale, rotate axis and amount, collide, which are not used yet) and <c>moneffectnifs.csv</c>
    /// (NIF number -> file name without extension).</summary>
    public MonsterTables WithEffects(string setsCsv, string effectsCsv, string nifsCsv)
    {
        foreach ((Dictionary<int, string[]> d, string csv) in new[] { (_effectSets, setsCsv), (_effects, effectsCsv), (_effectNifs, nifsCsv) })
            foreach ((int id, string[] row) in ById(csv))
                d.TryAdd(id, row.Select(x => x.Trim()).ToArray());
        return this;
    }

    /// <summary>
    /// The glyphs over a quest giver's head, by state ("available", "finish", "lesson", "lore", "pending"), from
    /// moneffects.csv's rows of those names ("Quest Completed Indicator", "Quest Pending Indicator", "Lore Quest
    /// Indicator", "Lesson Quest Indicator": quest_knot_complete, quest_knot_inactive_01, quest_lore, quest_lesson,
    /// attached at "Bip01 Helmet"). "Available" has no row; effects/quest_knot.nif is the same knot in gold (the
    /// completed one is cyan), as retail shows a quest to take and one to hand in.
    /// </summary>
    public IReadOnlyDictionary<string, MonsterEffect> QuestGlyphs()
    {
        var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Quest Completed Indicator"] = "finish", ["Quest Pending Indicator"] = "pending",
            ["Lore Quest Indicator"] = "lore", ["Lesson Quest Indicator"] = "lesson",
        };
        var glyphs = new Dictionary<string, MonsterEffect>();
        foreach (string[] fx in _effects.Values)
            if (fx.Length > 4 && states.TryGetValue(fx[1], out string? state) && int.TryParse(fx[2], out int nif)
                && _effectNifs.TryGetValue(nif, out string[]? file) && file.Length > 2 && file[2].Length > 0)
                glyphs.TryAdd(state, new MonsterEffect(file[2] + ".nif", fx[3], int.TryParse(fx[4], out int r) ? r : 0));
        if (glyphs.TryGetValue("finish", out MonsterEffect? finish))
            glyphs["available"] = finish with { Nif = "quest_knot.nif" };
        return glyphs;
    }

    /// <summary>The effects the client attaches to server model id <paramref name="modelId"/> (none for most).
    /// Needs <see cref="WithEffects"/>.</summary>
    public IReadOnlyList<MonsterEffect> Effects(int modelId)
    {
        var list = new List<MonsterEffect>();
        if (!_monsters.TryGetValue(modelId, out string[]? m) || m.Length <= EffectSetColumn
            || !int.TryParse(m[EffectSetColumn], out int set) || set <= 0 || !_effectSets.TryGetValue(set, out string[]? s))
            return list;
        foreach (string e in s.Skip(2).Take(6))
            if (int.TryParse(e, out int id) && id > 0 && _effects.TryGetValue(id, out string[]? fx) && fx.Length > 4
                && int.TryParse(fx[2], out int nif) && _effectNifs.TryGetValue(nif, out string[]? file) && file.Length > 2
                && file[2].Length > 0)
                list.Add(new MonsterEffect(file[2] + ".nif", fx[3], int.TryParse(fx[4], out int range) ? range : 0));
        return list;
    }

    /// <summary>Adds <c>canims.csv</c> (combat set id, the figure's animation set -> combat clip ids). Its combat
    /// idles go into the Catacombs figures (<see cref="ResolveCatacombs"/>) only: players are drawn on those.</summary>
    public MonsterTables WithCombatClips(string canimsCsv)
    {
        foreach ((int id, string[] row) in ById(canimsCsv))
            _canims.TryAdd(id, row);
        return this;
    }

    /// <summary>Adds the Catacombs tables: <c>fig3map.csv</c> ((figure, slot) -> part id per variant)
    /// and <c>fig3parts.csv</c> (part id -> file and archive).</summary>
    public MonsterTables WithFig3(string fig3mapCsv, string fig3partsCsv, string fig3hairCsv = "")
    {
        // fig3haircolormap.csv: figure, style, description, then (skin, tint, ?) per hair colour.
        foreach (string raw in fig3hairCsv.Split('\n'))
        {
            string[] c = raw.TrimEnd('\r').Split(',');
            if (c.Length > 3 && int.TryParse(c[0], out int figure) && int.TryParse(c[1], out int style))
                _hairColours.TryAdd((figure, style), c[3..].Select(x => x.Trim()).ToArray());
        }
        foreach (string raw in fig3mapCsv.Split('\n'))
        {
            string[] c = raw.TrimEnd('\r').Split(',');
            if (c.Length > 3 && int.TryParse(c[0], out int figure) && int.TryParse(c[1], out int slot))
                _fig3map.TryAdd((figure, slot), c[3..].Select(x => x.Trim()).ToArray());
        }
        foreach ((int id, string[] row) in ById(fig3partsCsv))
            _fig3parts.TryAdd(id, row);
        return this;
    }

    /// <summary>Adds the appearance tables: <c>fig3facemap</c>, <c>fig3eyecolormap</c> (figure -> a skin
    /// id per option), <c>fig3skincolormap</c> (figure -> a tint id per option) and <c>fig3tints</c>
    /// (tint id -> red, green, blue).</summary>
    public MonsterTables WithFig3Looks(string faceCsv, string eyeCsv, string skinCsv, string tintsCsv)
    {
        foreach ((Dictionary<int, string[]> d, string csv) in new[] { (_faceMap, faceCsv), (_eyeMap, eyeCsv), (_skinMap, skinCsv), (_tints, tintsCsv) })
            foreach ((int id, string[] row) in ById(csv))
                d.TryAdd(id, row.Select(x => x.Trim()).ToArray());
        return this;
    }

    /// <summary>The appearance options of fig3 figure <paramref name="figure"/> (a race and sex), or null
    /// if the tables have no face row for it. Needs <see cref="WithFig3Looks"/>.</summary>
    public CataLooks? Looks(int figure)
    {
        if (!_faceMap.TryGetValue(figure, out string[]? faces))
            return null;
        string? Skin(string id) => int.TryParse(id, out int i) && _skins.TryGetValue(i, out string? f) ? f : null;
        Vector3 Tint(string id) => int.TryParse(id, out int i) && _tints.TryGetValue(i, out string[]? t) && t.Length > 4
            && float.TryParse(t[2], CultureInfo.InvariantCulture, out float r) && float.TryParse(t[3], CultureInfo.InvariantCulture, out float g)
            && float.TryParse(t[4], CultureInfo.InvariantCulture, out float b)
            ? new Vector3(r, g, b) / 255f : Vector3.One;
        static IEnumerable<string> Options(string[]? row) =>
            (row ?? []).Skip(2).Reverse().SkipWhile(x => x.Length == 0).Reverse();
        var hair = new List<IReadOnlyList<(string?, Vector3)>>();
        for (int style = 1; _hairColours.TryGetValue((figure, style), out string[]? h); style++)
        {
            var colours = new List<(string?, Vector3)>();
            for (int c = 0; c + 1 < h.Length && h[c].Length > 0; c += 3)
                colours.Add((Skin(h[c]), Tint(h[c + 1])));
            hair.Add(colours);
        }
        return new CataLooks(Options(faces).Select(Skin).ToList(), Options(_eyeMap.GetValueOrDefault(figure)).Select(Skin).ToList(),
            Options(_skinMap.GetValueOrDefault(figure)).Select(Tint).ToList(), hair);
    }

    /// <summary>The Catacombs version of server model id <paramref name="modelId"/> (monsters.csv "Cata
    /// Nif"), or null if it has none. Needs <see cref="WithFig3"/>.</summary>
    public CataSpec? ResolveCatacombs(int modelId) =>
        _monsters.TryGetValue(modelId, out string[]? m)
            ? CatacombsFigure.Resolve(modelId, m, _monnifs, _skins, _fig3map, _fig3parts, n => ClipsOf(n, combat: true), _hairColours)
            : null;

    // The figure's animation set (monnifs column 3) -> a clip id per action -> its .kfa file.
    // (combat, a Catacombs figure: also its combat idles from canims.csv, same set id, and every swing; a creature only the
    // one-handed swings and the reactions.)
    private Dictionary<string, string> ClipsOf(string[] monnif) => ClipsOf(monnif, combat: false);

    private Dictionary<string, string> ClipsOf(string[] monnif, bool combat)
    {
        var clips = new Dictionary<string, string>();
        if (monnif.Length <= 3 || !int.TryParse(monnif[3], out int set))
            return clips;
        void Add(string[] row, (string Clip, int Column)[] columns)
        {
            foreach ((string clip, int col) in columns)
                if (col < row.Length && int.TryParse(row[col], out int id) && id > 0
                    && _animnifs.TryGetValue(id, out string[]? kfa) && kfa.Length > 2 && kfa[2].Trim().Length > 0)
                    clips[clip] = kfa[2].Trim();
        }
        if (_anims.TryGetValue(set, out string[]? a))
        {
            Add(a, ClipColumns);
            Add(a, [("run_flinch", RunFlinchColumn)]);
            Add(a, CastSlotColumns);
            Add(a, _emoteColumns);
            Add(a, RideSlotColumns);
            // In water: each base clip's "Swim Alt" (animnifs.csv column 14), e.g. the human idle 329 -> 1739
            // "Underwater Swim Idle", run 381 -> 1847 "Atlantis Swim", backward 332 -> 1854 "Swim backwards".
            foreach ((string clip, int col) in SwimColumns)
                if (col < a.Length && int.TryParse(a[col], out int baseId) && _animnifs.TryGetValue(baseId, out string[]? b)
                    && b.Length > SwimAltColumn && int.TryParse(b[SwimAltColumn], out int swimId) && swimId > 0
                    && _animnifs.TryGetValue(swimId, out string[]? kfa) && kfa.Length > 2 && kfa[2].Trim().Length > 0)
                    clips[clip] = kfa[2].Trim();
        }
        if (_canims.TryGetValue(set, out string[]? c))
        {
            if (combat)
                Add(c, CombatColumns);
            Add(c, combat ? CombatSlotColumns : CreatureCombatSlotColumns);
        }
        return clips;
    }

    /// <summary>Parses the CSV texts (rows keyed by their numeric ID column; headers skipped).
    /// <c>anims.csv</c> (animation set -> clip ids) and <c>animnifs.csv</c> (clip id -> .kfa) are optional.</summary>
    public static MonsterTables Parse(string monstersCsv, string monnifsCsv, string skinsCsv,
        string animsCsv = "", string animnifsCsv = "")
    {
        Dictionary<int, string[]> skins = ById(skinsCsv);
        return new MonsterTables(ById(monstersCsv), ById(monnifsCsv),
            skins.Where(kv => kv.Value.Length > 2 && kv.Value[2].Trim().Length > 0)
                 .ToDictionary(kv => kv.Key, kv => kv.Value[2].Trim()),
            ById(animsCsv), ById(animnifsCsv));
    }

    private static Dictionary<int, string[]> ById(string csv)
    {
        var d = new Dictionary<int, string[]>();
        foreach (string raw in csv.Split('\n'))
        {
            string[] c = raw.TrimEnd('\r').Split(',');
            if (c.Length > 1 && int.TryParse(c[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
                d.TryAdd(id, c);
        }
        return d;
    }

    // monnifs.csv "Stride" columns: Run, Walk, Back, Strafe (units the figure covers per loop of that clip at size 100).
    private const int StrideColumn = 4;

    /// <summary>
    /// Server model id <paramref name="modelId"/>'s strides (monnifs.csv columns 4-7: run, walk, back, strafe), from
    /// its classic figure's row (monsters.csv column 2) and its Catacombs figure's row ("Cata Nif"), or null where the
    /// row is missing. A 0 stride means "use the default" (the client's 150 / 75 / 75 / 75).
    /// </summary>
    public (Strides? Classic, Strides? Catacombs) StridesOf(int modelId)
    {
        if (!_monsters.TryGetValue(modelId, out string[]? m))
            return (null, null);
        Strides? Row(int column) => column < m.Length && int.TryParse(m[column], out int row) && row > 0
            && _monnifs.TryGetValue(row, out string[]? n) && n.Length >= StrideColumn + 4
            ? new Strides(Num(n[StrideColumn]), Num(n[StrideColumn + 1]), Num(n[StrideColumn + 2]), Num(n[StrideColumn + 3]))
            : null;
        static int Num(string v) => int.TryParse(v.Trim(), out int x) && x > 0 ? x : 0;
        return (Row(2), Row(CatacombsFigure.CataNifColumn));
    }

    /// <summary>
    /// The anims.csv slot a rider plays on server model id <paramref name="modelId"/> as a steed: its classic figure's
    /// monnifs.csv column 11 "Ride Anims", 71 (Ride Horse) when empty (daoc-re RE/80); null for an unknown model.
    /// </summary>
    public int? RideSlotOf(int modelId)
    {
        if (!_monsters.TryGetValue(modelId, out string[]? m) || m.Length < 3 || !int.TryParse(m[2], out int row)
            || !_monnifs.TryGetValue(row, out string[]? n))
            return null;
        return n.Length > RideAnimsColumn && int.TryParse(n[RideAnimsColumn].Trim(), out int slot) && slot > 0 ? slot : DefaultRideSlot;
    }

    private const int RideAnimsColumn = 11, DefaultRideSlot = 71;

    /// <summary>Every model id in monsters.csv, in order.</summary>
    public IEnumerable<int> ModelIds => _monsters.Keys.Order();

    /// <summary>The figure rows (monnifs.csv ids) that no monsters.csv row names, as its figure ("#", column 2) or its
    /// Catacombs version ("Cata Nif", column 67): figures the server can't show (the Stone/Shade/Mummy Minotaurs).</summary>
    public IEnumerable<int> UnusedFigureRows()
    {
        var used = new HashSet<int>();
        foreach (string[] m in _monsters.Values)
            foreach (int col in new[] { 2, CatacombsFigure.CataNifColumn })
                if (col < m.Length && int.TryParse(m[col], out int n))
                    used.Add(n);
        return _monnifs.Keys.Where(k => !used.Contains(k)).Order();
    }

    /// <summary>Figure row <paramref name="monnifsId"/> on its own, as no model dresses it: a classic figure in its
    /// parts' own textures (<see cref="FigureSpec.ModelId"/> is the row id), or null for a Catacombs row or a
    /// missing one.</summary>
    public FigureSpec? ResolveFigureRow(int monnifsId)
    {
        if (!_monnifs.TryGetValue(monnifsId, out string[]? n) || n.Length < 3 || n[2].Trim().Length == 0)
            return null;
        int version = n.Length > 12 && int.TryParse(n[12], out int v) ? v : 0;
        if (version >= 3)
            return null;
        // The skins of a model drawn with the same figure file (the row is often a revamp or copy of one in use).
        if (Sibling(n[2], 2) is { } m && Resolve(m) is { } dressed)
            return dressed with { ModelId = monnifsId, Name = n[1].Trim(), Scale = 1f, Clips = ClipsOf(n) };
        // No model uses the file: a skin named after it, "DR_Hulker" -> DR_Hulker.dds, "DR_rat" -> DR_Rat_Diseased.dds
        // (ours: a name match, for catalog pictures only; a NIF with no texture of its own is otherwise drawn white).
        string stem = n[2].Trim();
        var skins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_skins.OrderBy(kv => kv.Key).Select(kv => kv.Value).FirstOrDefault(f => Path.GetFileNameWithoutExtension(f) is var x
                && (x.Equals(stem, StringComparison.OrdinalIgnoreCase) || x.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase))) is { } named)
            skins["Body"] = named;
        return new FigureSpec(monnifsId, n[1].Trim(), stem + ".nif", version, skins, 1f) { Clips = ClipsOf(n) };
    }

    // The first monsters.csv row whose figure in <paramref name="column"/> (2 "#", or 67 "Cata Nif") is a monnifs row with
    // NIF name <paramref name="nif"/>: its model id, or null.
    private int? Sibling(string nif, int column)
    {
        foreach ((int id, string[] m) in _monsters.OrderBy(kv => kv.Key))
            if (column < m.Length && int.TryParse(m[column], out int r) && _monnifs.TryGetValue(r, out string[]? other)
                && other.Length > 2 && other[2].Trim().Equals(nif.Trim(), StringComparison.OrdinalIgnoreCase))
                return id;
        return null;
    }

    /// <summary>Catacombs figure row <paramref name="monnifsId"/> on its own: dressed in the skins of a model drawn on the
    /// same race's figure when there is one, else (daoc-re's rule for the catalog) each slot's default part: the first part of each slot but the cloak, worn only when an item gives one; the head
    /// in the race's first face, the first hair style in its first colour; the body parts in their own textures.
    /// Null for a classic row.</summary>
    public CataSpec? ResolveCatacombsRow(int monnifsId)
    {
        if (!_monnifs.TryGetValue(monnifsId, out string[]? n) || n.Length < 16 || !int.TryParse(n[12], out int version) || version < 3
            || !int.TryParse(n[13], out int figure) || !int.TryParse(n[15], out int skeletonArchive))
            return null;
        // A model drawn on the same race's figure (bri_m, mino) lends its skins: this row's parts, that model's textures.
        if (Sibling(n[2], CatacombsFigure.CataNifColumn) is { } sib && _monsters[sib].Clone() is string[] m)
        {
            m[CatacombsFigure.CataNifColumn] = monnifsId.ToString(CultureInfo.InvariantCulture);
            if (m.Length > 81) m[81] = "";
            if (CatacombsFigure.Resolve(monnifsId, m, _monnifs, _skins, _fig3map, _fig3parts, r => ClipsOf(r, combat: false), _hairColours) is { } lent)
                return lent with { Name = n[1].Trim(), Variants = new Dictionary<int, IReadOnlyList<CataPart?>>(), FullHelms = [] };
        }
        CataLooks? looks = Looks(figure);
        var parts = new List<CataPart>();
        foreach (int slot in new[] { 0, 1, 2, 3, 4, 5, 6, 8 })
        {
            if (!_fig3map.TryGetValue((figure, slot), out string[]? ids)
                || ids.FirstOrDefault(i => int.TryParse(i, out _)) is not { } first
                || !_fig3parts.TryGetValue(int.Parse(first, CultureInfo.InvariantCulture), out string[]? p) || p.Length < 6
                || !int.TryParse(p[5], out int archive))
                continue;
            string? skin = slot == 0 ? looks?.Faces.FirstOrDefault(f => f is not null)
                : slot == 8 && looks is { HairColours.Count: > 0 } && looks.HairColours[0].Count > 0 ? looks.HairColours[0][0].Texture : null;
            parts.Add(new CataPart(slot, archive, p[2].Trim() + ".nif", skin));
        }
        return parts.Count == 0 ? null
            : new CataSpec(monnifsId, n[1].Trim(), skeletonArchive, n[2].Trim() + "_skeleton.nif", parts, 1f)
            { Figure = figure, Clips = ClipsOf(n, combat: false) };
    }

    /// <summary>The figure for server model id <paramref name="modelId"/>, or null if a table lacks it.</summary>
    /// <summary>A clip file's hit time in ms (animnifs.csv column 7, "hit time"), 0 when none; a file named by several
    /// rows takes the first row's.</summary>
    public int HitMs(string kfa)
    {
        if (_hitMs is null)
        {
            _hitMs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach ((int _, string[] row) in _animnifs.OrderBy(kv => kv.Key))
                if (row.Length > HitTimeColumn && row[2].Trim().Length > 0 && int.TryParse(row[HitTimeColumn].Trim(), out int ms))
                    _hitMs.TryAdd(row[2].Trim(), ms);
        }
        return _hitMs.GetValueOrDefault(kfa.Trim());
    }

    private Dictionary<string, int>? _hitMs;
    private const int HitTimeColumn = 7;

    public FigureSpec? Resolve(int modelId)
    {
        if (!_monsters.TryGetValue(modelId, out string[]? m) || m.Length < 3 + Slots.Length
            || !int.TryParse(m[2], out int figure) || !_monnifs.TryGetValue(figure, out string[]? n) || n.Length < 3)
            return null;
        var skins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int s = 0; s < Slots.Length; s++)
            if (int.TryParse(m[3 + s], out int skin) && skin > 0 && _skins.TryGetValue(skin, out string? file))
                skins[Slots[s]] = file;
        int version = n.Length > 12 && int.TryParse(n[12], out int v) ? v : 0;
        // The face (column 18, "Face") is a skin id like the slot columns: 8 = b_mhed1.tga "Briton Male
        // Head", 1606 = HO_fhed1.tga "Half Ogre Female Head 1"; 0 = none.
        int face = m.Length > 18 && int.TryParse(m[18], out int f) ? f : 0;
        if (face > 0 && _skins.TryGetValue(face, out string? faceSkin))
            skins["Face"] = faceSkin;
        string nifName = n[2].Trim();
        float scale = m.Length > 12 && float.TryParse(m[12], NumberStyles.Float, CultureInfo.InvariantCulture, out float sc) && sc > 0
            ? sc / 100f : 1f;
        return new FigureSpec(modelId, m[1].Trim(), nifName + ".nif", version, skins, scale, face) { Clips = ClipsOf(n) };
    }
}

public static class MonsterFigure
{
    /// <summary>
    /// Dresses a classic figure: of each slot's variants only variant 1 stays visible (hidden ones
    /// become helpers, which the exporter drops), wearing that slot's skin. Head variants A and B both
    /// stay (A the face, B the hair) unless neither has a skin or texture; low-detail bodies (Lod*) and,
    /// unless the model has a cloak skin, cloaks are hidden.
    /// </summary>
    public static NifModel Dress(NifModel figure, FigureSpec spec)
    {
        var meshes = new List<NifMesh>(figure.Meshes.Count);
        // A full player figure (every variant of every slot: 44 parts) whose low-detail bodies aren't
        // named Lod*: HSharF/M, NSvartalfF/M and BHalfOgreM carry them as four whole-body "Editable Mesh"
        // shapes where the others have Lod1a-d. The small class figures (BScoutM: 5 parts and 2
        // unnamed shapes) are left as read.
        var slots = figure.Meshes.Select(m => SlotOf(m.ShapeName).Slot).ToList();
        bool unnamedAreLods = slots.Count(s => s.Length > 0) >= FullFigureParts && !slots.Contains("Lod");
        // A creature drawn as one unnamed shape wears the model's Body skin even when the shape names a texture of
        // its own: the table picks the coat (model 2173 "Brown Horse w/ Saddle": Classic_Body01_Mount_Horse.nif
        // carries Horse_Medium_palamino; the table says Horse_Medium_Brown). With several unnamed shapes (a body
        // and its own textured extras) only an untextured one does.
        bool singleBody = !unnamedAreLods && figure.Meshes.Count(m => !m.Helper && SlotOf(m.ShapeName).Slot.Length == 0) == 1
            && slots.All(s => s.Length == 0);
        foreach (NifMesh mesh in figure.Meshes)
        {
            (string slot, string variant) = SlotOf(mesh.ShapeName);
            bool shown = slot switch
            {
                "" => !mesh.Helper && !unnamedAreLods,  // not a part shape: leave as read
                "Lod" => false,
                "Cloak" => variant == "1" && spec.Skins.ContainsKey("Cloak"),
                _ => variant == "1",
            };
            // Both head parts wear the hair skin ("Head") on UV set 0, with the face skin ("Face") laid
            // over it on set 1. A creature is one shape, not named parts (Wolf.nif's "Editable Mesh"):
            // it wears the Body skin.
            bool head = slot is "HeadA" or "HeadB";
            string skinSlot = head ? "Head" : slot == "" ? "Body" : slot;
            string? face = head && mesh.UvSets is { Length: > 1 } && spec.Skins.TryGetValue("Face", out string? fs) ? fs : null;
            // A head part with no skin and no texture of its own is left off: "Headless Elf" (model 2222)
            // sets Head and Face to 0.
            if (head && mesh.TextureFile is null && face is null && !spec.Skins.ContainsKey(skinSlot))
                shown = false;
            string? skin = shown && (slot.Length > 0 || mesh.TextureFile is null || singleBody)
                && spec.Skins.TryGetValue(skinSlot, out string? s) ? s : null;
            // A textured part is drawn without the NIF's material colour, as retail draws figures (the Catacombs
            // figures' finding, M7b: the NIF's 0.59 grey is not applied). Model 2173's horse carries a green
            // diffuse (0.39, 0.53, 0.19) that turned its brown coat olive.
            string? texture = skin ?? mesh.TextureFile;
            meshes.Add(mesh with
            {
                Helper = mesh.Helper || !shown,
                BaseColor = texture is null ? mesh.BaseColor : null,
                TextureFile = texture,
                DecalTextureFile = shown ? face : null,
                DecalTexCoords = shown && face is not null ? mesh.UvSets![1] : null,
            });
        }
        return new NifModel { Version = figure.Version, Joints = figure.Joints, Meshes = meshes };
    }

    private const int FullFigureParts = 20;

    // A classic head is drawn the way multi-texturing would: each head part (HeadA, HeadB) wears the hair
    // skin on UV set 0 and the face skin on set 1 over it, through the face's alpha (213 of the install's
    // 218 <race>_<sex>hed textures cut out ~30%: brows, cheek marks, the rim). Evidence: both parts carry
    // the same set 1; drawn on set 0 the face wrapped round the head (owner, 2026-11-03); retail's troll
    // (Erikstaad market) shows its hair skin's colour in the face's brow and cheek cut-outs, while on
    // NTrollM the hair part lies ~0.44 NIF units outside the face, so a separate face shell can't be on
    // top there. OfflineDAoC's GPL pipeline also draws the face from set 1 ('HeadA1@1').

    // The number after the colon is one part numbering shared by every classic figure (surveyed over the
    // install's figures: each id carries the same part name in 30-51 files, a handful of outliers aside).
    // Some figures (HFirbolgF, HSharM/F) name their shapes only "Figure:<id>"; the id gives the part.
    private static readonly string[] PartIds =
    [
        "Body1", "Body1b", "Body2", "Body2b", "Body3", "Body3b", "LBody1", "LBody2", "LBody3", "Arms1",      //  0- 9
        "Arms2", "Arms3", "Arms4", "Gloves1", "Legs1", "Boots1", "Boots2", "Cloak1", "Cloak2", "HeadA1",     // 10-19
        "HeadA2", "HeadA3", "HeadA4", "HeadA5", "HeadB1", "HeadB2", "HeadB3", "HeadB4", "HeadB5", "Cloak3",  // 20-29
        "Body4", "Body4b", "Arms5", "Arms6", "Gloves2", "Gloves3", "Legs2", "Boots3", "Legs3", "LBody4",     // 30-39
        "Lod1a", "Lod1b", "Lod1c", "Lod1d", "Body5", "Body5b", "Legs4", "Boots4", "Boots5",                  // 40-48
    ];

    // "Body1b:3" -> ("Body", "1b"); "HeadA1:19" -> ("HeadA", "1"); "Lod1a" -> ("Lod", "1a");
    // "Figure:6" -> ("LBody", "1") by its part id; else ("", "").
    internal static (string Slot, string Variant) SlotOf(string shapeName)
    {
        string[] split = shapeName.Split(':');
        (string, string)? named = Named(split[0]);
        if (named is { } n) return n;
        if (split.Length == 2 && split[0] == "Figure" && int.TryParse(split[1], out int id) && id >= 0 && id < PartIds.Length
            && Named(PartIds[id]) is { } byId)
            return byId;
        return ("", "");

        static (string, string)? Named(string part)
        {
            foreach (string slot in new[] { "HeadA", "HeadB", "LBody", "Body", "Arms", "Gloves", "Legs", "Boots", "Cloak", "Lod" })
                if (part.StartsWith(slot, StringComparison.OrdinalIgnoreCase) && part.Length > slot.Length && char.IsDigit(part[slot.Length]))
                    return (slot, part[slot.Length..]);
            return null;
        }
    }
}
