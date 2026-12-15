// SPDX-License-Identifier: GPL-3.0-or-later
//
// The player's chat tabs: which tabs exist, what each shows, saved per character. Retail lets the player add, rename and
// filter tabs from a tab's right-click menu (daoc-re RE/76: every tab gets every line and shows the types its filter has
// on; saved in the character's ini [Chat]; up to 5 tabs a window, inferred). No Godot here: the chat window
// (godot WorldView.ChatWindow) draws the menu and the filter window.

using DaocProtocol.Packets;

namespace DaocProtocol.Session;

public static class ChatTabSetup
{
    /// <summary>The most tabs in the chat window (retail: 5 a window, inferred).</summary>
    public const int MaxTabs = 5;

    /// <summary>The longest tab name.</summary>
    public const int MaxNameLength = 16;

    /// <summary>The filter window's two groups, in retail's order with its names (RE/76).</summary>
    public static readonly (string Group, (ChatType Type, string Label)[] Types)[] Filters =
    [
        ("Channels",
        [
            (ChatType.Say, "Say"), (ChatType.Send, "Send"), (ChatType.Group, "Group"), (ChatType.Guild, "Guild"),
            (ChatType.Broadcast, "Broadcast"), (ChatType.Emote, "Emote"), (ChatType.Help, "Help"), (ChatType.Chat, "Chat"),
            (ChatType.Advise, "Advice"), (ChatType.Officer, "Officer"), (ChatType.Alliance, "Alliance"),
            (ChatType.BattleGroup, "Battle Group"), (ChatType.BattleGroupLeader, "BG Leader"), (ChatType.Staff, "Staff"),
            (ChatType.LookingForGroup, "LFG"), (ChatType.Trade, "Trade"),
        ]),
        ("Messages",
        [
            (ChatType.System, "System"), (ChatType.Important, "Important"), (ChatType.Action, "Action"),
            (ChatType.Spell, "Spell"), (ChatType.SpellExpires, "Spell Expires"), (ChatType.SpellResisted, "Spell Resisted"),
            (ChatType.SpellPulse, "Spell Pulse"), (ChatType.YouHit, "You Hit"), (ChatType.Damaged, "Damaged"),
            (ChatType.OthersCombat, "Others' Combat"), (ChatType.YourDeath, "Your Death"), (ChatType.OthersDeath, "Others' Death"),
            (ChatType.ResistsChanged, "Resists Changed"), (ChatType.Items, "Items"), (ChatType.Merchant, "Merchant"),
            (ChatType.Loot, "Loot"), (ChatType.KilledByAlb, "Killed by Albion"), (ChatType.KilledByMid, "Killed by Midgard"),
            (ChatType.KilledByHib, "Killed by Hibernia"),
        ]),
    ];

    /// <summary>
    /// The tabs a character starts with: retail's Main and Combat, except that Main also shows System (ours, owner
    /// 2026-12-15): a command's reply is a System line, and retail put it only behind the Combat tab.
    /// </summary>
    public static IReadOnlyList<ChatTab> Defaults() =>
    [
        With(ChatRules.Main, ChatType.System, true),
        ChatRules.Combat,
    ];

    /// <summary>The tab with <paramref name="type"/> shown or not.</summary>
    public static ChatTab With(ChatTab tab, ChatType type, bool shown)
    {
        var shows = new HashSet<ChatType>(tab.Shows);
        if (shown)
            shows.Add(type);
        else
            shows.Remove(type);
        return tab with { Shows = shows };
    }

    /// <summary>A new tab: shows nothing yet (Staff always shows), the player picks what.</summary>
    public static ChatTab New(string name) =>
        new(CleanName(name), new HashSet<ChatType>(), new Dictionary<ChatType, int>(), 0.58f, ChatMode.Say);

    /// <summary>A tab name as kept: trimmed, at most <see cref="MaxNameLength"/> characters, no "|"; null when empty.</summary>
    public static string CleanName(string name)
    {
        string n = name.Replace('|', ' ').Trim();
        return n.Length > MaxNameLength ? n[..MaxNameLength].TrimEnd() : n;
    }

    /// <summary>One tab as a settings line: name|opacity|channel|types|colours (types and colours as hex type ids).</summary>
    public static string Save(ChatTab tab) => string.Join('|',
        CleanName(tab.Name),
        tab.Opacity.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
        tab.Channel.ToString(),
        string.Join(',', tab.Shows.Order().Select(t => ((byte)t).ToString("x2"))),
        string.Join(',', tab.Colours.OrderBy(c => c.Key).Select(c => $"{(byte)c.Key:x2}:{c.Value}")));

    /// <summary>A tab from its settings line, or null when the line is damaged.</summary>
    public static ChatTab? Parse(string line)
    {
        string[] f = line.Split('|');
        if (f.Length != 5 || CleanName(f[0]) is not { Length: > 0 } name
            || !float.TryParse(f[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float opacity)
            || !System.Enum.TryParse(f[2], out ChatMode channel))
            return null;
        var shows = new HashSet<ChatType>();
        foreach (string t in f[3].Split(',', System.StringSplitOptions.RemoveEmptyEntries))
        {
            if (!byte.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out byte id))
                return null;
            shows.Add((ChatType)id);
        }
        var colours = new Dictionary<ChatType, int>();
        foreach (string c in f[4].Split(',', System.StringSplitOptions.RemoveEmptyEntries))
        {
            string[] kv = c.Split(':');
            if (kv.Length != 2 || !byte.TryParse(kv[0], System.Globalization.NumberStyles.HexNumber, null, out byte id)
                || !int.TryParse(kv[1], out int index) || index < 0 || index >= ChatRules.Palette.Length)
                return null;
            colours[(ChatType)id] = index;
        }
        return new ChatTab(name, shows, colours, System.Math.Clamp(opacity, 0.01f, 1f), channel);
    }

    /// <summary>The saved tabs, or the defaults when there are none or any line is damaged.</summary>
    public static IReadOnlyList<ChatTab> Load(IEnumerable<string> lines)
    {
        var tabs = new List<ChatTab>();
        foreach (string line in lines)
        {
            if (Parse(line) is not { } tab)
                return Defaults();
            tabs.Add(tab);
        }
        return tabs.Count is > 0 and <= MaxTabs ? tabs : Defaults();
    }
}
