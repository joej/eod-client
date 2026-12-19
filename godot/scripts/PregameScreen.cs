// SPDX-License-Identifier: GPL-3.0-or-later
//
// The screens before the world, in the install's own pregame layouts (RetailUi, as the creation screen is):
//   - the login dialog (pregame/login.xml): Login, Password, Save, OK, QUIT; ours adds the Server row and a list of
//     saved logins above them, since retail's launcher names the server;
//   - the realm page (realm_selection.xml): the three realm buttons, their names and descriptions (realmdesc.txt);
//   - the character page (character_selection.xml): ten slots with two text lines each, the chosen character standing
//     on the realm's stage behind, Play (Create on an empty slot), Delete with retail's confirm box, Realm, Options, Quit;
//   - retail's message box (ok.xml) for what goes wrong.
// The 1024 x 768 canvas is scaled evenly to the window, the stage filling the rest (as CreationScreen).
// No networking here: CharacterScreen does the work and drives the pages (CharacterScreen.Pregame).
//
// Ours, not retail's: the Server row and saved logins; Quit on the character page logs out to the login dialog (QUIT
// there closes the client); Customize is hidden (nothing to customise yet); the low-population lines stay empty.

using System;
using System.Collections.Generic;
using System.Linq;
using DaocAssets.Library;
using DaocAssets.Ui;
using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class PregameScreen : Control
{
    private const float CanvasWidth = 1024, CanvasHeight = 768;

    private readonly string _library;
    private readonly RetailUi _ui;
    private readonly CreationText _realmText;
    private Control _canvas = null!;
    private SubViewportContainer _stageView = null!;
    private StageView _stage = null!;
    private Realm _stageRealm = Realm.None;
    private Control _loginPage = null!, _realmPage = null!, _characterPage = null!;
    private Control? _modal;
    private Label _status = null!;

    // The login dialog.
    public LineEdit Server { get; private set; } = new();
    public LineEdit Account { get; private set; } = new();
    public LineEdit Password { get; private set; } = new();
    public CheckBox Save { get; private set; } = new();
    private PopupMenu _saved = null!;
    private Button? _savedArrow;              // the Login field's drop-down arrow: the saved logins

    // The character page.
    private readonly Button?[] _slots = new Button?[10];
    private readonly Button?[] _topText = new Button?[10];
    private readonly Button?[] _bottomText = new Button?[10];
    private readonly List<Button> _playButtons = [];
    private readonly List<Button> _deleteButtons = [];
    private Label? _pageTitle;
    private IReadOnlyList<CharacterSummary> _characters = [];
    private int _selectedSlot = -1;

    public event Action? LoginPressed;
    public event Action? QuitPressed;            // QUIT on the login dialog: close the client
    public event Action? LogoutPressed;          // Quit on the character page (ours: back to the login dialog)
    public event Action? OptionsPressed;
    public event Action<int>? SavedLoginPicked;  // index into the list given to SetSavedLogins
    public event Action? RemoveSavedLogin;
    public event Action<Realm>? RealmPicked;
    public event Action<int>? PlayPressed;       // slot 0-9
    public event Action? CreatePressed;
    public event Action<int>? DeletePressed;     // slot 0-9, after the confirm box

    public PregameScreen(string library)
    {
        _library = library;
        string pregame = System.IO.Path.Combine(library, "pregame");
        _ui = new RetailUi(System.IO.Path.Combine(pregame, "ui"));
        _realmText = CreationText.Load(System.IO.Path.Combine(pregame, "realmdesc.txt"), titled: false);
    }

    /// <summary>Whether the install's pregame layouts are in the library (make pregame).</summary>
    public static bool Available(string library)
    {
        var ui = new RetailUi(System.IO.Path.Combine(library, "pregame", "ui"));
        return ui.Ready && ui.Window("login") is not null && ui.Window("realm_selection") is not null
               && ui.Window("character_selection") is not null;
    }

    public Realm ListedRealm { get; private set; } = Realm.None;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        var black = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
        black.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(black);

        _stageView = new SubViewportContainer { Stretch = true };
        _stageView.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_stageView);
        var viewport = new SubViewport { OwnWorld3D = true, HandleInputLocally = true, Msaa3D = Viewport.Msaa.Msaa4X };
        _stageView.AddChild(viewport);
        _stage = new StageView();
        viewport.AddChild(_stage);
        _stage.AddLighting();

        _canvas = new Control { Size = new Vector2(CanvasWidth, CanvasHeight), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_canvas);
        _loginPage = Page();
        _realmPage = Page();
        _characterPage = Page();
        BuildLogin();
        BuildRealmPage();
        BuildCharacterPage();
        _status = new Label
        {
            Position = new Vector2(112, 630), Size = new Vector2(800, 22), HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _status.AddThemeFontSizeOverride("font_size", 15);
        _status.AddThemeColorOverride("font_color", Color.Color8(255, 200, 69));
        _status.AddThemeColorOverride("font_outline_color", Colors.Black);
        _status.AddThemeConstantOverride("outline_size", 4);
        _canvas.AddChild(_status);
        ShowLogin(Realm.Albion);
    }

    public override void _Process(double delta)
    {
        Vector2 size = GetViewportRect().Size;
        float k = Mathf.Min(size.X / CanvasWidth, size.Y / CanvasHeight);
        _canvas.Scale = new Vector2(k, k);
        _canvas.Position = (size - new Vector2(CanvasWidth, CanvasHeight) * k) / 2;
    }

    public string Status
    {
        get => _status.Text;
        set => _status.Text = value;
    }

    // --- pages ---

    /// <summary>The login dialog over the realm's stage (the last realm played, else Albion).</summary>
    public void ShowLogin(Realm backdrop)
    {
        CloseModal();
        ShowStage(backdrop == Realm.None ? Realm.Albion : backdrop);
        _stage.ClearFigure();
        _stageView.Visible = true;
        (_loginPage.Visible, _realmPage.Visible, _characterPage.Visible) = (true, false, false);
        CallDeferred(MethodName.FocusLogin);
    }

    private void FocusLogin() => (Account.Text.Length == 0 ? Account : Password).GrabFocus();

    public void ShowRealms()
    {
        CloseModal();
        _stageView.Visible = false;   // the realm page is a full picture
        (_loginPage.Visible, _realmPage.Visible, _characterPage.Visible) = (false, true, false);
        _status.Text = "";
    }

    /// <summary>The character page for a realm's list; selects <paramref name="select"/> (a slot), else the first
    /// character, else the first empty slot.</summary>
    public void ShowCharacters(CharacterOverview overview, Realm realm, int select = -1)
    {
        CloseModal();
        ListedRealm = realm;
        _characters = overview.Characters;
        ShowStage(realm);
        _stageView.Visible = true;
        (_loginPage.Visible, _realmPage.Visible, _characterPage.Visible) = (false, false, true);
        if (_pageTitle is not null)
            _pageTitle.Text = $"Select Character: {realm}";
        for (int slot = 0; slot < 10; slot++)
        {
            CharacterSummary? c = _characters.FirstOrDefault(x => x.Slot == slot);
            if (_topText[slot] is { } top)
                top.Text = c?.Name ?? "Empty Slot";
            if (_bottomText[slot] is { } bottom)
                bottom.Text = c is null ? "" : $"Level {c.Level} {c.RaceName} {c.ClassName}";
        }
        if (select < 0 || select > 9)
            select = _characters.Count > 0 ? _characters.OrderBy(c => c.Slot).First().Slot : CharacterDraftFreeSlot();
        SelectSlot(select);
    }

    private int CharacterDraftFreeSlot()
    {
        for (int slot = 0; slot < 10; slot++)
            if (_characters.All(c => c.Slot != slot))
                return slot;
        return 0;
    }

    /// <summary>The slot chosen on the character page (0-9), or -1.</summary>
    public int SelectedSlot => _selectedSlot;

    private void SelectSlot(int slot)
    {
        _selectedSlot = slot;
        if (_slots[slot] is { } radio)
            radio.ButtonPressed = true;
        CharacterSummary? c = _characters.FirstOrDefault(x => x.Slot == slot);
        foreach (Button play in _playButtons)
            play.TooltipText = c is null ? "Create" : "Play";
        foreach (Button play in _playButtons.Where(b => b.Text.Length > 0))
            play.Text = c is null ? "Create" : "Play";
        foreach (Button delete in _deleteButtons)
            delete.Disabled = c is null;
        if (c is null)
            _stage.ClearFigure();
        else
            Log.Print($"[pregame] {c.Name}: {_stage.SetFigure(PlayerModel.Id(c.Model), c.Look, c.Worn)}");
    }

    private void ShowStage(Realm realm)
    {
        if (realm == _stageRealm)
            return;
        _stageRealm = realm;
        if (StageView.LoadStages(_library).For(realm.ToString().ToLowerInvariant()).FirstOrDefault() is Stage stage)
            Log.Print($"[pregame] {_stage.Show(stage, _library)}");
        else
            GD.PrintErr($"[pregame] no stage for {realm} (make pregame)");
        _stage.UseCamera("full");
    }

    // --- the login dialog ---

    private void BuildLogin()
    {
        UiWindow layout = _ui.Window("login")!;
        // Ours: retail's dialog (320 x 146) taller and wider for the Server row; its rows keep their order and look.
        const float w = 420, h = 220;
        var dialog = new Control { Position = new Vector2((CanvasWidth - w) / 2, 300), Size = new Vector2(w, h) };
        _loginPage.AddChild(dialog);
        UiControl? frame = layout.Controls.FirstOrDefault(c => c.Kind == "FullResizeImageDef");
        UiControl? edit = layout.ById("1003");
        UiControl? label = layout.Controls.FirstOrDefault(c => c.Kind == "LabelDef");
        UiControl? button = layout.ById("1001");
        UiControl? check = layout.ById("1005") is { Kind: "CheckBoxDef" } cb ? cb
            : layout.Controls.FirstOrDefault(c => c.Kind == "CheckBoxDef");
        if (frame is null || edit is null || label is null || button is null || check is null)
            return;
        var controls = new List<UiControl>
        {
            frame with { Width = (int)w, Height = (int)h },
            label with { Id = "server_label", X = 14, Y = 20, Width = 96, Values = WithData(label, "Server:") },
            edit with { Id = "server", X = 116, Y = 16, Width = 196, Height = 30 },
            label with { Id = "login_label", X = 14, Y = 60, Width = 96, Values = WithData(label, "Login:") },
            edit with { Id = "account", X = 116, Y = 56, Width = 196, Height = 30 },
            label with { Id = "password_label", X = 14, Y = 100, Width = 96, Values = WithData(label, "Password:") },
            edit with { Id = "password", X = 116, Y = 96, Width = 196, Height = 30 },
            check with { Id = "save", X = 116, Y = 138, Label = Keychain.Available ? "Save password" : "Save (macOS only)" },
            button with { Id = "ok", Label = "OK", X = 116, Y = 176 },
            button with { Id = "quit", Label = "QUIT", X = 248, Y = 176 },
        };
        var built = _ui.Build(new UiWindow { Name = "login", Width = (int)w, Height = (int)h, Controls = controls }, dialog);
        Server = built.Get<LineEdit>("server") ?? Server;
        Account = built.Get<LineEdit>("account") ?? Account;
        Password = built.Get<LineEdit>("password") ?? Password;
        Save = built.Get<CheckBox>("save") ?? Save;
        Save.Disabled = !Keychain.Available;
        Server.PlaceholderText = "host:port";
        Account.MaxLength = Password.MaxLength = 32;
        Password.Secret = true;
        // Ours: the text boxes get a dark field with an edge, so it's plain where to type (retail's have none).
        foreach (LineEdit field in new[] { Server, Account, Password })
        {
            var box = new StyleBoxFlat
            {
                BgColor = new Color(0, 0, 0, 0.55f), BorderColor = Color.Color8(120, 100, 60),
                ContentMarginLeft = 6, ContentMarginRight = 6,
            };
            box.SetBorderWidthAll(1);
            var focus = (StyleBoxFlat)box.Duplicate();
            focus.BorderColor = Color.Color8(255, 192, 0);
            field.AddThemeStyleboxOverride("normal", box);
            field.AddThemeStyleboxOverride("focus", focus);
            field.AddThemeColorOverride("font_color", Colors.White);
            field.AddThemeColorOverride("caret_color", Colors.White);
        }
        Server.TextSubmitted += _ => Account.GrabFocus();
        Account.TextSubmitted += _ => Password.GrabFocus();
        Password.TextSubmitted += _ => LoginPressed?.Invoke();
        if (built.Get<Button>("ok") is { } ok)
            ok.Pressed += () => LoginPressed?.Invoke();
        if (built.Get<Button>("quit") is { } quit)
            quit.Pressed += () => QuitPressed?.Invoke();
        _saved = new PopupMenu();
        _saved.IndexPressed += index =>
        {
            if (index < _saved.ItemCount - 1)
                SavedLoginPicked?.Invoke((int)index);
            else
                RemoveSavedLogin?.Invoke();
        };
        AddChild(_saved);
        // The saved logins open from an arrow at the right end of the Login field, where people look for remembered
        // accounts (owner 2026-12-18: a "Saved" button read as a save action). The arrow is the drop-down arrow of
        // Godot's own theme, so no font needs the glyph; the field's text stops short of it.
        if (Account.GetThemeStylebox("normal") is StyleBoxFlat accountBox)
            accountBox.ContentMarginRight = 28;
        if (Account.GetThemeStylebox("focus") is StyleBoxFlat accountFocus)
            accountFocus.ContentMarginRight = 28;
        _savedArrow = new Button
        {
            Flat = true, FocusMode = FocusModeEnum.None, TooltipText = "Saved logins",
            Icon = GetThemeIcon("arrow", "OptionButton"), IconAlignment = HorizontalAlignment.Center,
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        Account.AddChild(_savedArrow);
        _savedArrow.SetAnchorsAndOffsetsPreset(LayoutPreset.RightWide);
        _savedArrow.OffsetLeft = -26;
        _savedArrow.Pressed += () =>
        {
            Vector2 scale = Account.GetGlobalTransformWithCanvas().Scale;
            Vector2 at = Account.GetScreenPosition() + new Vector2(0, Account.Size.Y * scale.Y);
            _saved.Popup(new Rect2I((Vector2I)at, new Vector2I((int)(Account.Size.X * scale.X), 0)));
        };
    }

    private static IReadOnlyDictionary<string, string> WithData(UiControl c, string data) =>
        new Dictionary<string, string>(c.Values) { ["Data"] = data, ["Alignment.CenterHorizontally"] = "false" };

    /// <summary>The saved logins for the Login field's list ("account@host:port"), the last entry removing the one shown.
    /// With none saved, the field shows no arrow.</summary>
    public void SetSavedLogins(IEnumerable<string> names)
    {
        _saved.Clear();
        foreach (string n in names)
            _saved.AddItem(n);
        if (_savedArrow is not null)
            _savedArrow.Visible = _saved.ItemCount > 0;
        _saved.AddSeparator();
        _saved.AddItem("Forget this login");
    }

    // --- the realm page ---

    private void BuildRealmPage()
    {
        RetailWindow w = _ui.Build(_ui.Window("realm_selection")!, _realmPage);
        (string Button, string Name, string Column, string Bonus, string Text, Realm Realm)[] realms =
        [
            ("1001", "1008", "1014", "1020", "1011", Realm.Albion),
            ("1002", "1009", "1015", "1021", "1012", Realm.Midgard),
            ("1003", "1010", "1016", "1022", "1013", Realm.Hibernia),
        ];
        foreach (var r in realms)
        {
            foreach (string id in new[] { r.Button, r.Name, r.Column })
                if (w.Get<Button>(id) is { } b)
                {
                    Realm realm = r.Realm;
                    b.Pressed += () => RealmPicked?.Invoke(realm);
                }
            if (w.Get<Button>(r.Bonus) is { } bonus)
                bonus.Visible = false;
            if (w.Get<RichTextLabel>(r.Text) is { } text)
            {
                text.Text = _realmText.Body(r.Realm.ToString().ToUpperInvariant()) ?? "";
                text.MouseFilter = MouseFilterEnum.Ignore;   // a click on the text picks the realm too
            }
        }
        // The invisible columns lie under the buttons in file order; keep the visible buttons on top.
        foreach (var r in realms)
            if (w.Get<Button>(r.Column) is { } column)
                _realmPage.MoveChild(column, 1);
        foreach (string id in new[] { "1004", "1007" })
            if (w.Get<Button>(id) is { } quit)
                quit.Pressed += () => QuitPressed?.Invoke();
    }

    // --- the character page ---

    private void BuildCharacterPage()
    {
        RetailWindow w = _ui.Build(_ui.Window("character_selection")!, _characterPage);
        var group = new ButtonGroup();
        for (int slot = 0; slot < 10; slot++)
        {
            int s = slot;
            _slots[slot] = w.Get<Button>((1030 + slot).ToString());
            _topText[slot] = w.Get<Button>((1050 + slot).ToString());
            _bottomText[slot] = w.Get<Button>((1070 + slot).ToString());
            if (_slots[slot] is { } radio)
            {
                (radio.ToggleMode, radio.ButtonGroup, radio.Text, radio.TooltipText) = (true, group, "", "");
                radio.Pressed += () => SelectSlot(s);
            }
            foreach (Button? text in new[] { _topText[slot], _bottomText[slot] })
                if (text is not null)
                {
                    text.Pressed += () => SelectSlot(s);
                    // A double click on a slot plays it (or creates in it), as the Play button.
                    text.GuiInput += e =>
                    {
                        if (e is InputEventMouseButton { DoubleClick: true, ButtonIndex: MouseButton.Left })
                            Play();
                    };
                }
            if (_bottomText[slot] is { } bottom)
                bottom.AddThemeColorOverride("font_color", Color.Color8(160, 160, 160));
        }
        foreach (string id in new[] { "1090", "1091" })
            if (w.Get<Button>(id) is { } play)
            {
                play.Pressed += Play;
                _playButtons.Add(play);
            }
        foreach (string id in new[] { "1094", "1095" })
            if (w.Get<Button>(id) is { } delete)
            {
                delete.Pressed += ConfirmDelete;
                _deleteButtons.Add(delete);
            }
        foreach (string id in new[] { "1100", "1101" })   // Customize: nothing to customise yet (ours)
            if (w.Get<Button>(id) is { } customize)
                customize.Visible = false;
        foreach (string id in new[] { "1096", "1097" })
            if (w.Get<Button>(id) is { } quit)
                quit.Pressed += () => LogoutPressed?.Invoke();
        foreach (string id in new[] { "1098", "1099" })
            if (w.Get<Button>(id) is { } realm)
                realm.Pressed += ShowRealms;
        foreach (string id in new[] { "1092", "1093" })
            if (w.Get<Button>(id) is { } options)
                options.Pressed += () => OptionsPressed?.Invoke();
        _pageTitle = w.Nodes.Select(n => n.Node).OfType<Label>().FirstOrDefault(l => l.Text == "Select Character");
    }

    private void Play()
    {
        if (_selectedSlot < 0)
            return;
        if (_characters.Any(c => c.Slot == _selectedSlot))
            PlayPressed?.Invoke(_selectedSlot);
        else
            CreatePressed?.Invoke();
    }

    private void ConfirmDelete()
    {
        if (_characters.FirstOrDefault(c => c.Slot == _selectedSlot) is not { } c || _ui.Window("delete_confirm") is not { } layout)
            return;
        int slot = c.Slot;
        RetailWindow w = Modal(layout);
        if (w.ByAdapter<Label>("delete_1_text") is { } l1)
            l1.Text = "Are you sure you want to delete";
        if (w.ByAdapter<Label>("delete_2_text") is { } l2)
            l2.Text = $"{c.Name}?";
        if (w.ByAdapter<Label>("delete_3_text") is { } l3)
            l3.Text = "Press Delete to complete.";
        if (w.Get<Button>("1003") is { } yes)
            yes.Pressed += () =>
            {
                CloseModal();
                DeletePressed?.Invoke(slot);
            };
        if (w.Get<Button>("1004") is { } no)
            no.Pressed += CloseModal;
    }

    /// <summary>Retail's message box (ok.xml) with <paramref name="text"/>.</summary>
    public void Message(string text)
    {
        if (_ui.Window("ok") is not { } layout)
        {
            _status.Text = text;
            return;
        }
        RetailWindow w = Modal(layout);
        if (w.ByAdapter<RichTextLabel>("ok_text") is { } body)
        {
            body.Text = text;
            body.MouseFilter = MouseFilterEnum.Ignore;
        }
        if (w.Get<Button>("1003") is { } ok)
            ok.Pressed += CloseModal;
    }

    // A dialog centred on the canvas over a see-through blocker that takes the clicks around it.
    private RetailWindow Modal(UiWindow layout)
    {
        CloseModal();
        var blocker = new Control { Size = new Vector2(CanvasWidth, CanvasHeight), MouseFilter = MouseFilterEnum.Stop };
        _canvas.AddChild(blocker);
        float w = Math.Max(layout.Width, layout.Controls.Max(c => c.X + (c.Width ?? 0)));
        var dialog = new Control
        {
            Position = new Vector2((CanvasWidth - w) / 2, (CanvasHeight - layout.Height) / 2), Size = new Vector2(w, layout.Height),
        };
        blocker.AddChild(dialog);
        _modal = blocker;
        return _ui.Build(layout, dialog);
    }

    private void CloseModal()
    {
        _modal?.QueueFree();
        _modal = null;
    }

    /// <summary>What the pages are missing (--pregame-check): every control the code drives, and each layout's controls
    /// RetailUi couldn't build.</summary>
    public List<string> Check()
    {
        var gaps = new List<string>();
        if (!Server.IsInsideTree() || !Account.IsInsideTree() || !Password.IsInsideTree() || !Save.IsInsideTree())
            gaps.Add("login: a text box or the Save box wasn't built");
        for (int slot = 0; slot < 10; slot++)
            if (_slots[slot] is null || _topText[slot] is null || _bottomText[slot] is null)
                gaps.Add($"character page: slot {slot + 1} incomplete");
        if (_playButtons.Count != 2 || _deleteButtons.Count != 2)
            gaps.Add($"character page: {_playButtons.Count} Play and {_deleteButtons.Count} Delete controls (2 each)");
        if (_pageTitle is null)
            gaps.Add("character page: no Select Character label");
        foreach (string name in new[] { "realm_selection", "character_selection", "login", "delete_confirm", "ok" })
            if (_ui.Window(name) is { } layout)
            {
                var probe = new Control();
                RetailWindow w = _ui.Build(layout, probe);
                foreach (UiControl c in w.Skipped)
                    gaps.Add($"{name}: {c.Kind} {c.Id} ({c.Template}) not built");
                Log.Print($"[pregame] {name}: {w.Nodes.Count()} controls built, {w.Skipped.Count} skipped");
                probe.Free();
            }
            else
                gaps.Add($"{name}.xml missing");
        foreach (Realm realm in new[] { Realm.Albion, Realm.Midgard, Realm.Hibernia })
            if (_realmText.Body(realm.ToString().ToUpperInvariant()) is null)
                gaps.Add($"realm page: no description for {realm}");
        return gaps;
    }

    private Control Page()
    {
        var page = new Control { Size = new Vector2(CanvasWidth, CanvasHeight), MouseFilter = MouseFilterEnum.Ignore };
        _canvas.AddChild(page);
        return page;
    }
}
