// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: Other players and NPCs (M5+): spawning, figures and their look, gear, attack mode, interpolation.

using DaocProtocol.Net;
using DaocProtocol.Packets;
using DaocProtocol.Session;
using DaocProtocol.World;
using Godot;

namespace EodClient;

public partial class WorldView
{
    // ----- Live entities (M5): spawn, move, remove -----

    /// <summary>
    /// 0xA1 carries ZONE-LOCAL coordinates and only the low 8 bits of the entity's zone-skin id, so
    /// resolve the full zone within the player's region (all in-view entities share it) and add that
    /// zone's region-coordinate offset to recover a region-global position. Falls back to the
    /// player's own zone when the skin byte matches nothing (the common case: everyone in one zone).
    /// </summary>
    private Vector3 ZoneLocalToGodot(ushort xOffset, ushort yOffset, ushort z, int zoneSkin)
    {
        ushort region = _world.Position.RegionId;
        Zone zone = Zones.All.FirstOrDefault(zz => zz.RegionId == region && zz.Id == zoneSkin)
            ?? Zones.All.FirstOrDefault(zz => zz.RegionId == region && (zz.Id & 0xFF) == (zoneSkin & 0xFF))
            ?? _world.Zone;
        return ToGodot(zone.X + xOffset, zone.Y + yOffset, z);
    }

    // Static world objects (0xD9: doors, items, banners), by object id: drawn by their model (WorldView.Objects), not as
    // entities, and a position update for one must not turn it into a capsule.
    private readonly Dictionary<ushort, ObjectCreate> _worldObjects = new();

    // OpenDAoC's model for a creature it has hidden (HideableNpc.HiddenModel).
    private const ushort HiddenModel = 1;

    // Untargetable NPCs with no figure (markers and effects, e.g. a teleporter's light node): not drawn,
    // and kept here so their position updates don't spawn a grey capsule either.
    private readonly HashSet<ushort> _hiddenNpcs = new();

    private void OnWorldObject(ObjectCreate o)
    {
        // OpenDAoC sends every object in range again every 30 s (world_object_update_interval): the same one, unchanged,
        // keeps its node instead of being rebuilt.
        if (_worldObjects.TryGetValue(o.ObjectId, out ObjectCreate? known) && known == o && _objectNodes.ContainsKey(o.ObjectId))
            return;
        _worldObjects[o.ObjectId] = o;
        DrawWorldObject(o);
        RegisterGroundObject(o);
    }

    // Nearest Loot's candidates: a 0xD9 object whose flags byte has 0x04 (it sets both of retail's loot fields; 0x12 needs
    // 0x04 and 0x08), as OpenDAoC marks a drop its player may take; 0x08 (a keep banner) isn't loot (daoc-re RE/99).
    private static bool IsLootable(ObjectCreate o) => (o.FlagsByte & 0x04) != 0;

    // A 0xD9 object can be targeted, as retail's ground objects (kind 0) can (daoc-re RE/76): left click targets it,
    // right click interacts, double click picks it up, Target Object and Nearest Loot find it. It stays where it was
    // placed (0xA1 doesn't move it). Doors (an id after the name) keep their own handling. A name plate only with
    // objects.csv Show Name.
    private void RegisterGroundObject(ObjectCreate o)
    {
        if (_entities.Remove(o.ObjectId, out Entity? old))
            old.Node.QueueFree();   // an NPC or capsule with that oid is replaced
        if (o.ExtraId is not null || !_objectNodes.TryGetValue(o.ObjectId, out Node3D? node))
            return;
        var e = new Entity
        {
            Node = node, ServerY = node.Position.Y, TargetYaw = node.Rotation.Y, LastUpdate = _seconds, Model = o.Model,
            GroundObject = true, Lootable = IsLootable(o), Name = o.Name, Pickable = true, Realm = o.Realm,
        };
        _entities[o.ObjectId] = e;
        AddObjectPickShape(node, o.ObjectId);
        e.NameColor = PlateColour(e, false);
        if (ObjectTemplate(o.Model) is var (_, entry, _) && entry.ShowName && o.Name.Length > 0)
            e.Nameplate = Nameplate(node, HeadHeight(e), o.Name, "", e.NameColor, ClientSettings.NameKinds.Monsters);
    }

    private void OnObjectMoved(ObjectUpdate u)
    {
        // The server sends 0xA1 for our own character too; we drive that from input, so skip it.
        if (u.ObjectId == _world.Position.ObjectId || _worldObjects.ContainsKey(u.ObjectId) || _hiddenNpcs.Contains(u.ObjectId))
            return;
        Vector3 pos = ZoneLocalToGodot(u.XOffsetInZone, u.YOffsetInZone, u.Z, u.ZoneSkin);
        float yaw = YawFromHeading(u.HeadingOnly);
        if (_entities.TryGetValue(u.ObjectId, out Entity? e))
        {
            e.Health = u.HealthPercent;
            TargetDown(u.ObjectId, u.HealthPercent);
            // Retail sets an NPC's position as sent (no blend), then moves it itself until the next update: along its
            // heading at the sent speed, or straight to the sent destination, stopping there (daoc-re RE/77).
            if (_motionLog)
                LogMotion(u, e, pos);
            SnapTo(e, pos);
            e.MoveSpeed = e.Dead ? 0 : u.UnitsPerSecond;
            e.ZSpeed = u.ZSpeed;
            e.Destination = u.HasDestination && !e.Dead
                ? ZoneLocalToGodot(u.DestinationX, u.DestinationY, u.DestinationZ, u.DestinationZoneSkin) : null;
            e.Follow = u.TargetId;
            if (e.Vehicle)
            {
                // Retail resets a vehicle's realm from every 0xA1 (0 when the bits are clear), and its 0x10 / 0x20 flags
                // replace 0x12's floating bit (daoc-re RE/98).
                e.GroundedAtSpawn = true;
                if (e.Realm != u.Realm)
                {
                    e.Realm = u.Realm;
                    RestylePlate(u.ObjectId);
                }
            }
            // Flying (0x20) or underwater (0x10): its height is its own.
            e.Grounded = e.GroundedAtSpawn && !u.Flying && !u.Underwater;
            TurnTo(e, yaw, blend: true);   // NPCs always turn over 500 ms
            e.LastUpdate = _seconds;
        }
        else if (_removedAt.TryGetValue(u.ObjectId, out double removed) && _seconds - removed < LateUpdateSeconds)
        {
            // An update that arrived just after the server removed the object (a creature it has just killed: owner,
            // 2026-12-20, a grey capsule beside the dead crab). Not a new object: no capsule and no create request,
            // which the server would answer for whatever gets that id next (the capsule became a crab far away).
            Log.Print($"[entity] {u.ObjectId}: an update {_seconds - removed:0.0} s after its removal: ignored");
        }
        else
        {
            // An update for something we never saw spawn (we entered mid-session, or the create
            // packet is one we don't parse yet): place a plain capsule so the world isn't empty, and ask
            // the server for its create packet (0xBE, as retail does), once per object.
            bool ask = _session is not null && _closedReason is null && _objectsRequested.Add(u.ObjectId);
            Log.Print($"[entity] {u.ObjectId}: seen only by its position updates (no create packet): a grey capsule" +
                (ask ? ", create requested" : ""));
            SpawnEntity(u.ObjectId, pos, yaw, new Color(0.55f, 0.55f, 0.6f));
            if (ask)
                _ = RequestObject(u.ObjectId);
        }
    }

    private void OnNpcSpawned(NpcCreate npc)
    {
        Vector3 pos = ToGodot(npc.X, npc.Y, npc.Z);
        // OpenDAoC hides a creature without removing it (HideableNpc: a night spawn by day) by sending it as
        // model 1, untargetable, name hidden and peaceful, and sends it again with its real model when it shows.
        // Model 1 is the client table's "Demon": drawn, the hidden zombie boars of Camelot Hills stood in a field
        // as red demons (owner, 2026-11-06).
        bool serverHidden = npc.ModelId == HiddenModel && npc.Untargetable;
        if (serverHidden || npc.Untargetable && Figure(npc.ModelId) is null && EffectsOf(npc.ModelId).Count == 0)
        {
            // A marker we have neither a figure nor an effect for: a capsule would stand where the real
            // client shows no creature.
            OnObjectRemoved(npc.ObjectId);
            _hiddenNpcs.Add(npc.ObjectId);
            Log.Print($"[entity] {npc.ObjectId} \"{npc.Name}\": " + (serverHidden
                ? "hidden by the server (model 1, untargetable): not drawn"
                : $"untargetable, no figure for model {npc.ModelId}: not drawn"));
            return;
        }
        // Shown again (a night spawn at nightfall): its position updates count once more.
        _hiddenNpcs.Remove(npc.ObjectId);
        bool drawn = SpawnEntity(npc.ObjectId, pos, YawFromHeading(npc.HeadingOnly), RealmColor(npc.Flags >> 6), npc.ModelId, npc.Size,
            pickable: !npc.Untargetable);
        if (_entities.TryGetValue(npc.ObjectId, out Entity? spawned))
        {
            // OpenDAoC's server has no terrain: a creature wandering over a hill keeps its spawn height and floats or
            // sinks (owner's goblin fishermen, Black Mtns. South, 2026-11-10). Unless it flies or swims, it stands on
            // the ground under where the server puts it (GroundEntities).
            spawned.Grounded = spawned.GroundedAtSpawn = !npc.Flying && !npc.Swimming;
            spawned.ProbedAt = new Vector3(float.NaN, 0, 0);
            // Created already moving (along its heading; the destination comes with its first 0xA1).
            spawned.MoveSpeed = (npc.Speed & 0x800) != 0 ? -(npc.Speed & 0x7FF) : npc.Speed & 0x7FF;
            SetQuestGlyph(spawned, npc.Quest);
            spawned.Name = npc.Name;
            spawned.Peaceful = npc.Peaceful;
            NameNpc(spawned, npc);
        }
        if (!drawn)
        {
            Log.Print($"[entity] {npc.ObjectId} \"{npc.Name}\": no figure for model {npc.ModelId} (sent {npc.Model}): a capsule");
            Fallbacks.Note("NPC drawn as a capsule", $"model {npc.ModelId}");
        }
    }

