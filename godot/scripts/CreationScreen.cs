// SPDX-License-Identifier: GPL-3.0-or-later
//
// The character creation screen (roadmap M13): the realm's stage (StageView, docs/stages.md) behind, with the character
// as it is being made standing on it, and the install's own creation windows over it on a 1024 x 768 canvas scaled to
// the window, built from its pregame layouts and art (RetailUi; make pregame copies them into the library):
//   - race, gender, class and name (pregame/character_creation.xml): descriptions on the left (the realm's, from
//     realmdesc.txt, and the race and class's, from charman/summary.txt), the choices on the right; Random fills in a
//     name from charman/names.dat (CreationNames). The class list is a tree, base class over the final classes it leads
//     to, in place of retail's sixteen class buttons; a class the race can't be is greyed (ours: retail lists only
//     what the race may take).
//   - the look (character_customize.xml's positions: pregame/uimain.xml includes character_customize_basic.xml instead,
//     which has only the camera buttons and step buttons, so retail likely draws the rows itself): face, the four face
//     sliders, skin, eyes, hair style and colour, size, with
//     the camera at the stage's face view and retail's camera buttons; Random and Default; a lock beside each row keeps
//     it from Random. The colour palettes are steppers for now (RetailUi: which palette strip is whose isn't known).
//   - the stats (character_customize_stats.xml, a 440 x 260 dialog, opened by the Adjust Attributes button of
//     character_customize_basic.xml): 30 points on the race's starting stats, at the server's prices (CharacterRules).
// Everything chosen is a CharacterDraft (DaocProtocol, no Godot): what still stops the create is its Problems(), and the
// create itself is the owner's (CharacterScreen.Create) through Submit. Not yet: tattoos, the mood slider, the face
// sliders' names (fig3descriptions), the start-town step (character_location.xml; Continue creates for now), the
// stats dialog's Optimize (ours: Done in its place).
//
// Dev check without a server: godot-mono --path godot -- --creation albion [--creation-step race|look|stats]
//     [--creation-race ID] [--creation-female] [--shot out.png]

