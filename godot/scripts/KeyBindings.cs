// SPDX-License-Identifier: GPL-3.0-or-later
//
// Which keys and mouse buttons drive which actions, by preset (docs/controls.md; docs/ui-windows.md "Keys"): retail's
// RPG (the default: W/S, A/D turn, Q/E strafe), MMO (A/D strafe, arrows turn) and FPS (E/D, S/F strafe, arrows turn),
// and the 2001 manual's classic layout (arrows, right/left mouse button forward/back), which takes RPG's other keys.
// A key may carry modifiers (Godot's KeyModifierMask bits, e.g. Shift+Y): movement keys are held and ignore them,
// the others need exactly their modifiers (retail's rule).
// The keyboard's size (full, TKL, 75 %, 65 %, 60 %) takes the preset's keys that size lacks off their actions, and gives
// a few of those actions a substitute (ours, not retail's: retail's presets assume a full keyboard).

using System.Collections.Generic;
using System.Linq;
using Godot;

namespace EodClient;

public enum ControlAction
{
    Forward, Back, TurnLeft, TurnRight, StrafeLeft, StrafeRight, Jump, Sprint, AutoRun, AttackMode, Map, Torch, ResetCamera, ToggleInterface,
    TargetEnemy, TargetFriend, Consider, TargetGroup1, TargetGroup2, TargetGroup3, TargetGroup4, TargetGroup5, TargetGroup6,
    TargetGroup7, TargetGroup8, LastAttacker, Sell, NearestLoot, TargetObject, Destroy, Get, GroundTarget, QuestJournal, ChatLog,
    ShowInventory, ShowStats, ShowGroup, ShowSpells, ShowSkills, ShowCombat,
}

public static class KeyBindings
{
    // Retail's shipped presets (keyboard.dat's rpgdefault, mmodefault, fpsdefault: daoc-re, 2026-11-06) and the 2001
    // manual's default. Walk (RPG: Scroll Lock; FPS/MMO: Shift+K) waits for the walk speed (W41).
    public static readonly string[] Presets = ["rpg", "mmo", "fps", "classic"];

    private static (Key[] Keys, MouseButton[] Buttons) K(params Key[] keys) => (keys, []);

    /// <summary>Movement actions are read while held and ignore modifiers; the rest are presses with exact modifiers.</summary>
    public static bool IsHeldAction(ControlAction a) => a <= ControlAction.Jump;

    private static Key Shift(Key k) => k | (Key)KeyModifierMask.MaskShift;
    private static Key Alt(Key k) => k | (Key)KeyModifierMask.MaskAlt;
    private static Key Ctrl(Key k) => k | (Key)KeyModifierMask.MaskCtrl;

