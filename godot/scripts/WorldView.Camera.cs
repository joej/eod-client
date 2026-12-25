// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the chase camera's home, as retail keeps it (camera note "Commands", "Saved settings"). Each character has
// one: a distance and height (game units), an orbit angle and a tilt (degrees, positive = above, looking down).
//   /setcamera       saves the current distance, height, angle and tilt as home
//   /resetcamera     sets home to 240 / height 10 / angle 0 / tilt 0, and applies it
//   Reset Camera key applies home (retail's presets: Num 5 RPG, Z MMO, X FPS; D or Home in the classic layout)
// Home is applied on entering the world and when the free-fly camera (F9) comes back. A character that never saved one
// starts at 500 / 10 / 0 / 0 (retail's new-character home; inferred by daoc-re), unless an older, shared /setcamera
// was saved (ClientSettings.CameraHomeOf).
//
// First person (camera note "Zoom", "First-person eye"; open-answers): zooming in past 50 units switches to it, zooming
// out returns to 50; a home distance under 50 starts in it. The eye is 68 units above the feet (not scaled by the model;
// +30 mounted, when mounts come), 12 above the water while swimming. Your whole body, its name plate and its shadow are
// hidden; the torch and anything else attached stays.
// Death camera (camera note "Collision", inventory row "Death camera"): when we die the camera leaves first person and,
// for 5 s, looks down at 70° from a fixed world direction (heading 0: the camera on our +y side, inferred), while its
// distance grows from 20 to 212 units over the first 2 s and then holds at 192 (both as the note gives them). After that
// it is a normal orbit (left-drag pans). Revival (release or a resurrection) returns to third person at home.
// Remember camera (Settings → Mouse; ours, off by default): the camera is saved per character whenever the view closes and
// entering the world starts there instead of at home. A zone or region change always keeps the camera (KeptCamera).
// Not yet: retail's Camera Toggle key (first → third → frozen view, inferred) and the eye under water (diving, W51).

using Godot;

namespace EodClient;

public partial class WorldView
{
    private static readonly ClientSettings.CameraHome ResetHome = new(240, 10, 0, 0);
    private static readonly ClientSettings.CameraHome NewCharacterHome = new(500, 10, 0, 0);   // inferred (daoc-re)

    // This character's home: saved, else a new character's.
    private ClientSettings.CameraHome CameraHomeNow => ClientSettings.CameraHomeOf(PlayerName) ?? NewCharacterHome;

    private double _deathCameraAt = -1;   // when the death camera began (-1: not in it)

    private void StartDeathCamera()
    {
        _deathCameraAt = _seconds;
        SetFirstPerson(false);
        Log.Print("[camera] death camera");
    }

    private void EndDeathCamera()
    {
        if (_deathCameraAt < 0)
            return;
        _deathCameraAt = -1;
        ApplyCameraHome(CameraHomeNow);
        Log.Print("[camera] death camera over: home");
    }

    // The first 5 s of the death camera: forced pitch, world direction and distance. False once it's a normal orbit.
    private bool DeathCameraForced()
    {
        if (_deathCameraAt < 0)
            return false;
        double t = _seconds - _deathCameraAt;
        if (t >= 5)
            return false;
        float units = t < 2 ? 20 + (212 - 20) * (float)(t / 2) : 192;
        _camDistance = units * RegionMetresPerUnit;
        _camPitch = -Mathf.DegToRad(70);   // our pitch is negative above
        // Heading 0: the camera on the +y side of us (region coordinates), whatever way we face.
        Vector3 away = ToGodot(0, 1, 0) - ToGodot(0, 0, 0);
        _camOrbit = Mathf.Atan2(away.X, away.Z) - _bodyYaw;   // the arm runs along the pivot's +Z, turned by body + orbit
        return true;
    }

    /// <summary>The camera from the view this one replaces (a zone or region change), instead of the home.</summary>
    public ClientSettings.CameraHome? KeptCamera { get; set; }

    /// <summary>Where the camera is now, for the next view.</summary>
    public ClientSettings.CameraHome CameraNow => CurrentCameraHome();

    /// <summary>Our own gear as last sent (0x02), for the next view: the character list's is older.</summary>
    public (System.Collections.Generic.IReadOnlyList<DaocProtocol.Packets.WornItem> Worn, bool HelmHidden, bool HoodUp, byte Weapons) GearNow =>
        (PlayerWorn, _ownHelmHidden, PlayerHoodUp, PlayerActiveWeapons);

    // Where the camera is now, as a home.
    private ClientSettings.CameraHome CurrentCameraHome() => new ClientSettings.CameraHome(
        _firstPerson ? 0 : Round(_camDistance / RegionMetresPerUnit), Round(_camHeight / RegionMetresPerUnit),
        Round(Mathf.RadToDeg(_camOrbit)), Round(-Mathf.RadToDeg(_camPitch))).Clamped();

    private static float Round(float v) => System.MathF.Round(v, 1) + 0f;   // + 0 turns -0 into 0

