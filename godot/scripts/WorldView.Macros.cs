// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: macros (work list B11; quickbar note "Macros", kind 52). /macro <name> <text> keeps up to 100 per character;
// a macro on a quickbar slot runs its text as if typed (a /command, a local one, or a line to say), text cut to 255
// characters. A slot whose macro no longer exists does nothing.
// Retail (siege note part 5): 100 slots, the new macro takes the first free one without checking the name (a second
// macro of the same name), goes onto the cursor to drop on a quickbar; with all 100 used nothing happens and nothing is
// printed (as ours).
// Ours: a macro goes on a slot through the slot's right-click menu; a name already used replaces that macro (our slots
// find their macro by name, so two of one name would be ambiguous); the lines a set macro prints; names are one word. Fewer than 3 words gives
// retail's usage line (siege note part 2, question 9), so a macro can't be deleted yet (retail's way isn't known; a
// name can be reused).
// Kept in our settings file (retail: [Macros] Macro_<i>=<name>,<text> in the character's ini).

using Godot;

namespace EodClient;

public partial class WorldView
{
    private const int MaxMacros = 100, MacroTextMax = 255;

    private void MacroCommand(string line)
    {
        string[] parts = line.Split(' ', 3, System.StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || parts[1].Contains(','))
        {
            Reply("To set a macro, use /macro <name> <text>");
            return;
        }
        string name = parts[1];
        string text = parts[2].Trim();
        if (text.Length > MacroTextMax)
            text = text[..MacroTextMax];
        var macros = ClientSettings.MacrosOf(PlayerName);
        int at = macros.FindIndex(m => m.Name.Equals(name, System.StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
            macros[at] = (name, text);
        else if (macros.Count >= MaxMacros)
            return;   // retail: nothing happens, nothing is printed
        else
            macros.Add((name, text));
        ClientSettings.SaveMacros(PlayerName, macros);
        Log.Print($"[macro] {name} = {text}");
        Reply($"Macro {name} set. Right-click a quickbar slot to place it.");   // (ours)
    }

    private void RunMacro(string name)
    {
        var macros = ClientSettings.MacrosOf(PlayerName);
        int at = macros.FindIndex(m => m.Name.Equals(name, System.StringComparison.OrdinalIgnoreCase));
        if (at < 0)
        {
            Log.Print($"[macro] {name}: no such macro");
            return;
        }
        Log.Print($"[macro] {name}: {macros[at].Text}");
        OnChatSubmitted(macros[at].Text);
    }
}