    // One preset: movement, then retail's defaults for the other actions (keyboard.dat, daoc-re 2026-11-13).
    private static Dictionary<ControlAction, (Key[] Keys, MouseButton[] Buttons)> Layout(Key forward, Key back, Key[] turnLeft,
        Key[] turnRight, Key strafeLeft, Key strafeRight, Key[] runlock, Key sprint, Key combat, Key torch, Key resetCamera,
        Key targetFriend, bool rpgTargets, Key[] nearestLoot, Key[] targetObject, Key get) => new()
    {
        [ControlAction.Forward] = K(forward), [ControlAction.Back] = K(back),
        [ControlAction.TurnLeft] = K(turnLeft), [ControlAction.TurnRight] = K(turnRight),
        [ControlAction.StrafeLeft] = K(strafeLeft), [ControlAction.StrafeRight] = K(strafeRight),
        [ControlAction.Jump] = K(Key.Space), [ControlAction.Sprint] = K(sprint), [ControlAction.AutoRun] = K(runlock),
        [ControlAction.AttackMode] = K(combat), [ControlAction.Map] = K(Key.M), [ControlAction.Torch] = K(torch),
        [ControlAction.ResetCamera] = K(resetCamera), [ControlAction.ToggleInterface] = K(Alt(Key.Z)),
        // Targeting: Tab and Shift+Tab (Last Attacker) in every preset; Consider and the group keys only in RPG (MMO and FPS leave them unbound).
        [ControlAction.TargetEnemy] = K(Key.Tab), [ControlAction.TargetFriend] = K(targetFriend),
        [ControlAction.LastAttacker] = K(Shift(Key.Tab)),
        [ControlAction.Sell] = K(Shift(Key.S)),   // every preset (keyboard note, slot 29)
        // Nearest Loot (slot 72) and Target Object (26) by preset; Destroy (38) Shift+D in every one.
        [ControlAction.NearestLoot] = K(nearestLoot), [ControlAction.TargetObject] = K(targetObject),
        [ControlAction.Destroy] = K(Shift(Key.D)),
        [ControlAction.Get] = K(get),   // slot 21: G, or = in FPS
        [ControlAction.Consider] = rpgTargets ? K(Key.F6) : K(),
        [ControlAction.TargetGroup1] = rpgTargets ? K(Key.F1) : K(), [ControlAction.TargetGroup2] = rpgTargets ? K(Key.F2) : K(),
        [ControlAction.TargetGroup3] = rpgTargets ? K(Key.F3) : K(), [ControlAction.TargetGroup4] = rpgTargets ? K(Key.F4) : K(),
        [ControlAction.TargetGroup5] = rpgTargets ? K(Shift(Key.F1)) : K(), [ControlAction.TargetGroup6] = rpgTargets ? K(Shift(Key.F2)) : K(),
        [ControlAction.TargetGroup7] = rpgTargets ? K(Shift(Key.F3)) : K(), [ControlAction.TargetGroup8] = rpgTargets ? K(Shift(Key.F4)) : K(),
    };

    // Turning in MMO/FPS: the arrows; retail forces NumLock off, so keypad 4/6 turn too.
    private static readonly Key[] TurnL = [Key.Left, Key.Kp4], TurnR = [Key.Right, Key.Kp6];

    private static readonly Dictionary<string, Dictionary<ControlAction, (Key[] Keys, MouseButton[] Buttons)>> Tables = new()
    {
        ["rpg"] = Layout(Key.W, Key.S, [Key.A], [Key.D], Key.Q, Key.E, [Key.Numlock], Key.V, Key.Quoteleft, Key.T, Key.Kp5, Ctrl(Key.Tab), true, [Key.F7], [Key.F8], Key.G),
        // MMO and FPS: Runlock is T / Y with NumLock as the second bind (Run Lock 2).
        ["mmo"] = Layout(Key.W, Key.S, TurnL, TurnR, Key.A, Key.D, [Key.T, Key.Numlock], Key.F, Key.X, Shift(Key.Y), Key.Z, Ctrl(Key.Tab), false, [Key.H], [Shift(Key.H)], Key.G),
        ["fps"] = Layout(Key.E, Key.D, TurnL, TurnR, Key.S, Key.F, [Key.Y, Key.Numlock], Key.G, Key.C, Shift(Key.Y), Key.X, Key.Quoteleft, false, [Key.Minus], [Shift(Key.Minus)], Key.Equal),   // Nearest Loot "-" is the minus key
        // 2001 manual: arrows, and the mouse buttons walk (right forward, left back); the rest as RPG.
        ["classic"] = Layout(Key.Up, Key.Down, [Key.Left], [Key.Right], Key.Q, Key.W, [Key.Numlock], Key.V, Key.Quoteleft, Key.T, Key.Kp5,
            Ctrl(Key.Tab), true, [Key.F7], [Key.F8], Key.G),
    };

