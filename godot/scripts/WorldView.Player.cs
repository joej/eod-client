// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: The player: free-fly and chase cameras, movement, ground and gravity, and position sends.

using DaocProtocol.Net;
using DaocProtocol.Packets;
using DaocProtocol.Session;
using DaocProtocol.World;
using Godot;

namespace EodClient;

public partial class WorldView
{
    // Free-fly movement: WASD plane, Q/E down/up, Shift sprint. Camera-relative.
    private void UpdateDebugCamera(double delta)
    {
        _camera.Rotation = new Vector3(_camPitch, _camYaw, 0);

        var dir = Vector3.Zero;
        if (Input.IsKeyPressed(Key.W)) dir -= _camera.GlobalTransform.Basis.Z;
        if (Input.IsKeyPressed(Key.S)) dir += _camera.GlobalTransform.Basis.Z;
        if (Input.IsKeyPressed(Key.A)) dir -= _camera.GlobalTransform.Basis.X;
        if (Input.IsKeyPressed(Key.D)) dir += _camera.GlobalTransform.Basis.X;
        if (Input.IsKeyPressed(Key.E)) dir += Vector3.Up;
        if (Input.IsKeyPressed(Key.Q)) dir += Vector3.Down;
        if (dir != Vector3.Zero)
        {
            float speed = Input.IsKeyPressed(Key.Shift) ? 120f : 30f;
            _camera.Position += dir.Normalized() * speed * (float)delta;
        }
    }