using DaocAssets.Library;
using DaocAssets.Ui;
using DaocProtocol.Characters;
using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class CreationScreen : Control
{
    private const float CanvasWidth = 1024, CanvasHeight = 768;

    /// <summary>Creates the draft: null when created (the owner closes the screen), else what to tell the player.</summary>
    public Func<CharacterDraft, Task<string?>>? Submit;
    /// <summary>The player left without creating.</summary>
    public event Action? Cancelled;

    /// <summary>Another realm was picked with the Realm button: the caller lists it and opens a new screen there.</summary>
    public event Action<Realm>? RealmChosen;

    private const float TextBottom = 650;   // canvas y of the banner arc's top edge
    private Control? _realmPicker;

    private readonly string _library;
    private readonly StartRule _rule;
    private CharacterDraft _draft;
    private readonly CreationText _summary, _realms;
    private readonly CreationNames _names;
    private readonly RetailUi _ui;
    private readonly Random _rng = new();
    private StageView _stage = null!;
    private Control _canvas = null!, _racePage = null!, _lookPage = null!, _statsDialog = null!;
    private Label _status = null!;
    private RichTextLabel? _realmText, _classText, _statsClassText;
    private Label? _realmTitle, _classTitle, _statsClassTitle;
    private LineEdit _name = null!;
    private readonly List<Button> _raceButtons = [];
    private Button? _male, _female;
    private Tree _classes = null!;
    private readonly List<Action> _refreshLook = [];
    private readonly List<(string Key, Action Roll)> _randomise = [];
    private readonly Dictionary<string, Button> _locks = [];
    private readonly Label?[] _statValues = new Label?[8];
    private Label? _points;
    private bool _busy;

    // The stats dialog's rows top to bottom (Strength, Constitution, Dexterity, ...) as indices into the packet order
    // CharacterRules uses (Strength, Dexterity, Constitution, Quickness, Intelligence, Piety, Empathy, Charisma).
    private static readonly int[] StatRows = [0, 2, 1, 3, 4, 5, 6, 7];

    public CreationScreen(string library, Realm realm, StartRule rule)
    {
        _library = library;
        _rule = rule;
        _draft = new CharacterDraft { Realm = realm };
        string pregame = System.IO.Path.Combine(library, "pregame");
        _summary = CreationText.Load(System.IO.Path.Combine(pregame, "summary.txt"), titled: true);
        _realms = CreationText.Load(System.IO.Path.Combine(pregame, "realmdesc.txt"), titled: false);
        _names = CreationNames.Load(System.IO.Path.Combine(pregame, "names.dat"));
        _ui = new RetailUi(System.IO.Path.Combine(pregame, "ui"));
        if (CharacterRules.Races(realm).FirstOrDefault() is { } first)
            _draft = _draft.WithRace(first.Id);
    }

    public CharacterDraft Draft => _draft;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;

        // The stage in a world of its own, so nothing else in the tree lights or shows in it.
        var container = new SubViewportContainer { Stretch = true };
        container.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(container);
        var viewport = new SubViewport { OwnWorld3D = true, HandleInputLocally = true, Msaa3D = Viewport.Msaa.Msaa4X };
        container.AddChild(viewport);
        _stage = new StageView();
        viewport.AddChild(_stage);
        _stage.AddLighting();
        if (StageView.LoadStages(_library).For(_draft.Realm.ToString().ToLowerInvariant()).FirstOrDefault() is Stage stage)
            Log.Print($"[creation] {_stage.Show(stage, _library)}");
        else
            GD.PrintErr($"[creation] no stage for {_draft.Realm} (make pregame)");

        _canvas = new Control { Size = new Vector2(CanvasWidth, CanvasHeight), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_canvas);
        _racePage = Page(_canvas);
        _lookPage = Page(_canvas);
        if (!_ui.Ready || _ui.Window("character_creation") is not { } race || _ui.Window("character_customize") is not { } look)
        {
            _status = Lbl(_canvas, "The creation screen's layouts aren't in the library: run make pregame.", 112, 360, 800, 20);
            _status.HorizontalAlignment = HorizontalAlignment.Center;
            Button back = _ui.MakeButton("button_pregame_medium", "Back");
            back.Position = new Vector2(461, 400);
            back.Pressed += () => Cancelled?.Invoke();
            _canvas.AddChild(back);
            return;
        }
        BuildRacePage(race);
        BuildLookPage(look);
        BuildStatsDialog();
        _status = Lbl(_canvas, "", 260, 640, 500, 18);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.AddThemeColorOverride("font_color", Color.Color8(255, 200, 69));
        _status.AddThemeColorOverride("font_outline_color", Colors.Black);
        _status.AddThemeConstantOverride("outline_size", 4);
        ShowStep("race");
        RaceChanged();
    }

    public override void _Process(double delta)
    {
        Vector2 size = GetViewportRect().Size;
        float k = Mathf.Min(size.X / CanvasWidth, size.Y / CanvasHeight);
        _canvas.Scale = new Vector2(k, k);
        _canvas.Position = (size - new Vector2(CanvasWidth, CanvasHeight) * k) / 2;
    }

    /// <summary>Shows a step: "race" (race, gender, class, name), "look", or "stats" (the look page with the stats
    /// dialog over it).</summary>
    public void ShowStep(string step)
    {
        if (_statsDialog is null)
            return;
        _racePage.Visible = step == "race";
        _lookPage.Visible = step is "look" or "stats";
        _statsDialog.Visible = step == "stats";
        _stage.UseCamera(step == "race" ? "full" : "face");
        if (step == "stats")
            RefreshStats();
    }

    // --- race, gender, class, name (character_creation.xml) ---

    private void BuildRacePage(UiWindow layout)
    {
        RetailWindow w = _ui.Build(layout, _racePage);
        // The upper description: the realm (ours: retail's race_desc label); the lower: the race and class.
        _realmTitle = w.ByAdapter<Label>("race_desc_label_text");
        _classTitle = w.ByAdapter<Label>("class_desc_label_text");
        _realmText = w.Get<RichTextLabel>("1054");
        _classText = w.Get<RichTextLabel>("1055");
        // The layout's text areas run under the banner arc and the step buttons (1055 ends at 694); kept above the
        // arc's top edge (ours).
        foreach (RichTextLabel? text in new[] { _realmText, _classText })
            if (text is not null && text.Position.Y + text.Size.Y > TextBottom)
                RetailUi.Keep(text, new Vector2(text.Size.X, TextBottom - text.Position.Y));
        if (w.ByAdapter<Label>("class_label_text") is { } classLabel)
            classLabel.Text = "Class";

        _name = w.Get<LineEdit>("1051") ?? new LineEdit();
        _name.PlaceholderText = "Name";
        _name.TextChanged += text => _draft = _draft with { Name = text.Trim() };
        if (w.Get<Button>("1013") is { } random)
            random.Pressed += RandomName;

        var races = new ButtonGroup();
        IReadOnlyList<RaceInfo> list = CharacterRules.Races(_draft.Realm);
        for (int i = 0; i <= 6; i++)
        {
            if (w.Get<Button>(Id(1014 + i)) is not { } b)
                continue;
            // Six race buttons; the seventh is the Minotaur's (OpenDAoC can't make one: no starting stats).
            if (i >= list.Count || i == 6)
            {
                b.Visible = false;
                continue;
            }
            RaceInfo race = list[i];
            b.Text = race.Name;
            b.ToggleMode = true;
            b.ButtonGroup = races;
            b.SetMeta("race", race.Id);
            b.Pressed += () =>
            {
                _draft = _draft.WithRace(race.Id) with { Look = CharacterLook.CreatorDefault };
                if (!race.AllowsGender(_draft.Female))
                    _draft = _draft with { Female = race.OnlyFemale == true };
                RaceChanged();
            };
            _raceButtons.Add(b);
        }

        var genders = new ButtonGroup();
        _male = w.Get<Button>("1090");
        _female = w.Get<Button>("1091");
        foreach ((Button? b, bool female) in new[] { (_male, false), (_female, true) })
        {
            if (b is null)
                continue;
            (b.ToggleMode, b.ButtonGroup) = (true, genders);
            b.Pressed += () => GenderChanged(female);
        }

        // The class tree in the class buttons' place (they're hidden).
        for (int id = 1021; id <= 1036; id++)
            if (w.Get<Button>(Id(id)) is { } b)
                b.Visible = false;
        _classes = new Tree { Position = new Vector2(790, 372), Size = new Vector2(216, 280), HideRoot = true };
        StyleTree(_classes);
        _classes.ItemSelected += ClassChosen;
        _racePage.AddChild(_classes);

        // Retail's step buttons along the bottom, each with its caption under it. Realm goes back to the character
        // list, where the realm is chosen (ours: retail has a realm step).
        Wire(w, () => Cancelled?.Invoke(), "1002", "1067");
        Wire(w, ToggleRealmPicker, "1053", "1066");
        BuildRealmPicker();
        Wire(w, () => ShowStep("look"), "1003", "1068");
    }

    private void RandomName()
    {
        if (_names.Random(_draft.Race, _rng) is not string name)
        {
            _status.Text = "No names for this race (make pregame copies names.dat).";
            return;
        }
        _name.Text = name;
        _draft = _draft with { Name = name };
    }

    private void GenderChanged(bool female)
    {
        if (CharacterRules.Race(_draft.Race) is { } race && !race.AllowsGender(female))
        {
            _status.Text = $"{race.Name} characters are {(race.OnlyFemale == true ? "female" : "male")} only.";
            UpdateGenderButtons();
            return;
        }
        _draft = _draft with { Female = female, Look = CharacterLook.CreatorDefault };
        RaceChanged();
    }

    // A new race or gender: the figure, the class tree and the descriptions follow.
    private void RaceChanged()
    {
        if (CharacterRules.Race(_draft.Race) is not { } race || _statsDialog is null)
            return;
        if (_draft.ClassId != 0 && !CharacterRules.CanBe(_draft.ClassId, _draft.Race, _draft.Female))
            _draft = _draft with { ClassId = 0 };
        foreach (Button b in _raceButtons)
            b.SetPressedNoSignal(b.GetMeta("race").AsInt32() == _draft.Race);
        UpdateGenderButtons();
        if (_realmTitle is not null)
            _realmTitle.Text = _draft.Realm.ToString();
        if (_realmText is not null)
            _realmText.Text = _realms.Body(_draft.Realm.ToString().ToUpperInvariant()) ?? "";
        Log.Print($"[creation] figure: {_stage.SetFigure(race.Model(_draft.Female), _draft.Look)}");
        BuildClassTree();
        UpdateClassText();
        RefreshLook();
        _status.Text = "";
    }

    private void UpdateGenderButtons()
    {
        RaceInfo? race = CharacterRules.Race(_draft.Race);
        if (_male is not null)
        {
            _male.SetPressedNoSignal(!_draft.Female);
            _male.Disabled = race is not null && !race.AllowsGender(false);
        }
        if (_female is not null)
        {
            _female.SetPressedNoSignal(_draft.Female);
            _female.Disabled = race is not null && !race.AllowsGender(true);
        }
    }

    // Base classes over their final classes (C2); a final class the race and gender can't be is greyed and can't be
    // picked. The chosen class's base turns gold, the path it takes.
    private void BuildClassTree()
    {
        _classes.Clear();
        TreeItem root = _classes.CreateItem();
        foreach (ClassBranch branch in CharacterRules.Tree(_draft.Realm))
        {
            TreeItem b = _classes.CreateItem(root);
            b.SetText(0, branch.Base.DisplayName(_draft.Female));
            b.SetSelectable(0, false);
            b.SetMeta("class", branch.Base.Id);
            foreach (ClassInfo final in branch.Finals)
            {
                TreeItem f = _classes.CreateItem(b);
                f.SetText(0, final.DisplayName(_draft.Female));
                f.SetMeta("class", final.Id);
                bool allowed = CharacterRules.CanBe(final.Id, _draft.Race, _draft.Female);
                f.SetSelectable(0, allowed);
                f.SetCustomColor(0, allowed ? Color.Color8(192, 192, 192) : Color.Color8(100, 100, 100));
                if (final.Id == _draft.ClassId)
                    f.Select(0);
            }
        }
        HighlightPath();
    }

    private void ClassChosen()
    {
        if (_classes.GetSelected() is not TreeItem item)
            return;
        _draft = _draft with { ClassId = (byte)item.GetMeta("class").AsInt32() };
        HighlightPath();
        UpdateClassText();
        // C1: what the server will store, when the last create on this login showed it.
        ClassInfo? chosen = CharacterRules.Class(_draft.ClassId);
        _status.Text = _rule == StartRule.BaseClass && chosen is { IsBase: false }
            ? CharacterRules.StartNotice(chosen.Id, chosen.BaseId, _draft.Female) ?? ""
            : "";
    }

    private void HighlightPath()
    {
        byte baseId = CharacterRules.Class(_draft.ClassId)?.BaseId ?? 0;
        if (_classes.GetRoot() is not TreeItem root)
            return;
        foreach (TreeItem b in root.GetChildren())
        {
            bool onPath = b.GetMeta("class").AsInt32() == baseId && baseId != 0;
            b.SetCustomColor(0, onPath ? Color.Color8(255, 192, 0) : Color.Color8(225, 225, 225));
        }
    }

    private void UpdateClassText()
    {
        ClassInfo? chosen = CharacterRules.Class(_draft.ClassId);
        byte baseId = chosen is null ? (byte)0 : chosen.IsBase ? chosen.Id : chosen.BaseId;
        RaceInfo? race = CharacterRules.Race(_draft.Race);
        string title = chosen is null ? "Class" : $"{race?.DisplayName(_draft.Female)} {chosen.DisplayName(_draft.Female)}";
        string text = CreationText.SummaryKey(_draft.Race, baseId) is string key && _summary.Body(key) is string body
            ? body
            : chosen is null ? "Choose a class." : "";
        foreach (Label? l in new[] { _classTitle, _statsClassTitle })
            if (l is not null)
                l.Text = title;
        foreach (RichTextLabel? t in new[] { _classText, _statsClassText })
            if (t is not null)
                t.Text = text;
    }

    // --- the look (character_customize.xml) ---

    private void BuildLookPage(UiWindow layout)
    {
        RetailWindow w = _ui.Build(layout, _lookPage);
        // Rows, as the layout has them: an arrow either side of a value label, or a slider; a lock at the right edge.
        Stepper(w, "face", "1089", "1090", "face_text", "1050", () => _draft.Look.Face, c => c.Faces,
            (l, v) => l with { FaceType = (byte)(v << 4 | l.FaceType & 0x0F) });
        for (int k = 0; k < 4; k++)
            FaceSlider(w, k);
        // The colour palettes aren't built (RetailUi): steppers at their rows, drawn with the face row's parts.
        Stepper(w, "skin", null, null, null, "1055", () => _draft.Look.SkinTone, c => c.Skins,
            (l, v) => l with { EyeColor = (byte)(l.EyeColor & 0xF0 | v) }, y: 323);
        Stepper(w, "eyes", null, null, null, "1056", () => _draft.Look.EyeColour, c => c.Eyes,
            (l, v) => l with { EyeColor = (byte)(v << 4 | l.EyeColor & 0x0F) }, y: 363);
        // Hair styles count from 1 on the wire; 0 is none (shown last, after the race's own styles).
        Stepper(w, "hair", "1092", "1093", "hair_text", "1057", () => _draft.Look.Hair == 0 ? -1 : _draft.Look.Hair - 1,
            c => c.HairStyles, (l, v) => l with { HairStyle = (byte)((v + 1) << 4 | l.HairStyle & 0x0F), HairColor = 0 },
            allowNone: true);
        Stepper(w, "colour", null, null, null, "1058", () => _draft.Look.HairColour,
            c => _draft.Look.Hair is int h and > 0 && h <= c.HairColours.Length ? c.HairColours[h - 1] : 0,
            (l, v) => l with { HairColor = (byte)v }, y: 443);
        // Tattoos aren't drawn on the figure yet: the row shows None and doesn't step.
        foreach (string id in new[] { "1095", "1096", "1059" })
            if (w.Get<Button>(id) is { } b)
                b.Disabled = true;
        if (w.ByAdapter<Label>("tattoo_text") is { } tattoo)
            tattoo.Text = "None";
        SizeStepper(w);

        Wire(w, RandomLook, "1028");
        Wire(w, () =>
        {
            _draft = _draft with { Look = CharacterLook.CreatorDefault, Size = 2 };
            _stage.SetLook(_draft.Look);
            RefreshLook();
        }, "1078");

        // Retail's camera buttons (Up and Down raise and lower the view: ours).
        Wire(w, _stage.ResetView, "1014");
        Wire(w, () => _stage.Turn(-20), "1024");
        Wire(w, () => _stage.Turn(20), "1025");
        Wire(w, () => _stage.Lift(0.05f), "1026");
        Wire(w, () => _stage.Lift(-0.05f), "1027");
        Wire(w, () => _stage.Zoom(1.15f), "1029");
        Wire(w, () => _stage.Zoom(1 / 1.15f), "1030");

        Wire(w, () => Cancelled?.Invoke(), "1002", "1039");
        // The layout puts this Cancel button 6 pixels right of the first page's (76 against 70), so it jumped between
        // pages, and its caption at x 163, about 90 pixels further right: the button sits where the first page's does
        // and the caption is centred under it (ours).
        if (w.Get<Button>("1002") is { } quit && w.Get<Button>("1039") is { } caption)
        {
            quit.Position -= new Vector2(6, 0);
            caption.Position = new Vector2(quit.Position.X + (quit.Size.X - caption.Size.X) / 2, caption.Position.Y);
        }
        Wire(w, () =>
        {
            ShowStep("race");
            ToggleRealmPicker();
        }, "1013", "1040");
        Wire(w, () => ShowStep("race"), "1004", "1041");
        // Continue would open the start-town step (character_location.xml), not built: it creates (ours).
        Wire(w, () => _ = Create(), "1003", "1068");
        // The basic layout's Adjust Attributes step button opens the stats dialog.
        if (_ui.Window("character_customize_basic") is { } basic)
            foreach (string id in new[] { "1130", "1131" })
                if (basic.ById(id) is { } def)
                {
                    Button b = _ui.MakeButton(def.Template, def.Label ?? "");
                    b.Position = new Vector2(def.X, def.Y);
                    b.Pressed += () => ShowStep(_statsDialog.Visible ? "look" : "stats");
                    _lookPage.AddChild(b);
                }
    }

    // One look choice: arrows either side of its value. A row the layout draws as a palette (y given) gets arrow
    // buttons and a label of the face row's templates at that height.
    private void Stepper(RetailWindow w, string key, string? leftId, string? rightId, string? adapter, string lockId,
        Func<int> get, Func<LookChoices, int> count, Func<CharacterLook, int, CharacterLook> set, bool allowNone = false,
        float? y = null)
    {
        Button? left = leftId is null ? null : w.Get<Button>(leftId);
        Button? right = rightId is null ? null : w.Get<Button>(rightId);
        Label? value = adapter is null ? null : w.ByAdapter<Label>(adapter);
        if (y is float rowY)
        {
            left = Arrow(w, "1089", rowY);
            right = Arrow(w, "1090", rowY);
            value = CloneLabel(w.ByAdapter<Label>("face_text"), rowY + 2);
        }
        void Refresh()
        {
            if (value is null)
                return;
            int n = _stage.Choices() is { } c ? count(c) : 0;
            int v = get();
            value.Text = n == 0 ? "-" : v < 0 ? "None" : $"{v + 1} of {n}";
        }
        void Step(int by)
        {
            if (_stage.Choices() is not { } c || count(c) is var n && n == 0)
                return;
            int lowest = allowNone ? -1 : 0;
            int v = get() + by;
            v = v < lowest ? n - 1 : v >= n ? lowest : v;
            _draft = _draft with { Look = set(_draft.Look, v) };
            _stage.SetLook(_draft.Look);
            RefreshLook();
        }
        if (left is not null)
            left.Pressed += () => Step(-1);
        if (right is not null)
            right.Pressed += () => Step(+1);
        Lock(w, key, lockId);
        _refreshLook.Add(Refresh);
        _randomise.Add((key, () =>
        {
            int n = _stage.Choices() is { } c ? count(c) : 0;
            if (n > 0)
                _draft = _draft with { Look = set(_draft.Look, _rng.Next(n)) };
        }));
    }

    private Button? Arrow(RetailWindow w, string like, float y)
    {
        if (w.Layout.ById(like) is not { } def)
            return null;
        Button b = _ui.MakeButton(def.Template, "");
        b.Position = new Vector2(def.X, y);
        _lookPage.AddChild(b);
        return b;
    }

    private Label? CloneLabel(Label? like, float y)
    {
        if (like?.Duplicate() is not Label l)
            return null;
        l.Position = new Vector2(like.Position.X, y);
        _lookPage.AddChild(l);
        return l;
    }

    // The lock beside a row: pressed, Random leaves the row alone.
    private void Lock(RetailWindow w, string key, string id)
    {
        if (w.Get<Button>(id) is not { } b)
            return;
        b.ToggleMode = true;
        b.TooltipText = "Locked rows keep their choice when you press Random.";
        _locks[key] = b;
    }

    private void RandomLook()
    {
        // The hair style before its colour: a colour is counted within the style.
        foreach ((string key, Action roll) in _randomise)
            if (!(_locks.TryGetValue(key, out Button? l) && l.ButtonPressed))
                roll();
        _stage.SetLook(_draft.Look);
        RefreshLook();
    }

    private void RefreshLook()
    {
        foreach (Action refresh in _refreshLook)
            refresh();
    }

    // A face slider (the race's morphs, 0-8 with 4 neutral; CharacterLook.Slider). Named "Feature N" until the race's
    // names (fig3descriptions "Morphs") are read.
    private void FaceSlider(RetailWindow w, int k)
    {
        if (w.Get<RetailSlider>(Id(1015 + k)) is not { } control)
            return;
        if (w.ByAdapter<Label>($"morph_{k}_text") is { } name)
            name.Text = $"Feature {k + 1}";
        HSlider slider = control.Slider;
        (slider.MinValue, slider.MaxValue, slider.Step, slider.Value) = (0, 8, 1, 4);
        void Set(int pos)
        {
            CharacterLook l = _draft.Look;
            l = k switch
            {
                0 => l with { EyeSize = (byte)(pos << 4 | l.EyeSize & 0x0F) },
                1 => l with { EyeSize = (byte)(l.EyeSize & 0xF0 | pos) },
                2 => l with { LipSize = (byte)(pos << 4 | l.LipSize & 0x0F) },
                _ => l with { LipSize = (byte)(l.LipSize & 0xF0 | pos) },
            };
            _draft = _draft with { Look = l };
        }
        slider.ValueChanged += v =>
        {
            Set((int)v);
            _stage.SetLook(_draft.Look);
        };
        string key = $"morph{k}";
        Lock(w, key, Id(1051 + k));
        _refreshLook.Add(() => slider.SetValueNoSignal(_draft.Look.Slider(k)));
        _randomise.Add((key, () => Set(_rng.Next(9))));
    }

    private void SizeStepper(RetailWindow w)
    {
        string[] sizes = ["Short", "Average", "Tall"];
        Label? value = w.ByAdapter<Label>("height_text");
        void Refresh()
        {
            if (value is not null)
                value.Text = sizes[Math.Clamp(_draft.Size - 1, 0, 2)];
        }
        void Step(int by)
        {
            _draft = _draft with { Size = (_draft.Size - 1 + by + 3) % 3 + 1 };
            Refresh();
        }
        Wire(w, () => Step(-1), "1098");
        Wire(w, () => Step(+1), "1099");
        Lock(w, "size", "1060");
        _refreshLook.Add(Refresh);
        _randomise.Add(("size", () => _draft = _draft with { Size = _rng.Next(3) + 1 }));
    }

    // --- the stats (character_customize_stats.xml) ---

    private void BuildStatsDialog()
    {
        _statsDialog = new Control { Position = new Vector2(292, 254), Size = new Vector2(440, 260) };
        _lookPage.AddChild(_statsDialog);
        if (_ui.Window("character_customize_stats") is not { } layout)
            return;
        _statsDialog.Size = new Vector2(layout.Width, layout.Height);
        RetailWindow w = _ui.Build(layout, _statsDialog);
        _statsClassTitle = w.ByAdapter<Label>("stat_desc_label_text");
        _statsClassText = w.Get<RichTextLabel>("1076");
        for (int row = 0; row < 8; row++)
        {
            int stat = StatRows[row];
            _statValues[stat] = w.Get<Label>(Id(1005 + row));
            Wire(w, () => Spend(stat, -1), Id(1039 + row));
            Wire(w, () => Spend(stat, +1), Id(1031 + row));
        }
        _points = w.ByAdapter<Label>("point_text");
        Wire(w, () =>
        {
            _draft = _draft with { Stats = CharacterRules.Race(_draft.Race)?.Base };
            RefreshStats();
        }, "1020");
        // Optimize (retail spends the points for the class) isn't built: Done closes the dialog in its place (ours).
        if (w.Get<Button>("1021") is { } done)
        {
            done.Text = "Done";
            done.Pressed += () => ShowStep("look");
        }
    }

    // One point more or less on a stat, at the server's price; never below the race's start or past the 30 points.
    private void Spend(int stat, int by)
    {
        if (_draft.Stats is not { } s || CharacterRules.Race(_draft.Race) is not { } race)
            return;
        byte[] v = CharacterRules.Values(s), start = CharacterRules.Values(race.Base);
        int next = v[stat] + by;
        if (next < start[stat] || next > 255)
            return;
        v[stat] = (byte)next;
        CharacterStats changed = CharacterRules.FromValues(v);
        if (CharacterRules.PointsSpent(_draft.Race, changed) is not int spent || spent > CharacterRules.PointBudget)
            return;
        _draft = _draft with { Stats = changed };
        RefreshStats();
    }

    private void RefreshStats()
    {
        byte[] v = _draft.Stats is { } s ? CharacterRules.Values(s) : new byte[8];
        for (int i = 0; i < 8; i++)
            if (_statValues[i] is { } label)
                label.Text = v[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_points is not null)
            _points.Text = _draft.PointsLeft.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // --- create ---

    private async Task Create()
    {
        if (_busy)
            return;
        _draft = _draft with { Name = _name.Text.Trim() };
        if (_draft.Problems() is { Count: > 0 } problems)
        {
            _status.Text = problems[0];
            // Points to spend: the stats dialog; a race, class or name: the first page.
            ShowStep(problems[0].Contains("point", StringComparison.OrdinalIgnoreCase) || problems[0] == "Set the stats." ? "stats" : "race");
            return;
        }
        if (Submit is null)
        {
            _status.Text = "Not connected: nothing to create on.";
            return;
        }
        _busy = true;
        _status.Text = $"Creating {_draft.Name}...";
        try
        {
            if (await Submit(_draft) is string problem)
                _status.Text = problem;
        }
        finally
        {
            _busy = false;
        }
    }

    // --- dev arguments (CharacterScreen passes them) ---

    /// <summary>--creation-race ID, --creation-female, --creation-step race|look|stats.</summary>
    public void ApplyDevArgs(string[] args)
    {
        int r = Array.IndexOf(args, "--creation-race");
        if (r >= 0 && r + 1 < args.Length && byte.TryParse(args[r + 1], out byte race) && CharacterRules.Race(race)?.Realm == _draft.Realm)
            _draft = _draft.WithRace(race);
        if (Array.IndexOf(args, "--creation-female") >= 0)
            _draft = _draft with { Female = true };
        RaceChanged();
        int s = Array.IndexOf(args, "--creation-step");
        if (s >= 0 && s + 1 < args.Length)
            ShowStep(args[s + 1]);
    }

    /// <summary>
    /// The headless live check (--create-check NAME with --autologin): goes through the screen as a player would, with
    /// its own controls: the second race button, the first class the tree allows, the name typed (or, for "random",
    /// the Random button's), every point spent one press at a time on the first stats, then Create. Returns the status
    /// line it ends on.
    /// </summary>
    public async Task<string> RunCheck(string name)
    {
        if (_raceButtons.Count > 1)
            _raceButtons[1].EmitSignal(BaseButton.SignalName.Pressed);
        TreeItem? pick = null;
        foreach (TreeItem b in _classes.GetRoot()?.GetChildren() ?? [])
            foreach (TreeItem f in b.GetChildren())
                pick ??= f.IsSelectable(0) ? f : null;
        if (pick is null)
            return "no class the race can take";
        pick.Select(0);
        if (name.Equals("random", StringComparison.OrdinalIgnoreCase))
        {
            RandomName();
        }
        else
        {
            _name.Text = name;
            _name.EmitSignal(LineEdit.SignalName.TextChanged, name);
        }
        ShowStep("stats");
        for (int stat = 0, presses = 0; _draft.PointsLeft > 0 && presses < 200; presses++)
        {
            int before = _draft.PointsLeft;
            Spend(stat, +1);
            if (_draft.PointsLeft == before)
                stat++;   // that stat's next point costs more than is left
        }
        string problems = string.Join(" ", _draft.Problems());
        Log.Print($"[creation] check: {_draft.Name}, {CharacterRules.Race(_draft.Race)?.Name} {(_draft.Female ? "female" : "male")} " +
                 $"{CharacterRules.Class(_draft.ClassId)?.Name}, {_draft.PointsLeft} points left, problems: " +
                 (problems.Length > 0 ? problems : "none"));
        await Create();
        return _status.Text;
    }

    // --- building blocks ---

    private static string Id(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static Control Page(Control canvas)
    {
        var page = new Control { Size = new Vector2(CanvasWidth, CanvasHeight), MouseFilter = MouseFilterEnum.Ignore };
        canvas.AddChild(page);
        return page;
    }

    // Gives the buttons with these ids one action (a step button and its caption both act).
    // The Realm step button: retail has a realm step; ours is a small choice above the button, which reopens the screen
    // in the realm picked (the character list follows).
    private void BuildRealmPicker()
    {
        _realmPicker = new Control { Position = new Vector2(246, 600), Size = new Vector2(96, 75), Visible = false };
        int row = 0;
        foreach (Realm realm in new[] { Realm.Albion, Realm.Midgard, Realm.Hibernia })
        {
            Button b = _ui.MakeButton("button_pregame_medium", realm.ToString());
            b.Position = new Vector2(0, row++ * 25);
            // The current realm shows as chosen (gold), like the race and gender buttons; picking it just closes the menu.
            b.ToggleMode = true;
            b.ButtonPressed = realm == _draft.Realm;
            b.Pressed += () =>
            {
                if (realm == _draft.Realm)
                    (b.ButtonPressed, _realmPicker!.Visible) = (true, false);
                else
                    RealmChosen?.Invoke(realm);
            };
            _realmPicker.AddChild(b);
        }
        _racePage.AddChild(_realmPicker);
    }

    private void ToggleRealmPicker()
    {
        if (_realmPicker is not null)
            _realmPicker.Visible = !_realmPicker.Visible;
    }

    private static void Wire(RetailWindow w, Action action, params string[] ids)
    {
        foreach (string id in ids)
            if (w.Get<Button>(id) is { } b)
                b.Pressed += action;
    }

    private static Label Lbl(Control parent, string text, float x, float y, float w, float h)
    {
        var label = new Label { Text = text, Position = new Vector2(x, y), Size = new Vector2(w, h), MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", 14);
        parent.AddChild(label);
        return label;
    }

    // The class tree in the layout's colours: no panel (the canvas draws the column), grey names, gold when chosen.
    private static void StyleTree(Tree tree)
    {
        var hover = new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.08f) };
        tree.AddThemeStyleboxOverride("hovered", hover);
        tree.AddThemeStyleboxOverride("hovered_dimmed", hover);
        tree.AddThemeColorOverride("font_hovered_color", Colors.White);
        tree.AddThemeColorOverride("font_hovered_dimmed_color", Colors.White);
        tree.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        tree.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        var chosen = new StyleBoxFlat { BgColor = new Color(0.35f, 0.27f, 0.08f, 0.7f) };
        tree.AddThemeStyleboxOverride("selected", chosen);
        tree.AddThemeStyleboxOverride("selected_focus", chosen);
        tree.AddThemeColorOverride("font_color", Color.Color8(192, 192, 192));
        tree.AddThemeColorOverride("font_selected_color", Color.Color8(255, 192, 0));
        tree.AddThemeFontSizeOverride("font_size", RetailUi.FontSize("medium"));
    }
}
