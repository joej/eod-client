// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the chat window as retail's (daoc-re RE/76, RE/82, RE/85; the rules are DaocProtocol's ChatRules):
// - one window, 312 x 195 skin pixels, at retail's default.ini place (0, 537 of 768: the bottom left), dragged by its
//   top edge, with retail's two tabs: Main (in front; channels, window 58% opaque) and Combat (game messages, 38%).
//   Every tab gets every line and shows the types its filter has on, each in the tab's palette colour.
// - a line stays drawn for 90 s while the window shows the newest lines; the mouse wheel scrolls back, and a window
//   scrolled up shows everything; scrolled back to the bottom, only the last 90 s again. 2500 lines kept.
// - plain text goes to the chat mode (the front tab's default channel, Say); /s /g /gu /c /as /os /bc and their long
//   forms followed by a space switch it; %t is the target's name; the same command within 250 ms is dropped.
// - 0xC8-0xCB in the middle of the screen (0xCA/0xCB also in chat, as Say).
// - resizable, as retail's (its layout line keeps the window's width and height): ours by a grip in the bottom-right
//   corner (how retail resizes isn't known), kept between 160 x 80 skin pixels and the game window, saved.
// - the player's tabs (ChatTabSetup): right-click a tab for Messages & channels (what it shows), Rename, New tab, Remove
//   tab and Restore default tabs; up to 5, saved per character, as retail lets the player do from the tab's menu.
// Ours: the client's own lines (local command replies) show on every tab; Main also shows System by default (command
// replies, owner 2026-12-15); chat lines stay unless Settings → Fade old chat lines; how long a middle-of-screen line
// stays (5 s) and its sizes; per-type colours aren't editable yet.