    // Self-driven movement: W/S walk along facing, A/D turn, mouse-look turns while held. Updates the
    // body's Godot position/yaw, then (throttled) sends the server the new region position + heading
    // through ClientSession.MoveToAsync. The server trusts the X/Y/Z we send, so this IS the movement;
    // the keep-alive goes on reporting whatever World.Position MoveToAsync last set.
    private void UpdatePlayer(double delta)
    {
        // Only chase mode drives the character from WASD. In free-fly the same keys fly the debug
        // camera (UpdateDebugCamera), and if they ALSO walked the body the character would wander —
        // into mobs, off cliffs — while you're only trying to look around. So free-fly freezes the
        // body's input; it still ground-snaps and keeps sending its (unchanged) position below, so it
        // stays grounded and link-alive where you left it. Likewise freeze while the chat box has
        // focus, so typing "wade" doesn't walk the character.
        bool driving = _chase && !ChatInputActive && !_dead   // the dead don't move until revived
            && _ownMount is not { Steed: > 0 };                // on a server steed or seat, it moves us
        if (_chase && !ChatInputActive && !_dead && _ownMount is { Steed: > 0 })
            DismountByMoving();

        // A/D turn (keys); mouse-look also turns in chase mode, feeding _bodyYaw from _Input.
        float turnKeys = 0f;
        if (driving && KeyBindings.Held(ControlAction.TurnLeft)) turnKeys += 1f;
        if (driving && KeyBindings.Held(ControlAction.TurnRight)) turnKeys -= 1f;
        const float turnRate = 2.5f; // radians/s
        _bodyYaw += turnKeys * turnRate * (float)delta;

        float forward = 0f;
        bool forwardHeld = driving && KeyBindings.Held(ControlAction.Forward), backHeld = driving && KeyBindings.Held(ControlAction.Back);
        bool strafeHeld = driving && (KeyBindings.Held(ControlAction.StrafeLeft) || KeyBindings.Held(ControlAction.StrafeRight));
        if (!forwardHeld)
            _autoRunForwardHeld = false;
        // Auto-run (NumLock) runs until a fresh Forward, Back or a strafe (daoc-re's keyboard note: Slide ends it; a Forward
        // already held when it began counts only after release).
        if ((forwardHeld && !_autoRunForwardHeld) || backHeld || strafeHeld)
        {
            _autoRun = false;
            (_walkPoint, _walkTo, _follow) = (null, 0, 0);   // and a run to a map point or an NPC, or a follow, stops
        }
        if (forwardHeld || (_autoRun && driving)) forward += 1f;
        if (backHeld) forward -= 1f;

        // Q/E strafe left/right: sidestep without turning. Essential with the mouse-chase camera,
        // where you steer with the mouse and strafe to line up — forward + strafe is how you move.
        float strafe = 0f;
        if (driving && KeyBindings.Held(ControlAction.StrafeLeft)) strafe -= 1f;
        if (driving && KeyBindings.Held(ControlAction.StrafeRight)) strafe += 1f;

        _body.Rotation = new Vector3(0, _bodyYaw, 0);

        bool moving = forward != 0f || strafe != 0f;
        _ownBackward = forward < 0;      // a horse under us backs up (WorldView.Riding)
        _runningForward = forward > 0;   // a hit then flinches with the run flinch (WorldView.Combat)
        // Sitting out the quit timer: walking or strafing stands up and calls the quit off. The server
        // decides on a change of X/Y (OpenDAoC PlayerMovementComponent.UpdatePosition → OnPlayerMove),
        // so a jump in place or a turn doesn't cancel, here or there.
        if (_quitting && moving)
        {
            _quitting = false;
            _note = "   standing up: quit cancelled";
            QuitInterrupted?.Invoke();
        }
        if (moving)
            _sitting = false;   // moving stands up (the server stands us up too: GamePlayer.OnPlayerMove)
        Vector3 stepStart = _body.Position;   // the ceiling check (below) undoes the whole step
        if (moving)
        {
            // Body faces -Z in Godot; forward is its -Z basis, strafe its +X basis (right). Both are
            // flattened to the ground plane, summed, then normalised so diagonal moves aren't faster.
            // Climbing, forward and back go up and down (Climb); only a strafe moves along the surface.
            float ahead = _climbing ? 0f : forward;
            Vector3 move = _body.GlobalTransform.Basis.Z * -ahead + _body.GlobalTransform.Basis.X * strafe;
            move.Y = 0;
            if (move.LengthSquared() > 0)
            {
                // Shift sprints (×4) to cross a ~15 km zone quickly, when the dev toggle allows it: only a
                // GM may (the server snaps a player back and then kicks them). The sent 0xA9 speed stays
                // the allowed run speed.
                float sprint = ClientSettings.Sprint && Input.IsKeyPressed(Key.Shift) ? 4f : 1f;
                if (sprint > 1)
                    _sprintedAt = _seconds;
                float unitsPerSec = MoveSpeed(ahead);
                if (ahead != 0)   // forward or backing up on a steep frontier slope (WorldView.Steep)
                    unitsPerSec = SteepSpeed(unitsPerSec, (ushort)((HeadingFromYaw(_bodyYaw) + (ahead < 0 ? 2048 : 0)) & 4095));
                float metresPerSec = unitsPerSec * RegionMetresPerUnit * sprint;
                // The zone's edge walls (WorldView.Bounds) slide or stop the step, as retail's do.
                Vector3 step = WallStep(_body.Position, _body.Position + move.Normalized() * metresPerSec * (float)delta);
                _body.Position = BoundedStep(_body.Position, step);
            }
        }

        // Space jumps from the ground, at most about once a second (retail, W32).
        if (driving && !_airborne && !_climbing && _groundHit && _seconds >= _jumpAgainAt && KeyBindings.Held(ControlAction.Jump))
        {
            _verticalSpeed = JumpSpeed;
            _airborne = true;
            _jumping = true;
            _fallTop = _body.Position.Y;
            _jumpAgainAt = _seconds + JumpCooldown;
        }
        bool wasShownAirborne = _airborne && (_jumping || Falling);
        if (_ownMount is { Steed: > 0 })
        {
            // A server steed carries us (UpdateRiders seats us each frame): no gravity, ground or climbing of our own.
            // Left on, the body fell from the saddle every frame and was put back, and downhill those drops added up to
            // falls reported as landings: fall damage along a horse route (owner, live 2026-12-20: died on the ride).
            (_airborne, _jumping, _climbing, _verticalSpeed, _landingSpeed, _groundHit) = (false, false, false, 0, 0, true);
        }
        else if (_climbing)
            Climb(delta, forwardHeld || (_autoRun && driving), backHeld);
        else
        {
            Ground(delta);
            TryStartClimb();
        }
        if (moving && !_climbing && CeilingBlocks(stepStart, _body.Position))
        {
            _body.Position = stepStart;   // a ceiling under 2.25 m at the new spot undoes the step (daoc-re, W55)
            (_airborne, _verticalSpeed, _groundHit) = (false, 0, true);
        }

        // In the air, the jump clip (legs tucked, held to its end); on landing standing still, the land clip
        // (down out of the tuck) before the idle; landing on the move goes straight back to the run.
        // DAoC's normal pace is a run; backing up has its own clip.
        _landLeft -= (float)delta;
        if (wasShownAirborne && !_airborne && !moving)
            PlayOnce("land", LandTime);
        if (_dead)
            PlayOnce("death");   // held on its last frame: lying down
        else if (_ownMount is { } mount)
            PlayBodyClip(mount.Clip);   // riding: the ride clip whatever we do (WorldView.Riding)
        else if (_climbing)
            PlayClimbClip();
        else if (_swimming)
            PlayBodyClip(!moving ? "swim_idle" : forward < 0 ? "swim_back" : "swim");
        else if (_airborne && (_jumping || Falling))   // a short drop (under 128 units) keeps the run
            PlayOnce("jump");
        else if ((_quitting || _sitting) && !moving)
            Sit();
        else if (_landLeft <= 0 || (moving && !_holdMoving))
        {
            if (_landLeft > 0 && _bodyClip.Length > 1 && char.IsAsciiDigit(_bodyClip[1]))
                Log.Print($"[anim] own {_bodyClip} cut short with {_landLeft:0.0} s left: moving (forward {forward}, strafe {strafe})");
            // Sideways only: the figure's strafe clip (anims.csv 13/14), else the run.
            string side = strafe < 0 ? "strafe_left" : "strafe_right";
            PlayBodyClip(!moving ? Idle(_bodyAnim, _attacking, _ownCombatIdle) : forward < 0 ? "back"
                : forward == 0 && _bodyAnim?.HasAnimation(side) == true ? side : "run");
        }

        // Position send (the event-driven shape adapted from OfflineDAoC's _send_position, GPL-3.0; the
        // rates are retail 1.127's): every 0.2 s while anything is changing, every 2 s standing still,
        // and at once on the first change after standing still, and on a landing. (We compare against
        // what the keep-alive/World already holds, so "changed" also covers mouse-look turns from _Input.)
        _posLeft -= (float)delta;
        ushort heading = HeadingFromYaw(_bodyYaw);
        (float rx, float ry, float rz) = ToRegion(_body.Position);
        // What others see us doing (0xA9 state byte): swimming 0x04, in a jump 0x08, sitting 0x10; strafing left 0x40 or
        // right 0x80. A change goes out at once.
        byte state = (byte)((_climbing ? ClimbState : _swimming ? 0x04 : _jumping ? 0x08 : (_quitting || _sitting) && !moving ? 0x10 : 0)
            | (strafe < 0 ? 0x40 : strafe > 0 ? 0x80 : 0));
        bool changed = moving || _airborne || (_climbing && _verticalSpeed != 0) || _landingSpeed > 0 || state != _stateSent
            || heading != _world.Position.Heading
            || Mathf.Abs(rx - _world.Position.X) > PositionEpsilon
            || Mathf.Abs(ry - _world.Position.Y) > PositionEpsilon
            || Mathf.Abs(rz - _world.Position.Z) > PositionEpsilon;

        if (_posLeft <= 0f || _landingSpeed > 0 || (changed && !_sendingChanges))
        {
            // Climbing, the speed is the strafe's only (inferred: the wall contact zeroes the forward speed).
            // Turning on the spot (on the ground, nothing else changing) goes out as 0xBA, as retail 1.127 sends it; the
            // 2 s 0xA9 keep-alive still runs meanwhile (ClientSession.TurnAsync). In water we keep 0xA9 (ours: unrecorded).
            bool turnOnly = heading != _world.Position.Heading && !moving && !_airborne && !_climbing && !_swimming
                && _landingSpeed <= 0 && state == _stateSent
                && Mathf.Abs(rx - _world.Position.X) <= PositionEpsilon
                && Mathf.Abs(ry - _world.Position.Y) <= PositionEpsilon
                && Mathf.Abs(rz - _world.Position.Z) <= PositionEpsilon;
            float sent = !moving ? 0f : _climbing ? (strafe != 0 ? MoveSpeed(0) : 0f)
                : forward < 0 ? -MoveSpeed(forward) : MoveSpeed(forward);
            if (turnOnly)
                SendTurn(heading, state);
            else
                SendMove(sent, state);
            _posLeft = changed ? MovingSendInterval : IdleSendInterval;
            _sendingChanges = changed;
        }
    }

