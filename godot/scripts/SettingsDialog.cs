// SPDX-License-Identifier: GPL-3.0-or-later
//
// The player's settings window (login screen button; F10 or the Settings button in the world):
// a Display tab (window mode: window, borderless, fullscreen; window size: fit the screen, or a common size that
// fits it; frame rate cap; field of view) and a Keyboard tab (KeyboardPanel: layout and key bindings). Changes are saved at once (ClientSettings) and raise ClientSettings.Changed, so the world
// applies them live.

using Godot;

namespace EodClient;

public partial class SettingsDialog : AcceptDialog
{
    // Common 16:9 and 16:10 sizes; only those that fit the screen are offered.
    private static readonly Vector2I[] CommonSizes =
    [
        new(1280, 720), new(1280, 800), new(1366, 768), new(1440, 900), new(1600, 900), new(1680, 1050),
        new(1920, 1080), new(1920, 1200), new(2560, 1440), new(2560, 1600), new(3840, 2160),
    ];

    private const int FitItem = 0;
    // 0 = the monitor's refresh rate (vsync), -1 = unlimited.
    private static readonly int[] FrameCaps = [0, 30, 60, 75, 90, 120, 144, 165, 240, -1];
    private readonly List<Vector2I> _sizes = [];
    private TabContainer _tabs = null!;

    /// <summary>Opens the window over <paramref name="parent"/>'s scene (one at a time).</summary>
    public static void Open(Node parent) => Open(parent, 0);

    /// <summary>Opens the window on tab <paramref name="tab"/> (0 Display, 1 Keyboard, 2 Game).</summary>
    public static void Open(Node parent, int tab)
    {
        foreach (Node n in parent.GetTree().Root.GetChildren())
            if (n is SettingsDialog open)
            {
                open.GrabFocus();
                return;
            }
        var dialog = new SettingsDialog();
        parent.GetTree().Root.AddChild(dialog);
        dialog.PopupCentered(new Vector2I(460, 0));
        dialog._tabs.CurrentTab = tab;
    }

    private const int SavedIdBase = 100, CustomId = 999;
    private OptionButton _graphics = null!, _smoothing = null!, _trees = null!, _view = null!, _scale = null!;
    private CheckBox _shadows = null!;
    private Button _deleteSet = null!;

    private static ClientSettings.GraphicsSet? GraphicsById(int id) =>
        id < ClientSettings.GraphicsPresets.Length ? ClientSettings.GraphicsPresets[id].Set
        : id >= SavedIdBase && id < CustomId && id - SavedIdBase < ClientSettings.SavedGraphics().Count ? ClientSettings.SavedGraphics()[id - SavedIdBase].Set
        : null;

    // The Graphics choice: the presets, then the player's saved sets, then Custom when the current mix is none of them
    // (a preset wins over a saved set with the same values).
    private void FillGraphics()
    {
        ClientSettings.GraphicsSet now = ClientSettings.CurrentGraphics;
        List<(string Name, ClientSettings.GraphicsSet Set)> saved = ClientSettings.SavedGraphics();
        _graphics.Clear();
        int match = -1;
        for (int k = 0; k < ClientSettings.GraphicsPresets.Length; k++)
        {
            _graphics.AddItem(ClientSettings.GraphicsPresets[k].Name, k);
            if (match < 0 && ClientSettings.GraphicsPresets[k].Set == now)
                match = k;
        }
        if (saved.Count > 0)
            _graphics.AddSeparator();
        for (int k = 0; k < saved.Count; k++)
        {
            _graphics.AddItem(saved[k].Name, SavedIdBase + k);
            if (match < 0 && saved[k].Set == now)
                match = SavedIdBase + k;
        }
        if (match < 0)
        {
            _graphics.AddItem("Custom", CustomId);
            match = CustomId;
        }
        _graphics.Select(_graphics.GetItemIndex(match));
        _deleteSet.Disabled = match < SavedIdBase || match == CustomId;
    }

    // The four rows show the saved values (after a preset was picked), without raising their own change events.
    private void SyncGraphicsRows()
    {
        _smoothing.Select(_smoothing.GetItemIndex((int)ClientSettings.Smoothing));
        _shadows.SetPressedNoSignal(ClientSettings.SunShadows);
        _trees.Select(ClientSettings.TreeDistance);
        _view.Select(ClientSettings.ViewDistance);
        _scale.Select(ClientSettings.RenderScale);
        FillGraphics();
    }

