// SPDX-License-Identifier: GPL-3.0-or-later
//
// The player's client settings, saved between sessions in Godot's per-user data folder
// (user://settings.cfg). Small for now; the settings UI comes with the HUD work (roadmap M9).

using System.Collections.Generic;
using System.Linq;
using Godot;

namespace EodClient;

public static class ClientSettings
{
    private const string Path = "user://settings.cfg";

    /// <summary>View distance as a multiple of the zone's own (SECTOR.DAT [fog] clip). "Classic" (1×)
    /// is what the original client drew; the longer ones are ours.</summary>
    public static readonly (string Label, float Multiple)[] ViewDistances =
        [("classic", 1f), ("x1.5", 1.5f), ("x2", 2f), ("x4", 4f)];

    public static int ViewDistance
    {
        get => System.Math.Clamp(Load().GetValue("graphics", "view_distance", 0).AsInt32(), 0, ViewDistances.Length - 1);
        set
        {
            ConfigFile cfg = Load();
            cfg.SetValue("graphics", "view_distance", value);
            cfg.Save(Path);
        }
    }

    /// <summary>How far away trees are drawn, in metres; 0 = as far as everything else (to the fog, retail's).
    /// Trees are the world's biggest drawing cost: at 250 m a wide view takes about a fifth less GPU time
    /// (tools/perf.sh, 2026-12-20). The shorter ones are ours.</summary>
    public static readonly (string Label, float Metres)[] TreeDistances =
        [("Full (to the fog)", 0f), ("600 m", 600f), ("400 m", 400f), ("250 m", 250f)];

    public static int TreeDistance
    {
        get => System.Math.Clamp(Load().GetValue("graphics", "tree_distance", 0).AsInt32(), 0, TreeDistances.Length - 1);
        set => Save("tree_distance", value);
    }

    /// <summary>The 3D scene's resolution as a share of the window's, scaled up with AMD FSR 1 (the interface stays at full
    /// resolution). The frame is pixel-bound: at 3440×1440 full screen the GPU takes 17 ms a frame, and 63% brings it to
    /// 9 ms (crowd benchmark, 2026-12-20). Below 100% is ours: the original client drew at the window's size.</summary>
    public static readonly (string Label, float Scale)[] RenderScales =
        [("100% (full)", 1f), ("85%", 0.85f), ("75%", 0.75f), ("67%", 0.67f), ("50%", 0.5f)];

    public static int RenderScale
    {
        get => System.Math.Clamp(Load().GetValue("graphics", "render_scale", 0).AsInt32(), 0, RenderScales.Length - 1);
        set => Save("render_scale", value);
    }

    /// <summary>Applies <see cref="RenderScale"/> to a viewport (the window's): FSR 1 upscaling below 100%.</summary>
    public static void ApplyRenderScale(Viewport viewport)
    {
        float scale = RenderScales[RenderScale].Scale;
        viewport.Scaling3DMode = scale < 1f ? Viewport.Scaling3DModeEnum.Fsr : Viewport.Scaling3DModeEnum.Bilinear;
        viewport.Scaling3DScale = scale;
    }

    /// <summary>The settings that trade frame time for looks, together (Settings → Graphics). The look's style switches
    /// (classic or modern lighting, particles, doors, the Manuscript look) aren't part of it: they're a choice of look, not
    /// of speed. Sun shadows apply only with modern lighting.</summary>
    public sealed record GraphicsSet(SmoothingKind Smoothing, bool SunShadows, int TreeDistance, int ViewDistance, int RenderScale = 0)
    {
        public string Encode() => $"{Smoothing},{(SunShadows ? 1 : 0)},{TreeDistance},{ViewDistance},{RenderScale}";

        // A set saved before the 3D resolution existed has 4 fields: full resolution.
        public static GraphicsSet? Decode(string s)
        {
            string[] f = s.Split(',');
            int scale = 0;
            return f.Length is 4 or 5 && System.Enum.TryParse(f[0], out SmoothingKind k) && int.TryParse(f[1], out int shadows)
                && int.TryParse(f[2], out int trees) && int.TryParse(f[3], out int view)
                && trees >= 0 && trees < TreeDistances.Length && view >= 0 && view < ViewDistances.Length
                && (f.Length == 4 || int.TryParse(f[4], out scale) && scale >= 0 && scale < RenderScales.Length)
                ? new GraphicsSet(k, shadows != 0, trees, view, scale) : null;
        }
    }

    /// <summary>The built-in sets (ours). Balanced is the defaults, so a new player starts on it. Measured on the benchmark
    /// poses (tools/perf.sh, 2026-12-20): MSAA 4x costs 3-9 ms a frame over FXAA, sun shadows 2-3 ms, trees to 250 m
    /// save up to 2 ms on a wide view; the 3D at 75% roughly halves the GPU's pixel work.</summary>
    public static readonly (string Name, GraphicsSet Set)[] GraphicsPresets =
    [
        ("Performance", new(SmoothingKind.Off, false, 3, 0, 2)),
        ("Balanced", new(SmoothingKind.Fxaa, true, 0, 0)),
        ("Best visual", new(SmoothingKind.Msaa4x, true, 0, 2)),
    ];

    private const string GraphicsSetsSection = "graphics_sets";

    public static GraphicsSet CurrentGraphics => new(Smoothing, SunShadows, TreeDistance, ViewDistance, RenderScale);

    /// <summary>Sets them all at once (the caller applies smoothing and raises <see cref="Changed"/>).</summary>
    public static void SetGraphics(GraphicsSet g)
    {
        ConfigFile cfg = Load();
        cfg.SetValue("graphics", "smoothing", g.Smoothing.ToString());
        cfg.SetValue("graphics", "sun_shadows", g.SunShadows);
        cfg.SetValue("graphics", "tree_distance", g.TreeDistance);
        cfg.SetValue("graphics", "view_distance", g.ViewDistance);
        cfg.SetValue("graphics", "render_scale", g.RenderScale);
        cfg.Save(Path);
    }

