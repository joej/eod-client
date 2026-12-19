// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the local ignore list (work list B11; chat note "@@", commands note). /ignore <name> adds the name to this
// character's list, or takes it off when it's there, and is also sent to the server (which keeps its own list and, with
// no name, shows it). A player's line ("@@") from an ignored name is dropped, except Staff lines; so are emotes from an
// ignored player. Names compare case-insensitively.
// /ignore alone shows the list in a text window ("Ignore List") and isn't sent; retail's added/removed lines (siege note
// part 2, question 8).
// As retail (siege note part 4): the whole name only, lower-cased with its first letter upper-cased ("tHOR" -> "Thor"),
// not checked against players in view or that it exists.
// Ours: the list is kept in our settings file (retail: [ignorelist] in <name>-<n>.ign).

using DaocProtocol.Packets;
using DaocProtocol.Session;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private List<string>? _ignored;
    private List<string> Ignored => _ignored ??= ClientSettings.IgnoreListOf(PlayerName);

    // True when handled here only; false when the command also goes to the server.
    private bool IgnoreCommand(string[] words)
    {
        if (words.Length < 2)
        {
            var lines = new List<string> { "", "You are currently ignoring", "sends, says, emotes and", "broadcasts from:", "" };
            lines.AddRange(Ignored);
            lines.AddRange(["", "To add or remove players", "from the IgnoreList, use:", "/IGNORE <NAME>"]);
            LocalTextWindow("Ignore List", lines);
            return true;
        }
        string name = words[1].ToLowerInvariant();
        name = name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : name;
        int at = Ignored.FindIndex(n => n.Equals(name, System.StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
            Ignored.RemoveAt(at);
        else
            Ignored.Add(name);
        ClientSettings.SaveIgnoreList(PlayerName, Ignored);
        Log.Print($"[chat] ignore list: {string.Join(", ", Ignored)}");
        Reply(at >= 0 ? $"[{name}] removed from your Ignore List." : $"[{name}] added to your Ignore List.");
        return false;
    }

    private bool IsIgnored(string? name) =>
        name is not null && Ignored.Exists(n => n.Equals(name, System.StringComparison.OrdinalIgnoreCase));

    // A player's chat line from an ignored name (Staff lines can't be ignored).
    private bool IgnoredLine(ChatMessage m) => m.Type != ChatType.Staff && IsIgnored(ChatRules.Sender(m));
}
