// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: quickbinds (work list B11; style-arrows and quickbar-keys note). /qbind <bank> <slot> [bar] binds the next key
// pressed (with its modifiers) to that exact quickbar slot, whatever page the bar shows; /qunbind <bank> <slot> <bar>
// removes it; /qbind alone lists them. Bank and slot run 1–10, bar 1–3 (bar 1 when left out). A bound key uses its slot
// before the number keys are looked at.
// Ours: the lines these print; Esc cancels a pending /qbind; a key bound twice moves to the newer slot; kept in our
// settings file (retail: [QuickBinds] Qbind<NNN>=<scancode>,<modifiers> in the character's ini).

using System.Linq;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private string? _qbindPending;   // "bar.page.slot" waiting for its key
    private System.Collections.Generic.Dictionary<string, long>? _qbinds;   // read once, written through on change
    private System.Collections.Generic.Dictionary<string, long> Quickbinds => _qbinds ??= ClientSettings.QuickbindsOf(PlayerName);

    private void QbindCommand(string[] words)
    {
        if (words.Length == 1)
        {
            var binds = Quickbinds;
            if (binds.Count == 0)
                Reply("You have no quickbinds.");   // (ours)
            foreach ((string slot, long key) in binds.OrderBy(b => b.Key))
                Reply($"{QbindName(slot)}: {OS.GetKeycodeString((Key)key)}");
            return;
        }
        if (QbindSlot(words, barRequired: false) is not string at)
        {
            Reply("Usage: /qbind <bank 1-10> <slot 1-10> [bar 1-3]");   // (ours)
            return;
        }
        _qbindPending = at;
        Reply($"Press the key to bind to {QbindName(at)} (Esc cancels).");   // (ours)
    }

    private void QunbindCommand(string[] words)
    {
        if (QbindSlot(words, barRequired: true) is not string at)
        {
            Reply("Usage: /qunbind <bank 1-10> <slot 1-10> <bar 1-3>");   // (ours)
            return;
        }
        var binds = Quickbinds;
        Reply(binds.Remove(at) ? $"{QbindName(at)} is no longer bound." : $"{QbindName(at)} has no quickbind.");   // (ours)
        ClientSettings.SaveQuickbinds(PlayerName, binds);
    }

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

    private static string QbindName(string at) => at.Split('.') is [string bar, string page, string slot]
        ? $"quickbar {bar}, bank {page}, slot {slot}" : at;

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
            foreach (string old in binds.Where(b => b.Value == key).Select(b => b.Key).ToList())
                binds.Remove(old);
            binds[at] = key;
            ClientSettings.SaveQuickbinds(PlayerName, binds);
            GD.Print($"[quickbar] qbind {at} = {OS.GetKeycodeString((Key)key)}");
            Reply($"{OS.GetKeycodeString((Key)key)} is bound to {QbindName(at)}.");   // (ours)
            return true;
        }
        string? slot = binds.FirstOrDefault(b => b.Value == key).Key;
        if (slot is null)
            return false;
        long now = System.Environment.TickCount64;
        if (_lastSlotUse.Key == slot && now - _lastSlotUse.Ms < 250)
            return true;
        _lastSlotUse = (slot, now);
        GD.Print($"[quickbar] quickbind {OS.GetKeycodeString((Key)key)}: {slot}");
        UseQuickbarEntry(ClientSettings.QuickbarSlot(PlayerName, slot));
        return true;
    }
}