    /// <summary>The player's own saved sets, by name (Settings → Graphics → Save).</summary>
    public static List<(string Name, GraphicsSet Set)> SavedGraphics()
    {
        ConfigFile cfg = Load();
        var list = new List<(string, GraphicsSet)>();
        if (cfg.HasSection(GraphicsSetsSection))
            foreach (string name in cfg.GetSectionKeys(GraphicsSetsSection))
                if (GraphicsSet.Decode(cfg.GetValue(GraphicsSetsSection, name).AsString()) is { } g)
                    list.Add((name, g));
        return list;
    }

    public static void SaveGraphicsSet(string name, GraphicsSet g)
    {
        ConfigFile cfg = Load();
        cfg.SetValue(GraphicsSetsSection, name, g.Encode());
        cfg.Save(Path);
    }

    public static void DeleteGraphicsSet(string name)
    {
        ConfigFile cfg = Load();
        if (cfg.HasSectionKey(GraphicsSetsSection, name))
            cfg.EraseSectionKey(GraphicsSetsSection, name);
        cfg.Save(Path);
    }

    /// <summary>How the world's window is shown: a normal window, a window without a frame, or fullscreen.</summary>
    public enum WindowKind { Windowed, Borderless, Fullscreen }

    public static WindowKind WindowMode
    {
        get
        {
            ConfigFile cfg = Load();
            if (System.Enum.TryParse(cfg.GetValue("graphics", "window_mode", "").AsString(), out WindowKind k))
                return k;
            // Before window_mode there was only a fullscreen switch.
            return cfg.GetValue("graphics", "fullscreen", false).AsBool() ? WindowKind.Fullscreen : WindowKind.Windowed;
        }
        set => Save("window_mode", value.ToString());
    }

    /// <summary>Fullscreen (F11) or not; turning it off goes back to a normal window.</summary>
    public static bool Fullscreen
    {
        get => WindowMode == WindowKind.Fullscreen;
        set => WindowMode = value ? WindowKind.Fullscreen : WindowKind.Windowed;
    }

    /// <summary>Frames per second: 0 = the monitor's refresh rate (vsync), -1 = unlimited.</summary>
    public static int FrameCap
    {
        get => Load().GetValue("graphics", "frame_cap", 0).AsInt32();
        set => Save("frame_cap", value);
    }

