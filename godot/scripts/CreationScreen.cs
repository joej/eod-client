// SPDX-License-Identifier: GPL-3.0-or-later
//
// The character creation screen (roadmap M13): the realm's stage (StageView, docs/stages.md) behind, with the character
// as it is being made standing on it, and the creation windows over it on a 1024 x 768 canvas scaled to the window, at
// the positions of the install's pregame layouts:
//   - race, gender, class and name (pregame/character_creation.xml): descriptions on the left (the realm's, from
//     realmdesc.txt, and the race and class's, from charman/summary.txt; make pregame copies both into the library),
//     the choices on the right. The class list is a tree, base class over the final classes it leads to; a class the
//     race can't be is greyed (ours: retail lists only what the race may take).
//   - the look (character_customize.xml): face, the four face sliders, skin, eyes, hair style and colour, size; the
//     camera goes to the stage's face view.
//   - the stats (character_customize_stats.xml, a 440 x 260 dialog): 30 points on the race's starting stats, at the
//     server's prices (CharacterRules).
// Everything chosen is a CharacterDraft (DaocProtocol, no Godot): what still stops the create is its Problems(), and the
// create itself is the owner's (CharacterScreen.Create) through Submit. Drawn with Godot's own controls, not yet the
// install's pregame art (ours). Not yet: tattoos, the mood slider, the start-town step, random names.
//
// Dev check without a server: godot-mono --path godot -- --creation albion [--creation-step race|look|stats]
//     [--creation-race ID] [--creation-female] [--shot out.png]

