// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: who the character is and what it has (roadmap M9): level, class, realm rank and titles (0x16
// subcode 3), XP and points (0x91), money (0xFA). Kept for the summary and menu-bar windows; until those
// exist, one status line shows them.

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private PlayerInfo? _info;
    private PointsUpdate? _points;
    private MoneyUpdate? _money;
    private WeaponStats? _weapon;   // weapon damage, weapon skill, armour factor (the character sheet's combat page)

    private void SubscribeCharacter()
    {
        _bridge.PlayerInfoChanged += i =>
        {
            _info = i;
            Log.Info($"[world] character: {i.Name}, level {i.Level} {i.RaceName} {i.ClassName}, realm rank {i.RealmRank}" +
                     (PlayerInfo.Shown(i.GuildName).Length > 0 ? $", guild {i.GuildName}" : ""));
        };
        _bridge.PointsChanged += p =>
        {
            _points = p;
            Log.Print($"[world] points: XP {p.Experience}/{p.ExperienceForNextLevel} ({p.LevelPermill / 10.0:0.0}%), " +
                     $"realm points {p.RealmPoints}, bounty {p.BountyPoints}, spec points {p.SpecPoints}");
        };
        _bridge.MoneyChanged += m =>
        {
            _money = m;
            Log.Print($"[world] money: {Money(m)}");
        };
        // The skill and spell lists (for the quickbars and the spell and style sheets): kept in _bridge.Skills.
        _bridge.SkillsChanged += list => Log.Print($"[world] skills: {list.Count} (" +
            string.Join(", ", list.GroupBy(s => s.Page).Select(g => $"{g.Count()} {g.Key}")) + ")");
        _bridge.SpellLinesChanged += lines =>
        {
            Log.Print($"[world] spell lines: {lines.Count}" +
                (lines.Count == 0 ? "" : " (" + string.Join(", ", lines.Select(l => $"{l.LineName} {l.Entries.Count}")) + ")"));
            foreach (DaocProtocol.Packets.SpellLinePage l in lines)
                Log.Print($"[world]   {l.LineName}: " + string.Join(", ", l.Entries.Select(e => $"{e.Level} {e.Name}")));
        };
        _bridge.WeaponStatsChanged += w => _weapon = w;
        _bridge.CooldownsChanged += d => Log.Print($"[world] cooldown: " + string.Join(", ",
            d.Skills.Select(s => $"skill #{s.Index} {s.Seconds} s")
                .Concat(d.Spells.Select(s => $"line {s.Line} entry {s.Entry} {d.SpellSeconds} s"))));
        _bridge.CraftingSkillsChanged += c => Log.Print($"[world] crafting skills: {c.Skills.Count}");
    }

    // "Lilillyn  L50 Paladin  RR 5L0  XP 9.1%  20g 0s 0c"
    private string CharacterLine
    {
        get
        {
            var parts = new System.Collections.Generic.List<string>();
            if (_info is PlayerInfo i)
                parts.Add($"{i.Name}  L{i.Level} {i.ClassName}  RR {i.RealmRank}");
            if (_points is PointsUpdate p)
                parts.Add($"XP {p.LevelPermill / 10.0:0.0}%");
            if (_money is MoneyUpdate m)
                parts.Add(Money(m));
            return parts.Count == 0 ? "" : "   " + string.Join("  ", parts);
        }
    }

    // /useskill NAME: finds it in the skill list or a spell line and asks the server to use it.
    private void UseSkillByName(string name)
    {
        if (_session is null || name.Length == 0)
        {
            AppendChat("Usage: /useskill <skill or spell name>", new Color(0.8f, 0.5f, 0.5f));
            return;
        }
        if (_bridge.Skills.Find(name) is not DaocProtocol.Session.UseTarget use)
        {
            AppendChat($"No skill or spell called \"{name}\".", new Color(0.8f, 0.5f, 0.5f));
            return;
        }
        double wait = _bridge.Skills.CooldownLeft(use.Name, System.Environment.TickCount64);
        // Retail checks a spell's recast itself: more than 1 s left, it says so and sends nothing (daoc-re RE/97; how it
        // words the time is ours). Skills and styles go to the server, which answers.
        if (use.Code == DaocProtocol.Packets.UseRequest.SpellCode && wait > 1)
        {
            AppendChat($"You must wait {RecastWait(wait)} to recast this type of spell.", new Color(0.8f, 0.8f, 0.6f));
            return;
        }
        if (wait > 0)
            AppendChat($"{use.Name}: ready in {wait:0} s (asking anyway).", new Color(0.8f, 0.8f, 0.6f));
        Log.Print($"[world] using {use.Name}: 0x{use.Code:X2} {use.First} {use.Second}");
        _ = _session.UseAsync(use);
    }

    private static string RecastWait(double seconds)
    {
        int s = (int)Math.Ceiling(seconds);
        return s >= 60 ? $"{s / 60} minute{(s / 60 == 1 ? "" : "s")} {s % 60} second{(s % 60 == 1 ? "" : "s")}"
            : $"{s} second{(s == 1 ? "" : "s")}";
    }

    private static string Money(MoneyUpdate m) =>
        (m.Mithril > 0 ? $"{m.Mithril}m " : "") + (m.Platinum > 0 || m.Mithril > 0 ? $"{m.Platinum}p " : "") +
        $"{m.Gold}g {m.Silver}s {m.Copper}c";
}