    private void AskGraphicsName()
    {
        var ask = new ConfirmationDialog { Title = "Save graphics set", OkButtonText = "Save", Exclusive = true };
        var name = new LineEdit { PlaceholderText = "Name", CustomMinimumSize = new Vector2(240, 0), MaxLength = 32 };
        ask.AddChild(name);
        ask.RegisterTextEnter(name);
        ask.Confirmed += () =>
        {
            string n = name.Text.Trim().Replace("=", "").Replace("\"", "");
            // A preset's name can't be taken; the same name again replaces that saved set.
            if (n.Length > 0 && n != "Custom" && !System.Array.Exists(ClientSettings.GraphicsPresets, p => p.Name == n))
                ClientSettings.SaveGraphicsSet(n, ClientSettings.CurrentGraphics);
            FillGraphics();
            ask.QueueFree();
        };
        ask.Canceled += ask.QueueFree;
        AddChild(ask);
        ask.PopupCentered();
        name.GrabFocus();
    }

    public override void _Ready()
    {
        Title = "Settings";
        OkButtonText = "Close";
        Exclusive = false;
        Confirmed += QueueFree;
        Canceled += QueueFree;

        // AcceptDialog lays out one child: tabs, Display (a column holding the settings grid and a note) and Keyboard.
        var tabs = _tabs = new TabContainer();
        AddChild(tabs);
        var column = new VBoxContainer { Name = "Display" };
        column.AddThemeConstantOverride("separation", 14);
        tabs.AddChild(column);
        tabs.AddChild(new KeyboardPanel());
        tabs.AddChild(GamePanel());
        tabs.AddChild(SoundPanel());
        tabs.AddChild(MousePanel());
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 10);
        column.AddChild(grid);

        // Window mode, then size (not used in fullscreen, which is always the screen's own resolution).
        grid.AddChild(new Label { Text = "Window mode" });
        var mode = new OptionButton { CustomMinimumSize = new Vector2(260, 0) };
        mode.AddItem("Window", (int)ClientSettings.WindowKind.Windowed);
        mode.AddItem("Borderless window", (int)ClientSettings.WindowKind.Borderless);
        mode.AddItem("Fullscreen (F11)", (int)ClientSettings.WindowKind.Fullscreen);
        mode.Select((int)ClientSettings.WindowMode);
        grid.AddChild(mode);

        grid.AddChild(new Label { Text = "Window size" });
        var size = new OptionButton { CustomMinimumSize = new Vector2(260, 0) };
        size.AddItem("Fit the screen", FitItem);
        Rect2I usable = DisplayServer.GetName() == "headless"
            ? new Rect2I(0, 0, 3840, 2160)
            : DisplayServer.ScreenGetUsableRect(DisplayServer.WindowGetCurrentScreen());
        Vector2I? saved = ClientSettings.WindowSize;
        foreach (Vector2I s in CommonSizes.Where(s => s.X <= usable.Size.X && s.Y <= usable.Size.Y))
            _sizes.Add(s);
        if (saved is Vector2I custom && !_sizes.Contains(custom))
            _sizes.Add(custom);   // set with --window: keep it choosable
        Log.Print($"[display] usable {usable.Size}; window sizes offered: {string.Join(", ", _sizes.Select(s => $"{s.X}x{s.Y}"))}");
        foreach (Vector2I s in _sizes)
            size.AddItem($"{s.X} × {s.Y}" + (CommonSizes.Contains(s) ? "" : " (custom)"), 1 + _sizes.IndexOf(s));
        size.Select(saved is Vector2I v ? 1 + _sizes.IndexOf(v) : FitItem);
        size.Disabled = ClientSettings.Fullscreen;
        size.ItemSelected += index =>
        {
            int id = size.GetItemId((int)index);
            ClientSettings.WindowSize = id == FitItem ? null : _sizes[id - 1];
            ClientSettings.NotifyChanged(display: true);
        };
        mode.ItemSelected += index =>
        {
            ClientSettings.WindowMode = (ClientSettings.WindowKind)mode.GetItemId((int)index);
            size.Disabled = ClientSettings.Fullscreen;
            ClientSettings.NotifyChanged(display: true);
        };
        grid.AddChild(size);