    // 0x12: a boat or siege weapon, as the retail client takes it (daoc-re RE/98): a ground object (kind 0) whose model is an
    // objects.csv row, drawn from the converted object model at scale 1. The vehicle bit lets 0xA1 move it like an NPC.
    // The same oid again with the same model, as a vehicle, is ignored (OpenDAoC sends the ram twice at a login); another
    // figure with that oid is replaced. A name plate only when the objects.csv row has Show Name; grounded unless flagged
    // floating. Left click targets it, right click interacts (0x7A). It is never a Target Enemy / Friend candidate.
    // Not built: the look bytes (emblem, figurehead at "bowsprit", hull and trim tints, the object's tint; OpenDAoC sends
    // 0 for all), its sound set, idle / run / siege load / fire animations and effect (objects.csv 21, 53-60, 55), riders
    // (0xC8 seats). Double-click pick-up (0xB5), Nearest Loot and Target Object treat it as a kind-0 object
    // (WorldView.Loot, WorldView.TargetKeys).
    private void OnMovingObject(MovingObjectCreate o)
    {
        if (_entities.TryGetValue(o.ObjectId, out Entity? known) && known.Vehicle && known.ObjectModel == o.ModelRow)
            return;
        _hiddenNpcs.Remove(o.ObjectId);
        if (_worldObjects.Remove(o.ObjectId))
            RemoveWorldObjectNode(o.ObjectId);   // a ground object with that oid is replaced
        ushort row = o.ModelRow;
        DaocAssets.Figures.ObjectModel? entry = row is not 0xFFFF && ObjectTemplate(row) is var (_, en, _) ? en : null;
        bool drawn = SpawnEntity(o.ObjectId, ToGodot(o.X, o.Y, o.Z), YawFromHeading(o.HeadingOnly), RealmColor(o.Realm),
            objectModel: row is 0xFFFF ? (ushort)0 : row, pickable: true);
        Log.Print($"[entity] {o.ObjectId} \"{o.Name}\": {(o.Vehicle ? "vehicle" : "object")}, model {o.Model}, flags 0x{o.Flags:X2} " +
                 $"(realm {o.Realm}{(o.Floating ? ", floating" : "")}{(o.Lootable ? ", lootable" : "")}), emblem {o.Emblem}" +
                 (drawn ? "" : row is 0xFFFF ? ": no model (0xFFFF)" : ": no object model, a capsule"));
        if (!_entities.TryGetValue(o.ObjectId, out Entity? e))
            return;
        if (row is 0xFFFF)
            e.Node.Visible = false;   // exists, but nothing to draw
        (e.GroundObject, e.Vehicle, e.Lootable) = (true, o.Vehicle, o.Lootable);
        (e.ObjectModel, e.PlayerBoat) = (row, entry?.PlayerBoat == true);
        e.Grounded = e.GroundedAtSpawn = !o.Floating;
        e.ProbedAt = new Vector3(float.NaN, 0, 0);
        (e.Name, e.Realm) = (o.Name, o.Realm);
        e.NameColor = PlateColour(e, false);
        if (entry?.ShowName == true && o.Name.Length > 0)
            e.Nameplate = Nameplate(e.Node, HeadHeight(e), o.Name, "", e.NameColor, ClientSettings.NameKinds.Monsters);
    }

    private void OnPlayerSpawned(PlayerCreate p)
    {
        _sessionObjects[p.SessionId] = p.ObjectId;
        Vector3 pos = ToGodot(p.X, p.Y, p.Z);
        // Drawn like your own character (its model id's Catacombs figure); without one, a capsule in a
        // brighter tint so other players read as players, not mobs.
        bool drawn = SpawnEntity(p.ObjectId, pos, YawFromHeading(p.HeadingOnly), new Color(0.95f, 0.85f, 0.3f), DaocProtocol.Packets.PlayerModel.Id(p.Model), look: p.Look);
        if (_entities.TryGetValue(p.ObjectId, out Entity? spawned))
        {
            (spawned.Name, spawned.Prefix, spawned.LastName) = (p.Name, p.Prefix, p.LastName);
            NamePlayer(spawned, p);
        }
        if (!drawn)
        {
            Log.Print($"[entity] {p.ObjectId} \"{p.Name}\": no figure for model {DaocProtocol.Packets.PlayerModel.Id(p.Model)} (sent {p.Model}): a capsule");
            Fallbacks.Note("player drawn as a capsule", $"model {DaocProtocol.Packets.PlayerModel.Id(p.Model)}");
        }
    }

    // Players we heard from but never saw created: asked for by session id (0xD5, as the server expects of a client), again
    // after 6 s if the create still hasn't come (retail's interval; out of range then, or gone).
    private readonly Dictionary<ushort, double> _playersRequested = new();

    private void RequestPlayer(ushort sessionId)
    {
        if (_session is null || _closedReason is not null || sessionId == 0
            || (_playersRequested.TryGetValue(sessionId, out double at) && _seconds - at < 6))
            return;
        _playersRequested[sessionId] = _seconds;
        Log.Print($"[entity] player session {sessionId}: heard from but never created, create requested");
        _ = Send(() => _session.RequestPlayerAsync(sessionId), "player create request");
    }

    // Objects whose create we asked for (0xBE), so each is asked for once while in view.
    private readonly HashSet<ushort> _objectsRequested = new();

    private async System.Threading.Tasks.Task RequestObject(ushort objectId)
    {
        try { await _session!.RequestObjectAsync(objectId); }
        catch (System.Exception e) { Log.Print($"[entity] {objectId}: create request failed: {e.Message}"); }
    }

    // A near NPC removed "with the death effect" (0xA2 type 0) stays as a corpse (daoc-re 2026-11-14): it lies in its
    // Death clip (started now if no 0xAE came), stops moving, any hover height settles to the ground over 1 s, and it
    // is dropped after CorpseSeconds. It is no longer reached by its id: a later 0xA2 can't remove it, and a new NPC
    // with the same id is a new figure beside it. Players, NPCs beyond 4000 units (retail's model unload) and objects
    // go at once. The death sound (sound set slot 4) plays when no 0xAE came. What retail does when the 20 s end
    // (fade, sink or removal) isn't known; we just remove it. The nameplate goes with the id (ours).
    private const double CorpseSeconds = 20;
    private const float CorpseMaxUnits = 4000;
    private readonly List<Corpse> _corpses = new();

    private sealed class Corpse
    {
        public required Entity Entity;
        public double Until;          // _seconds when it is dropped
        public float FromY, ToY;      // hover settle: height at the start and the ground under it
        public double Settled;        // _seconds the settle began
    }

    // When the server last removed each id (0xA2): a position update for it within LateUpdateSeconds is a late one.
    private readonly Dictionary<ushort, double> _removedAt = new();
    private const double LateUpdateSeconds = 5;

