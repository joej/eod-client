// SPDX-License-Identifier: GPL-3.0-or-later
//
// The client's interface layout files, as the install ships them (pregame/*.xml, ui/*.xml; "DAOCUi"):
//
//   asset.xml   Font, Texture and Canvas entries: a name and the file it comes from ("ui/fonts/button_12.tga",
//               "archive://pregame/pregame.mpk:small_button.tga").
//   styles.xml  templates (ButtonTemplate, TextAreaTemplate, HorizontalSliderTemplate, ImagePickerTemplate, ...): a
//               name and nested values, e.g. a button's Size, its Font colours per state and the Texture offsets
//               of each state's picture (Normal, Pressed, NormalHighlit, PressedHighlit, Disabled).
//   <window>.xml a WindowTemplate (Name, Width, Height) holding control definitions (ButtonDef, LabelDef,
//               EditBoxDef, TextAreaDef, HorizontalSliderDef, ImagePickerDef, StaticFileImageDef, ...): a ControlId,
//               a TemplateName (or a Canvasname), a Label, an Adapter (the client's text source), a Position, and
//               sometimes a Size.
//
// Values are kept as dotted paths ("Texture.Normal.X") so any template kind reads the same way; what the
// fields mean is the caller's business. Ids repeat in places (character_creation's two description labels share
// 1064), so a window keeps its controls in order and ById gives the first.

using System.Globalization;
using System.Xml.Linq;

namespace DaocAssets.Ui;

