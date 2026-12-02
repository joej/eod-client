// SPDX-License-Identifier: GPL-3.0-or-later
//
// Character class ids as the server sends them (in the social window's rows, 0xFC's overview and elsewhere), named as
// OpenDAoC-Core @f0aaa1e (GPL-3.0) names them (Enums/eCharacterClass.cs). The three Maulers share one name.

namespace DaocProtocol.World;

public static class CharacterClasses
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [1] = "Paladin", [2] = "Armsman", [3] = "Scout", [4] = "Minstrel", [5] = "Theurgist", [6] = "Cleric", [7] = "Wizard",
        [8] = "Sorcerer", [9] = "Infiltrator", [10] = "Friar", [11] = "Mercenary", [12] = "Necromancer", [13] = "Cabalist",
        [14] = "Fighter", [15] = "Elementalist", [16] = "Acolyte", [17] = "Rogue", [18] = "Mage", [19] = "Reaver",
        [20] = "Disciple", [21] = "Thane", [22] = "Warrior", [23] = "Shadowblade", [24] = "Skald", [25] = "Hunter",
        [26] = "Healer", [27] = "Spiritmaster", [28] = "Shaman", [29] = "Runemaster", [30] = "Bonedancer", [31] = "Berserker",
        [32] = "Savage", [33] = "Heretic", [34] = "Valkyrie", [35] = "Viking", [36] = "Mystic", [37] = "Seer", [38] = "Rogue",
        [39] = "Bainshee", [40] = "Eldritch", [41] = "Enchanter", [42] = "Mentalist", [43] = "Blademaster", [44] = "Hero",
        [45] = "Champion", [46] = "Warden", [47] = "Druid", [48] = "Bard", [49] = "Nightshade", [50] = "Ranger",
        [51] = "Magician", [52] = "Guardian", [53] = "Naturalist", [54] = "Stalker", [55] = "Animist", [56] = "Valewalker",
        [57] = "Forester", [58] = "Vampiir", [59] = "Warlock", [60] = "Mauler", [61] = "Mauler", [62] = "Mauler",
    };

    /// <summary>The class's name, or "" for an unknown id.</summary>
    public static string Name(int id) => Names.TryGetValue(id, out string? n) ? n : "";
}