    static KeyBindings()
    {
        Tables["classic"][ControlAction.Forward] = ([Key.Up], [MouseButton.Right]);
        Tables["classic"][ControlAction.Back] = ([Key.Down], [MouseButton.Left]);
        Tables["classic"][ControlAction.Jump] = K(Key.A);
        // Reset Camera: retail's Num 5 (RPG) or D (classic), plus Home and \ in both (ours, owner 2026-12-25): a
        // keyboard without a number pad still has a reset key even when its size is left at "full".
        Tables["rpg"][ControlAction.ResetCamera] = K(Key.Kp5, Key.Home, Key.Backslash);
        Tables["classic"][ControlAction.ResetCamera] = K(Key.D, Key.Home, Key.Backslash);
        // Ground Target (slot 44): F5 in RPG (and the classic layout), C in MMO, Alt+A in FPS (keyboard note).
        Tables["rpg"][ControlAction.GroundTarget] = K(Key.F5);
        Tables["classic"][ControlAction.GroundTarget] = K(Key.F5);
        Tables["mmo"][ControlAction.GroundTarget] = K(Key.C);
        Tables["fps"][ControlAction.GroundTarget] = K(Alt(Key.A));
        foreach (string preset in new[] { "rpg", "classic", "mmo", "fps" })
            Tables[preset][ControlAction.QuestJournal] = K(Key.J);   // slot 82, J in every preset (keyboard note)
        foreach (string preset in new[] { "rpg", "classic", "mmo", "fps" })
            Tables[preset][ControlAction.ChatLog] = K(Ctrl(Key.L));   // slot 37, Ctrl+L in every preset (keyboard note)
        // The character window's pages (slots 31, 30, 32, 28, 40, 41): press opens it at that page, again closes it.
        foreach (string preset in new[] { "rpg", "classic" })
            (Tables[preset][ControlAction.ShowInventory], Tables[preset][ControlAction.ShowStats], Tables[preset][ControlAction.ShowGroup],
             Tables[preset][ControlAction.ShowSpells], Tables[preset][ControlAction.ShowSkills], Tables[preset][ControlAction.ShowCombat]) =
                (K(Key.I), K(Key.C), K(Key.O), K(Key.K), K(Key.P), K(Key.L));
        foreach (string preset in new[] { "mmo", "fps" })
            (Tables[preset][ControlAction.ShowInventory], Tables[preset][ControlAction.ShowStats], Tables[preset][ControlAction.ShowGroup],
             Tables[preset][ControlAction.ShowSpells], Tables[preset][ControlAction.ShowSkills], Tables[preset][ControlAction.ShowCombat]) =
                (K(preset == "mmo" ? Key.B : Ctrl(Key.B)), K(Ctrl(Key.C)), K(Ctrl(Key.G)), K(Ctrl(Key.S)), K(Ctrl(Key.D)), K(Ctrl(Key.A)));
    }

    private static string? _preset;

    /// <summary>The layout in use (read from the settings once; setting it saves it). An unknown name is RPG.</summary>
    public static string Preset
    {
        get => _preset ??= Tables.ContainsKey(ClientSettings.Controls) ? ClientSettings.Controls : "rpg";
        set => ClientSettings.Controls = _preset = value;
    }

    private static Dictionary<ControlAction, (Key[] Keys, MouseButton[] Buttons)> Table => Adapted(Preset, Keyboard);

    // --- keyboard sizes ---

    /// <summary>Keyboard sizes, largest first: full, tenkeyless (no number pad), 75 %, 65 %, 60 %.</summary>
    public static readonly string[] Keyboards = ["full", "tkl", "75", "65", "60"];

    public static string KeyboardLabel(string size) => size switch
    {
        "tkl" => "Tenkeyless (no number pad)", "75" => "75 %", "65" => "65 % (no F keys)", "60" => "60 % (no F keys or arrows)",
        _ => "Full size",
    };

    private static string? _keyboard;

    /// <summary>The keyboard's size (read from the settings once; setting it saves it). Unknown is full size.</summary>
    public static string Keyboard
    {
        get => _keyboard ??= System.Array.IndexOf(Keyboards, ClientSettings.KeyboardSize) >= 0 ? ClientSettings.KeyboardSize : "full";
        set => ClientSettings.KeyboardSize = _keyboard = value;
    }