    // Gravity (roadmap M8 movement), as retail's floor check (daoc-re's player-collision note Q6, W55; values W32). The
    // character stands on the highest floor below a point 64 units (1.6 m) above its feet: terrain or a model's surface
    // (street, stair, bridge, keep wall, roof) that faces up enough to stand on, never leaves (alpha cut-out) or a wall.
    // A floor up to 64 units above or less than 1 unit below is stood on at once (stairs, slopes up); one 1 unit or more
    // below is fallen to under gravity (1000 units/s², at most 4000 units/s) and landed on. Only a fall from more than
    // 128 units above the floor shows the fall clip, and its landing is reported to the server (0xA9, which charges fall
    // damage) when faster than 333 units/s. Space jumps at 275 units/s, about once a second. With no floor below,
    // the character is put back on the terrain above it (under the ground after a bad position), or, away from the
    // terrain, falls as retail's does. Ours: which surfaces count as floors (drawn ones; retail's dungeons use `pickee`, W55).
    private void Ground(double delta)
    {
        if (_dropsLeft > 0 && !_dead)
        {
            if (_airborne || !_groundHit || _dropPending > 0)
                _dropAgainAt = -1;   // the clock starts on landing, once the landing has gone out
            else if (_dropAgainAt < 0)
                _dropAgainAt = _seconds + 1;
            else if (_seconds >= _dropAgainAt)
                (_dropPending, _dropsLeft, _dropAgainAt) = (_dropAgain, _dropsLeft - 1, -1);
        }
        if (_dropPending > 0 && _groundHit)
        {
            _body.Position += new Vector3(0, _dropPending, 0);
            Log.Print($"[world] --drop: lifted {_dropPending:0.#} m");
            _dropPending = 0;
        }
        Vector3 at = _body.Position;
        float dt = (float)delta;
        // The zone under the character is on its way but not built yet (a move by the server, or walking faster than
        // zones stream in): no ground isn't "nothing below" yet, so hold it where it is until the zone is in (W69).
        if (GroundPending(at) is ushort pending)
        {
            if (_heldFor != pending)
                Log.Print($"[world] holding: the ground of zone {pending} isn't loaded yet");
            _heldFor = pending;
            (_airborne, _verticalSpeed, _groundHit) = (false, 0, false);
            return;
        }
        if (_heldFor is ushort held)
        {
            Log.Print($"[world] zone {held}'s ground is in: released at {ToRegion(at)}");
            _heldFor = null;
        }
        float? floor = FloorBelow(at);
        if (floor is not null && Swim(at, floor.Value, dt))
            return;
        if (floor is null)
        {
            // Nothing below: outdoors that means under the ground, so back onto the terrain above.
            if (AnyTerrain && TerrainAbove(at) is float above)
            {
                _body.Position = new Vector3(at.X, above, at.Z);
                (_airborne, _verticalSpeed, _groundHit) = (false, 0, false);
                return;
            }
            // Elsewhere (a dungeon's rooms, a city's or sky city's floors) retail falls (W55). Ours: a fall with no
            // floor anywhere below ends after LostFall back where the character last stood, rather than without end,
            // and a character that hasn't stood anywhere yet (put over nothing) keeps its height.
            if (_lastStood is null)
            {
                (_airborne, _verticalSpeed, _groundHit) = (false, 0, false);
                return;
            }
            if (!_airborne)
                _fallTop = at.Y;
            _airborne = true;
            _fallTop = Mathf.Max(_fallTop, at.Y);
            _verticalSpeed = Mathf.Max(_verticalSpeed - Gravity * dt, -MaxFallSpeed);
            float down = at.Y + _verticalSpeed * dt;
            if (_fallTop - down > LostFall && _lastStood is Vector3 stood)
            {
                Log.Print($"[world] fell {(_fallTop - down) / RegionMetresPerUnit:0} units with no floor below: back at {ToRegion(stood)}");
                _body.Position = stood;
                (_airborne, _jumping, _verticalSpeed) = (false, false, 0);
            }
            else
                _body.Position = new Vector3(at.X, down, at.Z);
            _groundHit = false;
            return;
        }
        if (_airborne || _verticalSpeed > 0 || at.Y - floor.Value >= StepDown)
        {
            if (!_airborne)
                _fallTop = at.Y;
            _airborne = true;
            _fallTop = Mathf.Max(_fallTop, at.Y);
            _verticalSpeed = Mathf.Max(_verticalSpeed - Gravity * dt, -MaxFallSpeed);
            float y = at.Y + _verticalSpeed * dt;
            if (y <= floor.Value)
            {
                y = floor.Value;
                // Reported on the next position send only after a real fall (W32): more than 128 units, faster than 333/s.
                if (_fallTop - y > FallHeight && -_verticalSpeed > FallReportSpeed)
                {
                    _landingSpeed = -_verticalSpeed;
                    Log.Print($"[world] landed at {_landingSpeed:0.0} m/s ({_landingSpeed / RegionMetresPerUnit:0} units/s) after {(_fallTop - y) / RegionMetresPerUnit:0} units");
                }
                _verticalSpeed = 0;
                _airborne = false;
                _jumping = false;
            }
            _body.Position = new Vector3(at.X, y, at.Z);
        }
        else
        {
            _body.Position = new Vector3(at.X, floor.Value, at.Z);
            _verticalSpeed = 0;
        }
        _groundHit = !_airborne;
        if (_groundHit)
            _lastStood = _body.Position;
    }

