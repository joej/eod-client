// SPDX-License-Identifier: GPL-3.0-or-later
//
// Builds the client's own interface windows from the install's layout files (DaocAssets.Ui: asset.xml, styles.xml,
// <window>.xml) and their art, copied into the library by make pregame (pregame/ui). Every control becomes a Godot
// node at its position, styled by its template: buttons get each state's picture (Normal, NormalHighlit for the mouse
// over it, Pressed, Disabled) and font colours, labels their text, colour and size, sliders their bar and indicator,
// dialogs their nine-part frame. The caller finds the nodes by ControlId or Adapter
// and gives them behaviour; the layout and the look are the install's.
//
// Ours, until the bitmap fonts (ui/fonts/*.tga, no TTF behind them) are read: text is drawn with Godot's font at a
// size per font name. Retail's label adapters (the client filling a label's text) are the caller's. Not built:
// ImagePickerDef (the skin, eye and hair colour palettes: which strip of the sheet belongs to which race is not
// known yet, asked of daoc-re), so those controls are skipped.

using DaocAssets.Ui;
using Godot;

namespace EodClient;

public sealed class RetailUi
{
    private readonly string _dir;
    private readonly UiAssets _assets;
    private readonly Dictionary<string, Texture2D?> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);

    public UiStyles Styles { get; }

    /// <summary>Whether the folder holds the layouts (asset.xml and styles.xml).</summary>
    public bool Ready { get; }

    public RetailUi(string dir)
    {
        _dir = dir;
        if (Directory.Exists(dir))
            foreach (string f in Directory.EnumerateFiles(dir))
                _files[System.IO.Path.GetFileName(f)] = f;
        _assets = Read("asset.xml") is { } a ? UiAssets.Parse(a) : UiAssets.Empty;
        Styles = Read("styles.xml") is { } s ? UiStyles.Parse(s) : UiStyles.Empty;
        Ready = Styles.Count > 0 && _assets.Textures.Count > 0;
    }

    /// <summary>A window file's first window ("character_creation" → character_creation.xml), or null.</summary>
    public UiWindow? Window(string name) => Read(name + ".xml") is { } xml ? UiWindow.Parse(xml).FirstOrDefault() : null;

    /// <summary>An asset.xml texture by name ("misc_controls_new"), or null when the file isn't there.</summary>
    public Texture2D? Texture(string? name) =>
        name is not null && _assets.Textures.TryGetValue(name, out string? file) ? Load(UiAssets.FileName(file)) : null;

    /// <summary>An asset.xml canvas by name ("character_creation_canvas"): a full-window picture.</summary>
    public Texture2D? Canvas(string? name) =>
        name is not null && _assets.Canvases.TryGetValue(name, out string? file) ? Load(UiAssets.FileName(file)) : null;

    private string? Read(string file) => _files.TryGetValue(file, out string? path) ? File.ReadAllText(path) : null;

    private Texture2D? Load(string file)
    {
        if (_textures.TryGetValue(file, out Texture2D? cached))
            return cached;
        Texture2D? texture = null;
        if (_files.TryGetValue(file, out string? path))
        {
            var image = Image.LoadFromFile(path);
            if (image is not null && !image.IsEmpty())
                texture = ImageTexture.CreateFromImage(image);
            else
                GD.PrintErr($"[ui] can't read {path}");
        }
        _textures[file] = texture;
        return texture;
    }

    // --- building a window ---

    /// <summary>Builds every control of a window under <paramref name="parent"/>, in file order (later ones on top).</summary>
    public RetailWindow Build(UiWindow window, Control parent)
    {
        var built = new RetailWindow(window);
        foreach (UiControl c in window.Controls)
        {
            Control? node = c.Kind switch
            {
                "StaticFileImageDef" => Canvas(c.Canvas) is { } t
                    ? new TextureRect { Texture = t, StretchMode = TextureRect.StretchModeEnum.Keep, MouseFilter = Control.MouseFilterEnum.Ignore }
                    : null,
                "ButtonDef" => MakeButton(c),
                "InvisibleButtonDef" => MakeInvisibleButton(c),
                "CheckBoxDef" => MakeCheck(c),
                "LabelDef" => MakeLabel(c),
                "TextAreaDef" => MakeTextArea(c),
                "EditBoxDef" => MakeEditBox(c),
                "HorizontalSliderDef" => MakeSlider(c),
                "FullResizeImageDef" => MakeFrame(c),
                _ => null,
            };
            if (node is null)
            {
                built.Skipped.Add(c);
                continue;
            }
            node.Position = new Vector2(c.X, c.Y);
            // A widened picture (below) keeps its centre where the layout puts it.
            if (node.HasMeta(Widened))
                node.Position -= new Vector2((float)node.GetMeta(Widened), 0);
            parent.AddChild(node);
            built.Add(c, node);
        }
        return built;
    }

    // A layout's button: its template, with the control's own size if it gives one (the character list's 208 x 16 text
    // rows) and its label's alignment (TopLeft: left-aligned text).
    private Button MakeButton(UiControl c)
    {
        Button b = MakeButton(c.Template, c.Label ?? "", c.Width is int w && c.Height is int h ? new Vector2(w, h) : null);
        if (c.Flag("LabelAlignment.TopLeft"))
            b.Alignment = HorizontalAlignment.Left;
        return b;
    }

    // An area that takes clicks and draws nothing (the realm page's three columns).
    private static Button MakeInvisibleButton(UiControl c)
    {
        var b = new Button { Flat = true, FocusMode = Control.FocusModeEnum.None };
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled", "focus" })
            b.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        b.CustomMinimumSize = Vector2.Zero;
        return Keep(b, new Vector2(c.Width ?? 64, c.Height ?? 64));
    }

    // A check box: the template's unchecked (Normal) and checked (Pressed) pictures, their mouse-over pictures, and the
    // Data text beside it in the template's font colour.
    private CheckBox MakeCheck(UiControl c)
    {
        UiTemplate? t = Styles[c.Template];
        var box = new CheckBox { Text = c.Label ?? "", FocusMode = Control.FocusModeEnum.None };
        var size = t?.Point("Size") is var (w, h) ? new Vector2(w, h) : new Vector2(12, 12);
        if (Texture(t?.TextureName) is { } sheet && t is not null)
            foreach ((string icon, string path) in new[]
            {
                ("unchecked", "Normal"), ("checked", "Pressed"), ("unchecked_disabled", "Disabled"), ("checked_disabled", "Pressed"),
            })
                if (t.Point("Texture." + path) is var (x, y))
                    box.AddThemeIconOverride(icon, new AtlasTexture { Atlas = sheet, Region = new Rect2(x, y, size) });
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled", "focus" })
            box.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        if (t is not null)
        {
            SetColour(box, "font_color", t.Colour("Font.ColorNormal"));
            SetColour(box, "font_hover_color", t.Colour("Font.ColorHighlit"));
            SetColour(box, "font_pressed_color", t.Colour("Font.ColorNormal"));
            SetColour(box, "font_hover_pressed_color", t.Colour("Font.ColorHighlit"));
            box.AddThemeFontSizeOverride("font_size", FontSize(t.Text("Font.Name")));
        }
        return Keep(box, new Vector2(size.X + 6 + (c.Int("LabelWidth") ?? 64), Math.Max(size.Y, 16)));
    }

    /// <summary>A button styled by its template: each state's picture and font colour, the template's size (or
    /// <paramref name="sizeOverride"/>).</summary>
    public Button MakeButton(string? templateName, string text, Vector2? sizeOverride = null)
    {
        var button = new Button { Text = text, ClipText = true, FocusMode = Control.FocusModeEnum.None };
        UiTemplate? t = Styles[templateName] ?? Styles[StandIn(templateName)];
        // A template without a font draws no text (the picture is the label); the text stays as the tooltip.
        if (t?.Text("Font.Name") is "none")
            (button.Text, button.TooltipText) = ("", text);
        // A template without a picture lets its text run past the box, centred, as a caption does.
        if (t?.TextureName is null)
            button.ClipText = false;
        var size = sizeOverride ?? (t?.Point("Size") is var (w, h) ? new Vector2(w, h) : new Vector2(64, 21));
        Texture2D? sheet = Texture(t?.TextureName);
        Vector2 region = size;
        // The *_WIDE sheets (the creation step buttons) are drawn narrow, 38 x 52, for a client that stretches its
        // 4:3 layout across a 16:9 screen. We keep the layout 4:3 at any window shape, so the picture is drawn 4/3 as
        // wide instead (round again), about its centre (ours).
        if (IsWide(t?.TextureName))
        {
            size = new Vector2(MathF.Round(size.X * 4 / 3f), size.Y);
            button.SetMeta(Widened, (size.X - region.X) / 2);
        }
        foreach ((string state, string path) in new[]
        {
            ("normal", "Normal"), ("hover", "NormalHighlit"), ("pressed", "Pressed"), ("hover_pressed", "PressedHighlit"),
            ("disabled", "Disabled"), ("focus", ""),
        })
        {
            StyleBox box = sheet is not null && t is not null && path.Length > 0 && t.Point("Texture." + path) is var (x, y)
                ? new StyleBoxTexture { Texture = sheet, RegionRect = new Rect2(x, y, region), DrawCenter = true }
                : new StyleBoxEmpty();
            // No padding: the text centres in the picture, as retail's does (a taller box would show the next state's).
            box.ContentMarginTop = box.ContentMarginBottom = 0;
            box.ContentMarginLeft = box.ContentMarginRight = 2;
            button.AddThemeStyleboxOverride(state, box);
        }
        if (t is not null)
        {
            SetColour(button, "font_color", t.Colour("Font.ColorNormal"));
            SetColour(button, "font_focus_color", t.Colour("Font.ColorNormal"));
            SetColour(button, "font_hover_color", t.Colour("Font.ColorHighlit"));
            SetColour(button, "font_pressed_color", t.Colour("Font.ColorPressed"));
            SetColour(button, "font_hover_pressed_color", t.Colour("Font.ColorPressed"));
            SetColour(button, "font_disabled_color", t.Colour("Font.ColorDisabled"));
            button.AddThemeFontSizeOverride("font_size", FontSize(t.Text("Font.Name")));
        }
        // Sized last: before the styles, the default theme's larger minimum would win.
        button.CustomMinimumSize = size;
        return Keep(button, size);
    }

    // character_customize.xml names arrow templates styles.xml doesn't have (the file isn't one the client includes:
    // pregame/uimain.xml lists character_customize_basic.xml instead): the stats dialog's small arrows stand in (ours).
    private static string? StandIn(string? name) => name switch
    {
        "left_arrow_button" => "button_pregame_mini_left",
        "right_arrow_button" => "button_pregame_mini_right",
        _ => null,
    };

    private static Label MakeLabel(UiControl c)
    {
        var label = new Label
        {
            Text = c.Text("Data") ?? "",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ClipText = true,
            HorizontalAlignment = c.Flag("Alignment.CenterHorizontally") ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetColour(label, "font_color", c.Colour("Color"));
        label.AddThemeFontSizeOverride("font_size", FontSize(c.Text("FontName")));
        return Keep(label, new Vector2(c.Width ?? 120, c.Height ?? 16));   // after the font, which sets the minimum
    }

    private RichTextLabel MakeTextArea(UiControl c)
    {
        UiTemplate? t = Styles[c.Template];
        var text = new RichTextLabel
        {
            Size = new Vector2(c.Width ?? 200, c.Height ?? 100),
            ScrollActive = true,
            FitContent = false,
            MouseFilter = Control.MouseFilterEnum.Pass,
        };
        var pad = new StyleBoxEmpty
        {
            ContentMarginLeft = t?.Int("TextOffset.X") ?? 0,
            ContentMarginTop = t?.Int("TextOffset.Y") ?? 0,
            ContentMarginRight = 4,
        };
        text.AddThemeStyleboxOverride("normal", pad);
        SetColour(text, "default_color", t?.Colour("Font.ColorNormal"));
        text.AddThemeFontSizeOverride("normal_font_size", FontSize(t?.Text("Font.Name")));
        return Keep(text, new Vector2(c.Width ?? 200, c.Height ?? 100));
    }

    private LineEdit MakeEditBox(UiControl c)
    {
        UiTemplate? t = Styles[c.Template];
        var edit = new LineEdit
        {
            MaxLength = c.Int("MaxCharacters") ?? 20,
            Flat = true,
        };
        var pad = new StyleBoxEmpty { ContentMarginLeft = t?.Int("TextOffset.X") ?? 0, ContentMarginTop = t?.Int("TextOffset.Y") ?? 0 };
        edit.AddThemeStyleboxOverride("normal", pad);
        edit.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        edit.AddThemeStyleboxOverride("read_only", pad);
        SetColour(edit, "font_color", t?.Colour("Font.ColorActive"));
        SetColour(edit, "font_placeholder_color", t?.Colour("Font.ColorNormal"));
        edit.AddThemeFontSizeOverride("font_size", FontSize(t?.Text("Font.Name")));
        return Keep(edit, new Vector2(c.Width ?? 150, c.Height ?? 28));
    }

    // The slider: its HorizontalResizeImage bar (a left cap, a repeated middle, a right cap; on the install's sheet the
    // caps are arrow buttons) and its indicator picture.
    private RetailSlider MakeSlider(UiControl c)
    {
        UiTemplate? t = Styles[c.Template];
        UiTemplate? bar = Styles[t?.Text("BackgroundHResizeTemplate")];
        UiTemplate? knob = Styles[t?.Text("ImageAreaTemplate")];
        return new RetailSlider(Texture(bar?.TextureName), bar, Texture(knob?.TextureName), knob,
            c.Int("Width") ?? 160, t?.Int("Height") ?? 16);
    }

    private NineFrame? MakeFrame(UiControl c)
    {
        UiTemplate? t = Styles[c.Template];
        return Texture(t?.TextureName) is { } sheet && t is not null
            ? new NineFrame(sheet, t) { Size = new Vector2(c.Width ?? 200, c.Height ?? 100) }
            : null;
    }

    private const string Widened = "ui_widened";

    private bool IsWide(string? texture) =>
        texture is not null && _assets.Textures.TryGetValue(texture, out string? file)
        && System.IO.Path.GetFileNameWithoutExtension(UiAssets.FileName(file)).EndsWith("_WIDE", StringComparison.OrdinalIgnoreCase);

    // The layout's size, set again once the control is in the tree: set before, it is held to the default theme's
    // minimum (a 21-pixel button came out 31 tall, the 16-pixel captions too, pushing their text down and off).
    // Called again, the latest size wins.
    public static T Keep<T>(T control, Vector2 size) where T : Control
    {
        control.Size = size;
        if (!control.HasMeta(KeptSize))
            control.TreeEntered += () => Callable.From(() => control.Size = (Vector2)control.GetMeta(KeptSize)).CallDeferred();
        control.SetMeta(KeptSize, size);
        return control;
    }

    private const string KeptSize = "ui_kept_size";

    private static void SetColour(Control control, string name, (int R, int G, int B, int A)? colour)
    {
        if (colour is var (r, g, b, a))
            control.AddThemeColorOverride(name, Color.Color8((byte)r, (byte)g, (byte)b, (byte)a));
    }

    // Ours: Godot's font at about the pixel height of each of the install's bitmap fonts.
    public static int FontSize(string? font) => font?.ToLowerInvariant() switch
    {
        "arial9" or "button_small" => 11,
        "medium" or "arial11" => 12,
        "button_large" => 12,
        "arial14" or "med_gold" => 15,
        "large_gold" => 18,
        _ => 13,
    };
}

