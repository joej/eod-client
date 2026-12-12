// SPDX-License-Identifier: GPL-3.0-or-later
//
// Path controllers (NiPathController): a node that moves along a curve, an effect's orbiting spark or swooping trail. The
// controller holds the curve (NiPosData: positions in the node's parent space, keyed by "path time") and how far along it
// the node is over the controller's time (NiFloatData: a fraction, 0 = the curve's start, 1 = its end). Layouts from
// niftools nif.xml (GPL-3.0): NiTimeController, then (10.1 only) Path Flags u16, Bank Dir i32, Max Bank Angle f32,
// Smoothing f32, Follow Axis u16, Path Data ref, Percent Data ref. In 4.x the path flags live in the controller's own
// flags above its first four bits, as NiMaterialColorController keeps its target there (inferred; the refs are checked).
// Path flags (nif.xml PathFlags): 4 allow flip, 8 bank, 16 constant velocity, 32 follow, 64 flip.
// As stock Gamebryo runs it: the fraction is a distance along the curve's length with constant velocity, otherwise a
// point in the curve's key time; with follow, the node turns so its follow axis (0 X, 1 Y, 2 Z) points along the
// curve (flip: against it). The keys are interpolated by their type: linear, quadratic (Hermite with the stored
// tangents) or TBC (Kochanek–Bartels).
// Banking (flag 8, only with follow): the node rolls about its direction of travel into the turn, by bank dir x max bank
// angle x the path's turn there (its curvature about NIF Z) over the sharpest turn on the path (inferred: Gamebryo's own
// formula isn't published; 4 controllers in the install bank, moths and butterflies, 0.1 rad at most).
// Ours: the smoothing is not applied; a followed node keeps the world's up (NIF Z) as its roll reference;
// TBC tangents are not adjusted for uneven key spacing. The motion is sampled at 30 per second into ordinary keyframes,
// so the exporter's glTF animation carries it like a keyframe controller's.

using System.Numerics;

namespace DaocAssets.Nif;

internal static class NifPath
{
    private const float SamplesPerSecond = 30;

    /// <summary>A key group as read: type (1 linear, 2 quadratic, 3 TBC, 5 constant), and per key its time, value and
    /// the extras (quadratic: forward then backward tangent; TBC: tension, continuity, bias).</summary>
    internal sealed record Keys(uint Type, (float Time, float[] Value, float[] Extra)[] Items);

    private sealed record Controller(ushort Flags, float Start, float Stop, ushort PathFlags, int FollowAxis, int PathData, int PercentData,
        int BankDir = 1, float MaxBank = 0);