    // The highest standable surface below a point a step above the feet: a ray down that passes walls,
    // steep faces and alpha cut-out surfaces (leaves) to the first floor.
    private float? FloorBelow(Vector3 at)
    {
        RayCast3D ray = PlayerProbe();
        Vector3 from = at + new Vector3(0, StepUp, 0), to = at - new Vector3(0, MaxFallSearch, 0);
        for (int tries = 0; tries < 12; tries++)
        {
            if (!Cast(ray, from, to, ~NotSolid, backFaces: true))   // NPCs' pick shapes and water aren't floors
                return null;
            Vector3 point = ray.GetCollisionPoint();
            Vector3 normal = ray.GetCollisionNormal();
            GodotObject collider = ray.GetCollider();
            bool terrain = collider is CollisionObject3D co && (co.CollisionLayer & TerrainLayer) != 0;
            if (terrain || (Mathf.Abs(normal.Y) >= MinFloorNormal && !Leaves(collider)))
            {
                _terrainNormal = terrain ? (normal.Y < 0 ? -normal : normal) : null;   // the steep-slope rule's ground
                return point.Y;
            }
            ray.AddExceptionRid(ray.GetColliderRid());
        }
        return null;
    }

    // The player's probes share one ray node (no query object or result dictionary per ray: they run every physics step,
    // and that garbage cost a 15-20 ms collection now and then). Each use starts with the player's own colliders excluded.
    private RayCast3D? _playerProbe;

