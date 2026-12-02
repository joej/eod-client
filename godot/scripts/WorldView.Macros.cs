// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: macros (work list B11; quickbar note "Macros", kind 52). /macro <name> <text> keeps up to 100 per character;
// a macro on a quickbar slot runs its text as if typed (a /command, a local one, or a line to say), text cut to 255
// characters. A slot whose macro no longer exists does nothing.
// Ours: a macro goes on a slot through the slot's right-click menu (retail puts the new macro on the cursor, inferred);
// a name already used replaces that macro; /macro <name> alone deletes it; the lines /macro prints; names are one word.
// Kept in our settings file (retail: [Macros] Macro_<i>=<name>,<text> in the character's ini).

using Godot;

namespace EodClient;

public partial class WorldView
{
    private const int MaxMacros = 100, MacroTextMax = 255;

    private void MacroCommand(string line)
    {
        string[] parts = line.Split(' ', 3, System.StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[1].Contains(','))
        {
            Reply("Usage: /macro <name> <text>");   // (ours)
            return;
        }
        string name = parts[1];
        string text = parts.Length > 2 ? parts[2].Trim() : "";
        if (text.Length > MacroTextMax)
            text = text[..MacroTextMax];
        var macros = ClientSettings.MacrosOf(PlayerName);
        int at = macros.FindIndex(m => m.Name.Equals(name, System.StringComparison.OrdinalIgnoreCase));
        if (text.Length == 0)
        {
            if (at < 0)
            {
                Reply($"You have no macro named {name}.");   // (ours)
                return;
            }
            macros.RemoveAt(at);
            ClientSettings.SaveMacros(PlayerName, macros);
            Reply($"Macro {name} deleted.");   // (ours)
            return;
        }
        if (at >= 0)
            macros[at] = (name, text);
        else if (macros.Count >= MaxMacros)
        {
            Reply("You can't have more than 100 macros.");   // (ours)
            return;
        }
        else
            macros.Add((name, text));
        ClientSettings.SaveMacros(PlayerName, macros);
        GD.Print($"[macro] {name} = {text}");
        Reply($"Macro {name} set. Right-click a quickbar slot to place it.");   // (ours)
    }

    private void RunMacro(string name)
    {
        var macros = ClientSettings.MacrosOf(PlayerName);
        int at = macros.FindIndex(m => m.Name.Equals(name, System.StringComparison.OrdinalIgnoreCase));
        if (at < 0)
        {
            GD.Print($"[macro] {name}: no such macro");
            return;
        }
        GD.Print($"[macro] {name}: {macros[at].Text}");
        OnChatSubmitted(macros[at].Text);
    }
}