using DaocProtocol.Packets;
using DaocProtocol.Session;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private readonly record struct ChatLine(string Text, ChatType? Type, Color Colour, double At);

    private List<ChatTab> _chatTabs = [];
    private string? _chatTabsOf;                // whose tabs are loaded (by character name)
    private HudWindow? _chatFilterWindow, _chatRenameWindow;
    private const float ChatFilterRow = 13;    // the filter window's row pitch (skin pixels)
    private static readonly Vector2 ChatDefaultSize = new(312, 195);   // retail's default.ini, skin pixels
    private static readonly Vector2 ChatMinSize = new(160, 80);
    private Vector2 ChatSize = ChatDefaultSize;                         // the window's size now (skin pixels)
    private Control? _chatGrip;
    private const float ChatFont = 10, CentreSeconds = 5;

    private readonly List<ChatLine> _chatHistory = [];
    private HudWindow? _chatWindow;
    private readonly List<Button> _chatTabButtons = [];
    private int _chatTab;                       // the front tab (0 Main, 1 Combat by default)
    private ChatMode _chatMode = ChatMode.Say;
    private bool _chatScrolledUp;
    private int _chatWritten;                   // lines in the label now
    private double _chatNextExpiry = double.MaxValue;
    private bool _chatFade;                     // Settings → Fade old chat lines (retail's 90 s; off by default)
    private bool _chatFadeSubscribed;
    private string? _lastChatSent;
    private double _lastChatSentAt = -1;
    private Label? _centreText;
    private double _centreUntil;

    private void BuildChatWindow(CanvasLayer overlay)
    {
        float s = UiScale;
        Vector2 room = GetViewport().GetVisibleRect().Size / s;
        ChatSize = (ClientSettings.PanelSize("chat") ?? ChatDefaultSize).Clamp(ChatMinSize, room.Max(ChatMinSize));
        _chatWindow = new HudWindow("chat", ChatSize, s, screen => new Vector2(0, screen.Y - ChatSize.Y - 36))
        {
            Wheel = ChatWheel,
        };
        if (_chatTabsOf != PlayerName || _chatTabs.Count == 0)
        {
            _chatTabs = ChatTabSetup.Load(ClientSettings.ChatTabs(PlayerName)).ToList();
            _chatTabsOf = PlayerName;
        }
        _chatTab = System.Math.Clamp(_chatTab, 0, _chatTabs.Count - 1);
        BuildChatTabButtons();
        _chatLog = new RichTextLabel
        {
            BbcodeEnabled = false, ScrollFollowing = true, SelectionEnabled = false,
            // The newest line at the bottom however few are left: as lines hide after 90 s, the rest stayed at the top
            // with blank space under them, which read as the window scrolling up.
            VerticalAlignment = VerticalAlignment.Bottom,
            MouseFilter = Control.MouseFilterEnum.Ignore,   // the window takes the wheel and the drag
            FocusMode = Control.FocusModeEnum.None,
            Position = new Vector2(4, 15) * s,
        };
        FixSize(_chatLog, new Vector2(ChatSize.X - 8, ChatSize.Y - 34) * s);
        foreach (string f in new[] { "normal_font_size", "bold_font_size", "italics_font_size", "mono_font_size" })
            _chatLog.AddThemeFontSizeOverride(f, Mathf.RoundToInt(ChatFont * s));
        _chatWindow.AddChild(_chatLog);   // its scroll bar fully drawn (was half-transparent, easy to miss)
        _chatFade = ClientSettings.ChatFade;
        if (!_chatFadeSubscribed)
        {
            _chatFadeSubscribed = true;
            ClientSettings.Changed += OnChatFadeSetting;
            TreeExiting += () => ClientSettings.Changed -= OnChatFadeSetting;
        }
        string typed = _chatInput is not null && IsInstanceValid(_chatInput) ? _chatInput.Text : "";
        _chatInput = new LineEdit
        {
            MaxLength = 512,   // well inside one packet (CommandRequest.MaxLength) with the longest command in front
            Text = typed,
            Position = new Vector2(2, ChatSize.Y - 17) * s,
        };
        FixSize(_chatInput, new Vector2(ChatSize.X - 4, 15) * s);
        _chatInput.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(ChatFont * s));
        // A slim box: the default style's padding made it taller than the window's 15-pixel input row.
        foreach (string state in new[] { "normal", "focus", "read_only" })
            _chatInput.AddThemeStyleboxOverride(state, new StyleBoxFlat
            {
                BgColor = new Color(0.03f, 0.035f, 0.045f, state == "focus" ? 0.9f : 0.6f),
                BorderColor = new Color(0.55f, 0.85f, 1f, state == "focus" ? 0.6f : 0.25f),
                BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
                ContentMarginLeft = 3 * s, ContentMarginRight = 3 * s, ContentMarginTop = 0, ContentMarginBottom = 0,
            });
        _chatInput.TextSubmitted += OnChatSubmitted;
        _chatInput.FocusExited += KeyBindings.TypingEnded;
        _chatWindow.AddChild(_chatInput);
        _chatGrip = ChatGrip(s);
        _chatWindow.AddChild(_chatGrip);
        overlay.AddChild(_chatWindow);

        _centreText ??= NewCentreText(overlay);
        SelectChatTab(_chatTab);
    }

    // The bottom-right resize grip: drag it to size the window; the log and the input row follow, saved on release.
    private Control ChatGrip(float s)
    {
        var grip = new Label
        {
            Text = "◢", MouseFilter = Control.MouseFilterEnum.Stop, MouseDefaultCursorShape = Control.CursorShape.Fdiagsize,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            TooltipText = "Drag to resize",
        };
        grip.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(8 * s));
        grip.AddThemeColorOverride("font_color", new Color(0.55f, 0.85f, 1f, 0.6f));
        FixSize(grip, new Vector2(10, 12) * s);
        grip.Position = (ChatSize - new Vector2(10, 12)) * s;
        Vector2? from = null;
        grip.GuiInput += e =>
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } b)
            {
                from = b.Pressed ? b.GlobalPosition : null;
                if (!b.Pressed)
                    ClientSettings.SavePanelSize("chat", ChatSize);
                grip.AcceptEvent();
            }
            else if (e is InputEventMouseMotion m && from is Vector2 at && _chatWindow is not null)
            {
                Vector2 room = (GetViewport().GetVisibleRect().Size - _chatWindow.Position) / s;
                Vector2 size = (ChatSize + (m.GlobalPosition - at) / s).Clamp(ChatMinSize, room.Max(ChatMinSize));
                from = at + (size - ChatSize) * s;
                SizeChat(size, s);
                grip.AcceptEvent();
            }
        };
        return grip;
    }

    private void SizeChat(Vector2 size, float s)
    {
        ChatSize = size;
        _chatWindow?.Resize(size);
        if (_chatLog is not null)
            FixSize(_chatLog, new Vector2(size.X - 8, size.Y - 34) * s);
        if (_chatInput is not null)
        {
            _chatInput.Position = new Vector2(2, size.Y - 17) * s;
            FixSize(_chatInput, new Vector2(size.X - 4, 15) * s);
        }
        if (_chatGrip is not null)
            _chatGrip.Position = (size - new Vector2(10, 12)) * s;
    }

    private Label NewCentreText(CanvasLayer overlay)
    {
        var label = new Label
        {
            AnchorLeft = 0, AnchorRight = 1, AnchorTop = 0.28f, AnchorBottom = 0.28f, Visible = false,
            HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.9f));
        overlay.AddChild(label);
        return label;
    }

    private void SelectChatTab(int tab)
    {
        _chatTab = tab;
        ChatTab t = _chatTabs[tab];
        _chatMode = t.Channel;   // the mode starts as the front tab's default channel
        for (int i = 0; i < _chatTabButtons.Count; i++)
            _chatTabButtons[i].AddThemeColorOverride("font_color", i == tab ? Colors.White : new Color(0.6f, 0.62f, 0.66f));
        _chatWindow?.AlphaFrom($"chat_{t.Name}", t.Opacity);   // each tab its own (retail: per chat window line)
        _chatScrolledUp = false;
        RenderChat();
        UpdateChatPrompt();
    }

    // One button a tab; a right click opens the tab's menu.
    private void BuildChatTabButtons()
    {
        if (_chatWindow is null)
            return;
        foreach (Button b in _chatTabButtons)
            if (IsInstanceValid(b))   // already gone with a rebuilt window
                b.QueueFree();
        _chatTabButtons.Clear();
        for (int i = 0; i < _chatTabs.Count; i++)
        {
            int tab = i;
            Button b = _chatWindow.Button(_chatTabs[i].Name, new Vector2(2 + 50 * i, 1), 48, () => SelectChatTab(tab), 12);
            b.TooltipText = "Right-click: messages & channels, rename, new tab";
            b.GuiInput += e =>
            {
                if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right } r)
                {
                    if (!r.Pressed)
                        ChatTabMenu(tab, r.GlobalPosition);
                    b.AcceptEvent();   // not the window's opacity menu
                }
            };
            _chatTabButtons.Add(b);
        }
    }

    private void ChatTabMenu(int tab, Vector2 at)
    {
        if (_chatWindow is null)
            return;
        var menu = new PopupMenu();
        menu.AddItem("Messages & channels…", 0);
        menu.AddItem("Rename…", 1);
        menu.AddItem("New tab", 2);
        menu.SetItemDisabled(2, _chatTabs.Count >= ChatTabSetup.MaxTabs);
        menu.AddItem("Remove tab", 3);
        menu.SetItemDisabled(3, _chatTabs.Count <= 1);
        menu.AddSeparator();
        menu.AddItem("Restore default tabs", 4);
        menu.IdPressed += id =>
        {
            switch (id)
            {
                case 0:
                    OpenChatFilter(tab);
                    break;
                case 1:
                    OpenChatRename(tab);
                    break;
                case 2:
                    _chatTabs.Add(ChatTabSetup.New($"Tab {_chatTabs.Count + 1}"));
                    ChatTabsChanged(_chatTabs.Count - 1);
                    OpenChatFilter(_chatTabs.Count - 1);   // a new tab shows nothing until the player picks
                    break;
                case 3:
                    _chatTabs.RemoveAt(tab);
                    ChatTabsChanged(System.Math.Min(_chatTab == tab ? 0 : _chatTab - (_chatTab > tab ? 1 : 0), _chatTabs.Count - 1));
                    break;
                case 4:
                    _chatTabs = ChatTabSetup.Defaults().ToList();
                    ChatTabsChanged(0);
                    break;
            }
        };
        menu.PopupHide += () => menu.QueueFree();
        _chatWindow.AddChild(menu);
        menu.Popup(new Rect2I((Vector2I)at, Vector2I.Zero));
    }

    // Saves the tabs, rebuilds their buttons and brings <front> forward; the filter and rename windows close (their tab
    // may have moved).
    private void ChatTabsChanged(int front)
    {
        ClientSettings.SaveChatTabs(PlayerName, _chatTabs.Select(ChatTabSetup.Save).ToArray());
        CloseChatSetupWindows();
        BuildChatTabButtons();
        SelectChatTab(System.Math.Clamp(front, 0, _chatTabs.Count - 1));
    }

    private void CloseChatSetupWindows()
    {
        foreach (HudWindow? w in new[] { _chatFilterWindow, _chatRenameWindow })
            if (w is not null && IsInstanceValid(w))
                w.QueueFree();
        _chatFilterWindow = _chatRenameWindow = null;
    }

    // Messages & channels: a tick box per type, in two columns; changes show and are saved at once.
    private void OpenChatFilter(int tab)
    {
        if (_chatWindow?.GetParent() is not Node overlay)
            return;
        CloseChatSetupWindows();
        float s = UiScale;
        int rows = ChatTabSetup.Filters.Max(g => g.Types.Length);
        var size = new Vector2(300, 36 + rows * ChatFilterRow);
        var w = new HudWindow("chatfilter", size, s, screen => new Vector2(System.Math.Min(ChatSize.X + 8, screen.X - size.X), screen.Y - size.Y - 36));
        Label title = w.Label(new Vector2(0, 3), new Vector2(size.X, 14), 10, centred: true);
        title.Text = $"Messages & channels: {_chatTabs[tab].Name}";
        w.Arrow("✕", new Vector2(size.X - 18, 1), new Vector2(17, 14), CloseChatSetupWindows);
        for (int g = 0; g < ChatTabSetup.Filters.Length; g++)
        {
            (string group, (ChatType Type, string Label)[] types) = ChatTabSetup.Filters[g];
            float x = 8 + g * 148;
            Label head = w.Label(new Vector2(x, 19), new Vector2(140, 13), 9);
            head.Text = group;
            head.AddThemeColorOverride("font_color", new Color(0.55f, 0.85f, 1f));
            for (int i = 0; i < types.Length; i++)
            {
                ChatType type = types[i].Type;
                bool staff = type == ChatType.Staff;
                var box = new CheckBox
                {
                    Text = types[i].Label, ButtonPressed = _chatTabs[tab].Has(type), FocusMode = Control.FocusModeEnum.None,
                    Position = new Vector2(x, 32 + i * ChatFilterRow) * s, Disabled = staff,
                    TooltipText = staff ? "Staff messages always show." : "",
                };
                box.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(8 * s));
                // No padding: the default style's made each box taller than its row.
                foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled", "focus" })
                    box.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
                FixSize(box, new Vector2(140, ChatFilterRow) * s);
                box.Toggled += on =>
                {
                    _chatTabs[tab] = ChatTabSetup.With(_chatTabs[tab], type, on);
                    ClientSettings.SaveChatTabs(PlayerName, _chatTabs.Select(ChatTabSetup.Save).ToArray());
                    if (tab == _chatTab)
                        RenderChat();
                };
                w.AddChild(box);
            }
        }
        _chatFilterWindow = w;
        overlay.AddChild(w);
    }

    // Rename…: a name box; Enter or OK keeps it, an empty name is refused.
    private void OpenChatRename(int tab)
    {
        if (_chatWindow?.GetParent() is not Node overlay)
            return;
        CloseChatSetupWindows();
        float s = UiScale;
        var size = new Vector2(200, 40);
        var w = new HudWindow("chatrename", size, s, screen => new Vector2(System.Math.Min(ChatSize.X + 8, screen.X - size.X), screen.Y - size.Y - 36));
        Label title = w.Label(new Vector2(0, 3), new Vector2(size.X, 14), 10, centred: true);
        title.Text = "Rename tab";
        w.Arrow("✕", new Vector2(size.X - 18, 1), new Vector2(17, 14), CloseChatSetupWindows);
        var name = new LineEdit { Text = _chatTabs[tab].Name, MaxLength = ChatTabSetup.MaxNameLength, Position = new Vector2(6, 20) * s };
        name.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(9 * s));
        FixSize(name, new Vector2(140, 16) * s);
        void Keep()
        {
            string clean = ChatTabSetup.CleanName(name.Text);
            if (clean.Length == 0)
                return;
            _chatTabs[tab] = _chatTabs[tab] with { Name = clean };
            name.ReleaseFocus();
            ChatTabsChanged(tab);
        }
        name.TextSubmitted += _ => Keep();
        name.FocusExited += KeyBindings.TypingEnded;
        w.AddChild(name);
        w.Button("OK", new Vector2(152, 20), 40, Keep, 16);
        _chatRenameWindow = w;
        overlay.AddChild(w);
        name.GrabFocus();
        name.SelectAll();
    }

    private bool ChatSetupWindowsHave(Vector2 at) =>
        new[] { _chatFilterWindow, _chatRenameWindow }.Any(w => w is { Visible: true } && IsInstanceValid(w) && w.GetGlobalRect().HasPoint(at));

    private void UpdateChatPrompt()
    {
        if (_chatInput is not null && IsInstanceValid(_chatInput))
            _chatInput.PlaceholderText = $"Enter to chat ({_chatMode}), / for a command";
    }

    private bool ChatShows(ChatLine line) => line.Type is not ChatType type || _chatTabs[_chatTab].Has(type);

    private Color ChatColour(ChatLine line)
    {
        if (line.Type is not ChatType type)
            return line.Colour;
        (byte r, byte g, byte b) = ChatRules.Palette[_chatTabs[_chatTab].ColourIndex(type)];
        return Color.Color8(r, g, b);
    }

    private void AddChatLine(string text, ChatType? type, Color? colour)
    {
        var line = new ChatLine(text, type, colour ?? Colors.White, _seconds);
        LogChatLine(text);
        _chatHistory.Add(line);
        if (_chatHistory.Count > ChatRules.MaxLines)
            _chatHistory.RemoveRange(0, _chatHistory.Count - ChatRules.MaxLines);
        if (_chatLog is null || !IsInstanceValid(_chatLog) || !ChatShows(line))
            return;
        WriteChatLine(line);
        if (_chatFade && !_chatScrolledUp)
            _chatNextExpiry = System.Math.Min(_chatNextExpiry, line.At + ChatRules.LineSeconds);
    }

    // Read when a setting changes, not per line (each read opens the settings file).
    private void OnChatFadeSetting(bool display)
    {
        bool fade = ClientSettings.ChatFade;
        if (fade == _chatFade)
            return;
        _chatFade = fade;
        RenderChat();
    }

    private void WriteChatLine(ChatLine line)
    {
        if (_chatWritten++ > 0)
            _chatLog.Newline();
        _chatLog.PushColor(ChatColour(line));
        _chatLog.AddText(line.Text);
        _chatLog.Pop();
    }

    // The front tab's lines: all of them, unless fading is on and the window is at the bottom: then those under 90 s old.
    private void RenderChat()
    {
        if (_chatLog is null || !IsInstanceValid(_chatLog))
            return;
        _chatLog.Clear();
        _chatWritten = 0;
        _chatNextExpiry = double.MaxValue;
        foreach (ChatLine line in _chatHistory)
        {
            if (!ChatShows(line))
                continue;
            if (_chatFade && !_chatScrolledUp)
            {
                double expires = line.At + ChatRules.LineSeconds;
                if (expires <= _seconds)
                    continue;
                _chatNextExpiry = System.Math.Min(_chatNextExpiry, expires);
            }
            WriteChatLine(line);
        }
        _chatLog.ScrollFollowing = !_chatScrolledUp;
    }

    // Each frame: lines past their 90 s drop out of a window at the bottom; the middle-of-screen text times out.
    private void UpdateChat()
    {
        if (!_chatScrolledUp && _seconds >= _chatNextExpiry)
            RenderChat();
        if (_centreText is not null && _centreText.Visible && _seconds >= _centreUntil)
            _centreText.Visible = false;
    }

    // The wheel over the window: up scrolls back (showing every line), down forward; at the bottom again, the last 90 s.
    private void ChatWheel(int direction)
    {
        VScrollBar bar = _chatLog.GetVScrollBar();
        float step = 3 * ChatFont * UiScale * 1.3f;
        if (direction < 0)
        {
            if (!_chatScrolledUp)
            {
                _chatScrolledUp = true;
                RenderChat();
                bar.Value = bar.MaxValue;
            }
            bar.Value = System.Math.Max(0, bar.Value - step);
        }
        else if (_chatScrolledUp)
        {
            bar.Value += step;
            if (bar.Value >= bar.MaxValue - bar.Page - 1)
            {
                _chatScrolledUp = false;
                RenderChat();
            }
        }
    }

    private void ShowCentreText(string text, CentreSize size)
    {
        if (_centreText is null)
            return;
        _centreText.Text = text;
        _centreText.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt((size == CentreSize.Large ? 20 : 14) * UiScale));
        _centreText.AddThemeConstantOverride("outline_size", Mathf.RoundToInt(3 * UiScale));
        _centreText.Visible = true;
        _centreUntil = _seconds + CentreSeconds;
    }

    // The current target's name, for %t ("" when it has none).
    private string? TargetName() =>
        _target != 0 && _entities.TryGetValue(_target, out Entity? e) && e.Name.Length > 0 ? e.Name : null;
}
