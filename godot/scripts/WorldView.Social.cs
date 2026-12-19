// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the Community window ("Social"; work list B10), laid out as retail's ui/atlantis/community_window.xml
// (605 × 410): tabs News, Guild, Alliance, Friends, LFGuild at (5, 15).
// - News: three boxes (Realm vs Realm Global / Local, Player vs Enemy) at y 63 / 176 / 294, REFRESH (518, 50).
// - Guild: name, members, level, money, dues, house lot, bounty, realm and merit points (rows y 48 and 64), the member
//   list (15, 78) 575 × 202, Show Offline, PROMOTE / DEMOTE / NOTE / SEND, page arrows with "n of m", DEPLOY and the
//   banner status, REFRESH, the guild message (15, 320).
// - Alliance: name and members (y 56), the member list, REFRESH, Show Offline, SEND, page arrows, the alliance message.
// - Friends and LFGuild: a list (15, 50) 575 × 327, REFRESH, SEND (and INVITE on LFGuild).
// Filled by 0xAF type-100 lines (SocialState). What the client sends (commands it holds, inventory note): /gc info 2
// (which tabs show) on opening, then per tab /news, /gc info 1 + /gc who window <sort> <page> <offline>, /gc alliance 1 +
// the same with a trailing 1, /friend window, /lfguild window. Interface Elements → Social Window and the command
// window's FRIENDS open it.
// Ours: which command each tab sends and when (inferred from the client's command strings), the column headers and
// widths (drawn by the client, not in the XML), full class names, FRIENDS opening the Friends tab, SEND starting a
// "/send <name> " line, the default place. Not built: PROMOTE, DEMOTE, NOTE, COMMANDS, DEPLOY, INVITE and the money
// button (their dialogs aren't known), sorting by a header click.

