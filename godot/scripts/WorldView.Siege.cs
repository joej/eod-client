// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the siege weapon you control (work list B2), laid out as retail's ui/atlantis/siege_window.xml (240 × 210):
// - the title ("<weapon> (<state>)", as the server writes it) at (0, 4), 200 wide, centred;
// - AIM (7, 25), FIRE (7, 43), MOVE (7, 119), RELEASE (7, 137), REPAIR (7, 155), SALVAGE (7, 173): 60 × 16 buttons,
//   each a C→S 0xF5 command. AIM turns the weapon to your target; MOVE walks it to your ground target;
// - "Siege Timer" (83, 25) over a green bar 145 wide at (85, 41): the current action's time, from 0xF5's timer byte
//   (100 ms) and the weapon's 0xE3 (ms);
// - "Siege Condition" (83, 57) over a red bar at (85, 73): the weapon's health from its own updates (0xA1);
// - at (83, 89), 149 × 100: the ammunition list (a click loads that stack: command 1 with its slot), or, for a ram
//   (no ammunition), its three lines "For more damage, swing your / ram when the timer bar / reaches full.".
// S→C 0xF5 opens it when you take control (interact with the weapon) and refreshes it on every change; its close form
// hides it. Ours: its default place, the list's look, when the ram text shows (inferred: no ammunition and "ram" in the name),
// the ✕ hiding the window without letting go of the weapon. 0xE3 load and fire play the weapon's own clips for anyone
// who receives it. Not built: the weapon turning toward the shot and the shot's flight, siege effects (work list A2).

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private HudWindow? _siegeWindow;
    private Label? _siegeTitle;
    private HudBar? _siegeTimer, _siegeCondition;
    private VBoxContainer? _siegeAmmoList;
    private readonly List<Label> _siegeRamText = [];
    private SiegeWindow? _siege;
    private double _siegeTimerStart, _siegeTimerEnd;

    private static readonly Color SiegeGrey = new(192 / 255f, 192 / 255f, 192 / 255f);

    private void BuildSiegeWindow(CanvasLayer overlay)
    {
        float s = UiScale;
        _siegeRamText.Clear();
        var w = new HudWindow("siege", new Vector2(240, 210), s, screen => new Vector2(screen.X / 2 - 120, screen.Y - 420)) { Visible = false };   // (ours)
        _siegeTitle = w.Label(new Vector2(0, 4), new Vector2(200, 16), 11, centred: true);
        w.Arrow("✕", new Vector2(224, 1), new Vector2(14, 14), () => w.Visible = false);
        foreach ((string label, float y, byte command) in new (string, float, byte)[]
                 {
                     ("AIM", 25, SiegeCommand.Aim), ("FIRE", 43, SiegeCommand.Fire), ("MOVE", 119, SiegeCommand.Move),
                     ("RELEASE", 137, SiegeCommand.Release), ("REPAIR", 155, SiegeCommand.Repair), ("SALVAGE", 173, SiegeCommand.Salvage),
                 })
            w.Button(label, new Vector2(7, y), 60, () => CommandSiege(command), 16);
        SiegeLabel(w, "Siege Timer", new Vector2(83, 25), 11);
        _siegeTimer = new HudBar(145 * s, 6 * s, new Color(0.2f, 0.75f, 0.25f)) { Position = new Vector2(85, 41) * s };
        w.AddChild(_siegeTimer);
        SiegeLabel(w, "Siege Condition", new Vector2(83, 57), 11);
        _siegeCondition = new HudBar(145 * s, 6 * s, new Color(0.85f, 0.12f, 0.1f)) { Position = new Vector2(85, 73) * s };
        w.AddChild(_siegeCondition);
        foreach ((string line, float y) in new[] { ("For more damage, swing your", 89f), ("ram when the timer bar", 103f), ("reaches full.", 117f) })
            _siegeRamText.Add(SiegeLabel(w, line, new Vector2(83, y), 9));
        var scroll = new ScrollContainer
        {
            Position = new Vector2(83, 89) * s, Size = new Vector2(149, 100) * s,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        _siegeAmmoList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _siegeAmmoList.AddThemeConstantOverride("separation", 0);
        scroll.AddChild(_siegeAmmoList);
        w.AddChild(scroll);
        _siegeWindow = w;
        overlay.AddChild(w);
        if (_siege is SiegeWindow open)
            ShowSiege(open);
    }

    private static Label SiegeLabel(HudWindow w, string text, Vector2 at, int size)
    {
        Label l = w.Label(at, new Vector2(150, 16), size);
        l.Text = text;
        l.AddThemeColorOverride("font_color", SiegeGrey);
        return l;
    }

    // S→C 0xF5.
    private void OnSiegeWindow(SiegeWindow p)
    {
        Log.Print(p.Closed ? "[siege] window closed"
            : $"[siege] #{p.WeaponId} \"{p.Title}\": {p.Action} {p.Tenths / 10.0:0.0} s, ammo {p.Ammo.Count} (slot {p.LoadedSlot}), move {p.CanMove}");
        if (p.Closed)
        {
            _siege = null;
            if (_siegeWindow is not null && IsInstanceValid(_siegeWindow))
                _siegeWindow.Visible = false;
            return;
        }
        _siege = p;
        if (p.Action != SiegeAction.None && p.Tenths > 0)
            StartSiegeTimer(p.Tenths / 10.0);
        ShowSiege(p);
    }

    // S→C 0xE3: for the weapon we control, the action's time restarts the timer bar. For any weapon (everyone who receives
    // it sees it, as retail), its own clips (objects.csv Siege Load / Siege Fire): action 2 (OpenDAoC's arming; retail's
    // animation state 2) plays the load clip, the arm drawn back over the arming time (a catapult's is 300 frames at
    // 30 fps: OpenDAoC's 10 s arming; a ram's 5 s), and action 4 (fire; state 3) the fire clip. Inferred: retail's states
    // 2 and 3 are those two columns. Action 3 (load) is the loading effect only, no clip.
    private void OnSiegeAnimation(SiegeAnimation a)
    {
        Log.Print($"[siege] anim #{a.WeaponId}: {a.Action} {a.Milliseconds} ms, target #{a.TargetId} at ({a.X}, {a.Y}, {a.Z}), effect {a.Effect}");
        if (_siege is SiegeWindow s && a.WeaponId == s.WeaponId && a.Action != SiegeAction.None && a.Milliseconds > 0)
            StartSiegeTimer(a.Milliseconds / 1000.0);
        string? clip = a.Action switch { SiegeAction.Arming => "load", SiegeAction.Fire => "fire", _ => null };
        if (clip is not null && a.WeaponId <= ushort.MaxValue && _entities.TryGetValue((ushort)a.WeaponId, out Entity? weapon))
            PlaySiegeClip(weapon, clip);
    }

    // A weapon's load or fire clip from its start, once (clamped: it holds its last frame), then its idle again.
    private void PlaySiegeClip(Entity weapon, string clip)
    {
        if (weapon.Player is not AnimationPlayer player || !player.HasAnimation(clip))
            return;
        SetLoop(player.GetAnimation(clip), Animation.LoopModeEnum.None);
        player.SpeedScale = 1;
        player.Play(clip, customBlend: 0.1);
        player.Seek(0, true);
        weapon.Clip = clip;
        weapon.HoldUntil = _seconds + player.GetAnimation(clip).Length;
        weapon.HoldMoving = false;
        Log.Print($"[siege] plays {clip} ({player.GetAnimation(clip).Length:0.0} s)");
    }

    private void StartSiegeTimer(double seconds) => (_siegeTimerStart, _siegeTimerEnd) = (_seconds, _seconds + seconds);

    private void ShowSiege(SiegeWindow p)
    {
        if (_siegeWindow is null || !IsInstanceValid(_siegeWindow))
            return;
        _siegeTitle!.Text = p.Title;
        // The ram's lines: a ram, which has no ammunition (ours: by its name; OpenDAoC's catapults also send none).
        bool ram = p.Ammo.Count == 0 && System.Text.RegularExpressions.Regex.IsMatch(p.Title, @"\bram\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (Label l in _siegeRamText)
            l.Visible = ram;
        foreach (Node old in _siegeAmmoList!.GetChildren())
            old.QueueFree();
        float s = UiScale;
        foreach (SiegeAmmo ammo in p.Ammo)
        {
            byte slot = ammo.Slot;
            var row = new Label
            {
                Text = ammo.Name, ClipText = true, MouseFilter = Control.MouseFilterEnum.Stop,
                CustomMinimumSize = new Vector2(145, 14) * s,
            };
            row.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(9 * s));
            row.AddThemeColorOverride("font_color", slot == p.LoadedSlot ? new Color(1f, 1f, 0.55f) : Colors.White);
            row.GuiInput += e =>
            {
                if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
                {
                    CommandSiege(SiegeCommand.Load, slot);
                    row.AcceptEvent();
                }
            };
            _siegeAmmoList.AddChild(row);
        }
        UpdateSiegeWindow();
        _siegeWindow.Visible = true;
    }

    // Each frame: the timer bar and the weapon's condition.
    private void UpdateSiegeWindow()
    {
        if (_siege is not SiegeWindow p || _siegeWindow is not { Visible: true } || !IsInstanceValid(_siegeWindow))
            return;
        double span = _siegeTimerEnd - _siegeTimerStart;
        _siegeTimer!.Set(span <= 0 ? 0 : Mathf.RoundToInt((float)Mathf.Clamp((_seconds - _siegeTimerStart) / span * 100, 0, 100)));
        _siegeCondition!.Set(_entities.TryGetValue(p.WeaponId, out Entity? e) ? e.Health : 100);
    }

    private double _lastSiegeCommand = -10;

    private void CommandSiege(byte command, byte ammoSlot = 0)
    {
        if (_session is not { } session)
            return;
        // Retail sends at most one command a second (daoc-re's siege answer).
        if (_seconds - _lastSiegeCommand < 1)
        {
            AddChatLine("You must wait one more second to interact again!", ChatType.System, null);
            return;
        }
        _lastSiegeCommand = _seconds;
        Log.Print($"[siege] command {command}{(command == SiegeCommand.Load ? $" slot {ammoSlot}" : "")}");
        _ = Send(() => session.CommandSiegeAsync(command, ammoSlot), "siege command");
    }

    // --siege-demo (offline): a made-up siege window (layout check only).
    private void SiegeDemo()
    {
        OnSiegeWindow(new SiegeWindow(false, 0x26, true, 50, SiegeAction.Arming, 40, 0, 1, "catapult (Armed)",
            [new SiegeAmmo(40, 0, "12 stones"), new SiegeAmmo(41, 0, "5 ice balls"), new SiegeAmmo(42, 0, "barrel of oil")]));
    }
}
