// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: Classic or Modern lighting (ClassicLighting, Settings → Lighting; --lighting classic|modern overrides the
// setting, for paired shots). With Classic, every mesh that enters the world is drawn with the classic light (converted
// the frame after it's added, when whatever built it has set its materials), the sun casts no shadows, and the sky's
// ambient and sun colours go to the shaders as global parameters.

using System.Collections.Generic;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private readonly List<MeshInstance3D> _toLight = [];
    private const float PlayerLightHeight = 128;   // units above the feet

    // Before anything of the world is built: the shaders made from here on are classic or not.
    private void StartLighting()
    {
        string[] args = OS.GetCmdlineUserArgs();
        int at = System.Array.IndexOf(args, "--lighting");
        bool modern = at >= 0 && at + 1 < args.Length ? args[at + 1] == "modern" : ClientSettings.ModernLighting;
        ClassicLighting.On = !modern;
        _grassOff = System.Array.IndexOf(args, "--no-grass") >= 0;   // a dev run without grass (WorldView.Grass)
        Log.Print($"[world] lighting: {(modern ? "modern" : "classic")}");
        // Both: Classic converts every lit material, Modern only double-sided cut-outs (ClassicLighting.Wrap).
        GetTree().NodeAdded += QueueForLight;
        if (!ClassicLighting.On)
        {
            StartModernPlayerLight(args);
            return;
        }
        RenderingServer.GlobalShaderParameterSet("classic_units_per_metre", 1f / RegionMetresPerUnit);
        // Until a sky file sets them (none in a dungeon): the default environment's grey ambient and a white sun overhead.
        PushClassicLight(new Color(0.6f, 0.6f, 0.6f), Colors.White, Vector3.Up);
    }

    // Modern lighting's version of the client's own light at the player (Classic adds 2 / (0.006 d) per vertex): a white
    // omni light at the same height, so the ground around the player is lit as with Classic (D2, 2026-12-20: without it
    // the grass near the player was about 10% darker than Classic's; away from the player the two already matched).
    // Energy and range: the fit to Classic on the grass around the player at Prydwen (9:34 and 11:00: 93,80,64 against
    // Classic's 94,79,57; poses away from the player unchanged). --player-light ENERGY RANGE overrides them (0 = none).
    private OmniLight3D? _modernPlayerLight;
    private float _playerLightEnergy = ModernPlayerLightEnergy, _playerLightRange = ModernPlayerLightRange;
    private const float ModernPlayerLightEnergy = 1f, ModernPlayerLightRange = 20f;   // metres

    private void StartModernPlayerLight(string[] args)
    {
        int at = System.Array.IndexOf(args, "--player-light");
        if (at >= 0 && at + 2 < args.Length
            && float.TryParse(args[at + 1], System.Globalization.CultureInfo.InvariantCulture, out float e)
            && float.TryParse(args[at + 2], System.Globalization.CultureInfo.InvariantCulture, out float r))
            (_playerLightEnergy, _playerLightRange) = (e, r);
        if (_playerLightEnergy <= 0)
            return;
        _modernPlayerLight = new OmniLight3D
        {
            Name = "PlayerLight", LightColor = Colors.White, LightEnergy = _playerLightEnergy, LightSpecular = 0f,
            OmniRange = _playerLightRange, OmniAttenuation = 1f, ShadowEnabled = false,
        };
        AddChild(_modernPlayerLight);
    }

    // The player light's diffuse on our own figure (retail: a second light at the same point, diffuse 0.5 instead of 2).
    private const float OwnFigurePlayerLight = 0.5f;

    private void StopLighting()
    {
        GetTree().NodeAdded -= QueueForLight;
    }

    private void QueueForLight(Node node)
    {
        if (node is MeshInstance3D mi && IsAncestorOf(mi))
            _toLight.Add(mi);
    }

    private void UpdateLighting()
    {
        // The client's own light at the player (daoc-re RE/100 §8), following the character: at its x, y and about 128
        // units above the feet (inferred by daoc-re from z). Retail lights the player's own figure with diffuse 0.5
        // instead of 2 (OwnFigureLight).
        if (ClassicLighting.On && _body is not null)
            RenderingServer.GlobalShaderParameterSet("classic_player", _body.GlobalPosition + Vector3.Up * (PlayerLightHeight * RegionMetresPerUnit));
        if (_modernPlayerLight is not null && _body is not null)
            _modernPlayerLight.GlobalPosition = _body.GlobalPosition + Vector3.Up * (PlayerLightHeight * RegionMetresPerUnit);
        if (_toLight.Count == 0)
            return;
        foreach (MeshInstance3D mi in _toLight)
        {
            ClassicLighting.Convert(mi);
            if (ClassicLighting.On && IsInstanceValid(mi) && _ownFigure is not null && IsInstanceValid(_ownFigure) && _ownFigure.IsAncestorOf(mi))
                mi.SetInstanceShaderParameter("classic_player_gain", OwnFigurePlayerLight);
        }
        _toLight.Clear();
    }

    /// <summary>Sun shadows: the setting's, never in a dungeon, and never with Classic lighting (retail casts none).</summary>
    private bool SunShadowsOn => ClientSettings.SunShadows && !_inDungeon && !ClassicLighting.On;

    // The classic light's inputs, in display space: ambient and sun colours (already times their amounts), and the
    // direction toward the sun (Godot world space).
    private static void PushClassicLight(Color ambient, Color sun, Vector3 towardSun)
    {
        if (!ClassicLighting.On)
            return;
        RenderingServer.GlobalShaderParameterSet("classic_ambient", new Vector3(ambient.R, ambient.G, ambient.B));
        RenderingServer.GlobalShaderParameterSet("classic_sun", new Vector3(sun.R, sun.G, sun.B));
        _towardSun = towardSun.Normalized();   // also for the paper doll (reading a global back is editor-only)
        RenderingServer.GlobalShaderParameterSet("classic_sun_dir", _towardSun);
    }
}