    private void OnObjectRemoved(ushort objectId, ushort type)
    {
        _removedAt[objectId] = _seconds;
        // Retail (remove-object note): only types 0, 1 and 2; type 1 finds no player (nor a corpse: ours are out of _entities
        // already), type 2 finds only players.
        bool isPlayer = _entities.TryGetValue(objectId, out Entity? found) && found.IsPlayer;
        if (type > RemoveObject.Player || type == RemoveObject.NonPlayer && isPlayer || type == RemoveObject.Player && !isPlayer)
        {
            Log.Print($"[entity] 0xA2 type {type} for #{objectId}: ignored (as retail)");
            return;
        }
        if (_entities.TryGetValue(objectId, out Entity? vehicle) && vehicle.Vehicle)
        {
            // A boat or siege weapon: no corpse. Type 0 leaves a player boat for 20 s, stopped, with no fade or sink (as the
            // remove-object note found), anything else goes at once (daoc-re RE/98).
            if (type == RemoveObject.WithDeathEffect && vehicle.PlayerBoat)
            {
                (vehicle.MoveSpeed, vehicle.Destination) = (0, null);
                Node3D node = vehicle.Node;
                GetTree().CreateTimer(20).Timeout += () =>
                {
                    if (_entities.TryGetValue(objectId, out Entity? still) && still.Node == node)
                        OnObjectRemoved(objectId);
                };
                return;
            }
            OnObjectRemoved(objectId);
            return;
        }
        if (type == RemoveObject.WithDeathEffect)
            TargetDown(objectId, 0);
        if (type == RemoveObject.WithDeathEffect && _entities.TryGetValue(objectId, out Entity? dying) && !dying.IsPlayer
            && dying.Node.Position.DistanceTo(_body.Position) <= CorpseMaxUnits * RegionMetresPerUnit)
        {
            _entities.Remove(objectId);
            if (!dying.Dead)
            {
                if (Audio?.Tables is not null && _soundSets?.Creature(dying.Model) is int row &&
                    Audio.Tables.Creatures.Get(row, DeathVocal) is string vocal)
                    Audio.Play(vocal, dying.Node.Position);   // no 0xAE came: its death sound now (WorldView.Sound)
                DropEntity(dying, true);
            }
            if (dying.Nameplate is not null && IsInstanceValid(dying.Nameplate))
                dying.Nameplate.Visible = false;
            float y = dying.Node.Position.Y;
            _corpses.Add(new Corpse
            {
                Entity = dying, Until = _seconds + CorpseSeconds, FromY = y, ToY = dying.GroundY ?? float.NaN, Settled = _seconds,
            });
        }
        OnObjectRemoved(objectId);
    }

    // Corpses settle to the ground over their first second and go when their time is up.
    private void UpdateCorpses()
    {
        for (int i = _corpses.Count - 1; i >= 0; i--)
        {
            Corpse c = _corpses[i];
            if (!IsInstanceValid(c.Entity.Node) || _seconds >= c.Until)
            {
                if (IsInstanceValid(c.Entity.Node))
                    c.Entity.Node.QueueFree();
                _corpses.RemoveAt(i);
                continue;
            }
            if (float.IsNaN(c.ToY))
                continue;   // a flyer's ground is probed in the next physics frame (ProbeCorpses)
            float f = Mathf.Min(1f, (float)(_seconds - c.Settled));
            Vector3 p = c.Entity.Node.Position;
            c.Entity.Node.Position = new Vector3(p.X, c.FromY + (c.ToY - c.FromY) * f, p.Z);
        }
    }

    // A corpse that wasn't standing on the ground (a flyer, a swimmer) is grounded once: the floor or terrain under it,
    // probed in the physics frame like GroundEntities; with none found it stays where it is.
    private void ProbeCorpses()
    {
        foreach (Corpse c in _corpses)
        {
            if (!float.IsNaN(c.ToY) || !IsInstanceValid(c.Entity.Node))
                continue;
            Vector3 at = c.Entity.Node.Position;
            c.ToY = GroundRay(new Vector3(at.X, at.Y + 3f, at.Z), new Vector3(at.X, at.Y - 400f, at.Z), ~NotSolid) ?? at.Y;
            (c.FromY, c.Settled) = (at.Y, _seconds);
        }
    }

    private void OnObjectRemoved(ushort objectId)
    {
        _objectsRequested.Remove(objectId);
        _equipment.Remove(objectId);
        _worldObjects.Remove(objectId);
        RemoveWorldObjectNode(objectId);
        _hiddenNpcs.Remove(objectId);
        if (_entities.Remove(objectId, out Entity? e))
            e.Node.QueueFree();
        ForgetTarget(objectId);
        ForgetSecondary(objectId);
    }

    // Retail deletes an entity more than 6000 units (3D) from the player (daoc-re RE/77 "When the client deletes entities
    // itself"), and with it the target. OpenDAoC sees objects to about 3600 units, so it creates one afresh when the
    // player comes back. Before, a target stayed selected across the map (owner 2026-12-20: the stablemaster after a horse
    // route). Checked twice a second; the steed carrying us is kept.
    private const float ForgetBeyondUnits = 6000;
    private double _farCheckAt;
    private readonly List<ushort> _farAway = [];

    private void ForgetFarEntities()
    {
        if (_seconds < _farCheckAt)
            return;
        _farCheckAt = _seconds + 0.5;
        float beyond = ForgetBeyondUnits * RegionMetresPerUnit;
        Vector3 me = _body.GlobalPosition;
        _farAway.Clear();
        foreach ((ushort id, Entity e) in _entities)
            if (id != SelfId && id != _ownMount?.Steed && IsInstanceValid(e.Node) && e.Node.GlobalPosition.DistanceSquaredTo(me) > beyond * beyond)
                _farAway.Add(id);
        foreach (ushort id in _farAway)
        {
            Log.Print($"[entity] #{id} more than {ForgetBeyondUnits:0} units away: removed");
            OnObjectRemoved(id);
        }
    }

    private static Color RealmColor(int realm) => realm switch
    {
        1 => new Color(0.6f, 0.2f, 0.2f),   // Albion red
        2 => new Color(0.2f, 0.4f, 0.75f),  // Midgard blue
        3 => new Color(0.3f, 0.6f, 0.3f),   // Hibernia green
        _ => new Color(0.55f, 0.55f, 0.6f), // neutral
    };

    // look: a player (drawn with its Catacombs figure, dressed in its face and hair); null for an NPC.
    // Returns whether it is drawn as a figure (false: a capsule).
    // objectModel: an objects.csv model instead (a boat or siege weapon, 0x12), drawn from its converted object model.
    private bool SpawnEntity(ushort objectId, Vector3 pos, float yaw, Color color, ushort model = 0, byte size = 50,
        CharacterLook? look = null, bool pickable = true, ushort objectModel = 0)
    {
        // Free any node we already have for this id before replacing it. This happens normally: an
        // entity first seen via a bare 0xA1 update spawns grey (OnObjectMoved), then its 0xDA/0x4B
        // create arrives and re-spawns it realm-coloured. Without freeing the old node it is orphaned
        // in the scene tree — the NPC is drawn twice (a grey ghost left at the old spot, z-fighting
        // the coloured one) until it next moves. Also covers a repeated create for a re-seen id.
        if (_entities.Remove(objectId, out Entity? existing))
            existing.Node.QueueFree();

        var node = new Node3D { Position = pos, Rotation = new Vector3(0, yaw, 0) };
        (bool figured, AnimationPlayer? anim, Node3D? dressed, float figureScale) = AttachFigure(node, objectId, color, model, size, look, objectModel);
        if (pickable)
            AddPickShape(node, objectId, size);
        _entityRoot.AddChild(node);
        var entity = new Entity { Node = node, ServerY = pos.Y, TargetYaw = yaw, Player = anim, LastUpdate = _seconds,
            Figure = dressed, Model = model, Look = look ?? default, Strides = StridesOf(model, catacombs: look is not null),
            SizeScale = figureScale * Mathf.Max(size, 1) / 50f, Pickable = pickable };
        _entities[objectId] = entity;
        PlayClip(entity, "idle");
        return figured;
    }

    // An entity's look under its node: a vehicle's object model, a figure (dressed when it has a Catacombs look), a model
    // that is only effects, or a capsule. Each part is marked FigureMeta, so a model change (0xDB) can take it off again.
    private const string FigureMeta = "eod_figure";