/// <summary>A HorizontalSlider: the bar's left and right caps (arrows that step the value: ours, retail's are drawn
/// the same way), the middle slice repeated under the track, and the indicator as the grabber.</summary>
public partial class RetailSlider : Control
{
    public HSlider Slider { get; }

    public RetailSlider(Texture2D? sheet, UiTemplate? bar, Texture2D? knobSheet, UiTemplate? knob, int width, int height)
    {
        Size = CustomMinimumSize = new Vector2(width, height);
        int left = bar?.Int("LeftWidth") ?? 0, right = bar?.Int("RightWidth") ?? 0, repeat = bar?.Int("RepeatWidth") ?? 0;
        Slider = new HSlider { Position = new Vector2(left, 0), Size = new Vector2(width - left - right, height),
            FocusMode = FocusModeEnum.None };
        if (sheet is not null && bar is not null)
        {
            if (repeat > 0 && bar.Point("Texture.Repeat") is var (rx, ry))
            {
                var track = new StyleBoxTexture { Texture = sheet, RegionRect = new Rect2(rx, ry, repeat, height),
                    AxisStretchHorizontal = StyleBoxTexture.AxisStretchMode.Tile, ContentMarginTop = height / 2f,
                    ContentMarginBottom = height / 2f };
                Slider.AddThemeStyleboxOverride("slider", track);
            }
            Slider.AddThemeStyleboxOverride("grabber_area", new StyleBoxEmpty());
            Slider.AddThemeStyleboxOverride("grabber_area_highlight", new StyleBoxEmpty());
            Cap(sheet, bar.Point("Texture.Left"), new Vector2(0, 0), left, height, -1);
            Cap(sheet, bar.Point("Texture.Right"), new Vector2(width - right, 0), right, height, +1);
        }
        if (knobSheet is not null && knob?.Point("Size") is var (kw, kh))
        {
            var region = new AtlasTexture { Atlas = knobSheet,
                Region = new Rect2(knob.Int("TopLeft.X") ?? 0, knob.Int("TopLeft.Y") ?? 0, kw, kh) };
            Slider.AddThemeIconOverride("grabber", region);
            Slider.AddThemeIconOverride("grabber_highlight", region);
        }
        AddChild(Slider);
    }

