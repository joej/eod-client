// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the summary and target windows (roadmap M9; docs/ui-windows.md). Laid out as retail's skin lays
// out new_summary_window (160 x 90) and float_target_window (150 x 70): the same controls at the same
// positions, in skin pixels scaled by the UI scale (ClientSettings.UiScale; retail's ui_scale). Drawn in our
// own plain style until the skin loader draws retail's art. Both can be dragged by their top edge; where they
// were left is remembered.
//
// Summary: your name, level and realm rank; your health (red), endurance (green) and power (yellow) with their
// percentages (the power bar always, empty for a class without power); your target's name in its con colour and its health. Target: the target's name and health, and
// FACE, FOLLOW, STICK, INVITE, ASSIST, ATTACK. Retail's /face, /follow and /stick are the client's own (the
// server has no such commands): face turns you toward the target; follow runs after it, stopping about 5 m
// away; stick keeps you within about 2 m and facing it. A movement key ends follow and stick. Invite and assist
// are server commands; attack toggles attack mode.

using DaocProtocol.Packets;
using DaocProtocol.World;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private HudWindow _summary = null!, _targetWindow = null!;
    private Button? _inviteButton, _assistButton;

    /// <summary>
    /// Gives a game-window control its size in pixels, now and again when it enters the scene. Set before its font override
    /// (or outside the scene), Godot holds a control to the default theme's larger minimum and never shrinks it: buttons
    /// overlapped and labels sat 20 skin pixels high where 11 were asked (tools/uicheck.py, 2026-11-11).
    /// </summary>
    internal static T FixSize<T>(T c, Vector2 size) where T : Control
    {
        c.Size = size;
        c.Ready += () => c.Size = size;
        return c;
    }

    private static void Dim(Button? b, bool off)
    {
        if (b is not null && b.Disabled != off)
            b.Disabled = off;
    }
    private HudBar _hpBar = null!, _endBar = null!, _powerBar = null!, _targetBar = null!, _floatTargetBar = null!;
    private Label _summaryTitle = null!, _summaryLevel = null!, _summaryTarget = null!, _floatTargetName = null!;
    private ushort _follow;          // follow or stick: the object followed (0: none)
    private float _followMetres;     // how close to keep

    /// <summary>The UI scale in use: the player's, else the screen's (see ClientSettings.UiScale).</summary>
    internal static float UiScale
    {
        get
        {
            float s = ClientSettings.UiScale;
            // --ui-scale X (the UI check runs each window at several sizes) overrides the setting.
            string[] args = OS.GetCmdlineUserArgs();
            int at = System.Array.IndexOf(args, "--ui-scale");
            if (at >= 0 && at + 1 < args.Length && float.TryParse(args[at + 1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float forced))
                s = forced;
            if (s <= 0)
            {
                // Not set: retail's default, 1.0 (ui_scale 1000; no reference resolution, so windows keep their pixel size
                // and look smaller on a bigger screen; daoc-re RE/63), times the screen's density (2 on a Retina display,
                // whose sizes are in points). We used to scale as if for a 720-line screen (1.5 at 1080p), which made every
                // window and its text half again retail's size (the owner's side-by-side, 2026-11-11).
                if (DisplayServer.GetName() == "headless")
                    return 1;
                s = DisplayServer.ScreenGetScale(DisplayServer.WindowGetCurrentScreen());
            }
            return Mathf.Clamp(s, 0.5f, 4f);
        }
    }

    private void BuildHud(CanvasLayer overlay)
    {
        float s = UiScale;
        // Defaults (until dragged) follow the window's size: the summary on the left edge below the dev panels and above
        // quickbar 3,
        // the target window centred low, where retail's default.ini puts FloatTarget (y 547 at 1024 x 768: 221 skin
        // pixels above the bottom, clear of the quickbars).
        _builtClassicSummary = ClientSettings.ClassicSummary;
        if (_builtClassicSummary)
            BuildClassicSummary(s);
        else
        {
            _summary = new HudWindow("summary", new Vector2(160, 90), s, screen => new Vector2(0, screen.Y * 0.29f));
            _summaryTitle = _summary.Label(new Vector2(11, 2), new Vector2(138, 14), 11, centred: true);
            _summaryLevel = _summary.Label(new Vector2(8, 16), new Vector2(144, 12), 9);
            _hpBar = _summary.Bar(new Vector2(26, 31), 125, new Color(0.85f, 0.15f, 0.12f), new Vector2(3, 28));
            _endBar = _summary.Bar(new Vector2(26, 42), 125, new Color(0.2f, 0.75f, 0.25f), new Vector2(3, 39));
            _powerBar = _summary.Bar(new Vector2(26, 52), 125, new Color(0.9f, 0.8f, 0.2f), new Vector2(3, 50));
            _summaryTarget = _summary.Label(new Vector2(5, 61), new Vector2(150, 14), 11, centred: true);
            _targetBar = _summary.Bar(new Vector2(26, 77), 125, new Color(0.85f, 0.15f, 0.12f), new Vector2(3, 75));
            (_summaryXp, _summaryXpFine) = (null, null);
        }
        overlay.AddChild(_summary);

        _targetWindow = new HudWindow("target", new Vector2(150, 70), s,
            screen => new Vector2(screen.X / 2 - 75, screen.Y - 221));
        _floatTargetName = _targetWindow.Label(new Vector2(15, 2), new Vector2(120, 13), 11, centred: true);
        _floatTargetBar = _targetWindow.Bar(new Vector2(28, 17), 115, new Color(0.85f, 0.15f, 0.12f), new Vector2(1, 14));
        _targetWindow.Button("FACE", new Vector2(4, 30), 44, FaceTarget);
        _targetWindow.Button("FOLLOW", new Vector2(50, 30), 48, () => Follow(5f));
        _targetWindow.Button("STICK", new Vector2(102, 30), 43, () => Follow(2f));
        _inviteButton = _targetWindow.Button("INVITE", new Vector2(4, 50), 44, () => TargetCommand("/invite"));
        _assistButton = _targetWindow.Button("ASSIST", new Vector2(50, 50), 48, () => TargetCommand("/assist"));
        _targetWindow.Button("ATTACK", new Vector2(102, 50), 43, () => _ = SendAttack(!_attacking));
        overlay.AddChild(_targetWindow);
        // Offline (no server: the fixed camera views) there's nothing to show, and they would hide the world.
        _summary.Visible = _session is not null;
    }

    // Each frame: the windows show what the client holds.
    private void UpdateHud()
    {
        if (_summary is null)
            return;
        _summaryTitle.Text = _info?.Name ?? "";
        _summaryLevel.Text = _info is PlayerInfo i ? $"Level {i.Level}    RR {i.RealmRank}" : "";
        if (_vitals is StatusUpdate v)
        {
            _hpBar.Set(v.HealthPercent);
            _endBar.Set(v.EndurancePercent);
            // Always drawn, as retail's: a class without power shows it empty (0), not missing.
            _powerBar.Set(v.MaxMana > 0 ? v.ManaPercent : 0);
        }
        if (_summaryXp is not null)
        {
            _summaryXp.Full = _points?.Bubbles ?? 0;
            _summaryXpFine!.Set(_points?.BubbleProgress ?? 0);
        }
        bool has = _target != 0 && _entities.TryGetValue(_target, out _);
        Entity? t = has ? _entities[_target] : null;
        bool self = _target != 0 && _target == SelfId;   // Target Friend or our own group key: we aren't an entity
        string name = self ? PlayerName : t is null ? "" : t.Name.Length > 0 ? t.Name : $"#{_target}";
        _summaryTarget.Text = name;
        _floatTargetName.Text = name;
        if (t is not null)
        {
            // The windows' own palette (icons-con-combat "Window text"): a creature that cons in its window con colour,
            // anything else (players, friendly NPCs) white.
            bool cons = !t.IsPlayer && !(t.Realm != 0 && (t.Realm == (int)PlayerRealm || PlayerRealm == Realm.None));
            Color text = cons ? WindowConColour(ConColors.Of(PlayerLevel, t.Level)) : Colors.White;
            _summaryTarget.AddThemeColorOverride("font_color", text);
            _floatTargetName.AddThemeColorOverride("font_color", text);
        }
        else if (self)
        {
            // Yourself: your own level cons yellow (the con rule applied to yourself; the note infers the trigger).
            Color text = WindowConColour(ConColors.Of(PlayerLevel, PlayerLevel));
            _summaryTarget.AddThemeColorOverride("font_color", text);
            _floatTargetName.AddThemeColorOverride("font_color", text);
        }
        int health = self ? (_session?.IsDead == true ? 0 : _session?.HealthPercent ?? -1) : t?.Dead == true ? 0 : t?.Health ?? -1;
        _targetBar.Set(health);
        _floatTargetBar.Set(health);
        // Retail's buttons are always live (float_target_window.xml has no rules); ours dim where the server would refuse:
        // INVITE only a player of your realm; ASSIST anyone of your realm, players and friendly NPCs (a guard: its target),
        // not monsters or enemies (OpenDAoC's /assist: "We cannot assist npc's or players of an enemy realm").
        bool ours = t is not null && t.Realm != 0 && (PlayerRealm == Realm.None || t.Realm == (int)PlayerRealm);
        Dim(_inviteButton, !(ours && t!.IsPlayer));
        Dim(_assistButton, !ours);
        // Retail keeps the target window open, empty without a target; we hide it then (less clutter).
        _targetWindow.Visible = (t is not null || self) && _session is not null && _showTargetWindow;
    }

    // /face (targeting note): keep facing the target, refused beyond 2999 units, stopped beyond 3000, with retail's messages
    // ("too far away to face" at the start is ours, after the follow and stick wording).
    private ushort _face;

    private void FaceTarget()
    {
        var tone = new Color(1f, 1f, 1f);
        if (_target == 0 || !_entities.TryGetValue(_target, out Entity? e))
        {
            _face = 0;
            AppendChat("You are no longer auto-following your target.", tone);
            return;
        }
        if (e.Node.Position.DistanceTo(_body.Position) > 2999 * RegionMetresPerUnit)
        {
            AppendChat($"{e.Name} is too far away to face!", tone);
            return;
        }
        _face = _target;
        AppendChat($"You auto-face {e.Name}.", tone);
        FaceStep();
    }

    // Each physics frame with the follow step: turn to the faced entity, stop when it is gone or beyond 3000 units.
    private void FaceStep()
    {
        if (_face == 0)
            return;
        if (!_entities.TryGetValue(_face, out Entity? e) || e.Dead)
        {
            _face = 0;
            return;
        }
        if (e.Node.Position.DistanceTo(_body.Position) > 3000 * RegionMetresPerUnit)
        {
            AppendChat($"{e.Name} is too far away to keep facing!", new Color(1f, 1f, 1f));
            _face = 0;
            return;
        }
        Vector3 d = e.Node.Position - _body.Position;
        if (d.LengthSquared() > 0.01f)
            _bodyYaw = Mathf.Atan2(-d.X, -d.Z);   // the body faces its -Z
    }

    // Retail's /follow and /stick (targeting note): refused if the target is farther than 767 units, stopped beyond 3072
    // (follow) or 1200 (stick), with its messages.
    private float _followStopUnits;

    private void Follow(float metres)
    {
        var tone = new Color(1f, 1f, 1f);
        if (_target == 0 || !_entities.TryGetValue(_target, out Entity? e))
        {
            (_follow, _autoRun) = (0, false);
            AppendChat("You are no longer auto-following your target.", tone);
            return;
        }
        bool stick = metres <= 3;
        if (e.Node.Position.DistanceTo(_body.Position) > 767 * RegionMetresPerUnit)
        {
            AppendChat($"{e.Name} is too far away to {(stick ? "stick to" : "follow")}!", tone);
            return;
        }
        (_follow, _followMetres, _followStopUnits) = (_target, metres, stick ? 1200 : 3072);
        AppendChat(stick ? $"You auto-stick {e.Name}." : $"You auto-follow {e.Name}.", tone);
    }

    // Called with the walk-to code each physics frame: run after the followed entity, stop when close.
    private void FollowStep()
    {
        if (_follow == 0)
            return;
        if (!_entities.TryGetValue(_follow, out Entity? e) || e.Dead)
        {
            (_follow, _autoRun) = (0, false);
            return;
        }
        if (e.Node.Position.DistanceTo(_body.Position) > _followStopUnits * RegionMetresPerUnit)
        {
            AppendChat($"{e.Name} is too far away to keep {(_followMetres <= 3 ? "sticking" : "following")}!", new Color(1f, 1f, 1f));
            (_follow, _autoRun) = (0, false);
            return;
        }
        Vector3 d = e.Node.Position - _body.Position;
        d.Y = 0;
        if (d.LengthSquared() > 0.01f)
            _bodyYaw = Mathf.Atan2(-d.X, -d.Z);
        _autoRun = d.Length() > _followMetres;
    }

    private void TargetCommand(string command)
    {
        if (_session is null || _target == 0)
            return;
        _ = _session.SendCommandAsync(command);
    }

    // A small game window: a panel of skin-pixel size × scale, draggable by its top 14 skin pixels.
    private sealed partial class HudWindow : Panel
    {
        private readonly string _key;
        private readonly float _scale;
        private readonly System.Func<Vector2, Vector2> _defaultAt;   // screen size → top-left, in skin pixels
        private Vector2? _home;                                      // where the player put it (skin pixels), or null: the default;
                                                                     // a negative coordinate counts from the right or bottom edge
        public bool DragAnywhere;                                    // dragged by any free spot, not just the top edge
        private readonly StyleBoxFlat _style;
        private string _alphaKey;                                    // whose opacity: the window's, or (chat) its front tab's
        private float _defaultAlpha;
        public System.Action<int>? Wheel;                            // the mouse wheel over it: -1 up, +1 down
        private float _panNotches;                                   // a trackpad scroll's part notches, kept until whole
        private Vector2? _dragFrom;

        public string Key => _key;
        public float SkinScale => _scale;

        public HudWindow(string key, Vector2 skinSize, float scale, System.Func<Vector2, Vector2> defaultAt)
        {
            (_key, _scale, _defaultAt) = (key, scale, defaultAt);
            Size = skinSize * scale;
            MouseFilter = MouseFilterEnum.Stop;
            _style = new StyleBoxFlat
            {
                BgColor = new Color(0.06f, 0.07f, 0.09f, 0.68f), BorderColor = new Color(0.55f, 0.85f, 1f, 0.35f),
                BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
                CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3, CornerRadiusBottomLeft = 3, CornerRadiusBottomRight = 3,
            };
            AddThemeStyleboxOverride("panel", _style);
            (_alphaKey, _defaultAlpha) = (key, key == "clock" ? 0.38f : 0.68f);   // retail's default.ini
            ApplyAlpha();
            _home = ClientSettings.WindowPosition(key);
            Ready += () =>
            {
                Place();
                GetViewport().SizeChanged += Place;
            };
        }

        // Where the player put it, else its default, recomputed whenever the game window changes size; kept on screen. The
        // clamp never changes the home: the world first opens in the small login window, and clamping a remembered place to
        // that lost it once the window grew (owner, 2026-11-10: "quickbar placement is not remembered").
        private void Place()
        {
            Vector2 screen = GetViewportRect().Size / _scale;
            Position = (_home is Vector2 h ? FromEdges(h, screen) : _defaultAt(screen)) * _scale;
            Clamp();
        }

        public Label Label(Vector2 at, Vector2 size, int fontSize, bool centred = false)
        {
            var l = new Label
            {
                Position = at * _scale, ClipText = true,
                HorizontalAlignment = centred ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore,
            };
            l.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(fontSize * _scale));
            FixSize(l, size * _scale);
            AddChild(l);
            return l;
        }

        public HudBar Bar(Vector2 at, float width, Color colour, Vector2 numberAt, float height = 7)
        {
            var bar = new HudBar(width * _scale, height * _scale, colour) { Position = at * _scale };
            AddChild(bar);
            bar.Number = Label(numberAt, new Vector2(22, 11), 9, centred: true);
            return bar;
        }

        public Button Button(string text, Vector2 at, float width, System.Action pressed, float height = 17)
        {
            var b = new Button
            {
                Text = text, Position = at * _scale, FocusMode = FocusModeEnum.None, ClipText = true,
            };
            b.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(System.Math.Min(8, height - 2) * _scale));
            // Retail's buttons are 17 skin pixels high: no padding, or Godot's default grows them out of the frame.
            b.AddThemeColorOverride("font_disabled_color", new Color(0.5f, 0.52f, 0.55f, 0.6f));   // dimmed: can't apply here
            foreach ((string state, float shade) in new[] { ("normal", 0.16f), ("hover", 0.24f), ("pressed", 0.10f), ("disabled", 0.08f) })
                b.AddThemeStyleboxOverride(state, new StyleBoxFlat
                {
                    BgColor = new Color(shade, shade + 0.02f, shade + 0.05f, 0.95f),
                    BorderColor = new Color(0.55f, 0.85f, 1f, 0.3f),
                    BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
                    CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2,
                });
            // Sized once it is in the scene: before that Godot measures its minimum with the default theme's font (31 pixels
            // high at scale 1.15), holds the size to it and never shrinks it, so stacked buttons overlapped (owner, 2026-11-11).
            FixSize(b, new Vector2(width, height) * _scale);
            b.Pressed += pressed;
            AddChild(b);
            return b;
        }

        // A small clickable glyph (a page arrow): a label, not a button, so it fits a few skin pixels.
        public Label Arrow(string glyph, Vector2 at, Vector2 size, System.Action pressed)
        {
            var l = new Label
            {
                Text = glyph, Position = at * _scale, MouseFilter = MouseFilterEnum.Stop,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                MouseDefaultCursorShape = CursorShape.PointingHand,
            };
            l.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(7 * _scale));
            l.AddThemeColorOverride("font_color", new Color(0.6f, 0.85f, 1f));
            FixSize(l, size * _scale);
            l.GuiInput += e =>
            {
                if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
                {
                    pressed();
                    l.AcceptEvent();
                }
            };
            AddChild(l);
            return l;
        }

        /// <summary>Whose opacity the window shows (saved under <paramref name="key"/>) and its default: the chat window
        /// switches it with the front tab.</summary>
        public void AlphaFrom(string key, float byDefault)
        {
            (_alphaKey, _defaultAlpha) = (key, byDefault);
            ApplyAlpha();
        }

        private void ApplyAlpha() =>
            _style.BgColor = _style.BgColor with { A = ClientSettings.WindowAlpha(_alphaKey) ?? _defaultAlpha };

        // Right-click on the window itself: its opacity (retail's window context menu has the window alpha, 1-100%).
        private void AlphaMenu(Vector2 at)
        {
            var menu = new PopupMenu();
            float now = ClientSettings.WindowAlpha(_alphaKey) ?? _defaultAlpha;
            menu.AddItem("Window opacity", 0);
            menu.SetItemDisabled(0, true);
            foreach (int percent in new[] { 100, 85, 68, 50, 38, 25, 10 })
            {
                menu.AddRadioCheckItem($"{percent}%", percent);
                menu.SetItemChecked(menu.ItemCount - 1, Mathf.Abs(now * 100 - percent) < 0.5f);
            }
            menu.IdPressed += id =>
            {
                ClientSettings.SaveWindowAlpha(_alphaKey, id / 100f);
                ApplyAlpha();
            };
            menu.PopupHide += () => menu.QueueFree();
            AddChild(menu);
            menu.Popup(new Rect2I((Vector2I)(GetScreenPosition() + at), Vector2I.Zero));
        }

        public override void _GuiInput(InputEvent e)
        {
            if (e is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Right } right)
            {
                AlphaMenu(right.Position);
                AcceptEvent();
                return;
            }
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel && Wheel is not null)
            {
                Wheel(wheel.ButtonIndex == MouseButton.WheelUp ? -1 : 1);
                AcceptEvent();
                return;
            }
            // A trackpad or Magic Mouse scroll comes as pan gestures: one wheel notch per TrackpadNotches-scaled unit, as the
            // camera counts them (ours).
            if (e is InputEventPanGesture pan && Wheel is not null)
            {
                _panNotches += pan.Delta.Y * TrackpadNotches;
                while (Mathf.Abs(_panNotches) >= 1)
                {
                    int notch = _panNotches > 0 ? 1 : -1;
                    _panNotches -= notch;
                    Wheel(notch);
                }
                AcceptEvent();
                return;
            }
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb)
            {
                if (mb.Pressed && (DragAnywhere || mb.Position.Y < 14 * _scale))
                    _dragFrom = mb.Position;
                else if (!mb.Pressed && _dragFrom is not null)
                {
                    _dragFrom = null;
                    _home = ToEdges(Position / _scale, GetViewportRect().Size / _scale);
                    ClientSettings.SaveWindowPosition(_key, _home.Value);
                }
                AcceptEvent();
            }
            else if (e is InputEventMouseMotion mm && _dragFrom is Vector2 from)
            {
                Position += mm.Position - from;
                Clamp();
                AcceptEvent();
            }
        }

        // A window left in the right or bottom half of the screen keeps its distance from that edge (stored negative: its
        // far side's offset from the edge), so it stays in its corner when the UI scale or the window changes. Retail
        // stores the top-left corner only; at a bigger size the bars near the bottom then piled up on each other.
        private Vector2 ToEdges(Vector2 at, Vector2 screen)
        {
            Vector2 skin = Size / _scale;
            float x = at.X + skin.X / 2 > screen.X / 2 ? -(screen.X - at.X - skin.X) - 1 : at.X;
            float y = at.Y + skin.Y / 2 > screen.Y / 2 ? -(screen.Y - at.Y - skin.Y) - 1 : at.Y;
            return new Vector2(x, y);
        }

        private Vector2 FromEdges(Vector2 home, Vector2 screen)
        {
            Vector2 skin = Size / _scale;
            return new Vector2(home.X < 0 ? screen.X - skin.X + home.X + 1 : home.X, home.Y < 0 ? screen.Y - skin.Y + home.Y + 1 : home.Y);
        }

        /// <summary>The window resized (a resize grip) to <paramref name="skin"/> skin pixels: its top-left stays, its
        /// remembered place is stored again against the new size.</summary>
        public void Resize(Vector2 skin)
        {
            Size = skin * _scale;
            Clamp();
            _home = ToEdges(Position / _scale, GetViewportRect().Size / _scale);
            ClientSettings.SaveWindowPosition(_key, _home.Value);
        }

        // Kept wholly on screen, as retail clamps a dragged window.
        private void Clamp()
        {
            Vector2 screen = GetViewportRect().Size;
            Position = new Vector2(Mathf.Clamp(Position.X, 0, Mathf.Max(0, screen.X - Size.X)),
                Mathf.Clamp(Position.Y, 0, Mathf.Max(0, screen.Y - Size.Y)));
        }
    }

    // A status bar: a dark track and a coloured fill for 0–100%; -1 hides the fill and the number.
    private sealed partial class HudBar : Control
    {
        private readonly ColorRect _fill;
        private readonly float _width;
        public Label? Number;

        public HudBar(float width, float height, Color colour)
        {
            _width = width;
            Size = new Vector2(width, height);
            MouseFilter = MouseFilterEnum.Ignore;
            AddChild(new ColorRect { Size = Size, Color = new Color(0, 0, 0, 0.55f), MouseFilter = MouseFilterEnum.Ignore });
            _fill = new ColorRect { Size = Size, Color = colour, MouseFilter = MouseFilterEnum.Ignore };
            AddChild(_fill);
        }

        public void Set(int percent)
        {
            _fill.Visible = percent >= 0;
            _fill.Size = new Vector2(_width * Mathf.Clamp(percent, 0, 100) / 100f, Size.Y);
            if (Number is not null)
                Number.Text = percent >= 0 ? percent.ToString() : "";
        }
    }
}