    private (bool Figured, AnimationPlayer? Anim, Node3D? Dressed, float FigureScale) AttachFigure(Node3D node, ushort objectId,
        Color color, ushort model, byte size, CharacterLook? look, ushort objectModel)
    {
        AnimationPlayer? anim = null;
        Node3D? dressed = null;
        bool figured = false;
        float figureScale = 1f;
        if (objectModel != 0 && ObjectTemplate(objectModel) is var (objectTemplate, _, objectGlb))
        {
            figured = true;
            var inst = (Node3D)objectTemplate.Duplicate();
            inst.Rotation = new Vector3(0, Mathf.Pi, 0);   // as a figure: entities face -Z
            inst.SetMeta("glb", objectGlb);
            node.AddChild(inst);
            // A boat's or siege weapon's own clips (objects.csv's idle / move / load / fire, WorldObjects.Clips): it plays them
            // as a figure does (AnimateVehicle, OnSiegeAnimation).
            if (inst.FindChildren("*", "AnimationPlayer", true, false).FirstOrDefault() is AnimationPlayer own && own.HasAnimation("idle"))
                anim = own;
        }
        else if (model != 0 && ((look is not null ? Figure(model, catacombs: true) : null) ?? Figure(model)) is { } figure)
        {
            // The server's model id is the client's monsters.csv row; mpk figures converted it to
            // models/model<id>.glb. Size 50 is normal; the table's own scale applies on top.
            figured = true;
            figureScale = figure.Scale;
            var inst = (Node3D)figure.Template.Duplicate();
            float scale = figure.Scale * Mathf.Max(size, 1) / 50f;
            inst.Scale = new Vector3(scale, scale, scale);
            inst.Rotation = new Vector3(0, Mathf.Pi, 0);   // figures face +Z; entities face -Z
            if (look is { } l && ApplyLook(inst, model, l).Length > 0)
            {
                dressed = inst;
                if (_equipment.TryGetValue(objectId, out EquipmentUpdate? gear))
                    Outfit(inst, model, l, gear.Items, gear.HoodUp, gear.CloakHidden, gear.HelmHidden, gear.ActiveWeapons, false);
                else
                    Outfit(inst, model, l, [], false, false, false, 0xFF, false);
            }
            node.AddChild(inst);
            anim = inst.FindChildren("*", "AnimationPlayer", true, false).FirstOrDefault() as AnimationPlayer;
            AttachEffects(inst, model);
        }
        else if (model != 0 && EffectsOf(model) is { Count: > 0 } effects)
        {
            // A model that is only an effect (OpenDAoC's teleporter marker, model 1923: an empty figure with
            // the "teleporter_ground" ring): the effects alone, at the model's scale and the NPC's size.
            figured = true;
            float scale = effects[0].Scale * Mathf.Max(size, 1) / 50f;
            var holder = new Node3D { Scale = new Vector3(scale, scale, scale), Rotation = new Vector3(0, Mathf.Pi, 0) };
            node.AddChild(holder);
            AttachEffects(holder, model);
        }
        else
        {
            node.AddChild(new MeshInstance3D
            {
                Mesh = new CapsuleMesh { Radius = 0.4f, Height = 2f },
                Position = new Vector3(0, 1, 0),
                MaterialOverride = new StandardMaterial3D { AlbedoColor = color },
            });
        }
        foreach (Node c in node.GetChildren())
            c.SetMeta(FigureMeta, true);
        return (figured, anim, dressed, figureScale);
    }

    // Sets a clip's loop mode only when it differs. Figures of one model share their Animation resources, and any write
    // to one (even the same value) marks it changed, so every player using it rebuilds its caches on the next frame:
    // a walking crowd of 500 stalled 100 ms a frame on this (crowd benchmark, 2026-11-29).
    private static void SetLoop(Animation a, Animation.LoopModeEnum mode)
    {
        if (a.LoopMode != mode)
            a.LoopMode = mode;
    }

    // A figure's clip, looping; a no-op for a capsule or a clip the figure lacks.
    // Clip names as Godot string names, made once: passing a plain string to HasAnimation converts it to a new StringName
    // (a Godot object with a finalizer) on every call, every frame for every figure, and those were most of the crowd's
    // garbage (crowd benchmark, 2026-12-20).
    private static readonly Dictionary<string, StringName> s_clipNames = new();

    private static StringName ClipName(string clip)
    {
        if (!s_clipNames.TryGetValue(clip, out StringName? name))
            s_clipNames[clip] = name = new StringName(clip);
        return name;
    }

    private static bool HasClip(AnimationPlayer player, string clip) => player.HasAnimation(ClipName(clip));

    private static void PlayClip(Entity e, string clip, float rate = 1f)
    {
        if (e.Player is null || !HasClip(e.Player, clip))
            return;
        e.Player.SpeedScale = rate;
        if (e.Clip == clip)
            return;
        SetLoop(e.Player.GetAnimation(ClipName(clip)), Animation.LoopModeEnum.Linear);
        e.Player.Play(ClipName(clip), customBlend: 0.2);
        e.Clip = clip;
        s_clipSwitches++;   // counted for the crowd benchmark (WorldView.Bench)
    }

    // Converted figures by model id (null: none for that id), loaded once each and duplicated per
    // entity: classic ones (models/model<id>.glb, listed in figures.csv) and Catacombs ones
    // (models/cata<id>.glb, catacombs.csv), both written by mpk figures.
    private readonly Dictionary<(ushort, bool), (Node3D Template, float Scale, string File)?> _figures = new();
    private Dictionary<int, float>? _figureScales, _cataScales;

    private (Node3D Template, float Scale, string File)? Figure(ushort model, bool catacombs = false)
    {
        if (_figures.TryGetValue((model, catacombs), out var cached))
            return cached;
        (Node3D, float, string)? result = null;
        string lib = string.IsNullOrEmpty(_libraryPath) ? "" : _libraryPath;
        Dictionary<int, float> scales = catacombs
            ? _cataScales ??= ReadFigureScales(lib.PathJoin("models").PathJoin("catacombs.csv"))
            : _figureScales ??= ReadFigureScales(lib.PathJoin("models").PathJoin("figures.csv"));
        // A Catacombs model id is drawn with its race's figure (cata_fig<N>.glb, shared by every model of
        // that race); Dress then puts on the model's own skins.
        _cataFig3 ??= ReadCataFigures(lib.PathJoin("models").PathJoin("catacombs.csv"));
        string file = !catacombs ? $"model{model}.glb"
            : _cataFig3.TryGetValue(model, out int fig3) ? $"cata_fig{fig3}.glb" : "";
        string path = lib.PathJoin("models").PathJoin(file);
        if (lib.Length > 0 && file.Length > 0 && scales.TryGetValue(model, out float scale) && Godot.FileAccess.FileExists(path))
        {
            if (!_figureFiles.TryGetValue(file, out Node3D? template))
            {
                template = ModelTexturing.LoadGlb(path, TexDirs("figures"));
                _figureFiles[file] = template;
            }
            if (template is not null)
                result = (template, scale, file);
        }
        _figures[(model, catacombs)] = result;
        return result;
    }

    // Loaded figure files (null: failed), shared by the model ids drawn with them.
    private readonly Dictionary<string, Node3D?> _figureFiles = new();

    // ----- Catacombs appearance -----

    // fig3 figure number per Catacombs model id (catacombs.csv column 4), read once.
    private Dictionary<int, int>? _cataFig3;

    // The travel window (Shift+F9): pick a zone, and the GM jump takes us there. The landing spot where the
    // converter wrote one, else the zone's middle at height 0: outdoors the character is then under the
    // terrain and is put on top of it (Ground), so no height needs knowing in advance.
    private TravelDialog OpenTravel() => TravelDialog.Open(this, ZonesDir, zone =>
    {
        if (_session is null || _closedReason is not null)
        {
            AppendChat("(offline: can't travel)", new Color(0.8f, 0.5f, 0.5f));
            return;
        }
        (float x, float y, float z, string where) = TravelDialog.Target(zone, ZonesDir, 0f);
        string command = System.FormattableString.Invariant($"/jump to {x:0} {y:0} {z:0} {zone.RegionId}");
        AppendChat($"Travelling to {zone.Name} (zone {zone.Id}, {where}): {command}", new Color(0.6f, 0.8f, 1f));
        Log.Print($"[world] travel to zone {zone.Id} {zone.Name}: {command}");
        _ = SendTravel(command);
    });

    // Sends a slash command and reports a failure in the chat log (travel, sprint).
    private async System.Threading.Tasks.Task SendTravel(string command)
    {
        try { await _session!.SendCommandAsync(command); }
        catch (System.Exception e) { AppendChat($"(could not send: {e.Message})", new Color(0.8f, 0.5f, 0.5f)); }
    }

    // Each living's last visible gear (0x15): it can come before or after the player's create packet.
    private readonly Dictionary<ushort, EquipmentUpdate> _equipment = new();

    private void OnEquipmentChanged(EquipmentUpdate gear)
    {
        _equipment[gear.ObjectId] = gear;
        if (_entities.TryGetValue(gear.ObjectId, out Entity? e) && e.Figure is { } figure)
        {
            Outfit(figure, e.Model, e.Look, gear.Items, gear.HoodUp, gear.CloakHidden, gear.HelmHidden, gear.ActiveWeapons, e.InCombat);
            e.CombatIdle = CombatIdle(gear.Items, gear.ActiveWeapons);
        }
    }

    // ----- Attack mode: weapons drawn -----

    // Players' session ids (0xBA names a player by session, the rest by object id), from their 0x4B.
    private readonly Dictionary<ushort, ushort> _sessionObjects = new();

    private async System.Threading.Tasks.Task SendAttack(bool start, bool byPlayer = true)
    {
        // Stopping takes effect at once: the server never refuses a stop, and our copy of the mode may have drifted from
        // the server's (it ends the attack on death without a 0x74). Starting waits for the server's 0x74: it can refuse
        // (no target, out of range) and says why in chat (ours; retail's key behaviour not known).
        if (!start || _session is null)
            OnAttackModeChanged(start);
        if (_session is null)
            return;
        try { await _session.AttackAsync(start, byPlayer); }
        catch (System.Exception e) { AppendChat($"(could not send: {e.Message})", new Color(0.8f, 0.5f, 0.5f)); }
    }