using DaocAssets.Library;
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

    private readonly string _library;
    private readonly StartRule _rule;
    private CharacterDraft _draft;
    private readonly CreationText _summary, _realms;
    private StageView _stage = null!;
    private Control _canvas = null!, _racePage = null!, _lookPage = null!;
    private PanelContainer _statsDialog = null!;
    private Label _status = null!;
    private RichTextLabel _realmText = null!, _classText = null!, _statsClassText = null!;
    private Label _realmTitle = null!, _classTitle = null!;
    private LineEdit _name = null!;
    private readonly List<Button> _raceButtons = [];
    private Button _male = null!, _female = null!;
    private Tree _classes = null!;
    private readonly List<Action> _refreshLook = [];
    private readonly Label[] _statValues = new Label[8];
    private Label _points = null!;
    private bool _busy;

    private static readonly string[] StatNames =
        ["Strength", "Dexterity", "Constitution", "Quickness", "Intelligence", "Piety", "Empathy", "Charisma"];

    public CreationScreen(string library, Realm realm, StartRule rule)
    {
        _library = library;
        _rule = rule;
        _draft = new CharacterDraft { Realm = realm };
        _summary = CreationText.Load(System.IO.Path.Combine(library, "pregame", "summary.txt"), titled: true);
        _realms = CreationText.Load(System.IO.Path.Combine(library, "pregame", "realmdesc.txt"), titled: false);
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
            GD.Print($"[creation] {_stage.Show(stage, _library)}");
        else
            GD.PrintErr($"[creation] no stage for {_draft.Realm} (make pregame)");

        _canvas = new Control { Size = new Vector2(CanvasWidth, CanvasHeight), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_canvas);
        _racePage = Page();
        _lookPage = Page();
        BuildRacePage();
        BuildLookPage();
        BuildStatsDialog();
        _status = Lbl(_canvas, "", 230, 662, 564, 16);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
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
        _racePage.Visible = step == "race";
        _lookPage.Visible = step is "look" or "stats";
        _statsDialog.Visible = step == "stats";
        _stage.UseCamera(step == "look" ? "face" : "full");
        if (step == "stats")
            RefreshStats();
    }

    // --- race, gender, class, name (character_creation.xml) ---

    private void BuildRacePage()
    {
        Backdrop(_racePage, 10, 75, 240, 625);
        Backdrop(_racePage, 780, 75, 236, 625);
        Lbl(_racePage, "Descriptions", 30, 85, 180, 16);
        _realmTitle = Lbl(_racePage, "", 30, 115, 180, 16);
        _realmText = TextArea(_racePage, 20, 134, 220, 280);
        _classTitle = Lbl(_racePage, "Class", 30, 415, 180, 16);
        _classText = TextArea(_racePage, 20, 434, 220, 260);

        Lbl(_racePage, "Name", 808, 85, 180, 16);
        _name = new LineEdit { Position = new Vector2(790, 110), Size = new Vector2(212, 28), MaxLength = 20, PlaceholderText = "A name" };
        _name.TextChanged += text => _draft = _draft with { Name = text.Trim() };
        _racePage.AddChild(_name);

        Lbl(_racePage, "Race", 808, 161, 180, 16);
        var races = new ButtonGroup();
        IReadOnlyList<RaceInfo> list = CharacterRules.Races(_draft.Realm);
        for (int i = 0; i < list.Count && i < 6; i++)
        {
            RaceInfo race = list[i];
            Button b = Btn(_racePage, race.Name, i % 2 == 0 ? 795 : 901, 185 + 25 * (i / 2), 102, 22, () =>
            {
                _draft = _draft.WithRace(race.Id) with { Look = CharacterLook.CreatorDefault };
                if (!race.AllowsGender(_draft.Female))
                    _draft = _draft with { Female = race.OnlyFemale == true };
                RaceChanged();
            });
            b.ToggleMode = true;
            b.ButtonGroup = races;
            b.SetMeta("race", race.Id);
            _raceButtons.Add(b);
        }

        Lbl(_racePage, "Gender", 808, 283, 180, 16);
        var genders = new ButtonGroup();
        _male = Btn(_racePage, "Male", 795, 307, 102, 22, () => GenderChanged(false));
        _female = Btn(_racePage, "Female", 901, 307, 102, 22, () => GenderChanged(true));
        foreach (Button b in new[] { _male, _female })
            (b.ToggleMode, b.ButtonGroup) = (true, genders);

        Lbl(_racePage, "Class", 808, 352, 180, 16);
        _classes = new Tree { Position = new Vector2(790, 372), Size = new Vector2(216, 280), HideRoot = true };
        _classes.ItemSelected += ClassChosen;
        _racePage.AddChild(_classes);

        Btn(_racePage, "Back", 70, 712, 110, 30, () => Cancelled?.Invoke());
        Btn(_racePage, "Customize", 896, 712, 110, 30, () => ShowStep("look"));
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
        if (CharacterRules.Race(_draft.Race) is not { } race)
            return;
        if (_draft.ClassId != 0 && !CharacterRules.CanBe(_draft.ClassId, _draft.Race, _draft.Female))
            _draft = _draft with { ClassId = 0 };
        foreach (Button b in _raceButtons)
            b.SetPressedNoSignal(b.GetMeta("race").AsInt32() == _draft.Race);
        UpdateGenderButtons();
        _realmTitle.Text = _draft.Realm.ToString();
        _realmText.Text = _realms.Body(_draft.Realm.ToString().ToUpperInvariant()) ?? "";
        GD.Print($"[creation] figure: {_stage.SetFigure(race.Model(_draft.Female), _draft.Look)}");
        BuildClassTree();
        UpdateClassText();
        foreach (Action refresh in _refreshLook)
            refresh();
        _status.Text = "";
    }

    private void UpdateGenderButtons()
    {
        _male.SetPressedNoSignal(!_draft.Female);
        _female.SetPressedNoSignal(_draft.Female);
        RaceInfo? race = CharacterRules.Race(_draft.Race);
        _male.Disabled = race is not null && !race.AllowsGender(false);
        _female.Disabled = race is not null && !race.AllowsGender(true);
    }

    // Base classes over their final classes (C2); a final class the race and gender can't be is greyed and can't be
    // picked. The chosen class's base is highlighted, the path it takes.
    private void BuildClassTree()
    {
        _classes.Clear();
        TreeItem root = _classes.CreateItem();
        foreach (ClassBranch branch in CharacterRules.Tree(_draft.Realm))
        {
            TreeItem b = _classes.CreateItem(root);
            b.SetText(0, branch.Base.DisplayName(_draft.Female));
            b.SetSelectable(0, false);
            b.SetCustomColor(0, new Color(0.95f, 0.8f, 0.45f));
            b.SetMeta("class", branch.Base.Id);
            foreach (ClassInfo final in branch.Finals)
            {
                TreeItem f = _classes.CreateItem(b);
                f.SetText(0, final.DisplayName(_draft.Female));
                f.SetMeta("class", final.Id);
                bool allowed = CharacterRules.CanBe(final.Id, _draft.Race, _draft.Female);
                f.SetSelectable(0, allowed);
                if (!allowed)
                    f.SetCustomColor(0, new Color(0.5f, 0.5f, 0.5f));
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
            if (onPath)
                b.SetCustomBgColor(0, new Color(0.45f, 0.35f, 0.1f, 0.6f));
            else
                b.ClearCustomBgColor(0);
        }
    }

    private void UpdateClassText()
    {
        ClassInfo? chosen = CharacterRules.Class(_draft.ClassId);
        byte baseId = chosen is null ? (byte)0 : chosen.IsBase ? chosen.Id : chosen.BaseId;
        RaceInfo? race = CharacterRules.Race(_draft.Race);
        _classTitle.Text = chosen is null ? "Class" : $"{race?.DisplayName(_draft.Female)} {chosen.DisplayName(_draft.Female)}";
        string text = CreationText.SummaryKey(_draft.Race, baseId) is string key && _summary.Body(key) is string body
            ? body
            : chosen is null ? "Choose a class." : "";
        _classText.Text = text;
        if (_statsClassText is not null)
            _statsClassText.Text = text;
    }

    // --- the look (character_customize.xml) ---

    private void BuildLookPage()
    {
        Backdrop(_lookPage, 750, 75, 266, 580);
        Lbl(_lookPage, "Facial Features", 763, 83, 240, 16);
        Stepper("Face", 123, () => _draft.Look.Face, c => c.Faces,
            (l, v) => l with { FaceType = (byte)(v << 4 | l.FaceType & 0x0F) });
        for (int k = 0; k < 4; k++)
            FaceSlider(k, 163 + 40 * k);
        Stepper("Skin", 320, () => _draft.Look.SkinTone, c => c.Skins,
            (l, v) => l with { EyeColor = (byte)(l.EyeColor & 0xF0 | v) });
        Stepper("Eyes", 358, () => _draft.Look.EyeColour, c => c.Eyes,
            (l, v) => l with { EyeColor = (byte)(v << 4 | l.EyeColor & 0x0F) });
        // Hair styles count from 1 on the wire; 0 is none (shown last, after the race's own styles).
        Stepper("Hair", 403, () => _draft.Look.Hair == 0 ? -1 : _draft.Look.Hair - 1, c => c.HairStyles,
            (l, v) => l with { HairStyle = (byte)((v + 1) << 4 | l.HairStyle & 0x0F), HairColor = 0 }, allowNone: true);
        Stepper("Colour", 440, () => _draft.Look.HairColour,
            c => _draft.Look.Hair is int h and > 0 && h <= c.HairColours.Length ? c.HairColours[h - 1] : 0,
            (l, v) => l with { HairColor = (byte)v });
        SizeStepper(523);
        Lbl(_lookPage, "Drag: turn the character.  Wheel: zoom.", 763, 605, 240, 16);

        Btn(_lookPage, "Back", 76, 712, 110, 30, () => ShowStep("race"));
        Btn(_lookPage, "Stats", 680, 712, 110, 30, () => ShowStep("stats"));
        Btn(_lookPage, "Create", 896, 712, 110, 30, () => _ = Create());
    }

    // One look choice: arrows either side of its value (the XML's left/right arrow buttons around a label).
    private void Stepper(string title, float y, Func<int> get, Func<LookChoices, int> count,
        Func<CharacterLook, int, CharacterLook> set, bool allowNone = false)
    {
        Lbl(_lookPage, title, 763, y + 2, 62, 16);
        Label value = Lbl(_lookPage, "", 850, y + 2, 112, 16);
        value.HorizontalAlignment = HorizontalAlignment.Center;
        void Refresh()
        {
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
            foreach (Action r in _refreshLook)
                r();
        }
        Btn(_lookPage, "<", 826, y, 24, 22, () => Step(-1));
        Btn(_lookPage, ">", 962, y, 24, 22, () => Step(+1));
        _refreshLook.Add(Refresh);
    }

    // A face slider (the race's morphs, 0-8 with 4 neutral; CharacterLook.Slider). Named "Feature N" as the XML's own
    // labels are until the race's names (fig3descriptions "Morphs") are read.
    private void FaceSlider(int k, float y)
    {
        Lbl(_lookPage, $"Feature {k + 1}", 763, y + 2, 62, 16);
        var slider = new HSlider { Position = new Vector2(826, y + 2), Size = new Vector2(160, 16), MinValue = 0, MaxValue = 8, Step = 1, Value = 4 };
        slider.ValueChanged += v =>
        {
            int pos = (int)v;
            CharacterLook l = _draft.Look;
            l = k switch
            {
                0 => l with { EyeSize = (byte)(pos << 4 | l.EyeSize & 0x0F) },
                1 => l with { EyeSize = (byte)(l.EyeSize & 0xF0 | pos) },
                2 => l with { LipSize = (byte)(pos << 4 | l.LipSize & 0x0F) },
                _ => l with { LipSize = (byte)(l.LipSize & 0xF0 | pos) },
            };
            _draft = _draft with { Look = l };
            _stage.SetLook(l);
        };
        _lookPage.AddChild(slider);
        _refreshLook.Add(() => slider.SetValueNoSignal(_draft.Look.Slider(k)));
    }

    private void SizeStepper(float y)
    {
        string[] sizes = ["Short", "Average", "Tall"];
        Lbl(_lookPage, "Size", 763, y + 2, 62, 16);
        Label value = Lbl(_lookPage, "", 850, y + 2, 112, 16);
        value.HorizontalAlignment = HorizontalAlignment.Center;
        void Refresh() => value.Text = sizes[Math.Clamp(_draft.Size - 1, 0, 2)];
        void Step(int by)
        {
            _draft = _draft with { Size = (_draft.Size - 1 + by + 3) % 3 + 1 };
            Refresh();
        }
        Btn(_lookPage, "<", 826, y, 24, 22, () => Step(-1));
        Btn(_lookPage, ">", 962, y, 24, 22, () => Step(+1));
        _refreshLook.Add(Refresh);
    }

    // --- the stats (character_customize_stats.xml) ---

    private void BuildStatsDialog()
    {
        _statsDialog = new PanelContainer { Position = new Vector2(292, 254), Size = new Vector2(440, 260) };
        _statsDialog.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0.06f, 0.05f, 0.04f, 0.92f),
            BorderColor = new Color(0.6f, 0.5f, 0.3f), BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1 });
        _lookPage.AddChild(_statsDialog);
        var d = new Control();
        _statsDialog.AddChild(d);
        Lbl(d, "Class", 20, 10, 200, 16);
        _statsClassText = TextArea(d, 10, 31, 236, 146);
        Lbl(d, "Attributes", 272, 10, 128, 16);
        for (int i = 0; i < 8; i++)
        {
            int stat = i;
            float y = 34 + 20 * i;
            Btn(d, "-", 252, y, 20, 18, () => Spend(stat, -1));
            _statValues[i] = Lbl(d, "", 273, y + 1, 22, 16);
            _statValues[i].HorizontalAlignment = HorizontalAlignment.Center;
            Btn(d, "+", 295, y, 20, 18, () => Spend(stat, +1));
            Lbl(d, StatNames[i], 320, y + 1, 118, 16);
        }
        _points = Lbl(d, "", 273, 198, 22, 16);
        _points.HorizontalAlignment = HorizontalAlignment.Center;
        Lbl(d, "Points Remaining", 300, 198, 130, 16);
        Btn(d, "Reset", 252, 224, 80, 24, () =>
        {
            _draft = _draft with { Stats = CharacterRules.Race(_draft.Race)?.Base };
            RefreshStats();
        });
        Btn(d, "Done", 350, 224, 80, 24, () => ShowStep("look"));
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
            _statValues[i].Text = v[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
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
    /// its own controls: the second race button, the first class the tree allows, the name typed, every point spent
    /// one press at a time on the first stats, then Create. Returns the status line it ends on.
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
        _name.Text = name;
        _name.EmitSignal(LineEdit.SignalName.TextChanged, name);
        ShowStep("stats");
        for (int stat = 0, presses = 0; _draft.PointsLeft > 0 && presses < 200; presses++)
        {
            int before = _draft.PointsLeft;
            Spend(stat, +1);
            if (_draft.PointsLeft == before)
                stat++;   // that stat's next point costs more than is left
        }
        string problems = string.Join(" ", _draft.Problems());
        GD.Print($"[creation] check: {CharacterRules.Race(_draft.Race)?.Name} {(_draft.Female ? "female" : "male")} " +
                 $"{CharacterRules.Class(_draft.ClassId)?.Name}, {_draft.PointsLeft} points left, problems: " +
                 (problems.Length > 0 ? problems : "none"));
        await Create();
        return _status.Text;
    }

    // --- building blocks ---

    private Control Page()
    {
        var page = new Control { Size = new Vector2(CanvasWidth, CanvasHeight), MouseFilter = MouseFilterEnum.Ignore };
        _canvas.AddChild(page);
        return page;
    }

    // A dark panel behind a column, so its text reads over the scene (ours: retail's frames are pregame art).
    private static void Backdrop(Control parent, float x, float y, float w, float h)
    {
        var panel = new Panel { Position = new Vector2(x, y), Size = new Vector2(w, h), MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.55f), CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4, CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4 });
        parent.AddChild(panel);
    }

    private static Label Lbl(Control parent, string text, float x, float y, float w, float h)
    {
        var label = new Label { Text = text, Position = new Vector2(x, y), Size = new Vector2(w, h), MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", 13);
        parent.AddChild(label);
        return label;
    }

    private static Button Btn(Control parent, string text, float x, float y, float w, float h, Action pressed)
    {
        var button = new Button { Text = text, Position = new Vector2(x, y), Size = new Vector2(w, h), ClipText = true };
        button.AddThemeFontSizeOverride("font_size", 13);
        button.Pressed += pressed;
        parent.AddChild(button);
        return button;
    }

    private static RichTextLabel TextArea(Control parent, float x, float y, float w, float h)
    {
        var text = new RichTextLabel { Position = new Vector2(x, y), Size = new Vector2(w, h), ScrollActive = true, FitContent = false };
        text.AddThemeFontSizeOverride("normal_font_size", 12);
        parent.AddChild(text);
        return text;
    }
}
