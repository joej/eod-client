// SPDX-License-Identifier: GPL-3.0-or-later
//
// The Settings window's Keyboard tab, after retail's Configure Keyboard: the preset (retail's RPG, MMO, FPS, and the
// 2001 classic layout) and the keyboard's size (a smaller one moves or drops the keys it lacks: KeyBindings.Keyboards),
// then each action with its key. Click a key and press the new one; Backspace leaves the action
// without a key, Esc keeps it. The player's keys are saved over the preset (KeyBindings, ClientSettings "keys").

using Godot;

namespace EodClient;

public partial class KeyboardPanel : VBoxContainer
{
    private OptionButton _preset = null!, _size = null!;
    private Label _sizeNote = null!;
    private readonly System.Collections.Generic.Dictionary<ControlAction, Button> _keys = new();
    private ControlAction? _waiting;   // the action whose new key the next key press sets

    public override void _Ready()
    {
        Name = "Keyboard";
        AddThemeConstantOverride("separation", 10);

        var top = new HBoxContainer();
        top.AddThemeConstantOverride("separation", 12);
        top.AddChild(new Label { Text = "Layout" });
        _preset = new OptionButton { CustomMinimumSize = new Vector2(160, 0) };
        foreach (string p in KeyBindings.Presets)
            _preset.AddItem(p.ToUpperInvariant() == "CLASSIC" ? "Classic (2001)" : p.ToUpperInvariant());
        _preset.Selected = System.Array.IndexOf(KeyBindings.Presets, KeyBindings.Preset);
        _preset.ItemSelected += i =>
        {
            KeyBindings.Preset = KeyBindings.Presets[i];
            Refresh();
        };
        top.AddChild(_preset);
        var reset = new Button { Text = "Reset to layout" };
        reset.Pressed += () =>
        {
            KeyBindings.ResetToPreset();
            Refresh();
        };
        top.AddChild(reset);
        AddChild(top);

        var sizeRow = new HBoxContainer();
        sizeRow.AddThemeConstantOverride("separation", 12);
        sizeRow.AddChild(new Label { Text = "Keyboard" });
        _size = new OptionButton { CustomMinimumSize = new Vector2(240, 0) };
        foreach (string size in KeyBindings.Keyboards)
            _size.AddItem(KeyBindings.KeyboardLabel(size));
        _size.Selected = System.Array.IndexOf(KeyBindings.Keyboards, KeyBindings.Keyboard);
        _size.ItemSelected += i =>
        {
            KeyBindings.Keyboard = KeyBindings.Keyboards[i];
            Refresh();
        };
        sizeRow.AddChild(_size);
        AddChild(sizeRow);
        _sizeNote = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(420, 0),
            Modulate = new Color(1, 1, 1, 0.75f),
        };
        AddChild(_sizeNote);

        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 6);
        foreach (ControlAction action in System.Enum.GetValues<ControlAction>())
        {
            grid.AddChild(new Label { Text = KeyBindings.Label(action), CustomMinimumSize = new Vector2(160, 0) });
            var key = new Button { CustomMinimumSize = new Vector2(220, 0), FocusMode = FocusModeEnum.None };
            ControlAction a = action;
            key.Pressed += () =>
            {
                _waiting = a;
                Refresh();
            };
            _keys[action] = key;
            grid.AddChild(key);
        }
        // 25 actions: the list scrolls, so the dialog keeps its size.
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 360), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        scroll.AddChild(grid);
        AddChild(scroll);
        AddChild(new Label
        {
            Text = "Click a key, then press the new one. Backspace: no key. Esc: keep it. A key taken from another action " +
                "leaves that one without it. Your keys are kept over the layout's; Reset gives the layout's back.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(420, 0),
        });
        Refresh();
    }

    // The next key press while waiting is the new binding (consumed, so the dialog and the world don't see it).
    public override void _Input(InputEvent @event)
    {
        if (_waiting is not { } action || @event is not InputEventKey { Pressed: true, Echo: false } k)
            return;
        // A modifier on its own waits for the key it modifies (movement keys ignore modifiers, so take them bare).
        if (k.Keycode is Key.Shift or Key.Alt or Key.Ctrl or Key.Meta)
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        GetViewport().SetInputAsHandled();
        // Keys retail refuses to bind (daoc-re's keyboard note): the number row, ], Enter, ', / and F12; the capture goes on.
        if (k.Keycode is >= Key.Key0 and <= Key.Key9 or Key.Bracketright or Key.Enter or Key.KpEnter or Key.Apostrophe
            or Key.Slash or Key.F12)
            return;
        _waiting = null;
        // Home, End and the arrows bind without modifiers only.
        bool bare = KeyBindings.IsHeldAction(action) || k.Keycode is Key.Home or Key.End or Key.Up or Key.Down or Key.Left or Key.Right;
        if (k.Keycode == Key.Backspace)
            KeyBindings.Bind(action, Key.None);
        else if (k.Keycode != Key.Escape)
            KeyBindings.Bind(action, bare ? k.Keycode : k.GetKeycodeWithModifiers());
        Refresh();
    }

    private void Refresh()
    {
        string[] changes = [.. KeyBindings.Changes(KeyBindings.Preset, KeyBindings.Keyboard)];
        _sizeNote.Text = changes.Length == 0 ? "" : "For this keyboard: " + string.Join("; ", changes) + ".";
        foreach ((ControlAction action, Button button) in _keys)
        {
            Key[] keys = KeyBindings.KeysFor(action);
            button.Text = _waiting == action ? "Press a key…"
                : keys.Length == 0 ? "(no key)"
                : string.Join(", ", System.Linq.Enumerable.Select(keys, OS.GetKeycodeString)) + (KeyBindings.IsOwn(action) ? "  (yours)" : "");
        }
    }
}