    private static readonly Key[] NumberPad =
    [
        Key.Numlock, Key.Kp0, Key.Kp1, Key.Kp2, Key.Kp3, Key.Kp4, Key.Kp5, Key.Kp6, Key.Kp7, Key.Kp8, Key.Kp9,
        Key.KpAdd, Key.KpSubtract, Key.KpMultiply, Key.KpDivide, Key.KpPeriod, Key.KpEnter,
    ];

    // What each size has no key for (without its Fn layer), counted from the full layout down. A compact board's Fn
    // layer may still give some of these (often the F keys on the number row), but a default shouldn't need it.
    private static HashSet<Key> Missing(string size)
    {
        int rank = System.Array.IndexOf(Keyboards, size);
        var missing = new HashSet<Key>();
        if (rank >= 1)
            missing.UnionWith(NumberPad);
        if (rank >= 2)
            missing.UnionWith([Key.Scrolllock, Key.Pause, Key.Print, Key.Insert]);
        if (rank >= 3)
            missing.UnionWith([Key.F1, Key.F2, Key.F3, Key.F4, Key.F5, Key.F6, Key.F7, Key.F8, Key.F9, Key.F10, Key.F11,
                Key.F12, Key.Home, Key.End]);
        if (rank >= 4)
            missing.UnionWith([Key.Up, Key.Down, Key.Left, Key.Right, Key.Pageup, Key.Pagedown, Key.Delete]);
        return missing;
    }

    private static bool IsMissing(Key k, HashSet<Key> missing) => missing.Contains(k & (Key)KeyModifierMask.CodeMask);

    // Substitutes (ours) for an action whose preset keys are all missing, the first one the keyboard has. Only RPG (and
    // the classic layout, which takes RPG's keys) needs them: its autorun and target keys sit on the number pad and the
    // F row (camera reset needs none: Home and \ are bound in every size). The keys are ones RPG leaves free: Y is
    // FPS's autorun, H and Shift+H MMO's loot and object keys. Consider and the group keys get none, as MMO and FPS
    // leave them unbound.
    private static readonly Dictionary<ControlAction, Key[]> RpgSubstitutes = new()
    {
        [ControlAction.AutoRun] = [Key.Y],
        [ControlAction.GroundTarget] = [Shift(Key.G)],
        [ControlAction.NearestLoot] = [Key.H],
        [ControlAction.TargetObject] = [Shift(Key.H)],
    };

    private static readonly Dictionary<(string, string), Dictionary<ControlAction, (Key[] Keys, MouseButton[] Buttons)>> AdaptedTables = [];

    // The preset as this keyboard has it: missing keys dropped, substitutes where nothing is left.
    private static Dictionary<ControlAction, (Key[] Keys, MouseButton[] Buttons)> Adapted(string preset, string size)
    {
        if (AdaptedTables.TryGetValue((preset, size), out var cached))
            return cached;
        HashSet<Key> missing = Missing(size);
        var table = new Dictionary<ControlAction, (Key[] Keys, MouseButton[] Buttons)>();
        foreach ((ControlAction action, (Key[] keys, MouseButton[] buttons)) in Tables[preset])
        {
            Key[] kept = [.. keys.Where(k => !IsMissing(k, missing))];
            if (kept.Length == 0 && keys.Length > 0 && preset is "rpg" or "classic"
                && RpgSubstitutes.TryGetValue(action, out Key[]? subs) && subs.FirstOrDefault(k => !IsMissing(k, missing)) is var sub
                && sub != Key.None)
                kept = [sub];
            table[action] = (kept, buttons);
        }
        return AdaptedTables[(preset, size)] = table;
    }