    private void Cap(Texture2D sheet, (int X, int Y)? at, Vector2 position, int w, int h, int step)
    {
        if (at is not var (x, y) || w <= 0)
            return;
        var cap = new TextureButton { Position = position, Size = new Vector2(w, h), FocusMode = FocusModeEnum.None,
            TextureNormal = new AtlasTexture { Atlas = sheet, Region = new Rect2(x, y, w, h) } };
        cap.Pressed += () => Slider.Value += step * Slider.Step;
        AddChild(cap);
    }
}

/// <summary>A built window: its nodes by ControlId and Adapter.</summary>
public sealed class RetailWindow(UiWindow window)
{
    private readonly List<(UiControl Control, Control Node)> _nodes = [];

    public UiWindow Layout { get; } = window;
    public List<UiControl> Skipped { get; } = [];

    internal void Add(UiControl c, Control node) => _nodes.Add((c, node));

    public T? Get<T>(string id) where T : Control => _nodes.FirstOrDefault(n => n.Control.Id == id).Node as T;

    public IEnumerable<T> All<T>(string id) where T : Control => _nodes.Where(n => n.Control.Id == id).Select(n => n.Node).OfType<T>();

    public T? ByAdapter<T>(string adapter) where T : Control => _nodes.FirstOrDefault(n => n.Control.Adapter == adapter).Node as T;