    // Our attack mode, as the server has it: draw or sheathe the weapons, and stand in the weapon's combat idle.
    private void OnAttackModeChanged(bool on)
    {
        if (_session is not null)
            _session.InAttackMode = on;   // the 0x80 bit of our 0xA9 health byte
        if (on == _attacking)
            return;
        _attacking = on;
        CombatMusic(on);
        WeaponModeSound(on);
        Log.Print($"[world] attack mode {(on ? "on: weapons drawn" : "off: weapons put away")}");
        if (_ownFigure is not null && IsInstanceValid(_ownFigure))
            Regear(_ownFigure, PlayerModel, PlayerWorn, PlayerActiveWeapons, _ownHelmHidden, PlayerHoodUp, on);
    }

    // Another player moved (S→C 0xA9): its position, facing and attack mode.
    private void OnPlayerMoved(PlayerPosition p)
    {
        if (p.ObjectId == _world.Position.ObjectId)
            return;
        _sessionObjects[p.SessionId] = p.ObjectId;
        if (!_entities.TryGetValue(p.ObjectId, out Entity? e))
        {
            RequestPlayer(p.SessionId);   // not seen created yet: ask for its 0x4B, which places it
            return;
        }
        // Retail: a moving player sent within 64 units (2D) of where we have it keeps our x/y and takes only the height;
        // otherwise (standing, farther, or moved by the server: action flag 0x40) it is set where sent. Its heading
        // turns over 500 ms only when its previous update came within 500 ms, else snaps (daoc-re RE/77).
        Vector3 pos = ToGodot(p.X, p.Y, p.Z);
        Vector3 here = e.Node.Position;
        if (_motionLog && (e.MoveSpeed != 0 || p.Speed != 0))
            Log.Print($"[motion] player \"{e.Name}\": off by {new Vector2(pos.X - here.X, pos.Z - here.Z).Length() / RegionMetresPerUnit:0} units " +
                $"after {_seconds - e.LastUpdate:0.00} s (speed {e.MoveSpeed:0} -> {p.Speed:0}, strafe {p.Strafe}, grounded {(p.Heading & 0x1000) != 0}; " +
                $"clip {(e.Clip.Length > 0 ? e.Clip : "-")} at {e.Player?.SpeedScale ?? 0:0.00}x)");
        bool moving = p.Speed != 0 || p.Strafe != 0;
        if (moving && !p.Teleported && new Vector2(pos.X - here.X, pos.Z - here.Z).Length() <= 64 * RegionMetresPerUnit)
            e.ServerY = pos.Y;
        else
            SnapTo(e, pos);
        TurnTo(e, YawFromHeading(p.HeadingOnly), blend: _seconds - e.LastUpdate <= 0.5);
        e.MoveSpeed = e.Dead ? 0 : p.Speed;
        e.Strafe = e.Dead ? 0 : p.Strafe;
        e.Grounded = (p.Heading & 0x1000) != 0;   // heading bit 0x1000: standing on the ground
        e.LastUpdate = _seconds;
        e.Health = p.HealthPercent;
        SetCombat(p.ObjectId, e, p.InCombat);
        SetPosture(e, p.Posture);
    }

    // Another player turned, or its state changed standing still (0xBA).
    private void OnPlayerTurned(PlayerHeading h)
    {
        if (!_sessionObjects.TryGetValue(h.SessionId, out ushort objectId) || !_entities.TryGetValue(objectId, out Entity? e))
        {
            RequestPlayer(h.SessionId);
            return;
        }
        TurnTo(e, YawFromHeading(h.HeadingOnly), blend: _seconds - e.LastUpdate <= 0.5);
        e.LastUpdate = _seconds;
        SetCombat(objectId, e, h.InCombat);
        SetPosture(e, h.Posture);
    }

    // A player's posture changed (its 0xA9 / 0xBA state byte, daoc-re RE/77): dead lies down (also for one first seen
    // dead, whose 0xAE we never got) and gets up again; sitting sits down, then holds the sit idle; landing from a jump
    // standing still plays the land clip once. Riding has no mount to sit on yet: it stands (not built).
    private void SetPosture(Entity e, PlayerPosture posture)
    {
        if (e.Posture == posture)
            return;
        PlayerPosture was = e.Posture;
        e.Posture = posture;
        if (_motionLog)
            GetTree().CreateTimer(1.5).Timeout += () => Log.Print($"[motion] player \"{e.Name}\": {was} -> {posture}, " +
                $"clip 1.5 s later {e.Player?.CurrentAnimation.ToString() ?? "-"} at {e.Player?.SpeedScale ?? 0:0.00}x");
        if (posture == PlayerPosture.Dead)
        {
            if (!e.Dead)
                DropEntity(e, true);
            return;
        }
        if (was == PlayerPosture.Dead && e.Dead)
            DropEntity(e, false);
        e.Clip = "";   // the next frame picks the posture's clip
        if (was is PlayerPosture.Jump or PlayerPosture.Fly && posture == PlayerPosture.Normal && e.MoveSpeed == 0 && e.Strafe == 0
            && e.Player is { } player && player.HasAnimation("land"))
        {
            PlayHeld(e, "land");
            e.HoldUntil = _seconds + player.GetAnimation("land").Length;
        }
    }

    // A clip played once and held on its last frame (jump: the tucked pose in the air; land).
    private static void PlayHeld(Entity e, string clip)
    {
        if (e.Player is null || e.Clip == clip || !e.Player.HasAnimation(clip))
            return;
        e.Player.SpeedScale = 1f;
        StartOnce(e.Player, clip);
        e.Clip = clip;
    }

    // Sits down (Sit Down once), then holds Sit Idle; a figure without the sit clips stands idle.
    private static void SitDown(Entity e)
    {
        if (e.Player is null || e.Clip == "sit")
            return;
        if (!e.Player.HasAnimation("sit_down") || !e.Player.HasAnimation("sit_idle"))
        {
            PlayClip(e, "idle");
            return;
        }
        SetLoop(e.Player.GetAnimation("sit_down"), Animation.LoopModeEnum.None);
        SetLoop(e.Player.GetAnimation("sit_idle"), Animation.LoopModeEnum.Linear);
        e.Player.SpeedScale = 1f;
        e.Player.Play("sit_down", customBlend: 0.2);
        e.Player.Queue("sit_idle");
        e.Clip = "sit";
    }

    private void SetCombat(ushort objectId, Entity e, bool on)
    {
        if (e.InCombat == on)
            return;
        e.InCombat = on;
        if (e.Figure is { } figure && _equipment.TryGetValue(objectId, out EquipmentUpdate? gear))
            Regear(figure, e.Model, gear.Items, gear.ActiveWeapons, gear.HelmHidden, gear.HoodUp, on);
    }

    // Re-hangs a figure's weapons (FigureLook.Gear) for attack mode on or off; the look and armour stay.
    private void Regear(Node3D figure, ushort model, IReadOnlyList<WornItem> worn, byte activeWeapons, bool helmHidden,
        bool hoodUp, bool drawn)
    {
        string lib = _libraryPath ?? "";
        _cataFig3 ??= ReadCataFigures(lib.PathJoin("models").PathJoin("catacombs.csv"));
        if (_cataFig3.TryGetValue(model, out int fig3))
            FigureLook.Gear(figure, lib.PathJoin("models").PathJoin($"fig3_{fig3}.json"), GearPath, lib.PathJoin("models").PathJoin("colours.json"),
                lib.PathJoin("models"), worn, activeWeapons, helmHidden, hoodUp, drawn, TexDirs("items"));
    }

    private string CombatIdle(IReadOnlyList<WornItem> worn, byte activeWeapons) =>
        FigureLook.CombatIdle(GearPath, worn, activeWeapons);

    // Standing still: the idle, or in attack mode the weapon's combat idle (else the one-hand one; a figure
    // converted before the combat clips existed has neither and keeps its idle).
    private static string Idle(AnimationPlayer? player, bool combat, string combatIdle) =>
        !combat || player is null ? "idle"
        : HasClip(player, combatIdle) ? combatIdle
        : HasClip(player, "combat_idle") ? "combat_idle" : "idle";