    /// <summary>
    /// The keys a path controller gives its node (translations, and rotations when it follows the curve), merged over
    /// <paramref name="keys"/> (the node's keyframe controller's, if any: the path's channels replace its). Null when
    /// <paramref name="controller"/> isn't a readable path controller. <paramref name="block"/> gives a block's type and
    /// offset; <paramref name="typePrefixed"/> is true for 4.x, whose blocks start with their type string.
    /// </summary>
    internal static KfaTrack? Track(ReadOnlySpan<byte> bytes, int controller, Func<int, (string Type, int Offset)?> block,
        bool typePrefixed, string name, KfaTrack? keys, Quaternion restRotation)
    {
        if (block(controller) is not { Type: "NiPathController" } cb)
            return null;
        Controller ctl;
        try { ctl = ReadController(bytes, cb.Offset, typePrefixed); }
        catch (NifFormatException) { return null; }
        if (block(ctl.PathData) is not { Type: "NiPosData" } pb || block(ctl.PercentData) is not { Type: "NiFloatData" } fb)
            return null;
        Keys path, percent;
        try
        {
            path = ReadKeys(bytes, pb.Offset, typePrefixed, 3);
            percent = ReadKeys(bytes, fb.Offset, typePrefixed, 1);
        }
        catch (NifFormatException) { return null; }
        if (path.Items.Length == 0 || percent.Items.Length == 0)
            return null;
        NifUse.Mark(controller, "path");
        NifUse.Mark(ctl.PathData, "path");
        NifUse.Mark(ctl.PercentData, "path");

        bool constantVelocity = (ctl.PathFlags & 16) != 0, follow = (ctl.PathFlags & 32) != 0, flip = (ctl.PathFlags & 64) != 0;
        bool bank = follow && (ctl.PathFlags & 8) != 0 && ctl.MaxBank != 0;
        float start = ctl.Start, stop = ctl.Stop > ctl.Start ? ctl.Stop : percent.Items[^1].Time;
        if (stop <= start)
            stop = start + 1f / SamplesPerSecond;
        int n = Math.Max(2, (int)MathF.Ceiling((stop - start) * SamplesPerSecond) + 1);
        float pathStart = path.Items[0].Time, pathEnd = path.Items[^1].Time;
        (float[] Times, float[] Lengths)? arc = constantVelocity ? ArcTable(path) : null;

        var translations = new (float, Vector3)[n];
        var rotations = follow ? new (float, Quaternion)[n] : null;
        var pathTimes = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = start + (stop - start) * i / (n - 1);
            float pct = Math.Clamp(Sample(percent, t)[0], 0, 1);
            pathTimes[i] = arc is { } a ? TimeAtLength(a, pct * a.Lengths[^1]) : pathStart + pct * (pathEnd - pathStart);
            translations[i] = (t, Vec(Sample(path, pathTimes[i])));
        }
        if (rotations is not null)
        {
            float h = Math.Max((pathEnd - pathStart) / 512, 1e-4f);
            Vector3 At(float pt) => Vec(Sample(path, Math.Clamp(pt, pathStart, pathEnd)));
            // The turn about NIF Z at each sample: (v x a).z / |v|^3, from the curve around it.
            var turn = new float[n];
            if (bank)
                for (int i = 0; i < n; i++)
                {
                    Vector3 back = At(pathTimes[i] - h), here = At(pathTimes[i]), next = At(pathTimes[i] + h);
                    Vector3 v = (next - back) / (2 * h), acc = (next - 2 * here + back) / (h * h);
                    float speed = v.Length();
                    turn[i] = speed < 1e-6f ? 0 : Vector3.Cross(v, acc).Z / (speed * speed * speed);
                }
            float sharpest = turn.Length == 0 ? 0 : turn.Max(MathF.Abs);
            for (int i = 0; i < n; i++)
            {
                Vector3 ahead = At(pathTimes[i] + h) - At(pathTimes[i] - h);
                float roll = bank && sharpest > 1e-9f ? ctl.BankDir * ctl.MaxBank * turn[i] / sharpest : 0;
                rotations[i] = (translations[i].Item1, ahead.LengthSquared() < 1e-12f
                    ? (i > 0 ? rotations[i - 1].Item2 : restRotation)
                    : Facing(Vector3.Normalize(flip ? -ahead : ahead), ctl.FollowAxis, roll));
            }
        }
        return new KfaTrack(name, rotations ?? keys?.Rotations ?? [], translations, keys?.Scales ?? []);
    }

    private static Vector3 Vec(float[] v) => new(v[0], v[1], v[2]);

    // A rotation that turns the follow axis onto the direction, rolled to keep NIF Z (up) as near up as it can, then by
    // <paramref name="bank"/> radians about the direction: positive leans the top toward the left of travel (into a left turn).
    internal static Quaternion Facing(Vector3 dir, int followAxis, float bank = 0)
    {
        Vector3 up = MathF.Abs(Vector3.Dot(dir, Vector3.UnitZ)) > 0.999f ? Vector3.UnitY : Vector3.UnitZ;
        Vector3 side = Vector3.Normalize(Vector3.Cross(up, dir));
        Vector3 top = Vector3.Cross(dir, side);
        if (bank != 0)
            (side, top) = (side * MathF.Cos(bank) - top * MathF.Sin(bank), top * MathF.Cos(bank) + side * MathF.Sin(bank));
        // Columns: where the node's X, Y and Z axes go.
        (Vector3 x, Vector3 y, Vector3 z) = followAxis switch
        {
            0 => (dir, side, top),
            1 => (top, dir, side),
            _ => (side, top, dir),
        };
        // System.Numerics is row-vector: the rows of the matrix are the images of the axes.
        var m = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    // The curve's length up to each of 64 steps per key span, for constant velocity.
    private static (float[] Times, float[] Lengths) ArcTable(Keys path)
    {
        float t0 = path.Items[0].Time, t1 = path.Items[^1].Time;
        int steps = Math.Max(1, (path.Items.Length - 1) * 64);
        var times = new float[steps + 1];
        var lengths = new float[steps + 1];
        Vector3 last = Vec(Sample(path, t0));
        for (int i = 1; i <= steps; i++)
        {
            float t = t0 + (t1 - t0) * i / steps;
            Vector3 p = Vec(Sample(path, t));
            times[i] = t;
            lengths[i] = lengths[i - 1] + Vector3.Distance(last, p);
            last = p;
        }
        times[0] = t0;
        return (times, lengths);
    }

    private static float TimeAtLength((float[] Times, float[] Lengths) a, float length)
    {
        if (a.Lengths[^1] <= 0)
            return a.Times[0];
        int i = Array.BinarySearch(a.Lengths, length);
        if (i >= 0)
            return a.Times[i];
        i = ~i;
        if (i <= 0) return a.Times[0];
        if (i >= a.Lengths.Length) return a.Times[^1];
        float span = a.Lengths[i] - a.Lengths[i - 1];
        float u = span <= 0 ? 0 : (length - a.Lengths[i - 1]) / span;
        return a.Times[i - 1] + (a.Times[i] - a.Times[i - 1]) * u;
    }

    /// <summary>The keys' value at time t, held before the first key and after the last.</summary>
    internal static float[] Sample(Keys keys, float t)
    {
        var k = keys.Items;
        if (k.Length == 1 || t <= k[0].Time)
            return k[0].Value;
        if (t >= k[^1].Time)
            return k[^1].Value;
        int i = 1;
        while (k[i].Time < t)
            i++;
        float span = k[i].Time - k[i - 1].Time;
        float u = span <= 0 ? 1 : (t - k[i - 1].Time) / span;
        int size = k[0].Value.Length;
        var v = new float[size];
        switch (keys.Type)
        {
            case 5:   // constant: held until the next key
                return k[i - 1].Value;
            case 2:   // quadratic: Hermite with the stored tangents (the earlier key's forward, the later key's backward)
            case 3:   // TBC: Hermite with Kochanek–Bartels tangents
            {
                float u2 = u * u, u3 = u2 * u;
                float h00 = 2 * u3 - 3 * u2 + 1, h10 = u3 - 2 * u2 + u, h01 = -2 * u3 + 3 * u2, h11 = u3 - u2;
                for (int c = 0; c < size; c++)
                {
                    (float outgoing, float incoming) = keys.Type == 2
                        ? (k[i - 1].Extra[c], k[i].Extra[size + c])
                        : (Tbc(k, i - 1, c, outgoing: true), Tbc(k, i, c, outgoing: false));
                    v[c] = h00 * k[i - 1].Value[c] + h10 * outgoing + h01 * k[i].Value[c] + h11 * incoming;
                }
                return v;
            }
            default:  // linear
                for (int c = 0; c < size; c++)
                    v[c] = k[i - 1].Value[c] + (k[i].Value[c] - k[i - 1].Value[c]) * u;
                return v;
        }
    }

    // Kochanek–Bartels tangent of component c at key j: outgoing (toward j+1) or incoming (from j-1); a missing neighbour
    // takes the other side's difference.
    private static float Tbc((float Time, float[] Value, float[] Extra)[] k, int j, int c, bool outgoing)
    {
        float tension = k[j].Extra[0], continuity = k[j].Extra[1], bias = k[j].Extra[2];
        float before = j > 0 ? k[j].Value[c] - k[j - 1].Value[c] : j + 1 < k.Length ? k[j + 1].Value[c] - k[j].Value[c] : 0;
        float after = j + 1 < k.Length ? k[j + 1].Value[c] - k[j].Value[c] : before;
        float a = (1 - tension) * (outgoing ? (1 + continuity) : (1 - continuity)) * (1 + bias) / 2;
        float b = (1 - tension) * (outgoing ? (1 - continuity) : (1 + continuity)) * (1 - bias) / 2;
        return a * before + b * after;
    }

    private static Controller ReadController(ReadOnlySpan<byte> bytes, int offset, bool typePrefixed)
    {
        var c = new NifCursor(bytes);
        c.SeekTo(offset);
        if (typePrefixed)
            c.SizedString();
        // NiTimeController: Next Controller, Flags, Frequency, Phase, Start Time, Stop Time, Target.
        c.I32();
        ushort flags = c.U16();
        c.F32(); c.F32();
        float start = c.F32(), stop = c.F32();
        c.I32();
        ushort pathFlags = typePrefixed ? (ushort)(flags >> 4) : c.U16();
        int bankDir = c.I32();
        float maxBank = c.F32();
        c.F32();                            // smoothing
        int axis = c.U16();
        int pathData = c.I32(), percentData = c.I32();
        return new Controller(flags, start, stop, pathFlags, axis, pathData, percentData, bankDir, maxBank);
    }

    // A KeyGroup (NiPosData: size 3; NiFloatData: size 1): count, then (with keys) the type and the keys.
    internal static Keys ReadKeys(ReadOnlySpan<byte> bytes, int offset, bool typePrefixed, int size)
    {
        var c = new NifCursor(bytes);
        c.SeekTo(offset);
        if (typePrefixed)
            c.SizedString();
        uint n = c.U32();
        if (n == 0)
            return new Keys(1, []);
        if (n > 100_000) throw new NifFormatException($"Implausible key count {n}.");
        uint type = c.U32();
        if (type is < 1 or > 5 or 4) throw new NifFormatException($"Key type {type}.");
        var items = new (float, float[], float[])[n];
        for (int i = 0; i < n; i++)
        {
            float t = c.F32();
            var v = new float[size];
            for (int k = 0; k < size; k++) v[k] = c.F32();
            float[] extra = type switch { 2 => new float[2 * size], 3 => new float[3], _ => [] };
            for (int k = 0; k < extra.Length; k++) extra[k] = c.F32();
            items[i] = (t, v, extra);
        }
        return new Keys(type, items);
    }
}
