// SPDX-License-Identifier: GPL-3.0-or-later
//
// Changes to an entity in place: its model and size (0xDB: an illusion, a shapechange, a kicked player's ghost) and its
// level, guild and name (0xEE). Retail changes them without re-creating the entity (daoc-re RE/86), so the target,
// movement, clip state and name stay; only the figure (and the pick shape, the plate's height) is rebuilt.

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private void OnModelChanged(ModelChange m)
    {
        if (m.ObjectId == _world.Position.ObjectId)
        {
            // Ours: our own figure isn't rebuilt yet (an illusion cast on us keeps our look).
            GD.Print($"[entity] own model change to {m.Model} (size {m.Size}): not drawn");
            return;
        }
        if (!_entities.TryGetValue(m.ObjectId, out Entity? e) || e.GroundObject)
            return;
        ushort model = e.IsPlayer ? DaocProtocol.Packets.PlayerModel.Id(m.Model) : (ushort)(m.Model & 0x3FFF);
        // Players have no size (OpenDAoC sends 0); an NPC's 0 we take as normal (ours: what retail makes of 0 isn't traced).
        byte size = e.IsPlayer || m.Size == 0 ? (byte)50 : m.Size;
        // A player keeps its face and gear only on a Catacombs figure (a ghost or a creature form has neither).
        CharacterLook? look = e.IsPlayer && Figure(model, catacombs: true) is not null ? e.Look : null;

        Vector3 oldHead = HeadHeight(e);
        foreach (Node c in e.Node.GetChildren())
            if (c.HasMeta(FigureMeta) || c is StaticBody3D body && body.HasMeta("entity"))
            {
                e.Node.RemoveChild(c);
                c.QueueFree();
            }
        Color capsule = e.IsPlayer ? new Color(0.95f, 0.85f, 0.3f) : RealmColor(e.Realm);
        (bool figured, AnimationPlayer? anim, Node3D? dressed, float figureScale) =
            AttachFigure(e.Node, m.ObjectId, capsule, model, size, look, 0);
        if (e.Pickable)
            AddPickShape(e.Node, m.ObjectId, size);
        (e.Player, e.Figure, e.Model, e.Clip) = (anim, dressed, model, "");
        e.Strides = StridesOf(model, catacombs: look is not null);
        e.SizeScale = figureScale * size / 50f;
        if (e.Dead)
            DropEntity(e, true);   // a dead one lies in the new figure's Death clip
        else
            PlayClip(e, "idle");

        // The plate and quest glyph follow the new head.
        Vector3 shift = HeadHeight(e) - oldHead;
        if (e.Nameplate is not null && IsInstanceValid(e.Nameplate))
            e.Nameplate.Position += shift;
        if (e.QuestGlyph is not null && IsInstanceValid(e.QuestGlyph))
            e.QuestGlyph.Position += shift;
        GD.Print($"[entity] {m.ObjectId} \"{e.Name}\": model changed to {model} (sent {m.Model}), size {m.Size}" +
                 (m.Torch ? ", torch" : "") + (figured ? "" : ": no figure, a capsule"));
    }

    private void OnLivingDataChanged(LivingDataUpdate u)
    {
        if (u.ObjectId == _world.Position.ObjectId || !_entities.TryGetValue(u.ObjectId, out Entity? e))
            return;   // the client ignores its own id (daoc-re RE/86)
        if (!e.IsPlayer)
            e.Level = u.Level & 0x7F;
        if (u.Guild is not null)
        {
            if (e.IsPlayer)
                (e.Guild, e.LastName) = (u.Guild, u.Name ?? "");
            else
                (e.Guild, e.Name) = (u.Guild, u.Name ?? e.Name);
            if (e.Nameplate is not null && IsInstanceValid(e.Nameplate))
            {
                string name = e.IsPlayer
                    ? string.Join(' ', new[] { e.Prefix, e.Name, e.LastName }.Where(s => s.Length > 0))
                    : e.Name;
                e.Nameplate.Text = e.Guild.Length > 0 ? $"{name}\n<{e.Guild}>" : name;
            }
        }
        RestylePlate(u.ObjectId);   // the level changes an NPC's con colour
        GD.Print($"[entity] {u.ObjectId} \"{e.Name}\": data update, level {u.Level}" +
                 (u.Guild is null ? "" : $", guild \"{u.Guild}\", {(e.IsPlayer ? "last name" : "name")} \"{u.Name}\""));
    }
}
