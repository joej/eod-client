// SPDX-License-Identifier: GPL-3.0-or-later
//
// Emotes (S→C 0xF9: object id, emote id): emotes.csv in gamedata.mpk, one row per emote id (1-99): ID, description,
// the anims.csv slot of its clip (the figure's "a<slot>" clip, anims.csv column slot + 2, as the cast clips; 0: none,
// the emote is only its spell overlay), and a spells.csv id whose Target and Buildup effects play over it (0: none).

namespace DaocAssets.Figures;

/// <summary>One emotes.csv row.</summary>
public sealed record Emote(int Id, string Name, int Slot, int Spell);

public static class Emotes
{
    /// <summary>The rows of emotes.csv (headers and malformed lines skipped), by id.</summary>
    public static Dictionary<int, Emote> Parse(string csv)
    {
        var emotes = new Dictionary<int, Emote>();
        foreach (string line in csv.Split('\n'))
        {
            string[] c = line.TrimEnd('\r').Split(',');
            if (c.Length < 4 || !int.TryParse(c[0], out int id) || !int.TryParse(c[2].Trim(), out int slot)
                || !int.TryParse(c[3].Trim(), out int spell))
                continue;
            emotes.TryAdd(id, new Emote(id, c[1].Trim(), slot, spell));
        }
        return emotes;
    }

    /// <summary>The anims.csv slots the emotes play (no 0), each once, in order.</summary>
    public static int[] Slots(IEnumerable<Emote> emotes) =>
        emotes.Select(e => e.Slot).Where(s => s > 0).Distinct().Order().ToArray();
}