    /// <summary>Applies <see cref="FrameCap"/> (vsync for 0; otherwise vsync off and the engine's cap).</summary>
    public static void ApplyFrameCap()
    {
        int cap = FrameCap;
        Engine.MaxFps = cap > 0 ? cap : 0;
        if (DisplayServer.GetName() != "headless")
            DisplayServer.WindowSetVsyncMode(cap == 0 ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
    }

    /// <summary>Edge smoothing (anti-aliasing) of the 3D view; FXAA by default (owner, 2026-12-20). MSAA samples every edge several times (4x is what the project
    /// shipped with; on a wide view it costs up to 5 ms a frame, tools/perf.sh); FXAA blurs edges after the frame (cheap,
    /// softer textures).</summary>
    public enum SmoothingKind { Off, Fxaa, Msaa2x, Msaa4x }

    public static SmoothingKind Smoothing
    {
        get => System.Enum.TryParse(Load().GetValue("graphics", "smoothing", "").AsString(), out SmoothingKind k) ? k : SmoothingKind.Fxaa;
        set => Save("smoothing", value.ToString());
    }

    /// <summary>Applies <see cref="Smoothing"/> to a viewport (the window's, for the world).</summary>
    public static void ApplySmoothing(Viewport viewport)
    {
        ApplySmoothing(viewport, Smoothing);
        ApplyRenderScale(viewport);   // the window's other 3D drawing setting, applied with it
    }

    public static void ApplySmoothing(Viewport viewport, SmoothingKind kind)
    {
        EodClient.ManuscriptLook.Msaa = kind is SmoothingKind.Msaa2x or SmoothingKind.Msaa4x;   // cut-out edges follow (WorldView.UpdateManuscript)
        viewport.Msaa3D = kind switch
        {
            SmoothingKind.Msaa2x => Viewport.Msaa.Msaa2X,
            SmoothingKind.Msaa4x => Viewport.Msaa.Msaa4X,
            _ => Viewport.Msaa.Disabled,
        };
        viewport.ScreenSpaceAA = kind == SmoothingKind.Fxaa ? Viewport.ScreenSpaceAAEnum.Fxaa : Viewport.ScreenSpaceAAEnum.Disabled;
    }

    /// <summary>Window size in pixels (what is rendered), e.g. 1600×900; null = fit the screen.
    /// Set with --window WxH (tools/play.sh play --window 1600x900); --window max clears it.</summary>
    public static Vector2I? WindowSize
    {
        get => ParseSize(Load().GetValue("graphics", "window_size", "").AsString());
        set
        {
            Save("window_size", value is Vector2I v ? $"{v.X}x{v.Y}" : "");
            ForgetWindowPlace();   // a chosen size replaces where the player last left the window
        }
    }

    /// <summary>Where the player last left the game window in window mode (moved, resized or maximised by hand), restored
    /// at the next start; null until then, or after a size is chosen in Settings. The screen is found again from the
    /// rectangle, so a monitor that's gone falls back to the default placement.</summary>
    public static (Rect2I Rect, bool Maximised)? WindowPlace
    {
        get
        {
            ConfigFile cfg = Load();
            if (!cfg.HasSectionKey("graphics", "window_rect"))
                return null;
            Rect2I r = cfg.GetValue("graphics", "window_rect").AsRect2I();
            return r.Size.X > 0 && r.Size.Y > 0 ? (r, cfg.GetValue("graphics", "window_maximised", false).AsBool()) : null;
        }
    }

    private static void ForgetWindowPlace()
    {
        ConfigFile cfg = Load();
        if (!cfg.HasSectionKey("graphics", "window_rect"))
            return;
        cfg.EraseSectionKey("graphics", "window_rect");
        cfg.EraseSectionKey("graphics", "window_maximised");
        cfg.Save(Path);
    }

    /// <summary>True while the window shows the player's own window mode (not the small login window, not headless), so
    /// a move or resize then is the player's and worth remembering.</summary>
    public static bool TrackWindow { get; private set; }

    /// <summary>Stores the window's place if the player moved or resized it (window mode only; fullscreen and borderless
    /// remember just the screen). Called on resize, every second while the window moves, and on quit.</summary>
    public static void RememberWindow()
    {
        if (!TrackWindow || DisplayServer.GetName() == "headless")
            return;
        DisplayServer.WindowMode mode = DisplayServer.WindowGetMode();
        if (mode == DisplayServer.WindowMode.Minimized)
            return;
        ConfigFile cfg = Load();
        if (WindowMode != WindowKind.Windowed || mode is DisplayServer.WindowMode.Fullscreen or DisplayServer.WindowMode.ExclusiveFullscreen)
        {
            int screen = DisplayServer.WindowGetCurrentScreen();
            if (cfg.GetValue("graphics", "window_screen", -1).AsInt32() == screen)
                return;
            cfg.SetValue("graphics", "window_screen", screen);
            cfg.Save(Path);
            return;
        }
        bool maximised = mode == DisplayServer.WindowMode.Maximized;
        var rect = new Rect2I(DisplayServer.WindowGetPosition(), DisplayServer.WindowGetSize());
        if (maximised && WindowPlace is { } before)
            rect = before.Rect;   // keep the size it had before, for un-maximising; only the flag and the screen change
        if (maximised && ScreenOf(rect) != DisplayServer.WindowGetCurrentScreen())
            rect = new Rect2I(DisplayServer.WindowGetPosition(), rect.Size);   // maximised on another screen: remember that one
        if (WindowPlace is { } same && same.Rect == rect && same.Maximised == maximised)
            return;
        cfg.SetValue("graphics", "window_rect", rect);
        cfg.SetValue("graphics", "window_maximised", maximised);
        cfg.SetValue("graphics", "window_screen", DisplayServer.WindowGetCurrentScreen());
        cfg.Save(Path);
    }

    /// <summary>The screen whose usable area holds the rectangle's centre, or null (that monitor is gone).</summary>
    public static int? ScreenOf(Rect2I rect)
    {
        Vector2I centre = rect.Position + rect.Size / 2;
        for (int s = 0; s < DisplayServer.GetScreenCount(); s++)
            if (DisplayServer.ScreenGetUsableRect(s).HasPoint(centre))
                return s;
        return null;
    }

    /// <summary>The rectangle fitted inside <paramref name="area"/>: no bigger, and moved in if it hangs over an edge.</summary>
    public static Rect2I FitInside(Rect2I rect, Rect2I area)
    {
        var size = new Vector2I(System.Math.Min(rect.Size.X, area.Size.X), System.Math.Min(rect.Size.Y, area.Size.Y));
        var at = new Vector2I(System.Math.Clamp(rect.Position.X, area.Position.X, area.End.X - size.X),
            System.Math.Clamp(rect.Position.Y, area.Position.Y, area.End.Y - size.Y));
        return new Rect2I(at, size);
    }

    // The screen remembered for fullscreen and borderless, if it still exists.
    private static int? RememberedScreen()
    {
        int s = Load().GetValue("graphics", "window_screen", -1).AsInt32();
        return s >= 0 && s < DisplayServer.GetScreenCount() ? s : null;
    }

    /// <summary>"1600x900" → (1600, 900); anything else (including "max") → null.</summary>
    public static Vector2I? ParseSize(string text)
    {
        string[] wh = text.ToLowerInvariant().Split('x');
        return wh.Length == 2 && int.TryParse(wh[0], out int w) && int.TryParse(wh[1], out int h) && w >= 320 && h >= 240
            ? new Vector2I(w, h) : null;
    }

    public const float MinFieldOfView = 60, MaxFieldOfView = 130, RetailFieldOfView = 79.6f;

    /// <summary>The camera's HORIZONTAL field of view in degrees; the vertical follows the window's shape, so a wider
    /// window sees the same width and less height. Retail has no such option: its camera is fixed at 79.6 degrees across
    /// (daoc-re RE/72, W29), our default; the slider is ours. A vertical angle saved before (field_of_view) is read as
    /// the same width on a 16:9 window, so a player's chosen view doesn't change.</summary>
    public static float FieldOfView
    {
        get
        {
            ConfigFile cfg = Load();
            float across = cfg.HasSectionKey("graphics", "field_of_view_across")
                ? (float)cfg.GetValue("graphics", "field_of_view_across").AsDouble()
                : cfg.HasSectionKey("graphics", "field_of_view")
                    ? AcrossFromVertical((float)cfg.GetValue("graphics", "field_of_view").AsDouble(), 16f / 9f)
                    : RetailFieldOfView;
            return System.Math.Clamp(across, MinFieldOfView, MaxFieldOfView);
        }
        set => Save("field_of_view_across", value);
    }

    /// <summary>The angle across for a vertical one on a window of the given width / height.</summary>
    public static float AcrossFromVertical(float verticalDegrees, float aspect) =>
        (float)(2 * System.Math.Atan(System.Math.Tan(verticalDegrees * System.Math.PI / 360) * aspect) * 180 / System.Math.PI);

    /// <summary>Raised when a setting changes; <c>display</c> is true when the window mode did.</summary>
    public static event System.Action<bool>? Changed;

    public static void NotifyChanged(bool display) => Changed?.Invoke(display);

    /// <summary>Whose names show over heads: retail's Game Options "Display Names" switches (and /shownames,
    /// /hidenames). Group and guild members count as players until the client tracks groups and guilds.</summary>
    [System.Flags]
    public enum NameKinds
    {
        None = 0, Monsters = 1, Gravestones = 2, Players = 4, Self = 8, Groupmates = 16, Guildmates = 32, Enemies = 64,
        Default = Monsters | Gravestones | Players | Groupmates | Guildmates | Enemies,   // retail: all but your own
    }

    public static NameKinds ShowNames
    {
        get => (NameKinds)Load().GetValue("game", "show_names", (int)NameKinds.Default).AsInt32();
        set => SaveIn("game", "show_names", (int)value);
    }

    /// <summary>The compass strip over the quickbars (retail's Interface Elements → COMPASS). Ours starts shown; retail's
    /// default.ini starts it hidden.</summary>
    public static bool ShowCompass
    {
        get => Load().GetValue("game", "compass", true).AsBool();
        set => SaveIn("game", "compass", value);
    }

    /// <summary>Chat lines hide 90 s after they arrive while the window shows the newest (retail, RE/85). Off by default
    /// (ours, owner 2026-12-15): lines stay until scrolled away.</summary>
    public static bool ChatFade
    {
        get => Load().GetValue("game", "chat_fade", false).AsBool();
        set => SaveIn("game", "chat_fade", value);
    }

    /// <summary>The torch (T), kept between sessions as retail's user.dat `torchmode` is (per install, not per
    /// character); on for a new settings file, as retail's defaults are (daoc-re 2026-11-19).</summary>
    public static bool Torch
    {
        get => Load().GetValue("game", "torchmode", true).AsBool();
        set => SaveIn("game", "torchmode", value);
    }

    /// <summary>Music volume, 0–1 (ours: 0.7).</summary>
    public static float MusicVolume
    {
        get => Mathf.Clamp(Load().GetValue("sound", "music", 0.7f).AsSingle(), 0, 1);
        set => SaveIn("sound", "music", value);
    }

    /// <summary>Ambient music volume (sounds.dat sound_type 2), 0–1 (ours: 0.7; retail's default: unknown).</summary>
    public static float AmbientMusicVolume
    {
        get => Mathf.Clamp(Load().GetValue("sound", "ambient_music", 0.7f).AsSingle(), 0, 1);
        set => SaveIn("sound", "ambient_music", value);
    }

    /// <summary>Ambient sound volume (sounds.dat sound_type 1), 0–1 (ours: 0.8; retail's default: unknown).</summary>
    public static float AmbientSoundVolume
    {
        get => Mathf.Clamp(Load().GetValue("sound", "ambient_sound", 0.8f).AsSingle(), 0, 1);
        set => SaveIn("sound", "ambient_sound", value);
    }

    /// <summary>
    /// Which zone sounds play (make sounds with CLASSIC_CLIENT / CURRENT_CLIENT): "classic" (the zones as classic DAoC
    /// wrote them, the default) or "current" (retail 1.130's). Without the set in the library, the install's own.
    /// </summary>
    public static string ZoneSoundSet
    {
        get => Load().GetValue("sound", "zone_sounds", "classic").AsString() is "current" ? "current" : "classic";
        set => SaveIn("sound", "zone_sounds", value);
    }

    /// <summary>Mouse-look speed, a multiplier on retail's turn and tilt per pixel (0.25–3, default 1 = retail's).</summary>
    public static float MouseLookSpeed
    {
        get => Mathf.Clamp(Load().GetValue("mouse", "look_speed", 1f).AsSingle(), 0.25f, 3f);
        set => SaveIn("mouse", "look_speed", value);
    }

    /// <summary>Moving the mouse up looks down (and down looks up). Off by default.</summary>
    public static bool InvertMouse
    {
        get => Load().GetValue("mouse", "invert", false).AsBool();
        set => SaveIn("mouse", "invert", value);
    }

    /// <summary>Zoom step, a multiplier on retail's 50 units a wheel notch (0.25–2, default 1).</summary>
    public static float ZoomSpeed
    {
        get => Mathf.Clamp(Load().GetValue("mouse", "zoom_speed", 1f).AsSingle(), 0.25f, 2f);
        set => SaveIn("mouse", "zoom_speed", value);
    }

    /// <summary>Sound effects volume, 0–1 (ours: 0.8).</summary>
    public static float EffectsVolume
    {
        get => Mathf.Clamp(Load().GetValue("sound", "effects", 0.8f).AsSingle(), 0, 1);
        set => SaveIn("sound", "effects", value);
    }

    /// <summary>The clock (retail's Interface Elements → CLOCK): the game time of day. Shown by default.</summary>
    public static bool ShowClock
    {
        get => Load().GetValue("game", "clock", true).AsBool();
        set => SaveIn("game", "clock", value);
    }

    /// <summary>The classic summary (retail's `summary`: Hit, End, Pow and the Exp bubbles), our default; off, the newer
    /// new_summary_window (level and realm rank, no XP).</summary>
    public static bool ClassicSummary
    {
        get => Load().GetValue("game", "classic_summary", true).AsBool();
        set => SaveIn("game", "classic_summary", value);
    }

    /// <summary>The floating Level Exp. window (more XP bubbles; the classic summary and retail's menu bar have them too).
    /// Hidden by default, as retail's default.ini has it.</summary>
    public static bool ShowLevelXp
    {
        get => Load().GetValue("game", "level_xp", false).AsBool();
        set => SaveIn("game", "level_xp", value);
    }

    /// <summary>Retail's "Names: Colored": names in con and realm colours; off, all white.</summary>
    public static bool ColouredNames
    {
        get => Load().GetValue("game", "coloured_names", true).AsBool();
        set => SaveIn("game", "coloured_names", value);
    }

    /// <summary>The sun casts real shadows (buildings, trees). Ours: the original drew fixed ones.</summary>
    public static bool SunShadows
    {
        get => Load().GetValue("graphics", "sun_shadows", true).AsBool();
        set => Save("sun_shadows", value);
    }

    /// <summary>Shift runs four times as fast (dev). Off by default: the server's speed check exempts only
    /// GMs, and snaps back and then disconnects a player who does it.</summary>
    public static bool Sprint
    {
        get => Load().GetValue("graphics", "sprint", false).AsBool();
        set => Save("sprint", value);
    }

    /// <summary>The key layout (KeyBindings.Presets): "rpg" (the default), "mmo", "fps" or "classic".</summary>
    public static string Controls
    {
        get => Load().GetValue("controls", "preset", "rpg").AsString();
        set => SaveIn("controls", "preset", value);
    }

    /// <summary>The keyboard's size (KeyBindings.Keyboards): "full" (the default), "tkl", "75", "65" or "60".</summary>
    public static string KeyboardSize
    {
        get => Load().GetValue("controls", "keyboard", "full").AsString();
        set => SaveIn("controls", "keyboard", value);
    }

    /// <summary>
    /// A character's camera home (retail's panels file [Camera]): distance and height in game units, the orbit angle
    /// and tilt in degrees (positive tilt = above, looking down). /setcamera saves it, /resetcamera sets it to retail's
    /// 240 / 10 / 0 / 0, the Reset Camera key and entering the world apply it.
    /// </summary>
    public readonly record struct CameraHome(float Distance, float Height, float Angle, float Tilt)
    {
        /// <summary>Retail's limits for home: distance 0-500, height +-50, tilt +-80 degrees.</summary>
        public CameraHome Clamped() => new(System.Math.Clamp(Distance, 0, 500), System.Math.Clamp(Height, -50, 50),
            Angle, System.Math.Clamp(Tilt, -80, 80));
    }

    private static string CameraSection(string character) => character.Length > 0 ? $"camera {character}" : "camera";

    /// <summary>The character's saved camera home, or null: never saved. Before homes were per character, /setcamera
    /// saved one distance and pitch for everyone ([controls] camera_distance in metres, camera_pitch in radians, our
    /// sign: negative = above); that is still read for a character with none of its own.</summary>
    public static CameraHome? CameraHomeOf(string character)
    {
        ConfigFile cfg = Load();
        string section = CameraSection(character);
        if (cfg.HasSectionKey(section, "distance"))
            return new CameraHome((float)cfg.GetValue(section, "distance").AsDouble(), (float)cfg.GetValue(section, "height", 0.0).AsDouble(),
                (float)cfg.GetValue(section, "angle", 0.0).AsDouble(), (float)cfg.GetValue(section, "tilt", 0.0).AsDouble());
        if (cfg.HasSectionKey("controls", "camera_distance"))
            return new CameraHome((float)cfg.GetValue("controls", "camera_distance").AsDouble() / 0.025f, 10, 0,
                -(float)(cfg.GetValue("controls", "camera_pitch", 0.0).AsDouble() * 180 / System.Math.PI));
        return null;
    }

    /// <summary>
    /// Ours (owner 2026-12-25): the camera as it was when the character last left the world, used on entering instead of
    /// the home while <see cref="RememberCamera"/> is on. Retail always enters at the home. Kept beside the home, as last_*.
    /// </summary>
    public static bool RememberCamera
    {
        get => Load().GetValue("mouse", "remember_camera", false).AsBool();
        set => SaveIn("mouse", "remember_camera", value);
    }

    public static CameraHome? LastCameraOf(string character)
    {
        ConfigFile cfg = Load();
        string section = CameraSection(character);
        if (!cfg.HasSectionKey(section, "last_distance"))
            return null;
        return new CameraHome((float)cfg.GetValue(section, "last_distance").AsDouble(), (float)cfg.GetValue(section, "last_height", 0.0).AsDouble(),
            (float)cfg.GetValue(section, "last_angle", 0.0).AsDouble(), (float)cfg.GetValue(section, "last_tilt", 0.0).AsDouble());
    }

    public static void SaveLastCamera(string character, CameraHome camera)
    {
        ConfigFile cfg = Load();
        string section = CameraSection(character);
        cfg.SetValue(section, "last_distance", camera.Distance);
        cfg.SetValue(section, "last_height", camera.Height);
        cfg.SetValue(section, "last_angle", camera.Angle);
        cfg.SetValue(section, "last_tilt", camera.Tilt);
        cfg.Save(Path);
    }

    public static void SaveCameraHome(string character, CameraHome home)
    {
        ConfigFile cfg = Load();
        string section = CameraSection(character);
        cfg.SetValue(section, "distance", home.Distance);
        cfg.SetValue(section, "height", home.Height);
        cfg.SetValue(section, "angle", home.Angle);
        cfg.SetValue(section, "tilt", home.Tilt);
        cfg.Save(Path);
    }

    /// <summary>
    /// The scale of the game's windows (summary, target…): skin pixels to screen pixels, as retail's ui_scale
    /// (1.0–4.0; retail never goes below 1). 0 = not set: follow the screen's density (2 on a Retina display).
    /// </summary>
    public static float UiScale
    {
        get => (float)Load().GetValue("interface", "ui_scale", 0.0).AsDouble();
        set => SaveIn("interface", "ui_scale", value);
    }

    /// <summary>
    /// Classic terrain: the baked ground tiles instead of retail's default layered "Atlantis" ground (its own option has
    /// the same name). Off by default, as in retail.
    /// </summary>
    public static bool ClassicTerrain
    {
        get => Load().GetValue("graphics", "classic_terrain", false).AsBool();
        set => Save("classic_terrain", value);
    }

    /// <summary>
    /// Modern lighting: Godot's own (per-pixel, sun shadows) instead of Classic, the retail client's (per vertex, in display
    /// space, no cast shadows; ClassicLighting). Off by default: classic first.
    /// </summary>
    public static bool ModernLighting
    {
        get => Load().GetValue("graphics", "modern_lighting", false).AsBool();
        set => Save("modern_lighting", value);
    }

    /// <summary>Retail's Game Options → Spell Effect Icons: the icon grid's columns and rows (default 10 x 4; ours: 1–15
    /// columns, 1–8 rows, retail's limits aren't known).</summary>
    public static int EffectColumns
    {
        get => Mathf.Clamp(Load().GetValue("game", "effect_columns", 10).AsInt32(), 1, 15);
        set => SaveIn("game", "effect_columns", Mathf.Clamp(value, 1, 15));
    }

    public static int EffectRows
    {
        get => Mathf.Clamp(Load().GetValue("game", "effect_rows", 4).AsInt32(), 1, 8);
        set => SaveIn("game", "effect_rows", Mathf.Clamp(value, 1, 8));
    }

    /// <summary>Modern echo: a zone's sounds.dat [reverb] on effects and ambience (caves, dungeons). Off by default: retail
    /// 1.127 plays caves dry on today's Windows (heard side by side in Rugnog's Haven, owner 2026-12-02; its reverb likely needs
    /// EAX hardware, inferred).</summary>
    public static bool ModernEcho
    {
        get => Load().GetValue("sound", "modern_echo", false).AsBool();
        set => SaveIn("sound", "modern_echo", value);
    }

    /// <summary>
    /// Modern keep doors: a door without keyframes (keep pieces, a few house exteriors) (nothing moves in retail) swings open about a guessed hinge, or fades, and lets
    /// the player through while open (WorldView.DoorMotion). Off by default: classic first.
    /// </summary>
    public static bool ModernDoors
    {
        get => Load().GetValue("graphics", "modern_doors", false).AsBool();
        set => Save("modern_doors", value);
    }

    /// <summary>
    /// Modern particles: soft particles, fire and smoke cards fading out where they meet the ground or a wall instead of
    /// cutting a hard line through it (NifParticles). Off by default: retail's cards cut hard.
    /// </summary>
    public static bool ModernParticles
    {
        get => Load().GetValue("graphics", "modern_particles", false).AsBool();
        set => Save("modern_particles", value);
    }

    /// <summary>
    /// The Manuscript look: the world repainted as an illuminated manuscript (pigments, ink outlines, vellum;
    /// WorldView.Manuscript). Off by default: the classic look.
    /// </summary>
    public static bool ManuscriptLook
    {
        get => Load().GetValue("graphics", "manuscript_look", false).AsBool();
        set => Save("manuscript_look", value);
    }

    /// <summary>Where a game window was last dragged (its top-left, in skin pixels), or null: its default.</summary>
    public static Vector2? WindowPosition(string window)
    {
        ConfigFile cfg = Load();
        return cfg.HasSectionKey("windows", window) ? cfg.GetValue("windows", window).AsVector2() : null;
    }

    public static void SaveWindowPosition(string window, Vector2 position) => SaveIn("windows", window, position);

    /// <summary>A resizable game window's size in skin pixels, as the player set it, or null: its default.</summary>
    public static Vector2? PanelSize(string window)
    {
        ConfigFile cfg = Load();
        return cfg.HasSectionKey("window_size", window) ? cfg.GetValue("window_size", window).AsVector2() : null;
    }

    public static void SavePanelSize(string window, Vector2 size) => SaveIn("window_size", window, size);

    /// <summary>A character's chat tabs as ChatTabSetup lines (empty: none saved). Retail keeps them per character too
    /// (its ini [Chat]); ours by the character's name.</summary>
    public static string[] ChatTabs(string character)
    {
        ConfigFile cfg = Load();
        string key = character.ToLowerInvariant();
        return cfg.HasSectionKey("chat_tabs", key) ? cfg.GetValue("chat_tabs", key).AsStringArray() : [];
    }

    public static void SaveChatTabs(string character, string[] lines) =>
        SaveIn("chat_tabs", character.ToLowerInvariant(), lines);

    /// <summary>A game window's opacity (0.01-1), as the player set it from the window's right-click menu, or null: its
    /// default (retail's default.ini: 68%, the clock 38%, the chat tabs 58% / 38%).</summary>
    public static float? WindowAlpha(string window)
    {
        ConfigFile cfg = Load();
        return cfg.HasSectionKey("window_alpha", window) ? (float)cfg.GetValue("window_alpha", window).AsDouble() : null;
    }

    public static void SaveWindowAlpha(string window, float alpha) => SaveIn("window_alpha", window, alpha);

    /// <summary>Whether an optional window is shown (Interface Elements, the command window's buttons).</summary>
    public static bool WindowShown(string window, bool byDefault) =>
        Load().GetValue("window_shown", window, byDefault).AsBool();

    public static void SaveWindowShown(string window, bool shown) => SaveIn("window_shown", window, shown);

    /// <summary>What a character's quickbar slot holds ("bar.page.slot", 1-based), or "": see WorldView.Quickbar.</summary>
    public static string QuickbarSlot(string character, string key) =>
        Load().GetValue($"quickbar {character}", key, "").AsString();

    public static void SaveQuickbarSlot(string character, string key, string entry)
    {
        ConfigFile cfg = Load();
        if (entry.Length > 0)
            cfg.SetValue($"quickbar {character}", key, entry);
        else if (cfg.HasSectionKey($"quickbar {character}", key))
            cfg.EraseSectionKey($"quickbar {character}", key);
        cfg.Save(Path);
    }

    /// <summary>The page a character's quickbar shows (0-based).</summary>
    public static int QuickbarPage(string character, int bar) =>
        Load().GetValue($"quickbar {character}", $"page{bar + 1}", 0).AsInt32();

    public static void SaveQuickbarPage(string character, int bar, int page) =>
        SaveIn($"quickbar {character}", $"page{bar + 1}", page);

    /// <summary>Whether a quickbar shows (/quickbar): all three by default, as retail's default.ini (the 7th field of the
    /// QuickbarN= line is 1 in 50 of its 59 layouts for bar 3).</summary>
    /// <summary>The character in the world now ("" on the character screen): whose quickbar switches Settings → Game shows.</summary>
    public static string CurrentCharacter { get; set; } = "";

    public static bool QuickbarShown(string character, int bar) =>
        Load().GetValue($"quickbar {character}", $"shown{bar + 1}", true).AsBool();

    public static void SaveQuickbarShown(string character, int bar, bool shown) =>
        SaveIn($"quickbar {character}", $"shown{bar + 1}", shown);

    /// <summary>The player's own key bindings (section "keys": action name = key codes, comma-separated; empty =
    /// no key). Actions not listed use the preset's keys.</summary>
    public static Dictionary<ControlAction, Key[]> LoadKeys()
    {
        ConfigFile cfg = Load();
        var keys = new Dictionary<ControlAction, Key[]>();
        if (!cfg.HasSection("keys"))
            return keys;
        foreach (string name in cfg.GetSectionKeys("keys"))
            if (System.Enum.TryParse(name, out ControlAction action))
                keys[action] = cfg.GetValue("keys", name).AsString().Split(',', System.StringSplitOptions.RemoveEmptyEntries)
                    .Select(k => long.TryParse(k, out long code) ? (Key)code : Key.None).Where(k => k != Key.None).ToArray();
        return keys;
    }

    public static void SaveKeys(Dictionary<ControlAction, Key[]> keys)
    {
        ConfigFile cfg = Load();
        if (cfg.HasSection("keys"))
            cfg.EraseSection("keys");
        foreach ((ControlAction action, Key[] k) in keys)
            cfg.SetValue("keys", action.ToString(), string.Join(",", k.Select(x => ((long)x).ToString(System.Globalization.CultureInfo.InvariantCulture))));
        cfg.Save(Path);
    }

    /// <summary>Puts the window in the saved mode (no-op without a display, e.g. headless checks).</summary>
    public static void ApplyWindowMode()
    {
        if (DisplayServer.GetName() == "headless")
            return;
        WindowKind kind = WindowMode;
        // --window-mode windowed|borderless|fullscreen and --window-screen N (dev, e.g. benchmarks on a given monitor): for
        // this run only, the saved setting is left alone.
        string[] args = OS.GetCmdlineUserArgs();
        int at = System.Array.IndexOf(args, "--window-mode");
        if (at >= 0 && at + 1 < args.Length && System.Enum.TryParse(args[at + 1], true, out WindowKind forced))
            (kind, _forcedMode) = (forced, true);
        at = System.Array.IndexOf(args, "--window-screen");
        _forcedScreen = at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int screen) && screen >= 0
            && screen < DisplayServer.GetScreenCount() ? screen : null;
        TrackWindow = false;   // our own moves below aren't the player's
        try
        {
            ApplyMode(kind);
        }
        finally
        {
            // Once the window has settled (a frame later), moves and resizes are the player's.
            // A window placed by --window-mode/--window-screen is this run's only: never saved as the player's.
            if (_forcedScreen is null && !_forcedMode)
                Callable.From(() => TrackWindow = true).CallDeferred();
        }
    }