    /// <summary>Every preset on every keyboard size: a key the size lacks, or one key on two actions. Empty = fine.
    /// Run headless with --keys-check.</summary>
    public static List<string> Check()
    {
        var problems = new List<string>();
        foreach (string preset in Presets)
            foreach (string size in Keyboards)
            {
                HashSet<Key> missing = Missing(size);
                var seen = new Dictionary<Key, ControlAction>();
                foreach ((ControlAction action, (Key[] keys, _)) in Adapted(preset, size))
                    foreach (Key k in keys)
                    {
                        if (IsMissing(k, missing))
                            problems.Add($"{preset}/{size}: {action} on {OS.GetKeycodeString(k)}, which this keyboard lacks");
                        if (seen.TryGetValue(k, out ControlAction other))
                            problems.Add($"{preset}/{size}: {OS.GetKeycodeString(k)} on both {other} and {action}");
                        seen[k] = action;
                    }
            }
        return problems;
    }

    /// <summary>What a size changes in a preset, one line per action: for the Keyboard tab and --keys-check.</summary>
    public static IEnumerable<string> Changes(string preset, string size)
    {
        var full = Tables[preset];
        foreach ((ControlAction action, (Key[] keys, _)) in Adapted(preset, size))
            if (!keys.SequenceEqual(full[action].Keys))
                yield return $"{Label(action)}: {Names(full[action].Keys)} → {(keys.Length == 0 ? "no key" : Names(keys))}";
    }

    private static string Names(Key[] keys) => string.Join(", ", keys.Select(OS.GetKeycodeString));

    // The player's own keys per action (ClientSettings "keys"), over the preset: retail's rule (user.dat first, the
    // preset only for actions left unbound). An empty array is "no key".
    private static Dictionary<ControlAction, Key[]>? _own;
    private static Dictionary<ControlAction, Key[]> Own => _own ??= ClientSettings.LoadKeys();

    /// <summary>What each action is called in the keyboard settings.</summary>
    public static string Label(ControlAction a) => a switch
    {
        ControlAction.Forward => "Move forward", ControlAction.Back => "Move backward",
        ControlAction.TurnLeft => "Turn left", ControlAction.TurnRight => "Turn right",
        ControlAction.StrafeLeft => "Strafe left", ControlAction.StrafeRight => "Strafe right",
        ControlAction.Jump => "Jump", ControlAction.Sprint => "Sprint", ControlAction.AutoRun => "Auto-run",
        ControlAction.AttackMode => "Attack mode", ControlAction.Map => "Map", ControlAction.Torch => "Torch",
        ControlAction.ResetCamera => "Reset camera", ControlAction.ToggleInterface => "Toggle interface",
        ControlAction.TargetEnemy => "Target enemy", ControlAction.TargetFriend => "Target friend",
        ControlAction.Consider => "Consider", ControlAction.LastAttacker => "Last attacker", ControlAction.Sell => "Sell",
        ControlAction.NearestLoot => "Nearest loot", ControlAction.TargetObject => "Target object", ControlAction.Destroy => "Destroy item",
        ControlAction.Get => "Get (pick up)", ControlAction.GroundTarget => "Ground target", ControlAction.QuestJournal => "Quest journal", ControlAction.ChatLog => "Chat logging",
        ControlAction.ShowInventory => "Inventory", ControlAction.ShowStats => "Stats", ControlAction.ShowGroup => "Group",
        ControlAction.ShowSpells => "Spells", ControlAction.ShowSkills => "Skills", ControlAction.ShowCombat => "Combat (styles)",
        >= ControlAction.TargetGroup1 and <= ControlAction.TargetGroup8 => $"Target group {a - ControlAction.TargetGroup1 + 1}",
        _ => a.ToString(),
    };

    /// <summary>The keys that trigger <paramref name="action"/>: the player's own, else the preset's.</summary>
    public static Key[] KeysFor(ControlAction action) => Own.TryGetValue(action, out Key[]? own) ? own : Table[action].Keys;