        grid.AddChild(new Label { Text = "Frame rate" });
        var frames = new OptionButton { CustomMinimumSize = new Vector2(260, 0) };
        for (int k = 0; k < FrameCaps.Length; k++)
            frames.AddItem(FrameCaps[k] switch { 0 => "Monitor refresh (vsync)", -1 => "Unlimited", int f => $"{f} fps" }, k);
        frames.Select(Math.Max(0, Array.IndexOf(FrameCaps, ClientSettings.FrameCap)));
        frames.ItemSelected += index =>
        {
            ClientSettings.FrameCap = FrameCaps[(int)index];
            ClientSettings.ApplyFrameCap();
        };
        grid.AddChild(frames);

        // Graphics: a preset or the player's own saved set sets the four rows under it at once; any other mix is Custom,
        // which can be saved under a name and picked again later.
        grid.AddChild(new Label { Text = "Graphics" });
        var graphicsRow = new HBoxContainer();
        graphicsRow.AddThemeConstantOverride("separation", 6);
        _graphics = new OptionButton
        {
            CustomMinimumSize = new Vector2(150, 0),
            TooltipText = "Sets edge smoothing, sun shadows, trees, view distance and 3D resolution together. Change any of them and it becomes Custom; Save keeps that mix under a name.",
        };
        _graphics.ItemSelected += index =>
        {
            int id = _graphics.GetItemId((int)index);
            if (GraphicsById(id) is not { } set)
                return;
            ClientSettings.SetGraphics(set);
            ClientSettings.ApplySmoothing(GetTree().Root);
            ClientSettings.NotifyChanged(display: false);
            SyncGraphicsRows();
        };
        var saveSet = new Button { Text = "Save…", FocusMode = Control.FocusModeEnum.None, TooltipText = "Save the current mix under a name." };
        saveSet.Pressed += AskGraphicsName;
        _deleteSet = new Button { Text = "Delete", FocusMode = Control.FocusModeEnum.None, TooltipText = "Delete this saved set." };
        _deleteSet.Pressed += () =>
        {
            if (_graphics.GetSelectedId() >= SavedIdBase && _graphics.GetSelectedId() < CustomId)
            {
                ClientSettings.DeleteGraphicsSet(_graphics.GetItemText(_graphics.Selected));
                FillGraphics();
            }
        };
        graphicsRow.AddChild(_graphics);
        graphicsRow.AddChild(saveSet);
        graphicsRow.AddChild(_deleteSet);
        grid.AddChild(graphicsRow);

        // Edge smoothing, applied at once.
        grid.AddChild(new Label { Text = "Edge smoothing" });
        var smoothing = _smoothing = new OptionButton
        {
            CustomMinimumSize = new Vector2(260, 0),
            TooltipText = "MSAA smooths every edge (4x is the sharpest and costs the most); FXAA is cheap but softens textures a little.",
        };
        foreach (var (kind, label) in new[] { (ClientSettings.SmoothingKind.Off, "Off"), (ClientSettings.SmoothingKind.Fxaa, "FXAA"),
                     (ClientSettings.SmoothingKind.Msaa2x, "MSAA 2x"), (ClientSettings.SmoothingKind.Msaa4x, "MSAA 4x") })
            smoothing.AddItem(label, (int)kind);
        smoothing.ItemSelected += index =>
        {
            ClientSettings.Smoothing = (ClientSettings.SmoothingKind)smoothing.GetItemId((int)index);
            ClientSettings.ApplySmoothing(GetTree().Root);   // the game window's, not this dialog's
            ClientSettings.NotifyChanged(display: false);    // cut-out edges follow MSAA
            FillGraphics();
        };
        grid.AddChild(smoothing);

        // Sun shadows (modern lighting only: the classic light casts none, as retail), applied at once.
        grid.AddChild(new Label { Text = "Shadows" });
        _shadows = new CheckBox
        {
            Text = "Sun shadows", FocusMode = Control.FocusModeEnum.None,
            TooltipText = "Shadows cast by the sun (2-3 ms a frame). Only with modern lighting: the classic lighting casts none, as the original client.",
        };
        _shadows.Toggled += on =>
        {
            ClientSettings.SunShadows = on;
            ClientSettings.NotifyChanged(display: false);
            FillGraphics();
        };
        grid.AddChild(_shadows);