    private static bool _forcedMode;
    private static int? _forcedScreen;   // --window-screen: this run only, beats the remembered screen and window place

    private static void ApplyMode(WindowKind kind)
    {
        if (_forcedScreen is int forced)
        {
            // Moved while windowed (a full-screen window doesn't change monitors), then put in its mode there.
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            DisplayServer.WindowSetCurrentScreen(forced);
            if (kind == WindowKind.Windowed)
            {
                Rect2I usable = DisplayServer.ScreenGetUsableRect(forced);
                Vector2I now = DisplayServer.WindowGetSize();
                now = new Vector2I(System.Math.Min(now.X, usable.Size.X), System.Math.Min(now.Y, usable.Size.Y));
                DisplayServer.WindowSetPosition(usable.Position + (usable.Size - now) / 2);
                return;
            }
        }
        else if (kind != WindowKind.Windowed && RememberedScreen() is int remembered && remembered != DisplayServer.WindowGetCurrentScreen())
            DisplayServer.WindowSetCurrentScreen(remembered);
        if (kind == WindowKind.Fullscreen)
        {
            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, false);
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
            return;
        }
        int screen = DisplayServer.WindowGetCurrentScreen();
        if (kind == WindowKind.Borderless)
        {
            // A frameless window: the whole screen when no size is chosen, else that size, centred.
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, true);
            var area = new Rect2I(DisplayServer.ScreenGetPosition(screen), DisplayServer.ScreenGetSize(screen));
            Vector2I s = WindowSize is Vector2I w ? new Vector2I(System.Math.Min(w.X, area.Size.X), System.Math.Min(w.Y, area.Size.Y)) : area.Size;
            DisplayServer.WindowSetSize(s);
            DisplayServer.WindowSetPosition(area.Position + (area.Size - s) / 2);
            return;
        }
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, false);
        // Where the player last left it, on the same monitor if that's still there.
        if (WindowPlace is { } place && ScreenOf(place.Rect) is int placeScreen)
        {
            Rect2I fitted = FitInside(place.Rect, DisplayServer.ScreenGetUsableRect(placeScreen));
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            DisplayServer.WindowSetCurrentScreen(placeScreen);
            DisplayServer.WindowSetSize(fitted.Size);
            DisplayServer.WindowSetPosition(fitted.Position);
            if (place.Maximised)
                DisplayServer.WindowSetMode(DisplayServer.WindowMode.Maximized);
            Log.Print($"[display] window restored on screen {placeScreen}: {fitted.Position} {fitted.Size}{(place.Maximised ? ", maximised" : "")}");
            return;
        }
        if (WindowSize is Vector2I size)
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            Rect2I usable = DisplayServer.ScreenGetUsableRect(screen);
            size = new Vector2I(System.Math.Min(size.X, usable.Size.X), System.Math.Min(size.Y, usable.Size.Y));
            DisplayServer.WindowSetSize(size);
            DisplayServer.WindowSetPosition(usable.Position + (usable.Size - size) / 2);
        }
        else
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Maximized);
        }
    }

    /// <summary>The login and character screen: a form-sized window, centred, whatever the world uses.</summary>
    public static void ApplyLoginWindow()
    {
        if (DisplayServer.GetName() == "headless")
            return;
        TrackWindow = false;   // the login window's size is ours, not the player's
        int screen = DisplayServer.WindowGetCurrentScreen();
        Log.Print($"[display] screen {screen}: {DisplayServer.ScreenGetSize(screen)}, usable {DisplayServer.ScreenGetUsableRect(screen).Size}, " +
                 $"scale {DisplayServer.ScreenGetScale(screen)}");
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, false);
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        Rect2I usable = DisplayServer.ScreenGetUsableRect(DisplayServer.WindowGetCurrentScreen());
        var size = new Vector2I(System.Math.Min(900, usable.Size.X), System.Math.Min(700, usable.Size.Y));
        DisplayServer.WindowSetSize(size);
        DisplayServer.WindowSetPosition(usable.Position + (usable.Size - size) / 2);
    }

    private static void SaveIn(string section, string key, Variant value)
    {
        ConfigFile cfg = Load();
        cfg.SetValue(section, key, value);
        cfg.Save(Path);
    }

    private static string MacroSection(string character) => character.Length > 0 ? $"macros {character}" : "macros";
    private static string IgnoreSection(string character) => character.Length > 0 ? $"ignore {character}" : "ignore";

    private static string QbindSection(string character) => character.Length > 0 ? $"qbinds {character}" : "qbinds";

    /// <summary>A character's quickbinds: "bar.page.slot" → key with modifiers (Godot's keycode and modifier bits).</summary>
    public static Dictionary<string, long> QuickbindsOf(string character)
    {
        ConfigFile cfg = Load();
        string section = QbindSection(character);
        var binds = new Dictionary<string, long>();
        if (cfg.HasSection(section))
            foreach (string key in cfg.GetSectionKeys(section))
                binds[key] = cfg.GetValue(section, key).AsInt64();
        return binds;
    }

    public static void SaveQuickbinds(string character, Dictionary<string, long> binds)
    {
        ConfigFile cfg = Load();
        string section = QbindSection(character);
        if (cfg.HasSection(section))
            cfg.EraseSection(section);
        foreach ((string slot, long key) in binds)
            cfg.SetValue(section, slot, key);
        cfg.Save(Path);
    }

    /// <summary>A character's macros in order (retail: [Macros] Macro_0–99 = name,text in its ini).</summary>
    public static List<(string Name, string Text)> MacrosOf(string character)
    {
        ConfigFile cfg = Load();
        var list = new List<(string, string)>();
        for (int i = 0; i < 100; i++)
        {
            string v = cfg.GetValue(MacroSection(character), i.ToString(), "").AsString();
            if (v.Length == 0)
                break;
            int comma = v.IndexOf(',');
            list.Add(comma < 0 ? (v, "") : (v[..comma], v[(comma + 1)..]));
        }
        return list;
    }

    public static void SaveMacros(string character, IReadOnlyList<(string Name, string Text)> macros)
    {
        ConfigFile cfg = Load();
        if (cfg.HasSection(MacroSection(character)))
            cfg.EraseSection(MacroSection(character));
        for (int i = 0; i < macros.Count && i < 100; i++)
            cfg.SetValue(MacroSection(character), i.ToString(), $"{macros[i].Name},{macros[i].Text}");
        cfg.Save(Path);
    }

    /// <summary>A character's local ignore list (retail keeps one per character, [ignorelist] in its .ign file).</summary>
    public static List<string> IgnoreListOf(string character) =>
        [.. Load().GetValue(IgnoreSection(character), "names", new string[0]).AsStringArray()];

    public static void SaveIgnoreList(string character, IEnumerable<string> names)
    {
        ConfigFile cfg = Load();
        cfg.SetValue(IgnoreSection(character), "names", names.ToArray());
        cfg.Save(Path);
    }

    private static void Save(string key, Variant value)
    {
        ConfigFile cfg = Load();
        cfg.SetValue("graphics", key, value);
        cfg.Save(Path);
    }

    // The settings, parsed once and kept: every getter reads them, some every frame (the quickbars' 30 slots read the file
    // 30 times a frame, 3.3 ms, before this). Callers change the shared copy and save it, so it stays what the file holds;
    // the file is read again only when its modification time changes (another client on the same machine saved it), which
    // is looked at twice a second at most. The time has 1-second resolution, so a save by another process in the same
    // second as our last read is seen only at its next change.
    private static ConfigFile? _cached;
    private static ulong _cachedTime;

    private static ulong _checkedAtMs;

    private static ConfigFile Load()
    {
        // The file's time is looked at no more than twice a second (it's two file-system calls; some settings are read
        // dozens of times a frame).
        ulong nowMs = Time.GetTicksMsec();
        if (_cached is not null && nowMs - _checkedAtMs < 500)
            return _cached;
        _checkedAtMs = nowMs;
        ulong time = Godot.FileAccess.FileExists(Path) ? Godot.FileAccess.GetModifiedTime(Path) : 0;
        if (_cached is null || time != _cachedTime)
        {
            var cfg = new ConfigFile();
            cfg.Load(Path);   // missing file = defaults
            (_cached, _cachedTime) = (cfg, time);
        }
        return _cached;
    }
}
