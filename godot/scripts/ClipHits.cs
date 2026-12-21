// SPDX-License-Identifier: GPL-3.0-or-later
//
// A figure's clip hit times (the converter's glTF animation extras "hit_ms", from animnifs.csv "hit time"): when a swing
// lands, and how far ahead of it a parry, block or evade clip must start for its own hit to land then (daoc-re RE/75).
// Kept as metadata on the model's AnimationPlayer, so every copy of the model has them.

using Godot;

namespace EodClient;

public static class ClipHits
{
    private static readonly StringName Meta = "clip_hit_ms";

    /// <summary>The swing's hit time when a clip has none, or there is no swing (retail's 400 ms).</summary>
    public const double DefaultSeconds = 0.4;

    public static void Register(Node3D scene, GltfState state)
    {
        if (!state.Json.TryGetValue("animations", out Variant list) || list.VariantType != Variant.Type.Array)
            return;
        var hits = new Godot.Collections.Dictionary();
        foreach (Variant a in list.AsGodotArray())
            if (a.AsGodotDictionary() is { } d && d.TryGetValue("name", out Variant n)
                && d.TryGetValue("extras", out Variant e) && e.VariantType == Variant.Type.Dictionary
                && e.AsGodotDictionary().TryGetValue("hit_ms", out Variant ms))
                hits[n.AsString()] = ms.AsInt32();
        if (hits.Count == 0)
            return;
        foreach (Node p in scene.FindChildren("*", "AnimationPlayer", true, false))
            p.SetMeta(Meta, hits);
    }

    /// <summary>The clip's own hit time in seconds, 0 when it has none.</summary>
    public static double Seconds(AnimationPlayer? player, string clip) =>
        player is not null && clip.Length > 0 && player.HasMeta(Meta)
        && player.GetMeta(Meta).AsGodotDictionary().TryGetValue(clip, out Variant ms) ? ms.AsInt32() / 1000.0 : 0;

    /// <summary>When a swing lands: its clip's hit time, else 400 ms.</summary>
    public static double SwingSeconds(AnimationPlayer? player, string clip) =>
        Seconds(player, clip) is > 0 and var s ? s : DefaultSeconds;
}