        // How far trees are drawn, applied at once.
        grid.AddChild(new Label { Text = "Trees" });
        var trees = _trees = new OptionButton
        {
            CustomMinimumSize = new Vector2(260, 0),
            TooltipText = "How far away trees are drawn. Full draws them to the fog, as the original client does; nearer is faster on wide views.",
        };
        for (int k = 0; k < ClientSettings.TreeDistances.Length; k++)
            trees.AddItem(ClientSettings.TreeDistances[k].Label, k);
        trees.ItemSelected += index =>
        {
            ClientSettings.TreeDistance = (int)index;
            ClientSettings.NotifyChanged(display: false);
            FillGraphics();
        };
        grid.AddChild(trees);

        // View distance: the zone's own (what the original client draws) or further; applied at once (Alt+F12 cycles it too).
        grid.AddChild(new Label { Text = "View distance" });
        _view = new OptionButton
        {
            CustomMinimumSize = new Vector2(260, 0),
            TooltipText = "How far the world is drawn before the fog. Classic is each zone's own distance, as the original client; further costs more.",
        };
        for (int k = 0; k < ClientSettings.ViewDistances.Length; k++)
            _view.AddItem(k == 0 ? "Classic (the zone's own)" : ClientSettings.ViewDistances[k].Label.Replace("x", "") + "×", k);
        _view.ItemSelected += index =>
        {
            ClientSettings.ViewDistance = (int)index;
            ClientSettings.NotifyChanged(display: false);
            FillGraphics();
        };
        grid.AddChild(_view);

        // The 3D scene's resolution, scaled up to the window (the interface stays sharp); applied at once.
        grid.AddChild(new Label { Text = "3D resolution" });
        _scale = new OptionButton
        {
            CustomMinimumSize = new Vector2(260, 0),
            TooltipText = "Draws the world at part of the window's resolution and scales it up (AMD FSR 1); menus and text stay sharp. " +
                "Lower is much faster on large or high-resolution screens, a little softer.",
        };
        for (int k = 0; k < ClientSettings.RenderScales.Length; k++)
            _scale.AddItem(ClientSettings.RenderScales[k].Label, k);
        _scale.ItemSelected += index =>
        {
            ClientSettings.RenderScale = (int)index;
            ClientSettings.ApplyRenderScale(GetTree().Root);   // the game window's
            FillGraphics();
        };
        grid.AddChild(_scale);
        SyncGraphicsRows();

        // Retail's ground option: its layered "Atlantis" terrain (the default) or the classic baked tiles. Zones built
        // after the change use it (the next zone you enter, or a restart for the one you're in).
        grid.AddChild(new Label { Text = "Terrain" });
        var classic = new CheckBox
        {
            Text = "Classic terrain (baked tiles)", ButtonPressed = ClientSettings.ClassicTerrain, FocusMode = Control.FocusModeEnum.None,
            TooltipText = "Off: retail's default layered ground (Atlantis Terrain). Applies to zones loaded after the change.",
        };
        classic.Toggled += on => ClientSettings.ClassicTerrain = on;
        grid.AddChild(classic);

        // Classic lighting (retail's, per vertex, no cast shadows) or Godot's own. The world is lit when it's built, so it
        // applies from the next world entered (or zone change).
        grid.AddChild(new Label { Text = "Lighting" });
        var modern = new CheckBox
        {
            Text = "Modern lighting", ButtonPressed = ClientSettings.ModernLighting, FocusMode = Control.FocusModeEnum.None,
            TooltipText = "Off: the retail client's lighting (per vertex, no cast shadows). On: Godot's lighting with sun shadows. Applies to the next world entered.",
        };
        modern.Toggled += on => ClientSettings.ModernLighting = on;
        grid.AddChild(modern);

