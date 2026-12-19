// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: quickbinds (work list B11; style-arrows and quickbar-keys note; siege note part 2, question 10). /qbind <bank>
// <slot> [bar] binds the next key pressed (with its modifiers) to that exact quickbar slot, whatever page the bar shows;
// /qunbind <bank> <slot> <bar> removes it; /qbind alone lists them in a text window. Bank and slot run 1–10, bar 1–3 (bar 1
// when left out). A bound key uses its slot before the number keys are looked at. As retail: a key bound to a key action
// is refused, and a qbind whose key a key action took later is listed "(conflict, disabled)" and does nothing; a key
// already bound to another slot moves ("changed from"); retail's lines.
// Ours: the "press a key" prompt; Esc cancels a pending /qbind (retail likely refuses it as a bound key, inferred);
// "/qunbind all" for retail's clear-all line (its form isn't known); kept in our settings file (retail: [QuickBinds]
// Qbind<NNN>=<scancode>,<modifiers> in the character's ini).

using System.Linq;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private string? _qbindPending;   // "bar.page.slot" waiting for its key
    private System.Collections.Generic.Dictionary<string, long>? _qbinds;   // read once, written through on change
    private System.Collections.Generic.Dictionary<string, long> Quickbinds => _qbinds ??= ClientSettings.QuickbindsOf(PlayerName);

    private const string QbindInvalid =
        "Invalid bank/slot (must be a number between 1-10) or quickbar (not greater than 3) for quickbinding";

    private void QbindCommand(string[] words)
    {
        if (words.Length == 1)
        {
            var lines = new System.Collections.Generic.List<string>();
            var binds = Quickbinds;
            if (binds.Count == 0)
                lines.Add("There are no keys currently set as quickbinds.");
            foreach ((string slot, long key) in binds.OrderBy(b => b.Key))
                if (slot.Split('.') is [string bar, string page, string n])
                    lines.Add($"Quickbar #{bar} bank #{page} Slot #{n}: {KeyName(key)}{(QbindConflict(key) ? " (conflict, disabled)" : "")}");
            lines.Add("");
            lines.Add("Usage: /qbind [[qbar bank#] [qbar slot#] [qbar#(defaults to 1)]");
            lines.Add("Example: \"/qbind 1 2 1\" to bind quickbar bank #1 slot #2 in bar #1 to a key.");
            lines.Add("Use \"/qunbind # # #\" to remove a quickbinding.");
            LocalTextWindow("/qbind Quickbinding Keys", lines);
            return;
        }
        if (QbindSlot(words, barRequired: false) is not string at)
        {
            Reply(QbindInvalid);
            return;
        }
        _qbindPending = at;
        Reply($"Press the key to bind to {QbindName(at)} (Esc cancels).");   // (ours)
    }

    private void QunbindCommand(string[] words)
    {
        var binds = Quickbinds;
        if (words.Length == 2 && words[1].Equals("all", System.StringComparison.OrdinalIgnoreCase))
        {
            binds.Clear();
            ClientSettings.SaveQuickbinds(PlayerName, binds);
            Reply("All quickbinds cleared.");
            return;
        }
        if (QbindSlot(words, barRequired: true) is not string at)
        {
            Reply(QbindInvalid);
            return;
        }
        Reply(binds.Remove(at) ? $"Cleared quickbind for {QbindName(at)}" : $"There was nothing bound to {QbindName(at)}.");
        ClientSettings.SaveQuickbinds(PlayerName, binds);
    }

    // A key action bound to the same key wins over a quickbind.
    private static bool QbindConflict(long key) => KeyBindings.ActionFor((Key)key) is not null;

    private static string KeyName(long key) => OS.GetKeycodeString((Key)key);

    // "bar.page.slot" (1-based) from /qbind's bank, slot and bar.
    private static string? QbindSlot(string[] words, bool barRequired)
    {
        if (words.Length < (barRequired ? 4 : 3) || !int.TryParse(words[1], out int bank) || !int.TryParse(words[2], out int slot))
            return null;
        int bar = 1;
        if (words.Length > 3 && !int.TryParse(words[3], out bar))
            return null;
        return bank is >= 1 and <= BarPages && slot is >= 1 and <= BarSlots && bar is >= 1 and <= Bars ? $"{bar}.{bank}.{slot}" : null;
    }

    // Retail's wording: "bank #1 slot #2 quickbar #1".
    private static string QbindName(string at) => at.Split('.') is [string bar, string page, string slot]
        ? $"bank #{page} slot #{slot} quickbar #{bar}" : at;

    // A key press: binds a pending /qbind, or uses the slot it is bound to.
    private bool QuickbindKey(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } k
            || k.Keycode is Key.Shift or Key.Ctrl or Key.Alt or Key.Meta or Key.Unknown)
            return false;
        long key = (long)k.GetKeycodeWithModifiers();
        var binds = Quickbinds;
        if (_qbindPending is string at)
        {
            _qbindPending = null;
            if (k.Keycode == Key.Escape)
            {
                Reply("Quickbind cancelled.");   // (ours)
                return true;
            }
            if (KeyBindings.ActionFor((Key)key) is ControlAction taken)
            {
                // Retail's line; its trailing %s is the empty string (siege note part 4).
                Reply($"The key '{KeyName(key)}' is already bound to '{KeyBindings.Label(taken)}'. ");
                return true;
            }
            string? before = binds.FirstOrDefault(b => b.Value == key).Key;
            if (before == at)
            {
                Reply($"Key '{KeyName(key)}' was already bound to {QbindName(at)}");
                return true;
            }
            if (before is not null)
                binds.Remove(before);
            binds[at] = key;
            ClientSettings.SaveQuickbinds(PlayerName, binds);
            Log.Print($"[quickbar] qbind {at} = {KeyName(key)}");
            Reply($"Key '{KeyName(key)}' bound to {QbindName(at)}{(before is null ? "" : $" (changed from {QbindName(before)})")}");
            return true;
        }
        string? slot = binds.FirstOrDefault(b => b.Value == key).Key;
        if (slot is null || QbindConflict(key))
            return false;   // a key action took the key: the quickbind is disabled
        long now = System.Environment.TickCount64;
        if (_lastSlotUse.Key == slot && now - _lastSlotUse.Ms < 250)
            return true;
        _lastSlotUse = (slot, now);
        Log.Print($"[quickbar] quickbind {OS.GetKeycodeString((Key)key)}: {slot}");
        UseQuickbarEntry(ClientSettings.QuickbarSlot(PlayerName, slot));
        return true;
    }
}
