// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the online-friends list (S→C 0xC5, 0xC6) and retail's Mini-Friends window ("Friends Monitor",
// ui/atlantis/minifriends_window.xml: 128 x 96, a text area at (6, 18) 116 x 65), shown from Interface Elements.
// - 0xC5 replaces the list; 0xC6 flag 1 adds a name with "Your friend %s just entered the game.", flag 0 removes it with
//   "Your friend %s just left the game." (retail rules, RE/86). Against OpenDAoC the list holds only the friend who logged
//   in last: it sends 0xC5 with that one name.
// - One name per line, in the order received (ours: the XML's adapter text format isn't known); the window doesn't resize
//   yet (the XML allows it). The chat lines go out as System (ours).
// Not built: the Social window's friends tab (0xAF type 100 TF / F records), the menu bar's FRIENDS button.

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private readonly List<string> _onlineFriends = [];
    private bool _showFriends = ClientSettings.WindowShown("mini_friends", false);
    private HudWindow? _friendsWindow;
    private ItemList? _friendsList;

    private void OnFriendsListed(FriendsList m)
    {
        _onlineFriends.Clear();
        _onlineFriends.AddRange(m.Names);
        GD.Print($"[friends] list: {string.Join(", ", _onlineFriends)}");
        ShowFriends();
    }

    private void OnFriendChanged(FriendChange m)
    {
        if (m.Name.Length == 0)
            return;
        // (ours) Whether the client also edits its list on 0xC6 isn't known; we keep it in step with the line.
        _onlineFriends.RemoveAll(n => n.Equals(m.Name, StringComparison.OrdinalIgnoreCase));
        if (m.Online && _onlineFriends.Count < FriendsList.MaxNames)
            _onlineFriends.Add(m.Name);
        string line = $"Your friend {m.Name} just {(m.Online ? "entered" : "left")} the game.";
        GD.Print($"[friends] {line}");
        AddChatLine(line, DaocProtocol.Packets.ChatType.System, null);
        ShowFriends();
    }

    private void BuildFriendsWindow(CanvasLayer overlay)
    {
        float s = UiScale;
        var w = new HudWindow("mini_friends", new Vector2(128, 96), s, screen => new Vector2(screen.X - 128 - 200, 55))
        {
            Visible = _showFriends,
        };
        Label title = w.Label(new Vector2(12, 2), new Vector2(104, 14), 10, centred: true);
        title.Text = "Friends Monitor";
        w.Arrow("✕", new Vector2(110, 0), new Vector2(16, 14), () =>
        {
            _showFriends = Flip("mini_friends", true);
            ApplyElementWindows();
        });
        _friendsList = Styled(new ItemList(), w, s, new Vector2(6, 18), new Vector2(116, 65));
        _friendsList.SelectMode = ItemList.SelectModeEnum.Single;
        _friendsWindow = w;
        overlay.AddChild(w);
        ShowFriends();
    }

    private void ShowFriends()
    {
        if (_friendsList is null || !IsInstanceValid(_friendsList))
            return;
        _friendsList.Clear();
        foreach (string name in _onlineFriends)
            _friendsList.AddItem(name, null, selectable: false);
    }
}
