// SPDX-License-Identifier: GPL-3.0-or-later
//
// The far-distance pause of world objects' moving parts (daoc-re RE/80 §2 and the trail/distbld note, 2026-11-30): retail
// advances a fixture's "anim…" nodes only while the player is within the node's far distance (a "-D<n>" name suffix or
// "faranim" extra data, else 8000 units); beyond it they freeze in place and are still drawn. The converter writes the
// distance on the model's "anims" animation (glTF extras "far_units"). A copy that freezes resumes where it would have
// been had it kept running (retail's time is the time since the object was placed).
// Ours: the distance is to the copy's origin; material animations of scenery share their materials between copies, so a
// far copy only stops driving them (a near copy of the same model keeps them moving). Effects aren't paused (retail's
// rule is for fixtures; their own cull applies).

using System.Linq;
using Godot;

namespace EodClient;

public static class FarAnims
{
    public const string Group = "far_anim";
    public static readonly StringName FrozenMeta = "anim_frozen";
    private static readonly StringName FarMeta = "anim_far_units", FrozenAtMeta = "anim_frozen_at";
    private const float DefaultFarUnits = 8000;
    private static double _next;

    /// <summary>Marks a loaded model whose world-object animation or material tracks can pause with distance, with its far
    /// distance from the file (<paramref name="state"/>'s JSON). Copies made from it keep both.</summary>
    public static void Register(Node3D scene, GltfState state)
    {
        bool anims = scene.FindChildren("*", "AnimationPlayer", true, false).FirstOrDefault() is AnimationPlayer p
            && p.HasAnimation(DaocAssets.Nif.NifAnimation.Anims);
        if (!anims && !scene.HasMeta(MetaNames.MaterialAnims))
            return;
        float far = DefaultFarUnits;
        if (state.Json.TryGetValue("animations", out Variant list) && list.VariantType == Variant.Type.Array)
            foreach (Variant a in list.AsGodotArray())
                if (a.AsGodotDictionary() is { } d && d.TryGetValue("name", out Variant n) && n.AsString() == DaocAssets.Nif.NifAnimation.Anims
                    && d.TryGetValue("extras", out Variant e) && e.VariantType == Variant.Type.Dictionary
                    && e.AsGodotDictionary().TryGetValue("far_units", out Variant f))
                    far = (float)f.AsDouble();
        scene.SetMeta(FarMeta, far);
        scene.AddToGroup(Group, true);
    }

    /// <summary>Freezes or resumes each placed copy by its distance from <paramref name="player"/> (metres; four times
    /// a second).</summary>
    public static void Update(SceneTree tree, Vector3 player, float metresPerUnit)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (now < _next)
            return;
        _next = now + 0.25;
        foreach (Node n in tree.GetNodesInGroup(Group))
        {
            if (n is not Node3D model || model.HasMeta(MetaNames.AnimBorn))   // an effect: not paused
                continue;
            float far = model.HasMeta(FarMeta) ? (float)model.GetMeta(FarMeta).AsDouble() : DefaultFarUnits;
            bool frozen = model.GetMeta(FrozenMeta, false).AsBool();
            bool beyond = model.GlobalPosition.DistanceTo(player) > far * metresPerUnit;
            if (beyond == frozen)
                continue;
            model.SetMeta(FrozenMeta, beyond);
            if (model.FindChildren("*", "AnimationPlayer", true, false).FirstOrDefault() is not AnimationPlayer ap
                || ap.AssignedAnimation != DaocAssets.Nif.NifAnimation.Anims)
                continue;
            if (beyond)
            {
                model.SetMeta(FrozenAtMeta, now);
                ap.Active = false;
            }
            else
            {
                ap.Active = true;
                double away = now - model.GetMeta(FrozenAtMeta, now).AsDouble();
                double length = ap.CurrentAnimationLength;
                if (length > 0)
                    ap.Seek(Mathf.PosMod(ap.CurrentAnimationPosition + away, length), true);
            }
        }
    }
}