using System.Linq;
using DaocProtocol.Packets;
using DaocProtocol.Session;
using DaocProtocol.World;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private enum SocialTab { News, Guild, Alliance, Friends, LookingForGuild }

    private readonly SocialState _social = new();
    private HudWindow? _socialWindow;
    private readonly Control?[] _socialPages = new Control?[5];
    private readonly Button?[] _socialTabs = new Button?[5];
    private SocialTab _socialTab = SocialTab.Guild;
    private readonly RichTextLabel?[] _newsBoxes = new RichTextLabel?[3];
    private readonly Label?[] _guildValues = new Label?[9];
    private Tree? _guildList, _allianceList, _socialFriendsList, _lfgList;
    private Label? _guildPages, _alliancePages, _allianceName, _allianceCount, _guildBanner;
    private RichTextLabel? _guildMotd, _allianceMotd;
    private CheckBox? _guildOffline, _allianceOffline;

    private void BuildSocialWindow(CanvasLayer overlay)
    {
        float s = UiScale;
        var w = new HudWindow("community", new Vector2(605, 410), s, screen => new Vector2(screen.X / 2 - 302, 80)) { Visible = false };   // (ours)
        w.Label(new Vector2(0, 4), new Vector2(605, 16), 11, centred: true).Text = "Social";
        w.Arrow("✕", new Vector2(588, 2), new Vector2(15, 14), () => w.Visible = false);
        string[] names = ["News", "Guild", "Alliance", "Friends", "LFGuild"];
        for (int t = 0; t < names.Length; t++)
        {
            var tab = (SocialTab)t;
            _socialTabs[t] = w.Button(names[t], new Vector2(10 + 72 * t, 24), 70, () => ShowSocialTab(tab, request: true), 17);
            var page = new Control { Size = w.Size, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
            w.AddChild(page);
            _socialPages[t] = page;
        }

        // News.
        Control news = _socialPages[0]!;
        string[] newsTitles = ["Realm vs Realm Global", "Realm vs Realm Local", "Player vs Enemy"];
        float[] newsY = [50, 163, 281];
        for (int i = 0; i < 3; i++)
        {
            SocialLabel(news, s, newsTitles[i], new Vector2(26, newsY[i] + 1), new Vector2(400, 17));
            _newsBoxes[i] = SocialText(news, s, new Vector2(12, newsY[i] + 13), new Vector2(585, 80));
        }
        SocialButton(w, news, "REFRESH", new Vector2(518, 50), RefreshSocialTab);

        // Guild.
        Control guild = _socialPages[1]!;
        (string Label, float X, float Y, float ValueX)[] guildFields =
        [
            ("Name:", 17, 48, 48), ("Members:", 215, 48, 264), ("Level:", 302, 48, 333), ("Money:", 368, 48, 405), ("Dues:", 520, 48, 549),
            ("House Lot:", 17, 64, 70), ("Bounty Points:", 109, 64, 181), ("Realm Points:", 253, 64, 319), ("Merit Points:", 390, 64, 452),
        ];
        for (int i = 0; i < guildFields.Length; i++)
        {
            (string label, float x, float y, float vx) = guildFields[i];
            // The XML's 150-wide labels run past the window at the right edge: kept inside (ours).
            SocialLabel(guild, s, label, new Vector2(x, y), new Vector2(System.Math.Min(150, 603 - x), 18));
            _guildValues[i] = SocialLabel(guild, s, "", new Vector2(vx, y), new Vector2(System.Math.Min(110, 603 - vx), 18), Colors.White);
        }
        SocialButton(w, guild, "COMMANDS", new Vector2(520, 61), null);
        _guildList = SocialTree(guild, s, new Vector2(15, 78), new Vector2(575, 202), ["Name", "Level", "Rank", "Class", "Group", "Zone", "Note"]);
        _guildOffline = SocialCheck(guild, s, "Show Offline", new Vector2(18, 284), () => RequestMembers(SocialTab.Guild, _social.GuildPage));
        SocialButton(w, guild, "PROMOTE", new Vector2(130, 282), null);
        SocialButton(w, guild, "DEMOTE", new Vector2(220, 282), null);
        SocialButton(w, guild, "NOTE", new Vector2(310, 282), null);
        SocialButton(w, guild, "SEND", new Vector2(400, 282), () => SendToSelected(_guildList));
        _guildPages = SocialPager(w, guild, s, new Vector2(488, 282), by => RequestMembers(SocialTab.Guild, _social.GuildPage + by));
        SocialButton(w, guild, "DEPLOY", new Vector2(15, 301), null);
        SocialLabel(guild, s, "Banner Status:", new Vector2(99, 304), new Vector2(150, 18));
        _guildBanner = SocialLabel(guild, s, "", new Vector2(173, 304), new Vector2(340, 18), Colors.White);
        SocialButton(w, guild, "REFRESH", new Vector2(520, 301), RefreshSocialTab);
        _guildMotd = SocialText(guild, s, new Vector2(15, 320), new Vector2(575, 75));

        // Alliance.
        Control alliance = _socialPages[2]!;
        SocialLabel(alliance, s, "Name:", new Vector2(17, 56), new Vector2(150, 18));
        _allianceName = SocialLabel(alliance, s, "", new Vector2(48, 56), new Vector2(200, 18), Colors.White);
        SocialLabel(alliance, s, "Members:", new Vector2(238, 56), new Vector2(150, 18));
        _allianceCount = SocialLabel(alliance, s, "", new Vector2(287, 56), new Vector2(100, 18), Colors.White);
        _allianceList = SocialTree(alliance, s, new Vector2(15, 78), new Vector2(575, 202), ["Name", "Level", "Class", "Group", "Zone", "Guild"]);
        SocialButton(w, alliance, "REFRESH", new Vector2(15, 282), RefreshSocialTab);
        _allianceOffline = SocialCheck(alliance, s, "Show Offline", new Vector2(290, 284), () => RequestMembers(SocialTab.Alliance, _social.AlliancePage));
        SocialButton(w, alliance, "SEND", new Vector2(400, 282), () => SendToSelected(_allianceList));
        _alliancePages = SocialPager(w, alliance, s, new Vector2(488, 282), by => RequestMembers(SocialTab.Alliance, _social.AlliancePage + by));
        _allianceMotd = SocialText(alliance, s, new Vector2(15, 300), new Vector2(575, 95));

        // Friends and LFGuild.
        Control friends = _socialPages[3]!, lfg = _socialPages[4]!;
        _socialFriendsList = SocialTree(friends, s, new Vector2(15, 50), new Vector2(575, 327), ["Name", "Level", "Class", "Zone / last played"]);
        SocialButton(w, friends, "REFRESH", new Vector2(15, 379), RefreshSocialTab);
        SocialButton(w, friends, "SEND", new Vector2(520, 379), () => SendToSelected(_socialFriendsList));
        _lfgList = SocialTree(lfg, s, new Vector2(15, 50), new Vector2(575, 327), ["Name", "Level", "Class", "Location"]);
        SocialButton(w, lfg, "REFRESH", new Vector2(15, 379), RefreshSocialTab);
        SocialButton(w, lfg, "INVITE", new Vector2(425, 379), null);
        SocialButton(w, lfg, "SEND", new Vector2(520, 379), () => SendToSelected(_lfgList));

        _socialWindow = w;
        overlay.AddChild(w);
        ShowSocialTab(_socialTab, request: false);
        foreach (SocialPart part in System.Enum.GetValues<SocialPart>())
            ShowSocialPart(part);
    }

    private static Label SocialLabel(Control page, float s, string text, Vector2 at, Vector2 size, Color? colour = null)
    {
        var l = new Label { Text = text, Position = at * s, ClipText = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        l.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(9 * s));
        l.AddThemeColorOverride("font_color", colour ?? new Color(192 / 255f, 192 / 255f, 192 / 255f));
        FixSize(l, size * s);
        page.AddChild(l);
        return l;
    }

    private static RichTextLabel SocialText(Control page, float s, Vector2 at, Vector2 size)
    {
        var t = new RichTextLabel { Position = at * s, Size = size * s, ScrollFollowing = false, MouseFilter = Control.MouseFilterEnum.Pass };
        t.AddThemeFontSizeOverride("normal_font_size", Mathf.RoundToInt(9 * s));
        t.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.3f), ContentMarginLeft = 3 * s, ContentMarginTop = 2 * s });
        page.AddChild(t);
        return t;
    }

    // A button on one tab's page (HudWindow.Button adds to the window; moved onto the page). No action: dimmed (not built).
    private static Button SocialButton(HudWindow w, Control page, string text, Vector2 at, System.Action? pressed)
    {
        Button b = w.Button(text, at, 70, pressed ?? (() => { }), 17);
        w.RemoveChild(b);
        page.AddChild(b);
        b.Disabled = pressed is null;
        return b;
    }

    private static CheckBox SocialCheck(Control page, float s, string text, Vector2 at, System.Action toggled)
    {
        var c = new CheckBox { Text = text, Position = at * s, FocusMode = Control.FocusModeEnum.None };
        c.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(9 * s));
        FixSize(c, new Vector2(100, 16) * s);
        c.Pressed += toggled;
        page.AddChild(c);
        return c;
    }

    // ◀ "n of m" ▶ at retail's places (arrows at +0 and +85, the numbers between).
    private Label SocialPager(HudWindow w, Control page, float s, Vector2 at, System.Action<int> turn)
    {
        Label back = w.Arrow("◀", at, new Vector2(16, 16), () => turn(-1));
        Label next = w.Arrow("▶", at + new Vector2(85, 0), new Vector2(16, 16), () => turn(1));
        foreach (Label a in new[] { back, next })
        {
            w.RemoveChild(a);
            page.AddChild(a);
        }
        return SocialLabel(page, s, "", at + new Vector2(21, 2), new Vector2(62, 16), Colors.White);
    }

    private static Tree SocialTree(Control page, float s, Vector2 at, Vector2 size, string[] columns)
    {
        var t = new Tree
        {
            Position = at * s, Size = size * s, HideRoot = true, Columns = columns.Length, ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row, FocusMode = Control.FocusModeEnum.None,
        };
        for (int c = 0; c < columns.Length; c++)
        {
            t.SetColumnTitle(c, columns[c]);
            t.SetColumnExpand(c, c == 0 || c == columns.Length - 1 || columns[c] is "Zone" or "Class");
        }
        t.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(9 * s));
        t.AddThemeFontSizeOverride("title_button_font_size", Mathf.RoundToInt(9 * s));
        t.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.4f) });
        t.CreateItem();
        page.AddChild(t);
        return t;
    }

    private static void FillTree(Tree? t, IEnumerable<string[]> rows)
    {
        if (t is null || !IsInstanceValid(t))
            return;
        t.Clear();
        TreeItem root = t.CreateItem();
        foreach (string[] row in rows)
        {
            TreeItem item = t.CreateItem(root);
            for (int c = 0; c < row.Length && c < t.Columns; c++)
                item.SetText(c, row[c]);
        }
    }

    // ----- opening, tabs and requests -----

    private void OpenSocial(SocialTab? tab = null)
    {
        if (_socialWindow is null || !IsInstanceValid(_socialWindow))
            return;
        if (_socialWindow.Visible && tab is null)
        {
            _socialWindow.Visible = false;
            return;
        }
        _socialWindow.Visible = true;
        SendLine("/gc info 2");   // which tabs may show
        ShowSocialTab(tab ?? _socialTab, request: true);
    }

    private void ShowSocialTab(SocialTab tab, bool request)
    {
        _socialTab = tab;
        for (int i = 0; i < _socialPages.Length; i++)
        {
            if (_socialPages[i] is Control p && IsInstanceValid(p))
                p.Visible = i == (int)tab;
            _socialTabs[i]?.AddThemeColorOverride("font_color", i == (int)tab ? Colors.White : new Color(0.6f, 0.62f, 0.66f));
        }
        if (request)
            RefreshSocialTab();
    }

    private void RefreshSocialTab()
    {
        Log.Print($"[social] request {_socialTab}");
        switch (_socialTab)
        {
            case SocialTab.News:
                SendLine("/news");
                break;
            case SocialTab.Guild:
                SendLine("/gc info 1");
                RequestMembers(SocialTab.Guild, _social.GuildPage);
                break;
            case SocialTab.Alliance:
                SendLine("/gc alliance 1");
                RequestMembers(SocialTab.Alliance, _social.AlliancePage);
                break;
            case SocialTab.Friends:
                SendLine("/friend window");
                break;
            case SocialTab.LookingForGuild:
                SendLine("/lfguild window");
                break;
        }
    }

    // /gc who window <sort> <page> <show offline> [1 = alliance]; sort 1 = by name.
    private void RequestMembers(SocialTab tab, int page)
    {
        int total = tab == SocialTab.Alliance ? _social.AllianceTotal : _social.GuildTotal;
        page = Mathf.Clamp(page, 1, SocialState.Pages(total));
        bool offline = (tab == SocialTab.Alliance ? _allianceOffline : _guildOffline)?.ButtonPressed == true;
        SendLine($"/gc who window 1 {page} {(offline ? 1 : 0)}{(tab == SocialTab.Alliance ? " 1" : "")}");
    }

    private void SendToSelected(Tree? list)
    {
        if (list?.GetSelected() is not TreeItem item || item.GetText(0) is not { Length: > 0 } name)
            return;
        _chatInput.Text = $"/send {name} ";
        _chatInput.GrabFocus();
        _chatInput.CaretColumn = _chatInput.Text.Length;
    }

    // ----- the server's lines -----

    // An 0xAF type-100 line (never chat).
    private void OnSocialLine(ChatMessage m)
    {
        SocialPart part = _social.Apply(m.Text);
        if (part != SocialPart.None)
            ShowSocialPart(part);
    }

    private void ShowSocialPart(SocialPart part)
    {
        if (_socialWindow is null || !IsInstanceValid(_socialWindow))
            return;
        switch (part)
        {
            case SocialPart.Permissions:
                _socialTabs[1]!.Disabled = !_social.GuildTab;
                _socialTabs[2]!.Disabled = !_social.AllianceTab;
                break;
            case SocialPart.News:
                for (int i = 0; i < 3; i++)
                    _newsBoxes[i]!.Text = string.Join("\n", _social.News.Where(n => n.Type == i).Select(n => $"{n.Age}  {n.Text}"));
                break;
            case SocialPart.GuildInfo when _social.Guild is GuildInfo g:
                string[] values = ["", _social.GuildTotal.ToString(), g.Level.ToString(), CoinText(g.Bank), g.Dues, g.HouseLot.ToString(),
                    g.Bounty.ToString(), g.RealmPoints.ToString(), g.Merit.ToString()];
                for (int i = 1; i < values.Length; i++)
                    _guildValues[i]!.Text = values[i];
                _guildValues[0]!.Text = _info is { } me ? PlayerInfo.Shown(me.GuildName) : "";
                _guildBanner!.Text = g.Banner;
                _guildMotd!.Text = string.IsNullOrEmpty(g.OfficerMotd) ? g.Motd : $"{g.Motd}\n{g.OfficerMotd}";
                break;
            case SocialPart.GuildMembers:
                FillTree(_guildList, _social.GuildMembers.Select(m => new[]
                    { m.Name, m.Level.ToString(), m.Rank, CharacterClasses.Name(m.ClassId), m.Group == "0" ? "" : m.Group, m.Where, m.Extra }));
                _guildPages!.Text = $"{_social.GuildPage}  of  {SocialState.Pages(_social.GuildTotal)}";
                _guildValues[1]!.Text = _social.GuildTotal.ToString();
                break;
            case SocialPart.AllianceInfo:
                _allianceName!.Text = _social.AllianceName;
                _allianceMotd!.Text = _social.AllianceMotd;
                break;
            case SocialPart.AllianceMembers:
                FillTree(_allianceList, _social.AllianceMembers.Select(m => new[]
                    { m.Name, m.Level.ToString(), CharacterClasses.Name(m.ClassId), m.Group == "0" ? "" : m.Group, m.Where, m.Extra }));
                _alliancePages!.Text = $"{_social.AlliancePage}  of  {SocialState.Pages(_social.AllianceTotal)}";
                _allianceCount!.Text = _social.AllianceTotal.ToString();
                break;
            case SocialPart.Friends:
                FillTree(_socialFriendsList, _social.Friends.Select(m => new[] { m.Name, m.Level.ToString(), CharacterClasses.Name(m.ClassId), m.Where }));
                break;
            case SocialPart.LookingForGuild:
                FillTree(_lfgList, _social.LookingForGuild.Select(m => new[] { m.Name, m.Level.ToString(), CharacterClasses.Name(m.ClassId), m.Where }));
                break;
        }
    }

    // Money as "Np Ng Ns Nc" without the zero parts (ours; "0c" for none).
    private static string CoinText(long copper)
    {
        (ushort m, ushort p, ushort g, ushort sv, ushort c) = Coins.Split(copper);
        string text = string.Join(" ", new[] { (m, "m"), (p, "p"), (g, "g"), (sv, "s"), (c, "c") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1}{x.Item2}"));
        return text.Length > 0 ? text : "0c";
    }

    // --social-demo (offline): the window with made-up lines (layout check only).
    private void SocialDemo()
    {
        foreach (string line in new[]
                 {
                     "P,1,0,0,0,0,0", "I,1,0,0,0,0,200,0,2,None,\"Use '/gu <text>' to talk in this starter guild.\",\"Type '/gc quit' to leave the guild.\"",
                     "TE,1,6,6", "E,1,6,Eodarms,1,14,8,0,\"11/26/2026\",\"\"", "E,2,6,Quitcheck,21,2,8,1,\"Camelot Hills\",\"\"",
                     "E,3,6,Spellcheck,20,7,8,0,\"11/30/2026\",\"\"", "TF", "F,0,Tradecheck,1,14,\"Camelot Hills\"",
                     "N,0,0,2h,\"Caer Benowyc has been captured by Midgard\"", "N,2,1,5m,\"Quitcheck has slain a dragon\"",
                 })
            OnSocialLine(new ChatMessage(ChatType.SocialInterface, line, false, false));
        OpenSocial(SocialTab.Guild);
    }
}