/// <summary>A control definition in a window file. Width and Height come from a Size element or from Width/Height
/// children (labels, text areas and sliders use the latter); every other child is in Values by dotted path
/// ("Data", "Color.R", "FontName", "Background", "Numticks", "Alignment.CenterHorizontally").</summary>
public sealed record UiControl(string Kind, string? Id, string? Template, string? Canvas, string? Label,
    string? Adapter, int X, int Y, int? Width, int? Height)
{
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();

    public string? Text(string path) => Values.TryGetValue(path, out string? v) && v.Length > 0 ? v : null;

    public int? Int(string path) =>
        int.TryParse(Text(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    /// <summary>"Color" → (R, G, B, A), or null.</summary>
    public (int R, int G, int B, int A)? Colour(string path) =>
        Int(path + ".R") is int r && Int(path + ".G") is int g && Int(path + ".B") is int b
            ? (r, g, b, Int(path + ".A") ?? 255) : null;

    public bool Flag(string path) => string.Equals(Text(path), "true", StringComparison.OrdinalIgnoreCase);

    // Compared by what the record names, not the extra values (a dictionary compares by reference).
    public bool Equals(UiControl? other) =>
        other is not null && (Kind, Id, Template, Canvas, Label, Adapter, X, Y, Width, Height) ==
        (other.Kind, other.Id, other.Template, other.Canvas, other.Label, other.Adapter, other.X, other.Y, other.Width, other.Height);

    public override int GetHashCode() => HashCode.Combine(Kind, Id, Template, Canvas, Label, Adapter, X, Y);
}

/// <summary>A WindowTemplate: its size and its controls in file order.</summary>
public sealed class UiWindow
{
    public required string Name { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public required IReadOnlyList<UiControl> Controls { get; init; }

    /// <summary>The first control with this ControlId, or null.</summary>
    public UiControl? ById(string id) => Controls.FirstOrDefault(c => c.Id == id);

    /// <summary>The first control with this Adapter, or null.</summary>
    public UiControl? ByAdapter(string adapter) => Controls.FirstOrDefault(c => c.Adapter == adapter);

    /// <summary>Reads every WindowTemplate in a file (a window file usually holds one).</summary>
    public static IReadOnlyList<UiWindow> Parse(string xml)
    {
        var windows = new List<UiWindow>();
        foreach (XElement w in XDocument.Parse(xml).Root!.Elements("WindowTemplate"))
        {
            var controls = new List<UiControl>();
            foreach (XElement c in w.Elements())
            {
                if (!c.Name.LocalName.EndsWith("Def", StringComparison.Ordinal))
                    continue;
                XElement? pos = c.Element("Position");
                XElement? size = c.Element("Size");
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                UiStyles.Flatten(c, "", values);
                controls.Add(new UiControl(
                    c.Name.LocalName, Text(c, "ControlId"), Text(c, "TemplateName"), Text(c, "Canvasname"),
                    // A check box's text is its Data; adapters are AdapterName on some controls ("none" = none); the
                    // invisible buttons spell their size in lower case.
                    Text(c, "Label") ?? (c.Name.LocalName == "CheckBoxDef" ? Text(c, "Data") : null),
                    Text(c, "Adapter") ?? (Text(c, "AdapterName") is { } an && an != "none" ? an : null),
                    Int(pos, "X") ?? 0, Int(pos, "Y") ?? 0, Int(size, "X") ?? Int(c, "Width") ?? Int(c, "width"),
                    Int(size, "Y") ?? Int(c, "Height") ?? Int(c, "height"))
                {
                    Values = values,
                });
            }
            windows.Add(new UiWindow
            {
                Name = Text(w, "Name") ?? "",
                Width = Int(w, "Width") ?? 0,
                Height = Int(w, "Height") ?? 0,
                Controls = controls,
            });
        }
        return windows;
    }

    internal static string? Text(XElement? e, string child)
    {
        string? s = e?.Element(child)?.Value.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    internal static int? Int(XElement? e, string child) =>
        int.TryParse(Text(e, child), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
}

/// <summary>A template from styles.xml: its kind ("ButtonTemplate"), name and values by dotted path.</summary>
public sealed class UiTemplate
{
    public required string Kind { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyDictionary<string, string> Values { get; init; }

    public string? Text(string path) => Values.TryGetValue(path, out string? v) ? v : null;

    public int? Int(string path) =>
        int.TryParse(Text(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    /// <summary>"Size" → (Size.X, Size.Y), or null when either is missing.</summary>
    public (int X, int Y)? Point(string path) =>
        Int(path + ".X") is int x && Int(path + ".Y") is int y ? (x, y) : null;

    /// <summary>"Font.ColorNormal" → (R, G, B, A), or null.</summary>
    public (int R, int G, int B, int A)? Colour(string path) =>
        Int(path + ".R") is int r && Int(path + ".G") is int g && Int(path + ".B") is int b
            ? (r, g, b, Int(path + ".A") ?? 255) : null;

    /// <summary>The texture name a template draws from, or null for "none".</summary>
    public string? TextureName => Text("Texture.TextureName") is { } t && t != "none" ? t
        : Text("TextureName") is { } u && u != "none" ? u : null;
}

/// <summary>styles.xml: every template by name.</summary>
public sealed class UiStyles
{
    private readonly Dictionary<string, UiTemplate> _templates;

    private UiStyles(Dictionary<string, UiTemplate> templates) => _templates = templates;

    public static readonly UiStyles Empty = new(new Dictionary<string, UiTemplate>(StringComparer.OrdinalIgnoreCase));

    public int Count => _templates.Count;

    public UiTemplate? this[string? name] => name is not null && _templates.TryGetValue(name, out var t) ? t : null;

    public static UiStyles Parse(string xml)
    {
        var templates = new Dictionary<string, UiTemplate>(StringComparer.OrdinalIgnoreCase);
        foreach (XElement t in XDocument.Parse(xml).Root!.Elements())
        {
            if (UiWindow.Text(t, "Name") is not { } name)
                continue;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            Flatten(t, "", values);
            templates[name] = new UiTemplate { Kind = t.Name.LocalName, Name = name, Values = values };
        }
        return new UiStyles(templates);
    }

    internal static void Flatten(XElement e, string prefix, Dictionary<string, string> values)
    {
        foreach (XElement c in e.Elements())
        {
            string path = prefix + c.Name.LocalName;
            if (c.HasElements)
                Flatten(c, path + ".", values);
            else
                values[path] = c.Value.Trim();
        }
    }
}

/// <summary>asset.xml: fonts, textures and canvases by name, each to the file name it is read from.</summary>
public sealed class UiAssets
{
    public static readonly UiAssets Empty = new();

    public IReadOnlyDictionary<string, string> Fonts { get; private init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> Textures { get; private init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> Canvases { get; private init; } = new Dictionary<string, string>();

    public static UiAssets Parse(string xml)
    {
        var fonts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var textures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var canvases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (XElement e in XDocument.Parse(xml).Root!.Elements())
        {
            if (UiWindow.Text(e, "Name") is not { } name || UiWindow.Text(e, "File") is not { } file)
                continue;
            var into = e.Name.LocalName switch { "Font" => fonts, "Texture" => textures, "Canvas" => canvases, _ => null };
            if (into is not null)
                into[name] = file;
        }
        return new UiAssets { Fonts = fonts, Textures = textures, Canvases = canvases };
    }

    /// <summary>The bare file name of an asset reference: "archive://pregame/pregame.mpk:slider.tga" → "slider.tga",
    /// "ui/fonts/label.tga" → "label.tga".</summary>
    public static string FileName(string reference)
    {
        int colon = reference.LastIndexOf(':');
        string tail = colon >= 0 && reference.StartsWith("archive://", StringComparison.OrdinalIgnoreCase)
            ? reference[(colon + 1)..] : reference;
        return tail[(tail.LastIndexOfAny(['/', '\\']) + 1)..];
    }
}