    private void ApplyCameraHome(ClientSettings.CameraHome home)
    {
        home = home.Clamped();
        SetFirstPerson(home.Distance < 50);
        _camDistance = Mathf.Clamp(home.Distance * RegionMetresPerUnit, CamMin, CamMax);
        _camHeight = home.Height * RegionMetresPerUnit;
        _camOrbit = Mathf.Wrap(Mathf.DegToRad(home.Angle), -Mathf.Pi, Mathf.Pi);
        _camPitch = -Mathf.DegToRad(home.Tilt);   // our pitch is negative above
        Log.Print($"[camera] home: distance {home.Distance:0}, height {home.Height:0}, angle {home.Angle:0}, tilt {home.Tilt:0}");
    }

    // Leaving the view (quit, a region change, closing the client): the camera as it is, for Remember camera. Not the
    // free-fly camera's or the death camera's, and never offline (shots).
    private void SaveLastCamera()
    {
        if (_session is null || PlayerName.Length == 0 || !_chase || _deathCameraAt >= 0 || _camPivot is null)
            return;
        ClientSettings.SaveLastCamera(PlayerName, CurrentCameraHome());
    }

    private void SetCameraHome()
    {
        ClientSettings.CameraHome home = CurrentCameraHome();
        ClientSettings.SaveCameraHome(PlayerName, home);
        Reply($"Camera saved: distance {home.Distance:0}, height {home.Height:0}, angle {home.Angle:0}, tilt {home.Tilt:0}.");
    }

    private void ResetCameraHome()
    {
        ClientSettings.SaveCameraHome(PlayerName, ResetHome);
        ApplyCameraHome(ResetHome);
        Reply("Camera reset.");
    }

    private const float ZoomStep = 50 * RegionMetresPerUnit;   // a wheel notch (retail)
    // A trackpad/Magic Mouse scroll unit, in notches (ours: 0.1 on Godot 4.7). Godot 4.8 sends macOS pan gestures in raw
    // pixels where 4.7 scaled them by 0.03, so the same scroll is 0.1 x 0.03 notches a pixel now.
    private const float TrackpadNotches = 0.1f * 0.03f;
    private const float FirstPersonEyeUnits = 68, SwimEyeUnits = 12;

    private bool _firstPerson;
    private float _firstPersonOut;   // outward zoom summed while in first person, metres
    private bool _ownCharacterShown = true;   // the dev overlay's "Own character" switch

    // A zoom to <paramref name="metres"/>: in past 50 units is first person, out of first person comes back at 50.
    private void ZoomTo(float metres)
    {
        if (_firstPerson)
        {
            // Out only on a deliberate zoom out: half a notch outward, summed (ours). A trackpad or Magic Mouse scroll ends
            // with zero and slightly reversed coasting events; taking any of those as "out" bounced first person straight back.
            _firstPersonOut = metres < _camDistance ? 0 : _firstPersonOut + (metres - _camDistance);
            if (_firstPersonOut >= ZoomStep * 0.5f)
            {
                _camDistance = CamMin;
                SetFirstPerson(false);
            }
            return;
        }
        if (metres < CamMin - 0.001f)
        {
            SetFirstPerson(true);
            return;
        }
        _camDistance = Mathf.Clamp(metres, CamMin, CamMax);
    }

    private void SetFirstPerson(bool on)
    {
        if (on == _firstPerson)
            return;
        _firstPerson = on;
        _firstPersonOut = 0;
        if (!on && _camArm is not null)
            _camArm.SpringLength = _camDistance;   // straight back out, no easing (retail)
        Log.Print($"[camera] {(on ? "first person" : "third person")}");
        ShowOwnBody();
    }

    // The eye above the feet, metres: 68 units, or 12 units above the water while swimming.
    private float FirstPersonEye()
    {
        float eye = (FirstPersonEyeUnits + (_ownMount is { Steed: 0 } ? MountedEyeUnits : 0)) * RegionMetresPerUnit;   // on our horse: 30 higher
        return _swimming ? _swimSurface + SwimEyeUnits * RegionMetresPerUnit - _body.Position.Y : eye;
    }

    // Shows or hides what draws your own character (figure, capsule, plate), keeping the camera, the torch and the
    // colliders: hidden in first person and by the dev switch.
    private void ShowOwnBody()
    {
        if (_body is null || !IsInstanceValid(_body))
            return;
        bool show = _ownCharacterShown && !_firstPerson;
        foreach (Node n in _body.GetChildren())
            if (n is Node3D n3 && n != _camPivot && n != _torch && n is not CollisionObject3D and not CollisionShape3D
                && n != _ownNameplate)
                n3.Visible = show;
        if (_ownNameplate is not null && IsInstanceValid(_ownNameplate))
        {
            StyleNameplate(_ownNameplate);   // the names settings decide when it shows at all
            _ownNameplate.Visible &= show;
        }
    }
}