    private RayCast3D PlayerProbe()
    {
        if (_playerProbe is null)
        {
            _playerProbe = new RayCast3D
            {
                Name = "PlayerProbe", Enabled = false, ExcludeParent = false, CollideWithAreas = false, CollideWithBodies = true,
                TopLevel = true,
            };
            AddChild(_playerProbe);
        }
        _playerProbe.ClearExceptions();
        ExcludeColliders(_playerProbe, _body);
        return _playerProbe;
    }

    // Every collision object at or under a node, walked by index (no arrays made).
    private static void ExcludeColliders(RayCast3D ray, Node node)
    {
        if (node is CollisionObject3D co)
            ray.AddExceptionRid(co.GetRid());
        for (int i = 0, n = node.GetChildCount(); i < n; i++)
            ExcludeColliders(ray, node.GetChild(i));
    }

    // Casts the ray from `from` to `to` (its exceptions kept); whether it hit.
    private static bool Cast(RayCast3D ray, Vector3 from, Vector3 to, uint mask, bool backFaces)
    {
        ray.CollisionMask = mask;
        ray.HitBackFaces = backFaces;
        ray.GlobalTransform = new Transform3D(Basis.Identity, from);
        ray.TargetPosition = to - from;
        ray.ForceRaycastUpdate();
        return ray.IsColliding();
    }

    // Leaves, which are neither floor nor ceiling (ours): outdoors, a cut-out surface of a tree model (library/trees.txt,
    // WorldView.Sight). Cut-out alone isn't enough: whole buildings carry an alpha test (Camelot's gate, camwall: its
    // stone floor is MASK), and the character sank through them to the terrain. Not in a dungeon, where there's no foliage
    // and floors are cut-outs too (Inconnu Crypt's Inc_floor).
    private bool Leaves(GodotObject collider) =>
        !_inDungeon && collider is Node n && n.HasMeta(TreeMeta) && CutOut(collider);

    // A model surface drawn with an alpha cut-out: its collider's mesh uses alpha scissor.
    private static bool CutOut(GodotObject collider)
    {
        if (collider is not Node n || n.GetParent() is not MeshInstance3D mi)
            return false;
        for (int i = 0, count = mi.GetSurfaceOverrideMaterialCount(); i < count; i++)
            if (ClassicLighting.Source(mi.GetActiveMaterial(i))?.Transparency is BaseMaterial3D.TransparencyEnum.AlphaScissor
                or BaseMaterial3D.TransparencyEnum.Alpha)
                return true;
        return false;
    }

