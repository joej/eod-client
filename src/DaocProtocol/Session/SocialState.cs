// SPDX-License-Identifier: GPL-3.0-or-later
//
// The Community ("Social") window's data (work list B10): S→C 0xAF lines of type 100, never shown as chat. Each is a
// comma-separated record whose first field is a key; a field in double quotes may hold commas. What OpenDAoC-Core
// @f0aaa1e (GPL-3.0) writes (guild.cs "info 1|2", SendSocialWindowData; GuildMgr.GuildMemberView.ToString; NewsMgr;
// FriendsManager.SendPlayerFriendsSocial):
//   P,guild,alliance,?,lfguild,0,0                 which tabs may show (news and friends always)
//   N,type,index,age,"text"                        a news line: type 0 RvR global, 1 RvR local, 2 PvE
//   I,level,bank,dues,bounty,rp,merit,house,online,banner,"motd","officer motd"
//   TE,page,total,count / TA,…                     a member page starts (guild / alliance): 10 a page
//   E,position,total,name,level,class,rank,group,"zone or last online","note"
//   A,position,total,name,level,class,rank,group,"zone or last online","guild"
//   IA,name,motd,                                  alliance info
//   TF / F,index,name,level,class,"zone or last played"     the friends tab (cleared, one row)
//   TL / L,index,name,level,class,location                  the LFGuild tab (OpenDAoC never sends it)
// The retail client reads the same keys (each with a minimum field count; daoc-re); rows short of fields are dropped.

namespace DaocProtocol.Session;

/// <summary>What one social line changed, so the window redraws only that tab.</summary>
public enum SocialPart { None, Permissions, News, GuildInfo, GuildMembers, AllianceInfo, AllianceMembers, Friends, LookingForGuild }

public sealed record SocialMember(int Position, string Name, int Level, int ClassId, string Rank, string Group, string Where, string Extra);

public sealed record SocialNews(int Type, int Index, string Age, string Text);

public sealed record GuildInfo(int Level, long Bank, string Dues, long Bounty, long RealmPoints, long Merit, int HouseLot,
    int Online, string Banner, string Motd, string OfficerMotd);

public sealed class SocialState
{
    public bool GuildTab { get; private set; }
    public bool AllianceTab { get; private set; }
    public bool LookingForGuildTab { get; private set; }
    public List<SocialNews> News { get; } = [];
    public GuildInfo? Guild { get; private set; }
    public string AllianceName { get; private set; } = "";
    public string AllianceMotd { get; private set; } = "";
    public List<SocialMember> GuildMembers { get; } = [];
    public List<SocialMember> AllianceMembers { get; } = [];
    public int GuildPage { get; private set; } = 1;
    public int GuildTotal { get; private set; }
    public int AlliancePage { get; private set; } = 1;
    public int AllianceTotal { get; private set; }
    public List<SocialMember> Friends { get; } = [];
    public List<SocialMember> LookingForGuild { get; } = [];

    /// <summary>Pages of 10 rows (at least 1).</summary>
    public static int Pages(int total) => System.Math.Max(1, (total + 9) / 10);

    /// <summary>Takes one type-100 line; returns the part it changed (None for an unknown or short record).</summary>
    public SocialPart Apply(string line)
    {
        List<string> f = Split(line);
        if (f.Count == 0)
            return SocialPart.None;
        switch (f[0])
        {
            case "P" when f.Count >= 5:
                (GuildTab, AllianceTab, LookingForGuildTab) = (f[1] == "1", f[2] == "1", f[4] == "1");
                return SocialPart.Permissions;
            case "N" when f.Count >= 5:
                int newsIndex = Int(f[2]);
                if (newsIndex == 0)
                    News.Clear();   // each /news sends the whole list from index 0 (ours: a fresh list then)
                News.Add(new SocialNews(Int(f[1]), newsIndex, f[3], f[4]));
                return SocialPart.News;
            case "I" when f.Count >= 12:
                Guild = new GuildInfo(Int(f[1]), Long(f[2]), f[3], Long(f[4]), Long(f[5]), Long(f[6]), Int(f[7]), Int(f[8]), f[9], f[10], f[11]);
                return SocialPart.GuildInfo;
            case "TE" when f.Count >= 3:
                GuildMembers.Clear();
                (GuildPage, GuildTotal) = (Int(f[1]), Int(f[2]));
                return SocialPart.GuildMembers;
            case "TA" when f.Count >= 3:
                AllianceMembers.Clear();
                (AlliancePage, AllianceTotal) = (Int(f[1]), Int(f[2]));
                return SocialPart.AllianceMembers;
            case "E" when f.Count >= 10:
                GuildMembers.Add(Member(f));
                return SocialPart.GuildMembers;
            case "A" when f.Count >= 10:
                AllianceMembers.Add(Member(f));
                return SocialPart.AllianceMembers;
            case "IA" when f.Count >= 3:
                (AllianceName, AllianceMotd) = (f[1], f[2]);
                return SocialPart.AllianceInfo;
            case "TF":
                Friends.Clear();
                return SocialPart.Friends;
            case "F" when f.Count >= 6:
                Friends.Add(new SocialMember(Int(f[1]), f[2], Int(f[3]), Int(f[4]), "", "", f[5], ""));
                return SocialPart.Friends;
            case "TL":
                LookingForGuild.Clear();
                return SocialPart.LookingForGuild;
            case "L" when f.Count >= 6:
                LookingForGuild.Add(new SocialMember(Int(f[1]), f[2], Int(f[3]), Int(f[4]), "", "", f[5], ""));
                return SocialPart.LookingForGuild;
            default:
                return SocialPart.None;
        }
    }

    // E / A: position, total, name, level, class, rank, group, "zone or last online", "note" / "guild".
    private static SocialMember Member(List<string> f) => new(Int(f[1]), f[3], Int(f[4]), Int(f[5]), f[6], f[7], f[8], f[9]);

    private static int Int(string s) => int.TryParse(s, out int v) ? v : 0;
    private static long Long(string s) => long.TryParse(s, out long v) ? v : 0;

    /// <summary>Comma-separated fields; a field in double quotes may hold commas (the quotes are removed).</summary>
    public static List<string> Split(string line)
    {
        var fields = new List<string>();
        if (string.IsNullOrEmpty(line))
            return fields;
        var current = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char c in line)
        {
            if (c == '"')
                quoted = !quoted;
            else if (c == ',' && !quoted)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
                current.Append(c);
        }
        fields.Add(current.ToString());
        return fields;
    }
}
