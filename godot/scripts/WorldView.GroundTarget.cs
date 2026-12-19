// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the ground target (work list B2), as the retail client keeps it (daoc-re RE/76, the remove-object note,
// the keyboard note slot 44, the commands note):
// - The Ground Target key (F5 in RPG, C in MMO, Alt+A in FPS) arms placement; the next left click on the world sets the
//   ground target there instead of targeting. (Ours: one click, then disarmed; the key again disarms. Retail's mode
//   isn't traced: asked of daoc-re.)
// - Setting it sends C→S 0xEC and says "Your ground target has been set." at once: retail never learns of a refusal.
// - The marker is stylemap/target.bmp on a flat quad, shown for about 2 s.
// - /groundset <distance> [height] sets it ahead of us (ours: along our heading from our feet, height above them).
// - S→C 0xEC (/groundassist) sets it within about 4096 units, else "You attempt a GroundAssist, but the target is out
//   of range!".
// - While it is set and in line of sight, every 0xA9 and use request carries the ground-target-in-view bit.

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private Vector3? _groundTarget;
    private bool _groundArmed;
    private MeshInstance3D? _groundMarker;
    private double _groundMarkerUntil;

    private const double GroundMarkerSeconds = 2;
    private const float GroundMarkerUnits = 128;      // the quad's side (ours: not traced)
    private const float GroundAssistRange = 4096;     // region units (retail: "about 4096")

    // The Ground Target key; true when it was that key.
    private bool GroundTargetKey(InputEvent e)
    {
        if (!KeyBindings.Pressed(e, ControlAction.GroundTarget) || ChatInputActive)
            return false;
        _groundArmed = !_groundArmed;
        Log.Print($"[ground] placement {(_groundArmed ? "armed: click the ground" : "off")}");
        return true;
    }

    // A left click while placement is armed: the ground target at the world point under the cursor (terrain or solid
    // scenery). True when the click was used.
    private bool GroundTargetClick(Vector2 screen)
    {
        if (!_groundArmed)
            return false;
        _groundArmed = false;
        Vector3 from = _camera.ProjectRayOrigin(screen);
        var ray = PhysicsRayQueryParameters3D.Create(from, from + _camera.ProjectRayNormal(screen) * 4000f);
        ray.CollisionMask = ~NotSolid;
        Godot.Collections.Dictionary hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0)
            return true;   // the sky: nothing set (ours)
        SetGroundTarget(hit["position"].AsVector3(), "Your ground target has been set.");
        return true;
    }

    // /groundset <distance> [height]: retail's local command (commands note).
    private void GroundSetCommand(string[] words)
    {
        if (words.Length < 2 || !float.TryParse(words[1], System.Globalization.CultureInfo.InvariantCulture, out float distance)
            || words.Length > 2 && !float.TryParse(words[2], System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            Reply("Usage: /groundset <distance> [height]");
            return;
        }
        float height = words.Length > 2 ? float.Parse(words[2], System.Globalization.CultureInfo.InvariantCulture) : 0;
        var forward = new Vector3(-Mathf.Sin(_bodyYaw), 0, -Mathf.Cos(_bodyYaw));
        Vector3 at = _body.Position + forward * distance * RegionMetresPerUnit + Vector3.Up * height * RegionMetresPerUnit;
        SetGroundTarget(at, "Your ground target has been set.");
    }

    // S→C 0xEC: the server's /groundassist.
    private void OnServerGroundTarget(GroundTargetChange c)
    {
        Vector3 at = ToGodot(c.X, c.Y, c.Z);
        if (at.DistanceTo(_body.Position) / RegionMetresPerUnit > GroundAssistRange)
        {
            AddChatLine("You attempt a GroundAssist, but the target is out of range!", ChatType.System, null);
            return;
        }
        SetGroundTarget(at, "Your ground target has been set with GroundAssist.", send: false);
    }

    private void SetGroundTarget(Vector3 at, string message, bool send = true)
    {
        _groundTarget = at;
        bool inView = GroundTargetInSight();
        (float x, float y, float z) = ToRegion(at);
        Log.Print(System.FormattableString.Invariant($"[ground] set at {x:0} {y:0} {z:0}, in view {inView}"));
        if (_session is { } session)
        {
            session.GroundTargetInView = inView;
            if (send)
                _ = Send(() => session.SetGroundTargetAsync((uint)Mathf.Max(0, x), (uint)Mathf.Max(0, y), (uint)Mathf.Max(0, z), inView),
                    "ground target");
        }
        AddChatLine(message, ChatType.System, null);
        ShowGroundMarker(at);
    }

    // The ground target in line of sight: from our eyes (4/5 of our height) to a little above the point (ours: the same ray
    // as a target's, ending 8 units up so the ground itself doesn't block it).
    private bool GroundTargetInSight() =>
        _groundTarget is Vector3 g && Clear(EyeOf(SelfId), g + Vector3.Up * 8 * RegionMetresPerUnit);

    // Physics frame, with the target's check: keeps the session's flag current as we move.
    private void UpdateGroundTargetInView()
    {
        if (_session is { } session)
            session.GroundTargetInView = GroundTargetInSight();
    }

    private void ShowGroundMarker(Vector3 at)
    {
        if (_groundMarker is null || !IsInstanceValid(_groundMarker))
        {
            Texture2D? texture = ModelTexturing.Load("target", (_libraryPath ?? "").PathJoin("models").PathJoin("trails"));
            float side = GroundMarkerUnits * RegionMetresPerUnit;
            _groundMarker = new MeshInstance3D
            {
                Name = "GroundTarget",
                Mesh = new PlaneMesh { Size = new Vector2(side, side) },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                // Ours: additive and unlit, so the bitmap's black drops out; retail's blend isn't traced.
                MaterialOverride = new StandardMaterial3D
                {
                    AlbedoTexture = texture,
                    AlbedoColor = texture is null ? new Color(1f, 0.85f, 0.2f) : Colors.White,
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                },
            };
            AddChild(_groundMarker);
        }
        _groundMarker.Position = at + Vector3.Up * 0.05f;
        _groundMarker.Visible = true;
        _groundMarkerUntil = _seconds + GroundMarkerSeconds;
    }

    private void UpdateGroundMarker()
    {
        if (_groundMarker is not null && _groundMarker.Visible && _seconds >= _groundMarkerUntil)
            _groundMarker.Visible = false;
    }
}
