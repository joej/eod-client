// SPDX-License-Identifier: GPL-3.0-or-later
//
// Node metadata names read every frame, as Godot string names made once. HasMeta/GetMeta with a plain string convert it to
// a new StringName (a Godot object with a finalizer) on every call; per node per frame that was garbage the collector
// later stalled on (crowd benchmark, 2026-12-20).

using Godot;

namespace EodClient;

internal static class MetaNames
{
    public static readonly StringName Born = "born", Rate = "rate", Timing = "timing";
    public static readonly StringName AnimBorn = "anim_born", AnimRate = "anim_rate", MaterialAnims = "material_anims";
}