    // A player's Catacombs figure in full: its look (face, hair), its armour and cloak, then what it holds
    // and wears on its head. The look first, so a helm taken off gives the hair back.
    private string Outfit(Node3D figure, ushort model, CharacterLook look, IReadOnlyList<WornItem> worn,
        bool hoodUp, bool cloakHidden, bool helmHidden, byte activeWeapons, bool drawn)
    {
        string lib = _libraryPath ?? "";
        string text = ApplyLook(figure, model, look) + Dress(figure, model, look, worn, hoodUp, cloakHidden);
        if (_cataFig3 is not null && _cataFig3.TryGetValue(model, out int fig3))
            text += FigureLook.Gear(figure, lib.PathJoin("models").PathJoin($"fig3_{fig3}.json"), GearPath, lib.PathJoin("models").PathJoin("colours.json"),
                lib.PathJoin("models"), worn, activeWeapons, helmHidden, hoodUp, drawn, TexDirs("items"));
        return text;
    }

    // Dresses a player's Catacombs figure in worn items (FigureLook.Dress); a description for the log.
    private string Dress(Node3D figure, ushort model, CharacterLook look, IReadOnlyList<WornItem> worn, bool hoodUp, bool cloakHidden)
    {
        string lib = _libraryPath ?? "";
        _cataFig3 ??= ReadCataFigures(lib.PathJoin("models").PathJoin("catacombs.csv"));
        return _cataFig3.TryGetValue(model, out int fig3)
            ? FigureLook.Dress(figure, lib.PathJoin("models").PathJoin($"fig3_{fig3}.json"), lib.PathJoin("models").PathJoin("cata_items.json"),
                lib.PathJoin("models").PathJoin("cata_models.json"), lib.PathJoin("models").PathJoin("colours.json"), model, look, worn, hoodUp, cloakHidden,
                TexDirs("items"))
            : "";
    }

    // Dresses a player's Catacombs figure in its appearance (FigureLook); a description for the log.
    private string ApplyLook(Node3D figure, ushort model, CharacterLook look)
    {
        string lib = _libraryPath ?? "";
        _cataFig3 ??= ReadCataFigures(lib.PathJoin("models").PathJoin("catacombs.csv"));
        return _cataFig3.TryGetValue(model, out int fig3)
            ? FigureLook.Apply(figure, lib.PathJoin("models").PathJoin($"fig3_{fig3}.json"), look,
                TexDirs("figures"))
            : "";
    }

    // models/figures.csv and catacombs.csv (written by mpk figures; DaocAssets.Figures.FigureTable).
    private static Dictionary<int, DaocAssets.Figures.FigureRow> ReadFigureTable(string path) =>
        Godot.FileAccess.FileExists(path) ? DaocAssets.Figures.FigureTable.Read(TextFiles.Read(path)) : new();

    // catacombs.csv's fig3 per model id: the race's options file number.
    internal static Dictionary<int, int> ReadCataFigures(string path) =>
        ReadFigureTable(path).Values.Where(r => r.Fig3 is not null).ToDictionary(r => r.Id, r => r.Fig3!.Value);

    // ----- Model effects (monsters.csv "Mon Effect": glows, auras, the teleporter's ground ring) -----

    // models/effects.csv (model, scale, effect, attach, range), read once: the effects per model id.
    private Dictionary<int, List<(string Effect, string Attach, float Scale)>>? _effectTable;