        // Classic particles (retail's cards, cutting hard into the ground) or soft ones; applies at once.
        grid.AddChild(new Label { Text = "Particles" });
        var softParticles = new CheckBox
        {
            Text = "Modern particles", ButtonPressed = ClientSettings.ModernParticles, FocusMode = Control.FocusModeEnum.None,
            TooltipText = "Off: fire, smoke and mist drawn as the retail client draws them. On: soft particles, fading where they meet the ground or a wall.",
        };
        softParticles.Toggled += on =>
        {
            ClientSettings.ModernParticles = on;
            NifParticles.ApplySetting();
        };
        grid.AddChild(softParticles);

        // Doors without their own motion: as retail (nothing moves) or swung/faded open; applies at the next opening.
        grid.AddChild(new Label { Text = "Doors" });
        var modernDoors = new CheckBox
        {
            Text = "Modern keep doors", ButtonPressed = ClientSettings.ModernDoors, FocusMode = Control.FocusModeEnum.None,
            TooltipText = "Off: a keep door (or the odd house door with no animation of its own) stays shut when it opens, as in the retail client; the server moves you through it. On: it swings open (or fades) and you can walk through.",
        };
        modernDoors.Toggled += on => ClientSettings.ModernDoors = on;
        grid.AddChild(modernDoors);

        // The Manuscript look (pigments, ink outlines, vellum over the world); applies at once.
        grid.AddChild(new Label { Text = "Look" });
        var manuscript = new CheckBox
        {
            Text = "Manuscript", ButtonPressed = ClientSettings.ManuscriptLook, FocusMode = Control.FocusModeEnum.None,
            TooltipText = "The world painted as an illuminated manuscript: pigment colours, ink outlines, vellum. Names, water, effects and the interface stay as they are.",
        };
        manuscript.Toggled += on =>
        {
            ClientSettings.ManuscriptLook = on;
            ClientSettings.NotifyChanged(display: false);
        };
        grid.AddChild(manuscript);

