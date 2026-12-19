// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: riding (roadmap B8), as the retail client does it (daoc-re RE/80 "Mounts").
// - A player's own horse (S→C 0x4E, to the rider and everyone in range): the horse is a client-side model, horsemap.csv's
//   monster (models/horses.csv; an unknown horse id uses id 1), drawn under the rider. The rider's figure sits at the
//   horse's "saddle" node playing Ride Horse (anims slot 71); the horse walks or runs with the rider's speed (its own
//   strides); the first-person eye rises by 30 units. Horse id 0 takes the horse away.
// - A steed the server placed (S→C 0xC8: a horse NPC, a gryphon, a boat or siege seat), acted on only when both rider and
//   steed are known: each frame the rider sits at the steed's "saddle" node (an object's seat N: "saddle0<N+1>" under
//   "saddlepoint"), facing the steed's heading; without that node, 5 units above the steed. The rider plays the steed's
//   monnifs "Ride Anims" slot (models/steeds.csv, default 71), on an object Boat Ride (110).
// - Riding, an emote doesn't play (WorldView.Emotes).
// Not built (asked of daoc-re 2026-11-28): the horse's coat colour (horsemap "Body Textures"), which figure a Heavy or a
// Unicorn uses, barding and saddle looks (0x4E +3..+7), a mounted player's horse from 0x4B alone (we wait for 0x4E),
// siege points and the object seat spheres, the first seats' Idle on an object, mount/dismount sounds (creature sounds
// 23/24).
// - Getting off (C→S 0xC8, daoc-re RE/80): /dismount (WorldView.Commands), or a move key while a steed carries us, which
//   says "You try to dismount." as retail's movement tick does. Retail's resend rate isn't known: we send on a key going
//   down, at most once a second (ours).

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private const float MountedEyeUnits = 30, SteedFallbackUnits = 5;
    private const int RideHorseSlot = 71, BoatRideSlot = 110;

    private sealed class Mount
    {
        public Node3D? Horse;                 // our own horse model (0x4E); null on a server steed (0xC8)
        public AnimationPlayer? HorseAnim;
        public DaocAssets.Figures.Strides? HorseStrides;
        public float HorseScale = 1f;
        public ushort Steed;                  // 0xC8: the steed's object id (0: our own horse)
        public byte Seat;
        public string Clip = "";              // the rider's clip, "a<slot>"
        public Vector3 FigureHome;            // the rider figure's own local position, restored on dismount
        public string HorseClip = "";
        public ushort HorseModel;             // our own horse's model id (its creature sounds)
        public double HorseHoldUntil;         // a horse emote plays until then (the motion clips wait)
    }

    private Mount? _ownMount;
    private Dictionary<int, (ushort Model, int Coat)>? _horseTable;
    private Dictionary<int, int>? _steedSlots;

    private (ushort Model, int Coat)? HorseOf(int id)
    {
        if (_horseTable is null)
        {
            _horseTable = [];
            string path = (_libraryPath ?? "").PathJoin("models").PathJoin("horses.csv");
            if (Godot.FileAccess.FileExists(path))
                foreach (string line in Godot.FileAccess.GetFileAsString(path).Split('\n').Skip(1))
                {
                    string[] c = line.Trim().Split(',');
                    if (c.Length >= 3 && int.TryParse(c[0], out int h) && ushort.TryParse(c[1], out ushort m) && int.TryParse(c[2], out int coat))
                        _horseTable[h] = (m, coat);
                }
        }
        return _horseTable.TryGetValue(id, out var row) ? row : _horseTable.TryGetValue(1, out var first) ? first : null;
    }

    private int RideSlotOf(ushort steedModel)
    {
        if (_steedSlots is null)
        {
            _steedSlots = [];
            string path = (_libraryPath ?? "").PathJoin("models").PathJoin("steeds.csv");
            if (Godot.FileAccess.FileExists(path))
                foreach (string line in Godot.FileAccess.GetFileAsString(path).Split('\n').Skip(1))
                {
                    string[] c = line.Trim().Split(',');
                    if (c.Length >= 2 && int.TryParse(c[0], out int m) && int.TryParse(c[1], out int slot))
                        _steedSlots[m] = slot;
                }
        }
        return _steedSlots.GetValueOrDefault(steedModel, RideHorseSlot);
    }

    // The rider's node, figure and clips: ours or an entity's.
    private (Node3D Node, Node3D? Figure, AnimationPlayer? Anim)? Rider(ushort id) =>
        id == SelfId ? (_body, _ownFigure, _bodyAnim)
            : _entities.TryGetValue(id, out Entity? e) && !e.GroundObject ? (e.Node, e.Figure ?? FigureNode(e), e.Player) : null;

    // An entity's figure node (classic figures aren't kept in Entity.Figure): the child holding its AnimationPlayer.
    private static Node3D? FigureNode(Entity e) =>
        e.Player?.GetParent() is Node3D n && n != e.Node ? AncestorUnder(n, e.Node) : null;

    private static Node3D? AncestorUnder(Node3D n, Node3D root)
    {
        Node3D cur = n;
        while (cur.GetParent() is Node3D p && p != root)
            cur = p;
        return cur.GetParent() == root ? cur : null;
    }

    private Mount? MountOf(ushort id) => id == SelfId ? _ownMount : _entities.GetValueOrDefault(id)?.Riding;

    private void SetMount(ushort id, Mount? m)
    {
        if (id == SelfId)
            _ownMount = m;
        else if (_entities.TryGetValue(id, out Entity? e))
            e.Riding = m;
    }

    private bool IsRiding(ushort id) => MountOf(id) is not null;

    // ----- 0x4E: a player's own horse -----

    private void OnHorseChanged(ControlledHorse h)
    {
        Dismount(h.PlayerId);
        if (!h.Mounted || Rider(h.PlayerId) is not var (node, figure, anim))
        {
            Log.Print($"[ride] {h.PlayerId} off their horse");
            return;
        }
        var m = new Mount { Clip = $"a{RideHorseSlot}", FigureHome = figure?.Position ?? Vector3.Zero };
        if (HorseOf(h.HorseId) is var (model, coat) && Figure(model) is { } horse)
        {
            var inst = (Node3D)horse.Template.Duplicate();
            inst.Scale = new Vector3(horse.Scale, horse.Scale, horse.Scale);
            inst.Rotation = new Vector3(0, Mathf.Pi, 0);   // figures face +Z; entities face -Z
            inst.Name = "Horse";
            node.AddChild(inst);
            (m.Horse, m.HorseScale, m.HorseStrides, m.HorseModel) = (inst, horse.Scale, StridesOf(model, catacombs: false), model);
            m.HorseAnim = inst.FindChildren("*", "AnimationPlayer", true, false).FirstOrDefault() as AnimationPlayer;
            Log.Print($"[ride] {h.PlayerId} on horse {h.HorseId} (model {model}, coat {coat} not drawn; barding {h.Barding}, saddle {h.Saddle})");
        }
        else
            Log.Print($"[ride] {h.PlayerId} on horse {h.HorseId}: no horse model in the library");
        SetMount(h.PlayerId, m);
        StartRideClip(h.PlayerId, m, anim);
    }

    // ----- 0xC8: a steed or seat the server placed -----

    private void OnRiding(Riding r)
    {
        if (!r.Mount)
        {
            if (MountOf(r.RiderId) is { Steed: > 0 })
                Dismount(r.RiderId);
            Log.Print($"[ride] {r.RiderId} off {r.SteedId}");
            return;
        }
        if (Rider(r.RiderId) is not var (_, figure, anim) || !_entities.TryGetValue(r.SteedId, out Entity? steed))
        {
            Log.Print($"[ride] {r.RiderId} on {r.SteedId}: rider or steed unknown, ignored");
            return;
        }
        Dismount(r.RiderId);
        // On an object, retail seats riders at "saddleNN" (Boat Ride, clip 110) or at "siegepoint_NN", where they stand idle
        // (daoc-re's moving-objects note).
        bool siegeSeat = steed.GroundObject && NamedPoint(steed.Node, $"saddle{r.Seat + 1:00}") is null
            && NamedPoint(steed.Node, $"siegepoint_{r.Seat + 1:00}") is not null;
        string clip = siegeSeat ? "idle" : $"a{(steed.GroundObject ? BoatRideSlot : RideSlotOf(steed.Model))}";
        var m = new Mount { Steed = r.SteedId, Seat = r.Seat, Clip = clip, FigureHome = figure?.Position ?? Vector3.Zero };
        SetMount(r.RiderId, m);
        StartRideClip(r.RiderId, m, anim);
        Log.Print($"[ride] {r.RiderId} on {r.SteedId} seat {r.Seat}, clip {m.Clip}{(SeatPoint(steed, r.Seat) is null ? " (no seat: 5 units up)" : "")}");
    }

    private void StartRideClip(ushort id, Mount m, AnimationPlayer? anim)
    {
        if (anim is null || !anim.HasAnimation(m.Clip))
            return;
        SetLoop(anim.GetAnimation(m.Clip), Animation.LoopModeEnum.Linear);
        anim.Play(m.Clip, customBlend: 0.2);
        if (id == SelfId)
            _bodyClip = m.Clip;
        else if (_entities.TryGetValue(id, out Entity? e))
            e.Clip = m.Clip;
    }

    private ulong _dismountAskedMs;
    private bool _dismountKeyWasDown;

    // A move key on a server steed asks to get off (retail's movement tick); once per key press, at most once a second.
    private void DismountByMoving()
    {
        bool down = KeyBindings.Held(ControlAction.Forward) || KeyBindings.Held(ControlAction.Back)
            || KeyBindings.Held(ControlAction.StrafeLeft) || KeyBindings.Held(ControlAction.StrafeRight);
        bool pressed = down && !_dismountKeyWasDown;
        _dismountKeyWasDown = down;
        ulong now = Time.GetTicksMsec();
        if (!pressed || now - _dismountAskedMs < 1000 || _session is not { } session)
            return;
        _dismountAskedMs = now;
        Reply("You try to dismount.");
        _ = Send(() => session.DismountAsync(), "dismount");
    }

    private void Dismount(ushort id)
    {
        if (MountOf(id) is not { } m)
            return;
        SetMount(id, null);
        if (m.Horse is not null && IsInstanceValid(m.Horse))
            m.Horse.QueueFree();
        if (Rider(id) is var (_, figure, _) && figure is not null && IsInstanceValid(figure))
            figure.Position = m.FigureHome;
        if (id == SelfId)
            _bodyClip = "";   // the motion clips take over next frame
        else if (_entities.TryGetValue(id, out Entity? e))
            e.Clip = "";
    }

    // A seat on a steed, in world space: an object's "saddle0<seat+1>" (under "saddlepoint") or "siegepoint_0<seat+1>", else
    // the figure's "saddle".
    private static Vector3? SeatPoint(Entity steed, byte seat) =>
        steed.GroundObject ? NamedPoint(steed.Node, $"saddle{seat + 1:00}") ?? NamedPoint(steed.Node, $"siegepoint_{seat + 1:00}")
            : NamedPoint(steed.Node, "saddle");

    // Where a named point of a model is now: a node of that name, else a bone of its skeleton (a figure's "saddle" is
    // one of its bones, moving with its clip).
    private static Vector3? NamedPoint(Node3D root, string name)
    {
        if (root.FindChild(name, true, false) is Node3D node)
            return node.GlobalPosition;
        foreach (Node n in root.FindChildren("*", "Skeleton3D", true, false))
            if (n is Skeleton3D skel && skel.FindBone(name) is int bone and >= 0)
                return skel.GlobalTransform * skel.GetBoneGlobalPose(bone).Origin;
        return null;
    }

    // Each frame, after everything else has moved: riders onto their saddles, horses' clips to their riders' speed.
    private void UpdateRiders()
    {
        if (_ownMount is { } own)
            Seat(SelfId, own);
        foreach ((ushort id, Entity e) in _entities)
            if (e.Riding is { } m)
                Seat(id, m);
    }

    private void Seat(ushort id, Mount m)
    {
        if (Rider(id) is not var (node, figure, _))
            return;
        if (m.Steed == 0)
        {
            // Our own horse: the figure up onto its saddle; the horse's gait from the rider's speed.
            if (m.Horse is null || !IsInstanceValid(m.Horse))
                return;
            if (figure is not null && NamedPoint(m.Horse, "saddle") is Vector3 saddle)
                figure.GlobalPosition = saddle;
            float speed = id == SelfId ? _ownSpeed * (_ownBackward ? -1 : 1)
                : _entities.TryGetValue(id, out Entity? e) && e.Moved ? e.MoveSpeed : 0;
            AnimateHorse(m, speed);
            return;
        }
        if (!_entities.TryGetValue(m.Steed, out Entity? steed) || !IsInstanceValid(steed.Node))
        {
            Dismount(id);
            return;
        }
        // On a server steed the rider is where its seat is, facing the steed's way.
        Vector3 at = SeatPoint(steed, m.Seat) ?? steed.Node.GlobalPosition + Vector3.Up * SteedFallbackUnits * RegionMetresPerUnit;
        node.GlobalPosition = at;
        node.GlobalRotation = new Vector3(0, steed.Node.GlobalRotation.Y, 0);
        if (id == SelfId)
            _bodyYaw = steed.Node.GlobalRotation.Y;
    }

    // The horse's idle / walk / run / back, at its strides' rate (as AnimateMotion does for figures).
    private void AnimateHorse(Mount m, float units)
    {
        if (m.HorseAnim is not { } anim || (_seconds < m.HorseHoldUntil && Mathf.Abs(units) < 1))
            return;
        float runAbove = _speedPercent > 0 ? _speedPercent : 100;
        DaocAssets.Figures.Strides? s = m.HorseStrides;
        float Rate(float speed, int stride, float fallback) => Mathf.Clamp(Mathf.Abs(speed), 50, 600) / (m.HorseScale * (stride > 0 ? stride : fallback));
        (string clip, float rate) = Mathf.Abs(units) < 1 ? ("idle", 1f)
            : units > runAbove ? ("run", Rate(units, s?.Run ?? 0, 150))
            : units > 0 ? ("walk", Rate(units, s?.Walk ?? 0, 75))
            : (anim.HasAnimation("back") ? "back" : "walk", Rate(units, s?.Back ?? 0, 75));
        if (!anim.HasAnimation(clip))
            return;
        anim.SpeedScale = rate;
        if (m.HorseClip == clip)
            return;
        SetLoop(anim.GetAnimation(clip), Animation.LoopModeEnum.Linear);
        anim.Play(clip, customBlend: 0.2);
        m.HorseClip = clip;
    }
}