    // Retail's ceiling check (daoc-re's player-collision note): straight up from 64 units above where the step started,
    // at the new spot; a surface less than 90 units (2.25 m) above the new feet undoes the step. Lower geometry is the wall
    // box's. Outdoors, server objects don't count; leaves (alpha cut-out) don't either (ours).
    private bool CeilingBlocks(Vector3 start, Vector3 end)
    {
        float from = start.Y + StepUp, to = end.Y + CeilingClearance;
        if (to <= from)
            return false;
        RayCast3D ray = PlayerProbe();
        for (int tries = 0; tries < 8; tries++)
        {
            if (!Cast(ray, new Vector3(end.X, from, end.Z), new Vector3(end.X, to, end.Z), ~(NotSolid | TerrainLayer), backFaces: true))
                return false;
            GodotObject collider = ray.GetCollider();
            if (Leaves(collider) || !_inDungeon && collider is Node n && _entityRoot.IsAncestorOf(n))
            {
                ray.AddExceptionRid(ray.GetColliderRid());
                continue;
            }
            if (_seconds - _ceilingLogAt > 2)
            {
                _ceilingLogAt = _seconds;
                Log.Print($"[world] ceiling {(ray.GetCollisionPoint().Y - end.Y) / RegionMetresPerUnit:0} units above: step refused ({(collider as Node)?.Name})");
            }
            return true;
        }
        return false;
    }

    // The terrain surface above a point (the character got under the ground), or null.
    private float? TerrainAbove(Vector3 at)
    {
        RayCast3D ray = PlayerProbe();
        return Cast(ray, new Vector3(at.X, 400f, at.Z), at, TerrainLayer, backFaces: false) ? ray.GetCollisionPoint().Y : null;
    }

    private float _dropPending;               // --drop: metres to lift the character after spawning
    private float _dropAgain;                 // --drops: the height of each further lift
    private int _dropsLeft;                   // --drops: lifts still to come
    private double _dropAgainAt = -1;         // when the next one goes (a second after landing)
    private bool _airborne;
    private bool _jumping;                    // airborne from a jump: 0xA9 state flag 0x08 (others see it)
    private float _verticalSpeed;             // metres per second, up positive
    private float _landingSpeed;              // a landing's impact speed (m/s), until it is reported
    private float _landLeft;                  // seconds of the land clip still to show before the idle
    private const float LandTime = 0.8f;      // Cat_JU_H_B is standing again by about 1 s (the rest holds)
    private float _fallTop;                   // the highest point of the current fall or jump
    private Vector3? _lastStood;              // where the character last stood on a floor (forgotten on a move by the server)
    private ushort? _heldFor;                 // held in place until this zone's ground is built (W69)
    private double _jumpAgainAt;              // the jump cooldown's end
    private double _ceilingLogAt;
    private bool Falling => _airborne && _fallTop - _body.Position.Y > FallHeight;
    // Retail's values (daoc-re: W32 and the player-collision note), in units × 0.025 m.
    private const float StepUp = 64 * RegionMetresPerUnit;           // the floor ray's start: a rise walked up at once
    private const float StepDown = 1 * RegionMetresPerUnit;          // a drop of this or more is fallen
    private const float FallHeight = 128 * RegionMetresPerUnit;      // a fall: the fall clip and the landing report
    private const float FallReportSpeed = 333 * RegionMetresPerUnit; // a landing slower than this isn't reported
    private const float CeilingClearance = 90 * RegionMetresPerUnit; // a ceiling lower than this above the feet refuses a step
    private const float Gravity = 1000 * RegionMetresPerUnit;        // 25 m/s²
    private const float JumpSpeed = 275 * RegionMetresPerUnit;       // 6.9 m/s: about 0.95 m high, 0.55 s in the air
    private const float JumpCooldown = 1f;
    private const float MaxFallSpeed = 4000 * RegionMetresPerUnit;   // 100 m/s
    private const float MaxFallSearch = 600f; // how far below a floor is looked for
    private const float LostFall = 16000 * RegionMetresPerUnit;      // ours: a fall with no floor below ends after 400 m
    private const float MinFloorNormal = 0.6f;   // a surface up to ~53 degrees from flat is stood on

    // Region units per second for the way we're moving: running forward at the server's speed (0xB6); backing up
    // or strafing without going forward at retail's 85 of a 191 run (measured by daoc-re, 2026-11-05: backward
    // is sent as a negative speed), scaled with the server's speed.
    private float MoveSpeed(float forward) =>
        _swimming ? SwimUnitsPerSecond * (forward > 0 ? 1f : 0.85f)
        : (forward > 0 ? _runUnitsPerSecond : _runUnitsPerSecond * SlowUnits / 191f) * (_wading ? 0.5f : 1f);

    private const float SlowUnits = 85f;

    private byte _stateSent;   // the state byte of our last 0xA9
    private bool _sitting;     // the server sat us down (0xAD's sitting byte: /sit, the quit timer)

    private void SendTurn(ushort heading, byte state)
    {
        _stateSent = state;
        _world = _world with { Position = _world.Position with { Heading = heading } };
        if (_session is not null)
            _ = _session.TurnAsync(heading, state);
    }