        // Retail's ui_scale (1.0–4.0): every game window and its text together. Auto is retail's default, 1.0 (times a Retina display's density).
        grid.AddChild(new Label { Text = "UI scale" });
        var uiRow = new HBoxContainer();
        var ui = new HSlider
        {
            MinValue = 1, MaxValue = 4, Step = 0.05, Value = WorldView.UiScale, CustomMinimumSize = new Vector2(150, 0),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        // The exact value, typed (or stepped with its arrows).
        var uiValue = new SpinBox
        {
            MinValue = 1, MaxValue = 4, Step = 0.01, Value = WorldView.UiScale, CustomMinimumSize = new Vector2(84, 0),
            TooltipText = "UI scale, 1.00–4.00",
        };
        var auto = new Button { Text = "Auto", FocusMode = Control.FocusModeEnum.None, TooltipText = "Retail's default size (1.0)" };
        // While the handle is dragged the interface is stretched live (a preview); the windows are rebuilt at the new scale
        // when it's let go, or at once for a click, a key or a typed value (a rebuild on every step would stutter).
        bool dragging = false;
        void Apply(double value)
        {
            ClientSettings.UiScale = (float)value;
            ClientSettings.NotifyChanged(display: false);
        }
        ui.DragStarted += () => dragging = true;
        ui.DragEnded += changed =>
        {
            dragging = false;
            WorldView.PreviewUiScale(null);
            if (changed)
                Apply(ui.Value);
        };
        ui.ValueChanged += value =>
        {
            uiValue.SetValueNoSignal(value);
            if (dragging)
                WorldView.PreviewUiScale((float)value);
            else
                Apply(value);
        };
        uiValue.ValueChanged += value =>
        {
            ui.SetValueNoSignal(value);
            Apply(value);
        };
        auto.Pressed += () =>
        {
            ClientSettings.UiScale = 0;
            ui.SetValueNoSignal(WorldView.UiScale);
            uiValue.SetValueNoSignal(WorldView.UiScale);
            ClientSettings.NotifyChanged(display: false);
        };
        uiRow.AddChild(ui);
        uiRow.AddChild(uiValue);
        uiRow.AddChild(auto);
        grid.AddChild(uiRow);

        grid.AddChild(new Label { Text = "Field of view (across)", TooltipText = "Retail's is fixed at 79.6°" });
        var fovRow = new HBoxContainer();
        var fov = new HSlider
        {
            MinValue = ClientSettings.MinFieldOfView, MaxValue = ClientSettings.MaxFieldOfView, Step = 0.1,
            Value = ClientSettings.FieldOfView, CustomMinimumSize = new Vector2(200, 0),   // 79.6 until moved
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        var fovValue = new Label { Text = $"{ClientSettings.FieldOfView:0.#}°", CustomMinimumSize = new Vector2(48, 0) };
        fov.ValueChanged += value =>
        {
            ClientSettings.FieldOfView = (float)value;
            fovValue.Text = $"{value:0}°";
            ClientSettings.NotifyChanged(display: false);
        };
        fovRow.AddChild(fov);
        fovRow.AddChild(fovValue);
        grid.AddChild(fovRow);

        column.AddChild(new Label
        {
            Text = "Window mode and size are for the game world; this login screen stays a small window.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(420, 0),
        });
    }

    // Sound (M12): retail's four volumes (music, sound, ambient music, ambient sound), each in retail's steps (Off, 1–9,
    // Full), applied as the slider moves; at Off a channel starts nothing. Then which zone sounds play: Classic or
    // Current (ZoneSoundSets; the install's own when make sounds built neither).
    private static Control SoundPanel()
    {
        var grid = new GridContainer { Name = "Sound", Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 10);
        void Row(string label, float value, System.Action<float> set)
        {
            grid.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(160, 0) });
            static string Step(double v) => v <= 0 ? "Off" : v >= 10 ? "Full" : $"{v:0}";
            var slider = new HSlider
            {
                MinValue = 0, MaxValue = 10, Step = 1, Value = System.Math.Round(value * 10), CustomMinimumSize = new Vector2(200, 0),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            };
            var shown = new Label { Text = Step(slider.Value), CustomMinimumSize = new Vector2(48, 0) };
            slider.ValueChanged += v =>
            {
                set((float)v / 10);
                shown.Text = Step(v);
                GameAudio.Instance?.ApplyVolumes();
            };
            grid.AddChild(slider);
            grid.AddChild(shown);
        }
        Row("Music", ClientSettings.MusicVolume, v => ClientSettings.MusicVolume = v);
        Row("Sound", ClientSettings.EffectsVolume, v => ClientSettings.EffectsVolume = v);
        Row("Ambient music", ClientSettings.AmbientMusicVolume, v => ClientSettings.AmbientMusicVolume = v);
        Row("Ambient sound", ClientSettings.AmbientSoundVolume, v => ClientSettings.AmbientSoundVolume = v);
        grid.AddChild(new Label { Text = "Zone sounds", CustomMinimumSize = new Vector2(160, 0) });
        var sets = new OptionButton { TooltipText = "Classic: the zones as classic DAoC wrote them. Current: retail's today." };
        sets.AddItem("Classic");
        sets.AddItem("Current");
        sets.Selected = ClientSettings.ZoneSoundSet == "current" ? 1 : 0;
        sets.ItemSelected += i =>
        {
            ClientSettings.ZoneSoundSet = i == 1 ? "current" : "classic";
            ClientSettings.NotifyChanged(display: false);
        };
        grid.AddChild(sets);
        grid.AddChild(new Control());
        grid.AddChild(new Label { Text = "Caves", CustomMinimumSize = new Vector2(160, 0) });
        var echo = new CheckBox
        {
            Text = "Modern echo", ButtonPressed = ClientSettings.ModernEcho, FocusMode = Control.FocusModeEnum.None,
            TooltipText = "Off: caves and dungeons sound dry, as the retail client plays them today. On: the zone's echo from its sound file.",
        };
        echo.Toggled += on =>
        {
            ClientSettings.ModernEcho = on;
            GameAudio.ApplyEchoSetting();
        };
        grid.AddChild(echo);
        grid.AddChild(new Control());
        return grid;
    }

    // Mouse: mouse-look speed and zoom step as multipliers on retail's own (1 = retail), and invert up/down. Retail's own
    // mouse options are Mouse On/Off, Mouselook Up Default/Inverted/Off, Sensitivity 1–5 and Snapback (RE/82); ours differ.
    // Applied as they change.
    private static Control MousePanel()
    {
        var grid = new GridContainer { Name = "Mouse", Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 10);
        void Row(string label, float value, float min, float max, string tip, System.Action<float> set)
        {
            grid.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(160, 0), TooltipText = tip });
            var slider = new HSlider
            {
                MinValue = min, MaxValue = max, Step = 0.05, Value = value, CustomMinimumSize = new Vector2(200, 0),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, TooltipText = tip,
            };
            var shown = new Label { Text = $"{value:0.00}x", CustomMinimumSize = new Vector2(56, 0) };
            slider.ValueChanged += v =>
            {
                set((float)v);
                shown.Text = $"{v:0.00}x";
                ClientSettings.NotifyChanged(display: false);
            };
            grid.AddChild(slider);
            grid.AddChild(shown);
        }
        Row("Mouse-look speed", ClientSettings.MouseLookSpeed, 0.25f, 3f, "How fast the view turns while you hold a button and move the mouse. 1 = retail.",
            v => ClientSettings.MouseLookSpeed = v);
        Row("Zoom step", ClientSettings.ZoomSpeed, 0.25f, 2f, "How far one wheel notch zooms the camera. 1 = retail (50 units).",
            v => ClientSettings.ZoomSpeed = v);
        grid.AddChild(new Label { Text = "Invert up/down", CustomMinimumSize = new Vector2(160, 0) });
        var invert = new CheckBox { ButtonPressed = ClientSettings.InvertMouse, TooltipText = "Moving the mouse up looks down." };
        invert.Toggled += on =>
        {
            ClientSettings.InvertMouse = on;
            ClientSettings.NotifyChanged(display: false);
        };
        grid.AddChild(invert);
        grid.AddChild(new Control());
        grid.AddChild(new Label { Text = "Remember camera", CustomMinimumSize = new Vector2(160, 0) });
        var remember = new CheckBox
        {
            ButtonPressed = ClientSettings.RememberCamera,
            TooltipText = "Enter the world with the camera where you left it, instead of at the camera home (/setcamera).",
        };
        remember.Toggled += on => ClientSettings.RememberCamera = on;
        grid.AddChild(remember);
        grid.AddChild(new Control());
        return grid;
    }

    // Game: retail's Game Options "Names" choice and its "Display Names" switches, in its two columns.
    private static Control GamePanel()
    {
        var column = new VBoxContainer { Name = "Game" };
        column.AddThemeConstantOverride("separation", 10);
        var namesRow = new HBoxContainer();
        namesRow.AddChild(new Label { Text = "Names", CustomMinimumSize = new Vector2(160, 0) });
        var colour = new OptionButton { CustomMinimumSize = new Vector2(160, 0) };
        colour.AddItem("Colored");
        colour.AddItem("White");
        colour.Select(ClientSettings.ColouredNames ? 0 : 1);
        colour.ItemSelected += index =>
        {
            ClientSettings.ColouredNames = index == 0;
            ClientSettings.NotifyChanged(display: false);
        };
        namesRow.AddChild(colour);
        column.AddChild(namesRow);

        var compass = new CheckBox { Text = "Compass", ButtonPressed = ClientSettings.ShowCompass, FocusMode = Control.FocusModeEnum.None };
        compass.Toggled += on =>
        {
            ClientSettings.ShowCompass = on;
            ClientSettings.NotifyChanged(display: false);
        };
        column.AddChild(compass);
        var clock = new CheckBox { Text = "Clock", ButtonPressed = ClientSettings.ShowClock, FocusMode = Control.FocusModeEnum.None };
        clock.Toggled += on =>
        {
            ClientSettings.ShowClock = on;
            ClientSettings.NotifyChanged(display: false);
        };
        column.AddChild(clock);
        var chatFade = new CheckBox
        {
            Text = "Fade old chat lines", ButtonPressed = ClientSettings.ChatFade, FocusMode = Control.FocusModeEnum.None,
            TooltipText = "Retail's chat: a line hides 90 s after it arrives (scroll up to see it again).",
        };
        chatFade.Toggled += on =>
        {
            ClientSettings.ChatFade = on;
            ClientSettings.NotifyChanged(display: false);
        };
        column.AddChild(chatFade);
        var summaryRow = new HBoxContainer();
        summaryRow.AddChild(new Label { Text = "Summary" });
        var summary = new OptionButton { FocusMode = Control.FocusModeEnum.None };
        summary.AddItem("Classic");
        summary.AddItem("New");
        summary.Select(ClientSettings.ClassicSummary ? 0 : 1);
        summary.ItemSelected += index =>
        {
            ClientSettings.ClassicSummary = index == 0;
            ClientSettings.NotifyChanged(display: false);
        };
        summaryRow.AddChild(summary);
        column.AddChild(summaryRow);
        var xp = new CheckBox { Text = "Floating XP window", ButtonPressed = ClientSettings.ShowLevelXp, FocusMode = Control.FocusModeEnum.None };
        xp.Toggled += on =>
        {
            ClientSettings.ShowLevelXp = on;
            ClientSettings.NotifyChanged(display: false);
        };
        column.AddChild(xp);

        // Quickbars: retail's One / Two (Alt) / Three (Ctrl), per character (the same switch as /quickbar N); in the world only.
        if (ClientSettings.CurrentCharacter is { Length: > 0 } who)
        {
            var barsRow = new HBoxContainer();
            barsRow.AddChild(new Label { Text = "Quickbars", CustomMinimumSize = new Vector2(160, 0) });
            string[] names = ["One", "Two (Alt)", "Three (Ctrl)"];
            for (int b = 0; b < names.Length; b++)
            {
                int bar = b;
                var box = new CheckBox { Text = names[b], ButtonPressed = ClientSettings.QuickbarShown(who, b), FocusMode = Control.FocusModeEnum.None };
                box.Toggled += on =>
                {
                    ClientSettings.SaveQuickbarShown(who, bar, on);
                    ClientSettings.NotifyChanged(display: false);
                };
                barsRow.AddChild(box);
            }
            column.AddChild(barsRow);
        }

        // Spell Effect Icons: the effect grid's width and height, as retail's Game Options.
        var iconsRow = new HBoxContainer();
        iconsRow.AddChild(new Label { Text = "Spell Effect Icons", CustomMinimumSize = new Vector2(160, 0) });
        foreach ((string label, System.Func<int> get, System.Action<int> set, int max) in new (string, System.Func<int>, System.Action<int>, int)[]
        {
            ("Width", () => ClientSettings.EffectColumns, v => ClientSettings.EffectColumns = v, 15),
            ("Height", () => ClientSettings.EffectRows, v => ClientSettings.EffectRows = v, 8),
        })
        {
            iconsRow.AddChild(new Label { Text = label });
            var spin = new SpinBox { MinValue = 1, MaxValue = max, Step = 1, Value = get(), FocusMode = Control.FocusModeEnum.None };
            spin.ValueChanged += v =>
            {
                set((int)v);
                ClientSettings.NotifyChanged(display: false);
            };
            iconsRow.AddChild(spin);
        }
        column.AddChild(iconsRow);

        column.AddChild(new Label { Text = "Display Names" });
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 30);
        (string Label, ClientSettings.NameKinds Kind)[] order =
        [
            ("Monsters/NPCs", ClientSettings.NameKinds.Monsters), ("Groupmates", ClientSettings.NameKinds.Groupmates),
            ("Gravestones", ClientSettings.NameKinds.Gravestones), ("Guildmates", ClientSettings.NameKinds.Guildmates),
            ("Players", ClientSettings.NameKinds.Players), ("Enemy Players", ClientSettings.NameKinds.Enemies),
            ("Your Name", ClientSettings.NameKinds.Self),
        ];
        foreach ((string label, ClientSettings.NameKinds kind) in order)
        {
            var box = new CheckBox { Text = label, ButtonPressed = ClientSettings.ShowNames.HasFlag(kind), FocusMode = Control.FocusModeEnum.None };
            box.Toggled += on =>
            {
                ClientSettings.ShowNames = on ? ClientSettings.ShowNames | kind : ClientSettings.ShowNames & ~kind;
                ClientSettings.NotifyChanged(display: false);
            };
            grid.AddChild(box);
        }
        column.AddChild(grid);
        column.AddChild(new Label
        {
            Text = "As retail's Game Options. Groupmates and guildmates count as players until groups and guilds are shown.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(420, 0), Modulate = new Color(1, 1, 1, 0.7f),
        });
        return column;
    }
}
