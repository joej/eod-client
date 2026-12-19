// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: your pet (work list B4): the Mini-Pet window, laid out as retail's ui/atlantis/minipet_window.xml (135 × 125):
// - the pet's name at (15, 1), 100 wide, centred; a click on the title row (0–110 × 0–16) targets the pet (PetTarget);
// - its health, a red bar 119 wide at (8, 16), from the pet's own updates (0xA1);
// - Aggro / Defense / Passive checkboxes at (8, 25 / 40 / 55), Follow / Stay / Go Target / Here at (70, 25 / 40 / 55 / 70),
//   ticked by the server's stance in 0x88; a click sends C→S 0x8A with that stance alone;
// - ATTACK at (6, 85) and RELEASE at (69, 85): 0x8A command 1 (the owner's target) / 2;
// - six small effect icons from (8, 105), 20 apart (0x88's spells.csv ids; the server sends up to 8).
// S→C 0x88 opens it (action 2: a new pet), updates it (1) or closes it (0: no pet). Interface Elements → Pet Window hides or
// shows it while there is a pet.
// Ours: its default place, the checkbox look, RELEASE without a question (unconfirmed), the 0x8A size (3 bytes, as OpenDAoC reads).

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private HudWindow? _petWindow;
    private Label? _petTitle;
    private HudBar? _petHealth;
    private readonly List<CheckBox> _petAggression = [], _petWalk = [];
    private readonly TextureRect?[] _petIcons = new TextureRect?[6];
    private PetWindow? _pet;
    private bool _showPet = ClientSettings.WindowShown("mini_pet", true);

    private static readonly (string Label, PetAggression Value, float Y)[] PetAggressionBoxes =
        [("Aggro", PetAggression.Aggressive, 25), ("Defense", PetAggression.Defensive, 40), ("Passive", PetAggression.Passive, 55)];
    private static readonly (string Label, PetWalk Value, float Y)[] PetWalkBoxes =
        [("Follow", PetWalk.Follow, 25), ("Stay", PetWalk.Stay, 40), ("Go Target", PetWalk.GoTarget, 55), ("Here", PetWalk.Here, 70)];

    private void BuildPetWindow(CanvasLayer overlay)
    {
        float s = UiScale;
        _petAggression.Clear();
        _petWalk.Clear();
        var w = new HudWindow("mini_pet", new Vector2(135, 125), s, screen => new Vector2(screen.X - 330, 120)) { Visible = false };   // (ours)
        var titleRow = new Control { Size = new Vector2(110, 16) * s, MouseFilter = Control.MouseFilterEnum.Stop };
        titleRow.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && _pet is { PetId: not 0 } p)
            {
                SetTarget(p.PetId);
                titleRow.AcceptEvent();
            }
        };
        w.AddChild(titleRow);
        _petTitle = w.Label(new Vector2(15, 1), new Vector2(100, 16), 9, centred: true);
        w.Arrow("✕", new Vector2(119, 1), new Vector2(14, 14), () => SetPetShown(false));
        _petHealth = new HudBar(119 * s, 6 * s, new Color(0.85f, 0.12f, 0.1f)) { Position = new Vector2(8, 16) * s };
        w.AddChild(_petHealth);
        foreach ((string label, PetAggression value, float y) in PetAggressionBoxes)
            _petAggression.Add(PetCheck(w, s, label, new Vector2(8, y), () => CommandPet(value, PetWalk.None, 0)));
        foreach ((string label, PetWalk value, float y) in PetWalkBoxes)
            _petWalk.Add(PetCheck(w, s, label, new Vector2(70, y), () => CommandPet(PetAggression.None, value, 0)));
        w.Button("ATTACK", new Vector2(6, 85), 60, () => CommandPet(PetAggression.None, PetWalk.None, PetCommand.Attack));
        w.Button("RELEASE", new Vector2(69, 85), 60, () => CommandPet(PetAggression.None, PetWalk.None, PetCommand.Release));
        for (int i = 0; i < _petIcons.Length; i++)
        {
            _petIcons[i] = new TextureRect
            {
                Position = new Vector2(8 + 20 * i, 105) * s, Size = new Vector2(16, 16) * s, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            w.AddChild(_petIcons[i]);
        }
        _petWindow = w;
        overlay.AddChild(w);
        if (_pet is PetWindow open)
            ShowPet(open);
    }

    private CheckBox PetCheck(HudWindow w, float s, string text, Vector2 at, System.Action clicked)
    {
        var c = new CheckBox { Text = text, Position = at * s, FocusMode = Control.FocusModeEnum.None };
        c.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(8 * s));
        c.AddThemeConstantOverride("icon_max_width", Mathf.RoundToInt(10 * s));
        FixSize(c, new Vector2(58, 14) * s);
        c.Pressed += clicked;
        w.AddChild(c);
        return c;
    }

    // S→C 0x88.
    private void OnPetWindow(PetWindow p)
    {
        Log.Print($"[pet] {p.Action} {p.PetId}: {p.Aggression}, {p.Walk}, icons [{string.Join(", ", p.Icons)}]");
        _pet = p.Action == PetWindowAction.Close || p.PetId == 0 ? null : p;
        if (_pet is PetWindow open)
            ShowPet(open);
        else if (_petWindow is not null && IsInstanceValid(_petWindow))
            _petWindow.Visible = false;
    }

    private void ShowPet(PetWindow p)
    {
        if (_petWindow is null || !IsInstanceValid(_petWindow))
            return;
        _petTitle!.Text = _entities.TryGetValue(p.PetId, out Entity? e) ? e.Name : "";
        for (int i = 0; i < _petAggression.Count; i++)
            _petAggression[i].SetPressedNoSignal(PetAggressionBoxes[i].Value == p.Aggression);
        for (int i = 0; i < _petWalk.Count; i++)
            _petWalk[i].SetPressedNoSignal(PetWalkBoxes[i].Value == p.Walk);
        for (int i = 0; i < _petIcons.Length; i++)
            _petIcons[i]!.Texture = i < p.Icons.Count ? IconPictureTexture(p.Icons[i]) : null;
        UpdatePetWindow();
        _petWindow.Visible = _showPet;
    }

    // Each frame: the pet's name (it may arrive after 0x88) and health.
    private void UpdatePetWindow()
    {
        if (_pet is not PetWindow p || _petWindow is not { Visible: true } || !IsInstanceValid(_petWindow))
            return;
        if (_entities.TryGetValue(p.PetId, out Entity? e))
        {
            if (_petTitle!.Text != e.Name)
                _petTitle.Text = e.Name;
            _petHealth!.Set(e.Health);
        }
    }

    private void CommandPet(PetAggression aggression, PetWalk walk, byte command)
    {
        // A CheckBox flips itself on a click; the server's next 0x88 sets them all.
        if (_pet is PetWindow p)
            ShowPet(p);
        if (_session is not { } session)
            return;
        Log.Print($"[pet] command: {aggression}, {walk}, {command}");
        _ = Send(() => session.CommandPetAsync(aggression, walk, command), "pet command");
    }

    private void SetPetShown(bool shown)
    {
        if (shown != _showPet)
            _showPet = Flip("mini_pet", _showPet);
        if (_petWindow is not null && IsInstanceValid(_petWindow))
            _petWindow.Visible = _showPet && _pet is not null;
    }

    // --pet-demo (offline): a made-up pet window (layout check only).
    private void PetDemo() => OnPetWindow(new PetWindow(1, PetWindowAction.Open, PetAggression.Defensive, PetWalk.Follow, [1101, 3201, 4401]));
}