    private void SendMove(float speed, byte state)
    {
        _stateSent = state;
        (float rx, float ry, float rz) = ToRegion(_body.Position);
        ushort heading = HeadingFromYaw(_bodyYaw);
        // Reflect it locally at once so the overlay and keep-alive see the new position without
        // waiting for the async send; MoveToAsync sets the same values on the session.
        _world = _world with { Position = _world.Position with { X = rx, Y = ry, Z = rz, Heading = heading } };
        // While airborne the vertical speed goes along; the landing update carries the impact speed and
        // the landed bit, from which the server charges fall damage. Region units per second, falling negative.
        bool landed = _landingSpeed > 0;
        float vertical = (landed ? -_landingSpeed : _airborne || _climbing ? _verticalSpeed : 0f) / RegionMetresPerUnit;
        _landingSpeed = 0;
        if (_session is not null)
            _ = _session.MoveToAsync(rx, ry, rz, heading, speed, vertical, landed,
                stateFlags: state);
    }

    private double _sprintedAt = -10;   // when the dev fast move (×4) last moved us

    // The server moved us within the region (0x04). Take the position over at once — the next 0xA9
    // must carry it, or the server moves us back — then either move the body here or, in another
    // zone, hand over to a view of that zone.
    private void OnJumped(CharacterJump jump)
    {
        if (_session is null)
            return;
        WorldPosition moved;
        try
        {
            moved = _session.ApplyJump(jump);
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
        {
            GD.PrintErr($"[world] jump not applied: {e.Message}");
            return;
        }
        // A move right after the dev fast move is the server's speed check pulling us back (it kicks after five): a player
        // may not move ×4, so the toggle goes off and says why (live 2026-12-02: Quitcheck was kicked).
        if (ClientSettings.Sprint && _seconds - _sprintedAt < 2)
        {
            ClientSettings.Sprint = false;
            AppendChat("(dev) Fast move is off: the server pulled you back. Only a GM may move ×4 (F9 panel).", new Color(0.8f, 0.5f, 0.5f));
        }
        ResetOnTransition("move by the server", tellServer: true);
        Log.Print($"[world] moved by the server to {moved.Zone.Name} (zone {moved.Zone.Id}) x {moved.Position.X:0} y {moved.Position.Y:0} z {moved.Position.Z:0}");
        // Another zone of the region: with streaming the zones there load around the new position; without
        // it (explicit zone files) the owner builds a view of that zone.
        if (moved.Zone.Id != _world.Zone.Id && !_streaming)
        {
            _draining = false;
            _note = $"   moving to {moved.Zone.Name}…";
            Relocated?.Invoke(moved);
            return;
        }
        _world = moved;
        // The camera goes with the character: a free camera left behind would look as if nothing moved.
        SetChase(true);
        PositionAndObjectId p = moved.Position;
        _body.Position = ToGodot(p.X, p.Y, p.Z);
        _lastJumpCheck = null;   // a move by the server, not a step through a doorway
        // A fall with no floor must never take the character back across the move (W69: it put Quitcheck back at Prydwen,
        // 100,000 units from where the server had moved it), and the zone it's now in loads first.
        _lastStood = null;
        (_airborne, _jumping, _verticalSpeed) = (false, false, 0);
        Stream(0, force: true);
        _bodyYaw = YawFromHeading(p.Heading);
        _body.Rotation = new Vector3(0, _bodyYaw, 0);
        // The zone of the new spot not built (a release, a recall, a teleport): the owner covers it and its neighbours with the
        // loading screen until they're in, rather than the world assembling in view (owner 2026-12-20, T125).
        if (_streaming && _hereMissing)
            MovedIntoUnbuilt?.Invoke();
    }

    // The point the chase camera orbits: 68 units above the feet × the model's scale (monsters.csv scale %: a halfling
    // 0.63, a troll 1.26), as retail's (camera note "Pivot"). Retail also multiplies by the character's size %, which the
    // server doesn't send for ourselves, so ours is 100%. The camera home's height raises it (UpdateChaseCamera).
    private const float PivotUnits = 68;
    private float _pivotScale = 1f;
    private Vector3 PivotHeight => new(0, PivotUnits * _pivotScale * RegionMetresPerUnit, 0);

    // Chase camera: orient the pivot (pitch, yaw) and lerp the spring length toward the zoom target.
    // The SpringArm3D itself does the position + collision pull-in; the camera, as its child, always
    // frames the pivot. The only smoothing is on zoom (spring length), like OfflineDAoC.
    private void UpdateChaseCamera(double delta)
    {
        if (DeathCameraForced())
        {
            _camPivot.Rotation = new Vector3(_camPitch, _camOrbit, 0);
            _camPivot.Position = PivotHeight + new Vector3(0, _camHeight, 0);
            _camArm.SpringLength = _camDistance;   // down to 20 units: under the usual 50-unit floor
            return;
        }
        // The pivot is a CHILD of the body, so its rotation is relative to the body — the body's
        // yaw is already inherited. The SpringArm extends the camera along the pivot's +Z, and the
        // body faces -Z, so a pivot yaw of 0 puts the camera straight out the body's back (behind,
        // looking at the blue stripe). Only pitch varies (look up/down); the camera is rigidly
        // behind in chase mode and right-drag turns the body, not the camera. (Adding _bodyYaw here
        // double-counted the body's rotation and skewed the camera off to the side.)
        _camPivot.Rotation = new Vector3(_camPitch, _camOrbit, 0);
        if (_firstPerson)
        {
            // The eye: the camera at the pivot, no arm (see FirstPersonEye).
            _camPivot.Position = new Vector3(0, FirstPersonEye(), 0);
            _camArm.SpringLength = 0;
            return;
        }
        _camPivot.Position = PivotHeight + new Vector3(0, _camHeight, 0);
        // The arm's TARGET length is the zoom distance, taken at once (retail: no zoom smoothing); the SpringArm
        // shortens from it on its own when it hits placed geometry. Floored at CamMin so even a wall the arm catches
        // can't collapse the camera into the pivot (the "inside the capsule" bug).
        _camArm.SpringLength = Mathf.Max(CamMin, _camDistance);
    }

    // ----- Swimming (M8) -----
    // Retail's rules (daoc-re RE/58, static from 1.130; 40 units a metre, z is the feet): the character swims once
    // its feet are 0.9 m under the surface, and floats with them 1.0 m under (on ground between the two it swims
    // standing). Feet under the surface but not swimming is wading, at half the land speed. Swimming: no gravity,
    // no jump, the figure's "Swim Alt" clips, state flag 0x04 in each 0xA9; a fall into deep water takes no
    // landing (no fall damage). Swim speed: 85 units/s x (100 + w)/100 x the max speed %, w = 0xB6's water-speed
    // byte (realm ability Mastery of Water would add to it; capped at 100); backwards or sideways x 0.85.
    // Not yet: diving (W51). The surfaces are the zone's water bodies (water.glb, on WaterLayer).
    private bool _swimming, _wading;
    private float _swimSurface;   // the water surface while swimming (Godot y)
    private ushort _speedPercent = 100;
    private byte _waterSpeed;
    private const float SwimStart = 0.9f;     // feet this far under the surface: swimming
    private const float FloatDepth = 1.0f;    // and floating with them this far under

    private float SwimUnitsPerSecond => 85f * (100 + Mathf.Min(100, (int)_waterSpeed)) / 100f * _speedPercent / 100f;

    private bool Swim(Vector3 at, float floor, float dt)
    {
        float? surface = WaterSurface(at);
        bool deep = surface is float s && floor <= s - SwimStart && at.Y <= s - SwimStart + 0.02f;
        bool wading = !deep && surface is float w && at.Y < w - 0.05f && floor < w;
        if (wading && !_wading)
            AppendChat("Wading: you move more slowly.", new Color(0.6f, 0.8f, 1f));
        _wading = wading;
        if (!deep)
        {
            if (_swimming)
                Log.Print("[world] out of the water");
            _swimming = false;
            return false;
        }
        if (!_swimming)
            Log.Print($"[world] swimming (water {surface!.Value - floor:0.0} m deep, {SwimUnitsPerSecond:0} units/s)");
        _swimming = true;
        _swimSurface = surface!.Value;
        float y = Mathf.Max(floor, surface!.Value - FloatDepth);
        // Falling in: the water takes it, no landing (and no fall damage).
        (_airborne, _jumping, _verticalSpeed, _landingSpeed) = (false, false, 0, 0);
        _body.Position = new Vector3(at.X, Mathf.MoveToward(at.Y, y, 3f * dt + 0.02f), at.Z);
        _groundHit = false;   // no jumping off the water
        return true;
    }

    // The water surface straight above or below the feet, if any. Outdoors from high above: on a seabed deeper than the
    // ray's start the surface was never found, and the character walked the bottom until the water got shallow (Oceanus).
    // In a dungeon only just above, so a pool in a room overhead doesn't count.
    private float? WaterSurface(Vector3 at)
    {
        float above = _inDungeon ? 6f : 400f;
        RayCast3D ray = PlayerProbe();
        return Cast(ray, at + new Vector3(0, above, 0), at - new Vector3(0, 30f, 0), WaterLayer, backFaces: true) ? ray.GetCollisionPoint().Y : null;
    }
}