    private IReadOnlyList<(string Effect, string Attach, float Scale)> EffectsOf(ushort model)
    {
        if (_effectTable is null)
        {
            _effectTable = new();
            string path = (_libraryPath ?? "").PathJoin("models").PathJoin("effects.csv");
            if (!string.IsNullOrEmpty(_libraryPath) && Godot.FileAccess.FileExists(path))
                foreach (string line in TextFiles.Read(path).Split('\n').Skip(1))
                {
                    string[] c = line.Trim().Split(',');
                    if (c.Length >= 4 && int.TryParse(c[0], out int id)
                        && float.TryParse(c[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sc))
                    {
                        if (!_effectTable.TryGetValue(id, out var list))
                            _effectTable[id] = list = new();
                        list.Add((c[2], c[3], sc));
                    }
                }
        }
        return _effectTable.TryGetValue(model, out var found) ? found : [];
    }

    // Hangs the model's effects on the figure: on the bone they name (following its animation), else on a node
    // of that name, else on the figure's root. An effect file that failed to load is skipped.
    private void AttachEffects(Node3D figure, ushort model)
    {
        string lib = _libraryPath ?? "";
        foreach ((string effect, string attach, _) in EffectsOf(model))
        {
            string file = effect + ".glb";
            if (!_figureFiles.TryGetValue(file, out Node3D? template))
            {
                string path = lib.PathJoin("models").PathJoin(file);
                template = Godot.FileAccess.FileExists(path)
                    ? ModelTexturing.LoadGlb(path, TexDirs("effects")) : null;
                _figureFiles[file] = template;
            }
            if (template is null)
                continue;
            var fx = (Node3D)template.Duplicate();
            fx.Name = "Effect_" + effect;
            fx.Ready += () => ModelTexturing.PlayOwnAnimation(fx);   // its moving parts, looping
            if (figure.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>()
                    .FirstOrDefault(s => s.FindBone(attach) >= 0) is { } skeleton)
            {
                var bone = new BoneAttachment3D { Name = "EffectOn_" + attach, BoneName = attach };
                skeleton.AddChild(bone);
                fx.Transform = FromGltf;   // a bone's frame is the NIF's (units, Z up); the effect was converted to glTF
                bone.AddChild(fx);
            }
            else if (figure.FindChild(attach, true, false) is Node3D node)
                node.AddChild(fx);
            else
                figure.AddChild(fx);
        }
    }

    // Undoes the converter's NIF→glTF transform (units to metres, Z up to Y up) for a converted model hung on a figure's
    // bone, whose frame stays the NIF's: as the gear's frames do (cata_gear.json, WriteCataGear).
    private static readonly Transform3D FromGltf = MakeFromGltf();

    private static Transform3D MakeFromGltf()
    {
        System.Numerics.Matrix4x4.Invert(DaocAssets.Nif.GltfExporter.NifToGltfMatrix, out var m);
        return new Transform3D(new Basis(new Vector3(m.M11, m.M12, m.M13), new Vector3(m.M21, m.M22, m.M23), new Vector3(m.M31, m.M32, m.M33)),
            new Vector3(m.M41, m.M42, m.M43));
    }

    // ----- Quest glyphs (the knot over a quest giver's head) -----

    // models/quest.csv (state, effect model, attach node), read once.
    private Dictionary<string, (string Effect, string Attach)>? _questGlyphs;

    // Puts the glyph for `quest` over the entity (replacing any it has), or takes it away for None. It hangs on the
    // figure's helmet bone (where the client's table attaches it), else its head, else above the entity.
    private void SetQuestGlyph(Entity e, QuestIndicator quest)
    {
        if (e.QuestGlyph is { } old)
        {
            old.QueueFree();
            e.QuestGlyph = null;
        }
        if (quest == QuestIndicator.None)
            return;
        string lib = _libraryPath ?? "";
        if (_questGlyphs is null)
        {
            _questGlyphs = new();
            string path = lib.PathJoin("models").PathJoin("quest.csv");
            if (lib.Length > 0 && Godot.FileAccess.FileExists(path))
                foreach (string line in TextFiles.Read(path).Split('\n').Skip(1))
                    if (line.Trim().Split(',') is { Length: >= 3 } c)
                        _questGlyphs[c[0]] = (c[1], c[2]);
        }
        if (!_questGlyphs.TryGetValue(quest.ToString().ToLowerInvariant(), out var glyph))
            return;
        string file = glyph.Effect + ".glb";
        if (!_figureFiles.TryGetValue(file, out Node3D? template))
        {
            string path = lib.PathJoin("models").PathJoin(file);
            template = Godot.FileAccess.FileExists(path) ? ModelTexturing.LoadGlb(path, TexDirs("effects")) : null;
            _figureFiles[file] = template;
        }
        if (template is null)
            return;
        var node = (Node3D)template.Duplicate();
        node.Name = "QuestGlyph";
        // Placed as retail shows it (Wicoessa's gold knot, Astoissi's cyan one): upright, centred 0.9 m over
        // the head, room for the name between. The files don't say how retail gets there: hung on the helmet frame as stored, the knot (under a
        // node flipped 180 degrees, "Dummy01") would sit a metre below it. Their small glow cards are billboards
        // authored at other offsets, so they are left out.
        var box = new Aabb();
        bool any = false;
        foreach (MeshInstance3D mi in node.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
        {
            if (mi.Mesh is null || mi.Mesh.GetFaces().Length <= 6)
            {
                mi.Visible = false;
                continue;
            }
            Aabb b = mi.Transform * mi.GetAabb();
            box = any ? box.Merge(b) : b;
            any = true;
        }
        node.Position = HeadHeight(e) + new Vector3(0, 0.9f, 0) - (any ? box.GetCenter() : Vector3.Zero);
        e.Node.AddChild(node);
        e.QuestGlyph = node;
    }

    // Where an entity's head is, in its own node's space: the figure's helmet or head bone at spawn, else 2 m up.
    private static Vector3 HeadHeight(Entity e) => HeadHeight(e.Node);

    private static Vector3 HeadHeight(Node3D root)
    {
        foreach (Skeleton3D sk in root.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>())
            foreach (string name in new[] { "Bip01 Helmet", "Bip01 Head" })
                if (sk.FindBone(name) is int bone and >= 0)
                    return (root.GlobalTransform.AffineInverse() * sk.GlobalTransform * sk.GetBoneGlobalPose(bone)).Origin;
        return new Vector3(0, 2f, 0);
    }

    // Texture folders for one kind of model, in search order: overrides, the kind's own converted copies
    // (textures/figures, textures/items, textures/effects: the install's file of that name where it differs
    // from the zone one), the shared textures, the library. Items fall back to the figures' copies.
    private string[] TexDirs(string scope)
    {
        string lib = _libraryPath ?? "";
        string tex = lib.PathJoin("textures");
        return scope == "items"
            ? [lib.PathJoin("overrides"), tex.PathJoin("items"), tex.PathJoin("figures"), tex, lib]
            : [lib.PathJoin("overrides"), tex.PathJoin(scope), tex, lib];
    }

    internal static Dictionary<int, float> ReadFigureScales(string path) =>
        ReadFigureTable(path).ToDictionary(kv => kv.Key, kv => kv.Value.Scale);

    // The ground under each grounded entity, probed in the physics frame (rays are only reliable there) wherever it now
    // stands: the first floor or terrain from a little above it down; when there is none (it was sent under the
    // ground), the terrain from high above. Without either (the zone not loaded yet), its own height. Retail probes
    // every entity that moved, every frame (daoc-re RE/77 "Grounding").
    // Retail's probe starts at the entity's own height (RE/77: offset 0); one unit up keeps a floor it stands exactly on.
    private const float FloorProbeAbove = 1 * RegionMetresPerUnit;

    private void GroundEntities()
    {
        foreach (Entity e in _entities.Values)
        {
            if (!e.Grounded)
            {
                e.GroundY = null;
                continue;
            }
            Vector3 at = e.Node.Position;
            if (Mathf.Abs(at.X - e.ProbedAt.X) < 0.05f && Mathf.Abs(at.Z - e.ProbedAt.Z) < 0.05f && Mathf.Abs(e.ServerY - e.ProbedAt.Y) < 0.05f)
                continue;
            // From a little above the higher of where it stands and where the server puts it: a creature walking uphill
            // has climbed above the server's height (OpenDAoC has no terrain), one sent onto a floor may be above us.
            float top = Mathf.Max(float.IsNaN(e.ProbedAt.X) ? e.ServerY : at.Y, e.ServerY);
            // Retail looks for a floor from just above the entity, or for an NPC walking to a higher destination from that
            // height + 128 units (RE/77). Starting higher stood the Frontiers portal stone's teleport ring on the stone's top,
            // 86 units up (Cruachan Gorge, 2026-11-18). Retail's 256 units for large creatures isn't built: "large" isn't known.
            float from = top + FloorProbeAbove;
            if (e.Destination is Vector3 dest && dest.Y > top)
                from = dest.Y + 128 * RegionMetresPerUnit;
            float? y = GroundRay(new Vector3(at.X, from, at.Z), new Vector3(at.X, top - 40f, at.Z), ~NotSolid)
                       ?? GroundRay(new Vector3(at.X, top + 80f, at.Z), new Vector3(at.X, top - 40f, at.Z), TerrainLayer);
            if (y is null)
                continue;   // nothing loaded under it yet: probe again next frame
            // Over water: retail raises the ground to the water level − 40 units for an entity not flagged underwater or diving
            // (daoc-re's delve-and-movement note), so unflagged water snakes and eels stay just under the surface instead of
            // on the riverbed (they were pulled 25 m down, 2026-11-10).
            if (GroundRay(new Vector3(at.X, top + 40f, at.Z), new Vector3(at.X, y.Value, at.Z), WaterLayer) is float water
                && water > y.Value)
                y = Mathf.Max(y.Value, water - 40 * RegionMetresPerUnit);
            if (float.IsNaN(e.ProbedAt.X) && Mathf.Abs(y.Value - e.ServerY) > 1f)
                Log.Print($"[entity] \"{e.Name}\" stood on the ground: {(y.Value - e.ServerY) / RegionMetresPerUnit:+0;-0} units from the server's height");
            (e.GroundY, e.ProbedAt) = (y, new Vector3(at.X, e.ServerY, at.Z));
        }
    }

    // One ray node, moved for each probe: DirectSpaceState.IntersectRay makes a query object and a result dictionary per
    // call (Godot objects with finalizers), and with a few hundred NPCs walking that was enough garbage for a collection
    // every second or so, each stalling a frame by ~20 ms (tools crowd benchmark, 2026-12-20). Same hits: bodies only,
    // no back faces, nothing from inside.
    private RayCast3D? _groundCaster;

    private float? GroundRay(Vector3 from, Vector3 to, uint mask)
    {
        if (_groundCaster is null)
        {
            _groundCaster = new RayCast3D
            {
                Name = "GroundCaster", Enabled = false, ExcludeParent = false, HitBackFaces = false,   // not a bridge's underside
                CollideWithAreas = false, CollideWithBodies = true, TopLevel = true,
            };
            AddChild(_groundCaster);
        }
        _groundCaster.CollisionMask = mask;
        _groundCaster.GlobalTransform = new Transform3D(Basis.Identity, from);
        _groundCaster.TargetPosition = to - from;
        _groundCaster.ForceRaycastUpdate();
        return _groundCaster.IsColliding() ? _groundCaster.GetCollisionPoint().Y : null;
    }

    // An update's position, set as sent (retail doesn't blend positions); a grounded entity keeps its height until the
    // next ground probe there.
    private static void SnapTo(Entity e, Vector3 pos)
    {
        e.ServerY = pos.Y;
        e.Node.Position = new Vector3(pos.X, e.Grounded && e.GroundY is not null ? e.Node.Position.Y : pos.Y, pos.Z);
    }

    // A new heading: turned to linearly over 500 ms the short way round, or at once.
    private void TurnTo(Entity e, float yaw, bool blend)
    {
        e.TargetYaw = yaw;
        if (blend)
            (e.TurnFrom, e.TurnStart) = (e.Node.Rotation.Y, _seconds);
        else
        {
            e.TurnStart = -1;
            e.Node.Rotation = new Vector3(0, yaw, 0);
        }
    }

    // How long without an update before the client stops moving an entity (retail deletes it then: 5 s for a player, 10 s
    // for an NPC, daoc-re RE/77; OpenDAoC doesn't resend standing NPCs, so we only stop it).
    private const double PlayerQuiet = 5, NpcQuiet = 10;

    // Each frame, as retail does between updates (daoc-re RE/77 "Between updates"): an NPC with a destination faces it
    // and walks there at its speed, stopping within max(16, speed / 10) units; one following an object faces it while
    // more than 6 units away and walks to within 64 (inferred); anything else with speed moves along its heading
    // (players also sideways at 110 units/s while strafing), flyers and swimmers up or down at their z speed. A grounded
    // one then stands on the ground probed under it. Headings turn over 500 ms (TurnTo).
    private void InterpolateEntities(double delta)
    {
        ForgetFarEntities();
        float dt = (float)delta;
        foreach ((ushort id, Entity e) in _entities)
        {
            e.Age += delta;
            Vector3 p = e.Node.Position;
            float yaw = e.Node.Rotation.Y;
            if (e.TurnStart >= 0)
            {
                float f = Mathf.Min(1f, (float)((_seconds - e.TurnStart) / 0.5));
                yaw = e.TurnFrom + Mathf.AngleDifference(e.TurnFrom, e.TargetYaw) * f;
                if (f >= 1f)
                    e.TurnStart = -1;
            }
            if (_seconds - e.LastUpdate > (e.IsPlayer ? PlayerQuiet : NpcQuiet))
                (e.MoveSpeed, e.Strafe, e.ZSpeed, e.Destination) = (0f, 0, 0f, null);

            Vector3 start = p;
            float speed = e.MoveSpeed * RegionMetresPerUnit;   // metres per second
            if (e.Dead)
            {
                // lies where it fell
            }
            else if (e.Destination is Vector3 dest)
            {
                Vector3 to = dest - p;
                to.Y = 0;
                float dist = to.Length();
                if (dist <= Mathf.Max(16f, Mathf.Abs(e.MoveSpeed) / 10f) * RegionMetresPerUnit || e.MoveSpeed == 0)
                    (e.MoveSpeed, e.Destination) = (0f, null);   // arrived: it stands
                else
                {
                    yaw = Mathf.Atan2(-to.X, -to.Z);   // pointed straight at it, every frame
                    e.TurnStart = -1;
                    float step = Mathf.Min(Mathf.Abs(speed) * dt, dist);
                    p += to / dist * step;
                    if (!e.Grounded)
                        p.Y += (dest.Y - p.Y) * step / dist;   // a flyer reaches the height with the distance
                }
            }
            else if (e.Follow is not 0 and not 0xFFFF && FollowedPosition(e.Follow) is Vector3 followed)
            {
                Vector3 to = followed - p;
                to.Y = 0;
                float dist = to.Length();
                if (dist > 6 * RegionMetresPerUnit)
                {
                    yaw = Mathf.Atan2(-to.X, -to.Z);
                    e.TurnStart = -1;
                }
                float room = dist - 64 * RegionMetresPerUnit;
                if (speed > 0 && room > 0)
                    p += to / dist * Mathf.Min(speed * dt, room);
            }
            else if (speed != 0 || e.Strafe != 0 || e.ZSpeed != 0 && !e.Grounded)
            {
                var forward = new Vector3(-Mathf.Sin(yaw), 0, -Mathf.Cos(yaw));
                var right = new Vector3(Mathf.Cos(yaw), 0, -Mathf.Sin(yaw));
                float sideways = e.Posture == PlayerPosture.Swim ? SwimStrafeUnits : StrafeUnits;
                p += (forward * speed + right * (e.Strafe * sideways * RegionMetresPerUnit)) * dt;
                if (!e.Grounded)
                    p.Y += e.ZSpeed * RegionMetresPerUnit * dt;
            }
            if (e.Grounded && e.GroundY is float gy)
                p.Y = gy;
            else if (e.Grounded)
                p.Y = e.ServerY;
            e.Moved = new Vector2(p.X - start.X, p.Z - start.Z).LengthSquared() > 1e-8f;
            e.Node.Position = p;
            e.Node.Rotation = new Vector3(0, yaw, 0);
            if (e.Player is not null && !e.Dead)
                AnimateMotion(e);
        }
    }

    // --motion-log (dev): per update of a moving NPC, the 2D distance (units) between where our movement had it and where
    // the server now puts it, and a summary every 20 updates. Small = our movement between updates matches the server's.
    private bool _motionLog;
    private readonly List<float> _motionErrors = new();

    private void LogMotion(ObjectUpdate u, Entity e, Vector3 pos)
    {
        if (e.MoveSpeed == 0 && u.UnitsPerSecond == 0)
            return;
        float err = new Vector2(pos.X - e.Node.Position.X, pos.Z - e.Node.Position.Z).Length() / RegionMetresPerUnit;
        _motionErrors.Add(err);
        Log.Print($"[motion] #{u.ObjectId} \"{e.Name}\": off by {err:0} units after {_seconds - e.LastUpdate:0.00} s " +
            $"(speed {e.MoveSpeed:0} -> {u.UnitsPerSecond}, destination {(e.Destination is null ? "none" : "set")}" +
            $" -> {(u.HasDestination ? "set" : "none")}; clip {(e.Clip.Length > 0 ? e.Clip : "-")} at {e.Player?.SpeedScale ?? 0:0.00}x)");
        if (_motionErrors.Count % 20 == 0)
        {
            var sorted = _motionErrors.Order().ToList();
            Log.Print($"[motion] {sorted.Count} updates: median {sorted[sorted.Count / 2]:0} units, 90% {sorted[sorted.Count * 9 / 10]:0}, max {sorted[^1]:0}");
        }
    }

    // Retail's sideways strafe speed, units per second, on land and swimming.
    private const float StrafeUnits = 110f, SwimStrafeUnits = 73f;

    private Vector3? FollowedPosition(ushort objectId) =>
        objectId == _world.Position.ObjectId ? _body.Position
        : _entities.TryGetValue(objectId, out Entity? f) ? f.Node.Position : null;

    // The clip from the posture and the sent speed (daoc-re RE/77, RE/83, RE/84). Sitting sits; jumping or flying holds
    // the jump; climbing plays the ladder clip, frozen while it stands on the ladder (inferred); swimming plays the
    // figure's swim clips (its Swim Alt set, else its crawl) at their own rate (RE/83: "speed / 50 or a fixed rate";
    // ours: fixed). Otherwise run above OUR max speed (0xB6, normally 100 units/s; RE/82), walk above 0, back below 0,
    // and standing while strafing the strafe clip, at rate = clamp(speed, lo, hi) / (size% x stride / 100). Those four
    // freeze (rate 0) while a player is off the ground (its heading bit 0x1000 clear): falling mid-stride.
    private void AnimateMotion(Entity e)
    {
        AnimationPlayer player = e.Player!;
        if (_seconds < e.HoldUntil && (!e.Moved || e.HoldMoving))
            return;   // landing, a swing or a hit reaction (a siege weapon's load or fire)
        if (e.ObjectModel != 0)
        {
            // A boat or siege weapon: its move clip while it moves (oars, wheels), else its idle (a one-frame pose).
            PlayClip(e, e.Moved && HasClip(player, "move") ? "move" : "idle");
            return;
        }
        if (e.Riding is { } riding)
        {
            if (HasClip(player, riding.Clip))
                PlayClip(e, riding.Clip);   // the ride clip whatever it does (WorldView.Riding)
            return;
        }
        switch (e.Posture)
        {
            case PlayerPosture.Sit:
                SitDown(e);
                return;
            case PlayerPosture.Jump or PlayerPosture.Fly:
                PlayHeld(e, "jump");
                return;
            case PlayerPosture.Climb:
                PlayClip(e, First(player, "ladder", "idle"), e.Moved || e.ZSpeed != 0 ? 1f : 0f);
                return;
            case PlayerPosture.Swim:
                if (!e.Moved && e.Strafe == 0)
                    PlayClip(e, First(player, "swim_idle", "crawl", "idle"));
                else
                    PlayClip(e, e.MoveSpeed < 0 ? First(player, "swim_back", "swim", "crawl", "walk") : First(player, "swim", "crawl", "walk"));
                return;
        }
        float units = e.MoveSpeed, runAbove = _speedPercent > 0 ? _speedPercent : 100;
        // Walk/run clips freeze (rate 0) while airborne (open-answers-3): a player by the 0xA9 grounded bit, an NPC when more than
        // 8 units above the floor probed under it (ours: NPCs with no probe count as grounded).
        bool airborne = e.IsPlayer ? !e.Grounded
            : e.GroundY is float floor && e.Node.Position.Y - floor > 8 * RegionMetresPerUnit;
        float air = airborne ? 0f : 1f;
        DaocAssets.Figures.Strides? s = e.Strides;
        if (!e.Moved && e.Strafe == 0)
            PlayClip(e, Idle(player, e.InCombat, e.CombatIdle));
        else if (units > runAbove)
            PlayClip(e, "run", Rate(e, air, units, 50, 300, s?.Run ?? 0, 150));
        else if (units > 0)
            PlayClip(e, "walk", Rate(e, air, units, 50, 99999, s?.Walk ?? 0, 75));
        else if (units < 0)
            PlayClip(e, First(player, "back", "walk"), Rate(e, air, -units, 50, 99999, s?.Back ?? 0, 75));
        else
            PlayClip(e, First(player, e.Strafe < 0 ? "strafe_left" : "strafe_right", "walk"), Rate(e, air, 80, 80, 80, s?.Strafe ?? 0, 75));
    }

    // A walk/run/back/strafe clip's rate: the speed clamped, over the figure's stride (its size included).
    private static float Rate(Entity e, float air, float speed, float lo, float hi, int stride, float fallback) =>
        air * Mathf.Clamp(speed, lo, hi) / (e.SizeScale * (stride > 0 ? stride : fallback));

    // The first of these clips the figure has, else the last (no array or closure per call: this runs per figure per frame).
    private static string First(AnimationPlayer p, string a, string b) => HasClip(p, a) ? a : b;
    private static string First(AnimationPlayer p, string a, string b, string c) => HasClip(p, a) ? a : First(p, b, c);
    private static string First(AnimationPlayer p, string a, string b, string c, string d) => HasClip(p, a) ? a : First(p, b, c, d);

    // models/strides.csv (mpk strides), read once: each model id's figure strides, classic and Catacombs.
    private Dictionary<int, (DaocAssets.Figures.Strides? Classic, DaocAssets.Figures.Strides? Catacombs)>? _strideTable;

    private DaocAssets.Figures.Strides? StridesOf(ushort model, bool catacombs)
    {
        if (_strideTable is null)
        {
            string path = (_libraryPath ?? "").PathJoin("models").PathJoin("strides.csv");
            _strideTable = !string.IsNullOrEmpty(_libraryPath) && Godot.FileAccess.FileExists(path)
                ? DaocAssets.Figures.FigureTable.ReadStrides(TextFiles.Read(path)) : new();
        }
        return _strideTable.TryGetValue(model, out var row) ? (catacombs ? row.Catacombs ?? row.Classic : row.Classic ?? row.Catacombs) : null;
    }
}
