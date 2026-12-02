// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the local ignore list (work list B11; chat note "@@", commands note). /ignore <name> adds the name to this
// character's list, or takes it off when it's there, and is also sent to the server (which keeps its own list and, with
// no name, shows it). A player's line ("@@") from an ignored name is dropped, except Staff lines; so are emotes from an
// ignored player. Names compare case-insensitively.
// Ours: the name is taken as typed (the server also matches part of a name); the lines saying it was added or removed;
// the list is kept in our settings file (retail: [ignorelist] in <name>-<n>.ign).

using DaocProtocol.Packets;
using DaocProtocol.Session;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private List<string>? _ignored;
    private List<string> Ignored => _ignored ??= ClientSettings.IgnoreListOf(PlayerName);

    private void IgnoreCommand(string[] words)
    {
        if (words.Length < 2)
            return;   // the server shows its list
        string name = words[1];
        int at = Ignored.FindIndex(n => n.Equals(name, System.StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
            Ignored.RemoveAt(at);
        else
            Ignored.Add(name);
        ClientSettings.SaveIgnoreList(PlayerName, Ignored);
        GD.Print($"[chat] ignore list: {string.Join(", ", Ignored)}");
        Reply(at >= 0 ? $"{name} is no longer ignored." : $"{name} is now ignored.");   // (ours)
    }

    private bool IsIgnored(string? name) =>
        name is not null && Ignored.Exists(n => n.Equals(name, System.StringComparison.OrdinalIgnoreCase));

    // A player's chat line from an ignored name (Staff lines can't be ignored).
    private bool IgnoredLine(ChatMessage m) => m.Type != ChatType.Staff && IsIgnored(ChatRules.Sender(m));
}