    /// <summary>The action a key (with its modifiers) is bound to, or null.</summary>
    public static ControlAction? ActionFor(Key key)
    {
        foreach (ControlAction a in Table.Keys)
            if (System.Array.IndexOf(KeysFor(a), key) >= 0)
                return a;
        return null;
    }

    /// <summary>Whether the player has bound <paramref name="action"/> themselves.</summary>
    public static bool IsOwn(ControlAction action) => Own.ContainsKey(action);

    /// <summary>Binds <paramref name="action"/> to <paramref name="key"/> (Key.None: no key), taking that key off any
    /// other action so one key never does two things. Saved at once.</summary>
    public static void Bind(ControlAction action, Key key)
    {
        if (key != Key.None)
            foreach (ControlAction other in System.Enum.GetValues<ControlAction>())
                if (other != action && System.Array.IndexOf(KeysFor(other), key) >= 0)
                    Own[other] = [.. KeysFor(other).Where(k => k != key)];
        Own[action] = key == Key.None ? [] : [key];
        ClientSettings.SaveKeys(Own);
    }

    /// <summary>Drops the player's own keys: every action back to the preset's.</summary>
    public static void ResetToPreset()
    {
        Own.Clear();
        ClientSettings.SaveKeys(Own);
    }

    // Keys still down when typing ended: they were typed, not pressed to move, so Held ignores each until it is let go
    // (typing "/dance" and Enter left the E down, a strafe to the right).
    private static readonly HashSet<Key> Typed = [];

    /// <summary>The chat box gave the keyboard back: keys still held count for nothing until released.</summary>
    public static void TypingEnded()
    {
        foreach (Key[] keys in Table.Keys.Select(KeysFor))
            foreach (Key k in keys)
            {
                Key code = k & (Key)KeyModifierMask.CodeMask;
                if (Input.IsKeyPressed(code))
                    Typed.Add(code);
            }
    }

    /// <summary>True while a key or button bound to <paramref name="action"/> is held.</summary>
    public static bool Held(ControlAction action)
    {
        var (_, buttons) = Table[action];
        Key[] keys = KeysFor(action);
        foreach (Key k in keys)
        {
            Key code = k & (Key)KeyModifierMask.CodeMask;
            if (!Input.IsKeyPressed(code))
                Typed.Remove(code);
            else if (!Typed.Contains(code) && (action != ControlAction.Jump || ModifiersMatch(k)))
                return true;
        }
        foreach (MouseButton b in buttons)
            if (Input.IsMouseButtonPressed(b))
                return true;
        return false;
    }

    // Jump is held like movement but, as retail, only with its exact modifiers (Shift+Space isn't Jump; daoc-re's keyboard
    // note); the other movement keys ignore modifiers.
    private static bool ModifiersMatch(Key k) =>
        Input.IsKeyPressed(Key.Shift) == ((k & (Key)KeyModifierMask.MaskShift) != 0)
        && Input.IsKeyPressed(Key.Ctrl) == ((k & (Key)KeyModifierMask.MaskCtrl) != 0)
        && Input.IsKeyPressed(Key.Alt) == ((k & (Key)KeyModifierMask.MaskAlt) != 0);

    /// <summary>True when <paramref name="e"/> is a fresh press (not a repeat) of a key bound to <paramref name="action"/>.</summary>
    public static bool Pressed(InputEvent e, ControlAction action) =>
        e is InputEventKey { Pressed: true, Echo: false } k && System.Array.IndexOf(KeysFor(action), k.GetKeycodeWithModifiers()) >= 0;

    /// <summary>Whether the mouse button moves the character in this preset (classic: right forward, left back),
    /// so a click with it isn't also an inspect or a camera pan.</summary>
    public static bool Moves(MouseButton b) =>
        System.Array.IndexOf(Table[ControlAction.Forward].Buttons, b) >= 0 || System.Array.IndexOf(Table[ControlAction.Back].Buttons, b) >= 0;
}
