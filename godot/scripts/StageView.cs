// SPDX-License-Identifier: GPL-3.0-or-later
//
// A character-screen stage (docs/stages.md): the stage's scene, the character standing on its mark, and its cameras.
// The creation screen and the character list put one behind their windows; on its own (scenes/StageView.tscn) it is
// the tool for placing a stage's values by eye:
//
//   godot-mono --path godot --scene scenes/StageView.tscn -- --library private/library --stage retail-albion
//       [--model 32] [--look 44,44,20,01,00,20,00] [--camera full|face] [--turn DEGREES] [--shot out.png]
//
// --model is a Catacombs model id (Briton male 32; the race's male or female model from races.tsv), --look the seven
// appearance bytes in hex as ModelViewer takes them. Left-drag turns the character on its mark within nothing (the
// character turns, not the camera), wheel zooms within the stage's orbit limits, F toggles the face camera.
//
// Stage coordinates are the scene model's own, as converted: about a metre a unit, Y up; yaw and heading in degrees,
// 0 looking along -Z, positive turning left (Godot's); pitch positive looks up.

using System;
using System.Collections.Generic;
using System.Linq;
using DaocAssets.Library;
using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class StageView : Node3D
{
    private Camera3D _camera = null!;
    private Node3D? _scene;
    private Node3D _mark = null!;
    private Node3D? _figure;
    private Stage? _stage;
    private string _library = "";
    private string _view = "full";
    private float _turn;           // degrees the player has turned the character from the stage's heading
    private float _zoom = 1f;      // the stage camera's distance to the mark, as a factor
    private bool _dragging, _zoomDragging;
    private float _lift;           // metres the camera is raised (or lowered) by the Up/Down buttons

    public Stage? Stage => _stage;
    public string View => _view;

    public override void _Ready()
    {
        _camera = new Camera3D { Near = 0.05f, Current = true };
        AddChild(_camera);
        _mark = new Node3D { Name = "Mark" };
        AddChild(_mark);
        if (Arg("--stage") is not string name)
            return;

        // Standalone: the dev tool.
        AddLighting();
        string library = ResolvePath(Arg("--library") ?? "private/library");
        StageSet stages = LoadStages(library);
        foreach (Stage s in stages.All)
            foreach (string problem in s.Errors.Concat(s.Unknown))
                GD.PrintErr($"[stage] {problem}");
        if (stages.All.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not Stage stage)
        {
            GD.PrintErr($"[stage] no stage {name}: {string.Join(", ", stages.All.Select(s => s.Name))}");
            GetTree().Quit(1);
            return;
        }
        Log.Print($"[stage] {Show(stage, library)}");
        byte[] b = (Arg("--look") ?? "44,44,20,01,00,20,00").Split(',').Select(x => Convert.ToByte(x.Trim(), 16))
            .Concat(new byte[7]).Take(7).ToArray();
        Log.Print($"[stage] figure: {SetFigure(ushort.Parse(Arg("--model") ?? "32"), new CharacterLook(b[0], b[1], b[2], b[3], b[4], b[5], b[6]))}");
        if (float.TryParse(Arg("--turn"), System.Globalization.CultureInfo.InvariantCulture, out float turn))
            Turn(turn);
        UseCamera(Arg("--camera") ?? "full");
        if (Arg("--shot") is string shot)
            _ = ShotAndQuit(ResolvePath(shot));
    }

    /// <summary>A plain background, ambient light and sun (the scenes bring no lights; a stage's "light" lines add to
    /// these). Values ours.</summary>
    public void AddLighting()
    {
        AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = new Color(0.05f, 0.05f, 0.07f),
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.45f, 0.45f, 0.5f),
            },
        });
        AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-45, 35, 0) });
    }

    /// <summary>The client's own stages (godot/stages), then the library's, then its overrides: a later one replaces
    /// an earlier one of the same name.</summary>
    public static StageSet LoadStages(string library)
    {
        var set = new StageSet();
        set.AddFolder(ProjectSettings.GlobalizePath("res://stages"));
        if (library.Length > 0)
        {
            set.AddFolder(System.IO.Path.Combine(library, "stages"));
            set.AddFolder(System.IO.Path.Combine(library, "overrides", "stages"));
        }
        return set;
    }

    private static string[] TextureDirs(string library) =>
        [System.IO.Path.Combine(library, "overrides"), System.IO.Path.Combine(library, "textures"), library];

    /// <summary>Loads the stage's scene (an override of the same name wins) and puts the mark and camera where it says.
    /// Returns what was shown, or why not.</summary>
    public string Show(Stage stage, string library)
    {
        _stage = stage;
        _library = library;
        _scene?.QueueFree();
        _scene = null;
        string? path = new[] { System.IO.Path.Combine(library, "overrides", "models", stage.Scene + ".glb"),
                               System.IO.Path.Combine(library, "models", stage.Scene + ".glb") }
            .FirstOrDefault(System.IO.File.Exists);
        string result;
        if (path is null)
            result = $"{stage.Name}: scene {stage.Scene} not converted (make pregame)";
        else if (ModelTexturing.LoadGlb(path, TextureDirs(library)) is not Node3D scene)
            result = $"{stage.Name}: {path} failed to load";
        else
        {
            _scene = scene;
            AddChild(scene);
            MaterialAnims.Attach(scene, path);
            int systems = NifParticles.Attach(scene, path, TextureDirs(library));
            foreach (var player in scene.FindChildren("*", "AnimationPlayer", true, false).OfType<AnimationPlayer>())
                if (player.GetAnimationList() is { Length: > 0 } clips)
                {
                    player.GetAnimation(clips[0]).LoopMode = Animation.LoopModeEnum.Linear;
                    player.Play(clips[0]);
                }
            result = $"{stage.Name}: {System.IO.Path.GetFileName(path)}, {systems} particle system(s)";
        }
        foreach (StageLight l in stage.Lights)
            AddChild(new DirectionalLight3D
            {
                Name = "StageLight_" + l.Name,
                LightColor = new Color(l.R, l.G, l.B),
                LightEnergy = l.Energy,
                RotationDegrees = new Vector3(l.Pitch, l.Yaw, 0),
            });
        StageFigure mark = stage.Figure ?? new StageFigure(0, 0, 0, 0, null);
        _mark.Position = new Vector3(mark.X, mark.Y, mark.Z);
        _turn = 0;
        _zoom = 1;
        _lift = 0;
        ApplyTurn();
        UseCamera(_view);
        return result;
    }

    /// <summary>Puts a Catacombs figure for <paramref name="model"/> on the mark, in its look and worn items (the
    /// world's own assembly, FigureLook). Returns what was applied, or why nothing was.</summary>
    public string SetFigure(ushort model, CharacterLook look, IReadOnlyList<WornItem>? worn = null)
    {
        _figure?.QueueFree();
        _figure = null;
        string models = System.IO.Path.Combine(_library, "models");
        var fig3s = WorldView.ReadCataFigures(System.IO.Path.Combine(models, "catacombs.csv"));
        if (!fig3s.TryGetValue(model, out int fig3))
            return $"model {model} has no Catacombs figure (make figures)";
        string glb = System.IO.Path.Combine(models, $"cata_fig{fig3}.glb");
        string[] dirs = [System.IO.Path.Combine(_library, "overrides"), System.IO.Path.Combine(_library, "textures", "figures"),
            System.IO.Path.Combine(_library, "textures"), _library];
        if (!System.IO.File.Exists(glb) || ModelTexturing.LoadGlb(glb, dirs) is not Node3D figure)
            return $"{glb} missing or failed to load";
        float scale = WorldView.ReadFigureScales(System.IO.Path.Combine(models, "catacombs.csv")).GetValueOrDefault(model, 1f);
        figure.Scale = new Vector3(scale, scale, scale);
        figure.Rotation = new Vector3(0, Mathf.Pi, 0);   // figures face +Z; the mark's heading 0 faces -Z
        string options = System.IO.Path.Combine(models, $"fig3_{fig3}.json");
        worn ??= [];
        string applied = FigureLook.Apply(figure, options, look, dirs) +
            FigureLook.Dress(figure, options, System.IO.Path.Combine(models, "cata_items.json"), System.IO.Path.Combine(models, "cata_models.json"),
                System.IO.Path.Combine(models, "colours.json"), model, look, worn, false, false, dirs) +
            FigureLook.Gear(figure, options, System.IO.Path.Combine(models, "cata_gear.json"), System.IO.Path.Combine(models, "colours.json"),
                models, worn, 0xFF, false, false, false, dirs);
        _figure = figure;
        (_model, _options, _dirs, _worn) = (model, options, dirs, worn);
        _mark.AddChild(figure);
        string clip = ModelViewer.PlayClip(figure, _stage?.Figure?.Idle, null);
        return $"cata_fig{fig3} x{scale:0.###}{applied} {clip}";
    }

    /// <summary>Takes the figure off the mark (an empty slot on the character page).</summary>
    public void ClearFigure()
    {
        _figure?.QueueFree();
        _figure = null;
    }

    private ushort _model;
    private string _options = "";
    private string[] _dirs = [];
    private IReadOnlyList<WornItem> _worn = [];

    /// <summary>A new look on the figure already standing (no reload): face, hair, colours and sliders, and the skin
    /// tone on bare limbs.</summary>
    public void SetLook(CharacterLook look)
    {
        if (_figure is null)
            return;
        string models = System.IO.Path.Combine(_library, "models");
        FigureLook.Apply(_figure, _options, look, _dirs);
        FigureLook.Dress(_figure, _options, System.IO.Path.Combine(models, "cata_items.json"), System.IO.Path.Combine(models, "cata_models.json"),
            System.IO.Path.Combine(models, "colours.json"), _model, look, _worn, false, false, _dirs);
    }

    /// <summary>How many of each look option the standing figure's race offers (its fig3 options file); null without
    /// a figure. HairColours is per style, from style 1.</summary>
    public LookChoices? Choices()
    {
        if (_figure is null || !System.IO.File.Exists(_options))
            return null;
        using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(_options));
        var o = doc.RootElement;
        var hair = o.GetProperty("hair");
        return new LookChoices(o.GetProperty("faces").GetArrayLength(), o.GetProperty("eyes").GetArrayLength(),
            o.GetProperty("skins").GetArrayLength(), hair.GetArrayLength(),
            [.. hair.EnumerateArray().Select(h => h.GetProperty("colours").GetArrayLength())]);
    }

    /// <summary>Turns the character on its mark (degrees, positive left).</summary>
    public void Turn(float degrees)
    {
        _turn = Mathf.Wrap(_turn + degrees, -180f, 180f);
        ApplyTurn();
    }

    private void ApplyTurn() =>
        _mark.RotationDegrees = new Vector3(0, (_stage?.Figure?.Heading ?? 0) + _turn, 0);

    /// <summary>Zooms by a factor (above 1 nearer) within the stage's orbit limits.</summary>
    public void Zoom(float factor)
    {
        if (_stage is null)
            return;
        StageOrbit o = _stage.Orbit;
        _zoom = Mathf.Clamp(_zoom * factor, 1 / o.ZoomMax, 1 / o.ZoomMin);
        UseCamera(_view);
    }

    /// <summary>Raises (positive) or lowers the camera, up to half a metre either way (ours: the creation screen's
    /// Up and Down buttons; how far retail's go is unknown).</summary>
    public void Lift(float metres)
    {
        _lift = Mathf.Clamp(_lift + metres, -0.5f, 0.5f);
        UseCamera(_view);
    }

    /// <summary>The stage's own view again: character facing its mark's heading, no zoom, no lift.</summary>
    public void ResetView()
    {
        (_turn, _zoom, _lift) = (0, 1, 0);
        ApplyTurn();
        UseCamera(_view);
    }

    /// <summary>Moves to one of the stage's cameras ("full", "face"); the zoom factor slides it along its view line
    /// within the stage's orbit limits.</summary>
    public void UseCamera(string name)
    {
        _view = name;
        if ((_stage?.Camera(name) ?? _stage?.Camera("full")) is not StagePose pose)
            return;
        var at = new Vector3(pose.X, pose.Y, pose.Z);
        _camera.Rotation = new Vector3(Mathf.DegToRad(pose.Pitch), Mathf.DegToRad(pose.Yaw), 0);
        // Zoom moves along the view line, about the point the camera looks at nearest the mark.
        Vector3 forward = -_camera.Transform.Basis.Z;
        float toMark = Mathf.Max((_mark.Position - at).Dot(forward), 0.5f);
        _camera.Position = at + forward * toMark * (1 - _zoom) + Vector3.Up * _lift;
        _camera.Fov = pose.Fov;
        _faceAim = name == "face" ? FaceAim(pose) : null;
        if (_faceAim is { } aim)
            (_camera.Position, _camera.Rotation) = aim;
    }

    // The face camera follows the character's head: the stage gives its direction (yaw) and its distance from the mark,
    // the head bone (Bip01 Head, as it stands in its idle) its height, so a Troll and a Lurikeen frame alike. Null
    // without a figure or a head bone (the stage's own pose is used).
    private (Vector3 Position, Vector3 Rotation)? _faceAim;

    private (Vector3 Position, Vector3 Rotation)? FaceAim(StagePose pose)
    {
        if (_figure?.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>()
                .FirstOrDefault(k => k.FindBone(HeadBone) >= 0) is not Skeleton3D skeleton)
            return null;
        Vector3 head = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(skeleton.FindBone(HeadBone)).Origin;
        head += Vector3.Up * 0.06f;                                   // the bone sits at the neck's top: aim at the eyes
        var flat = new Vector3(pose.X - _mark.Position.X, 0, pose.Z - _mark.Position.Z);
        // Bigger races further off, smaller ones nearer, so every face fills the view alike.
        float distance = flat.Length() * _figure.Scale.X / Mathf.Max(_zoom, 0.1f);
        Vector3 at = head + flat.Normalized() * distance + Vector3.Up * distance * Mathf.Tan(Mathf.DegToRad(-pose.Pitch));
        at += Vector3.Up * _lift;
        var basis = Basis.LookingAt(head - at, Vector3.Up);
        return (at, basis.GetEuler());
    }

    private const string HeadBone = "Bip01 Head";

    public override void _UnhandledInput(InputEvent e)
    {
        if (_stage is null)
            return;
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } b:
                _dragging = b.Pressed;
                break;
            // Retail's hints: left click and drag to rotate, right click and drag to zoom; the wheel zooms too (ours).
            case InputEventMouseButton { ButtonIndex: MouseButton.Right } r:
                _zoomDragging = r.Pressed;
                break;
            case InputEventMouseMotion m when _dragging:
                Turn(m.Relative.X * 0.5f);
                break;
            case InputEventMouseMotion m when _zoomDragging:
                Zoom(Mathf.Pow(1.01f, -m.Relative.Y));
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } w:
                Zoom(w.ButtonIndex == MouseButton.WheelUp ? 1.1f : 1 / 1.1f);
                break;
            case InputEventKey { Pressed: true, Keycode: Key.F } when Arg("--stage") is not null:
                UseCamera(_view == "face" ? "full" : "face");
                break;
        }
    }

    public override void _Process(double delta)
    {
        // The head moves a little in the idle and when the character is turned: the face camera follows it, eased.
        if (_view == "face" && _stage?.Camera("face") is StagePose face && FaceAim(face) is { } aim)
        {
            float t = 1 - Mathf.Exp(-(float)delta * 6f);
            _camera.Position = _camera.Position.Lerp(aim.Position, t);
            _camera.Basis = _camera.Basis.Slerp(Basis.FromEuler(aim.Rotation), t);
        }
        MaterialAnims.Update(GetTree());
        NifParticles.UpdateTimelines(GetTree());
    }

    private async System.Threading.Tasks.Task ShotAndQuit(string path)
    {
        // A second of the scene's own animation and particles first (snow needs time to fall).
        await ToSignal(GetTree().CreateTimer(1.0), SceneTreeTimer.SignalName.Timeout);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        Image img = GetViewport().GetTexture().GetImage();
        if (System.IO.Path.GetDirectoryName(path) is { Length: > 0 } dir)
            DirAccess.MakeDirRecursiveAbsolute(dir);
        Error err = img.SavePng(path);
        Log.Print($"[stage] shot {(err == Error.Ok ? "saved" : "failed: " + err)}");
        GetTree().Quit(err == Error.Ok ? 0 : 1);
    }

    private static string? Arg(string name)
    {
        string[] args = OS.GetCmdlineUserArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    // Relative paths are from the repository root (the project is godot/).
    private static string ResolvePath(string path) =>
        System.IO.Path.IsPathRooted(path) ? path
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", path));
}

/// <summary>The look options a race offers, for the creation screen's steppers.</summary>
public sealed record LookChoices(int Faces, int Eyes, int Skins, int HairStyles, int[] HairColours);
