// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: steep slopes (daoc-re siege notes part 2, question 11, and part 4, follow-up 1). A frontier zone's
// toosteep.pcx (converted to toosteep.pgm beside the zone, SteepMask) marks 256 x 256-unit cells where walking on a steep
// slope changes the player's speed. On the ground, not swimming or wading, in a marked cell, when the terrain under the
// feet has an upward normal n with n.z <= 0.7:
//   d = (sin t, -cos t) for heading t (2-D), r = trunc(100 * d . n);
//   r > 20: speed unchanged; 1 <= r <= 20: speed * r / 20 (integer); r <= 0: speed - trunc(n.z * 0.25 * speed).
// Backing up uses heading + 2048. That is the client's rule as read; daoc-re reads r > 0 as moving uphill, so straight
// up a steep slope isn't slowed and slightly uphill across it crawls (inferred from the heading convention; a retail walk
// on a masked New Frontiers slope would confirm the side).
// Ours: n is the terrain collision triangle's normal under the player (built from the same height map; inferred to be
// the client's triangle); strafing alone isn't slowed (the client calls the rule for forward and backward only).

using DaocProtocol.World;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private Vector3? _terrainNormal;   // the terrain's normal under the feet at the last ground check (Godot frame), or null
    private readonly System.Collections.Generic.Dictionary<ushort, (int W, int H, byte[] Px)?> _steepMasks = new();

    /// <summary>The run speed (region units per second) after the steep-slope rule, for a step along heading
    /// <paramref name="heading"/>.</summary>
    private float SteepSpeed(float speed, ushort heading)
    {
        if (_swimming || _wading || _airborne || !_groundHit || _terrainNormal is not Vector3 g)
            return speed;
        Vector3 n = new Vector3(g.X, g.Z, g.Y).Normalized();   // region x, y, z (z up)
        if (n.Z <= 0 || n.Z > 0.7f)
            return speed;
        (float rx, float ry, _) = ToRegion(_body.Position);
        if (!SteepAt(rx, ry))
            return speed;
        return DaocAssets.Zone.SteepMask.Speed((int)speed, heading, new System.Numerics.Vector3(n.X, n.Y, n.Z));
    }

    private bool SteepAt(float rx, float ry)
    {
        if (Zones.Find(_world.Position.RegionId, rx, ry) is not Zone zone)
            return false;
        if (!_steepMasks.TryGetValue(zone.Id, out var mask))
        {
            if (!_zones.TryGetValue(zone.Id, out ZoneParts? parts))
                return false;   // not loaded yet: asked again once it is
            mask = null;
            if (parts.Dir.Length > 0)
            {
                string path = parts.Dir.PathJoin("toosteep.pgm");
                if (Godot.FileAccess.FileExists(path)
                    && DaocAssets.Zone.ZoneShadow.ReadPgm(Godot.FileAccess.GetFileAsBytes(path)) is var (w, h, px))
                    mask = (w, h, px);
            }
            _steepMasks[zone.Id] = mask;
        }
        return mask is var (mw, mh, pixels) && DaocAssets.Zone.SteepMask.Marks(mw, mh, pixels, rx - zone.X, ry - zone.Y);
    }
}
