// SPDX-License-Identifier: GPL-3.0-or-later
//
// Which keys and mouse buttons drive which actions, by preset (docs/controls.md; docs/ui-windows.md "Keys"): retail's
// RPG (the default: W/S, A/D turn, Q/E strafe), MMO (A/D strafe, arrows turn) and FPS (E/D, S/F strafe, arrows turn),
// and the 2001 manual's classic layout (arrows, right/left mouse button forward/back), which takes RPG's other keys.
// A key may carry modifiers (Godot's KeyModifierMask bits, e.g. Shift+Y): movement keys are held and ignore them,
// the others need exactly their modifiers (retail's rule).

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
        Tables["classic"][ControlAction.ResetCamera] = ([Key.D, Key.Home], []);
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

    private static Dictionary<ControlAction, (Key[] Keys, MouseButton[] Buttons)> Table => Tables[Preset];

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