    public IEnumerable<(UiControl Control, Control Node)> Nodes => _nodes;
}

/// <summary>A FullResizeImage dialog frame: nine pictures from one sheet (corners at their size, edges and middle
/// stretched to fill).</summary>
public partial class NineFrame : Control
{
    private readonly Texture2D _sheet;
    private readonly UiTemplate _t;

    public NineFrame(Texture2D sheet, UiTemplate template)
    {
        (_sheet, _t) = (sheet, template);
        MouseFilter = MouseFilterEnum.Stop;   // a dialog takes the clicks on it
    }

    public override void _Draw()
    {
        float lw = _t.Int("LeftWidth") ?? 40, mw = _t.Int("MiddleWidth") ?? 40, rw = _t.Int("RightWidth") ?? 40;
        float th = _t.Int("TopHeight") ?? 40, mh = _t.Int("MiddleHeight") ?? 40, bh = _t.Int("BottomHeight") ?? 40;
        float[] xs = [0, lw, Size.X - rw], ws = [lw, Size.X - lw - rw, rw], sw = [lw, mw, rw];
        float[] ys = [0, th, Size.Y - bh], hs = [th, Size.Y - th - bh, bh], sh = [th, mh, bh];
        string[] rows = ["Top", "Middle", "Bottom"], cols = ["Left", "Middle", "Right"];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                if (_t.Point($"Texture.{rows[r]}{cols[c]}") is var (x, y) && ws[c] > 0 && hs[r] > 0)
                    DrawTextureRectRegion(_sheet, new Rect2(xs[c], ys[r], ws[c], hs[r]), new Rect2(x, y, sw[c], sh[r]));
    }
}
