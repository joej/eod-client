// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the UI scale (retail's ui_scale; daoc-re RE/63). One multiplier for every window we draw: the summary,
// target window, quickbars, compass, XP bubbles, menu bar and clock (skin pixels × the scale), and the chat pane and NPC dialogue (laid out for 1.5,
// our default at 1080p, so they keep today's look there). Set in Settings → Display → UI scale, or as retail does:
// drag with the left button held in the screen's top-left 32 × 32 pixels ("UI Scale: x.xxx" in chat).
// Ours: while the slider or the corner is dragged, the whole interface is stretched live as a preview with the value
// beside the corner (the windows are rebuilt at the new scale on release; a rebuild per step would stutter); the corner
// drag holds the mouse, so up and left shrink as far as down and right grow (retail's drag is by screen position). Each
// window keeps itself on screen when placed (HudWindow.Place), but one taller than the game window can't fit.

using Godot;

namespace EodClient;

public partial class WorldView
{
    private const float ChatDesignScale = 1.5f;   // the chat pane and NPC window's sizes are for this scale
    private float _builtScale;                     // the scale the HUD windows were built at
    private Vector2? _scaleDragFrom;               // a corner drag in progress: where it was last
    private float _scaleDragValue;
    private Input.MouseModeEnum _scaleDragMouse;    // the mouse mode before the corner drag held the mouse
    private Label? _scaleReadout;                   // "UI Scale: x.xx" beside the corner while a preview shows

    /// <summary>A scale to preview (the interface stretched to it at once), or null to end the preview. The settings slider
    /// sends it while its handle is dragged.</summary>
    public static event System.Action<float?>? UiScalePreview;
    public static void PreviewUiScale(float? scale) => UiScalePreview?.Invoke(scale);

    private void OnUiScalePreview(float? scale)
    {
        if (_summary is null || !IsInstanceValid(_summary) || _summary.GetParent() is not CanvasLayer overlay)
            return;
        if (scale is not float s || _builtScale <= 0)
        {
            overlay.Scale = Vector2.One;
            if (_scaleReadout is not null)
                _scaleReadout.Visible = false;
            return;
        }
        overlay.Scale = Vector2.One * (s / _builtScale);
        if (_scaleReadout is null)
        {
            var layer = new CanvasLayer { Layer = 100 };   // above the stretched interface, unscaled
            _scaleReadout = new Label { Position = new Vector2(36, 8) };
            _scaleReadout.AddThemeFontSizeOverride("font_size", 20);
            _scaleReadout.AddThemeColorOverride("font_color", new Color(0.6f, 0.8f, 1f));
            _scaleReadout.AddThemeConstantOverride("outline_size", 4);
            _scaleReadout.AddThemeColorOverride("font_outline_color", Colors.Black);
            layer.AddChild(_scaleReadout);
            AddChild(layer);
        }
        _scaleReadout.Text = $"UI Scale: {s:0.00}";
        _scaleReadout.Visible = true;
    }

    // Builds or rebuilds everything the scale sizes, if it changed.
    private void ApplyInterfaceScale()
    {
        float s = UiScale;
        if (Mathf.IsEqualApprox(s, _builtScale) && ClientSettings.ClassicSummary == _builtClassicSummary)
            return;
        _builtScale = s;
        if (_summary is not null && IsInstanceValid(_summary) && _summary.GetParent() is CanvasLayer overlay)
        {
            // Rebuilt at the new size; each window keeps its remembered place (stored in skin pixels).
            foreach (Node old in new Node?[] { _chatWindow, _elementsWindow, _commandWindow, _summary, _targetWindow, _compassWindow, _xpWindow, _menuBar, _mainMenu, _clockWindow, _statsPanel, _miniInfo, _infoWindow, _dialogWindow, _merchantWindow, _trainWindow, _questWindow, _journalWindow, _tradeWindow, _petWindow, _siegeWindow, _socialWindow, _storeWindow }
                         .Concat(_bars.Select(b => (Node)b.Window)).OfType<Node>())
                old.QueueFree();
            _bars.Clear();
            _compassWindow = null;
            BuildChatWindow(overlay);
            BuildHud(overlay);
            BuildQuickbars(overlay);
            BuildCompass(overlay);
            BuildXpWindow(overlay);
            BuildMenuBar(overlay);
            BuildClock(overlay);
            BuildStatsPanel(overlay);
            BuildItemWindows(overlay);
            BuildDialog(overlay);
            BuildMerchantWindow(overlay);
            BuildTrainWindow(overlay);
            BuildQuestWindows(overlay);
            BuildTradeWindow(overlay);
            BuildPetWindow(overlay);
            BuildSiegeWindow(overlay);
            BuildSocialWindow(overlay);
            BuildStoreWindow(overlay);
            BuildEffectWindows(overlay);
            BuildElementWindows(overlay);
            overlay.Scale = Vector2.One;
        }
        ScaleChatAndNpc(s / ChatDesignScale);
    }

    private void ScaleChatAndNpc(float k)
    {
        int font = Mathf.RoundToInt(16 * k);
        foreach (string f in new[] { "normal_font_size", "bold_font_size", "italics_font_size", "mono_font_size" })
            _npcText.AddThemeFontSizeOverride(f, font);
        _npcWindow.CustomMinimumSize = new Vector2(440 * k, 0);
        _npcText.CustomMinimumSize = new Vector2(400 * k, 0);
        _npcWindow.Position = new Vector2(-220 * k, 270 * k);
        foreach (Node n in _npcWindow.FindChildren("*", "Button", true, false))
            ((Button)n).AddThemeFontSizeOverride("font_size", font);
        _npcWindow.ResetSize();
    }

    // Retail's way: hold the left button in the top-left 32 × 32 pixels and drag; the scale moves by (dx + dy) × 0.001
    // per pixel (retail also multiplies by the mouse sensitivity, 1 here). Applied and saved on release.
    private bool InterfaceScaleDrag(InputEvent e)
    {
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } b)
        {
            if (b.Pressed && b.Position.X < 32 && b.Position.Y < 32)
            {
                (_scaleDragFrom, _scaleDragValue, _scaleDragMouse) = (b.Position, UiScale, Input.MouseMode);
                Input.MouseMode = Input.MouseModeEnum.Captured;   // relative motion: up/left shrink as far as down/right grow
                OnUiScalePreview(_scaleDragValue);
                return true;
            }
            if (!b.Pressed && _scaleDragFrom is Vector2 pressedAt)
            {
                _scaleDragFrom = null;
                Input.MouseMode = _scaleDragMouse;
                Input.WarpMouse(pressedAt);
                OnUiScalePreview(null);
                ClientSettings.UiScale = Mathf.Clamp(_scaleDragValue, 1f, 4f);
                ClientSettings.NotifyChanged(display: false);
                AppendChat($"UI Scale: {UiScale:0.000}", new Color(0.6f, 0.8f, 1f));
                return true;
            }
        }
        else if (e is InputEventMouseMotion m && _scaleDragFrom is not null)
        {
            _scaleDragValue = Mathf.Clamp(_scaleDragValue + (m.Relative.X + m.Relative.Y) * 0.001f, 1f, 4f);
            OnUiScalePreview(_scaleDragValue);
            return true;
        }
        return false;
    }
}
