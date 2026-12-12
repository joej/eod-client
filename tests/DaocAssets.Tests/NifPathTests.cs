// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using DaocAssets.Nif;

namespace DaocAssets.Tests;

/// <summary>Path controllers (NifPath): the curve's keys interpolated by type, and the controller sampled into keyframes.</summary>
public sealed class NifPathTests
{
    private static NifPath.Keys Keys(uint type, params (float T, float[] V, float[] E)[] items) => new(type, items);

    [Fact]
    public void LinearKeysInterpolateAndHoldOutsideTheirSpan()
    {
        var k = Keys(1, (0, [0f], []), (2, [10f], []));
        Assert.Equal(5f, NifPath.Sample(k, 1)[0], 4);
        Assert.Equal(0f, NifPath.Sample(k, -1)[0]);
        Assert.Equal(10f, NifPath.Sample(k, 3)[0]);
    }

    [Fact]
    public void ConstantKeysHoldUntilTheNextKey()
    {
        var k = Keys(5, (0, [1f], []), (1, [4f], []));
        Assert.Equal(1f, NifPath.Sample(k, 0.9f)[0]);
    }

    [Fact]
    public void QuadraticKeysUseTheStoredTangents()
    {
        // Zero tangents: a smoothstep from 0 to 1; at the middle exactly half, a quarter of the way 0.15625.
        var flat = Keys(2, (0, [0f], [0f, 0f]), (1, [1f], [0f, 0f]));
        Assert.Equal(0.5f, NifPath.Sample(flat, 0.5f)[0], 4);
        Assert.Equal(0.15625f, NifPath.Sample(flat, 0.25f)[0], 4);
        // Tangents of 1 (forward of the first key, backward of the second): a straight line.
        var line = Keys(2, (0, [0f], [1f, 1f]), (1, [1f], [1f, 1f]));
        Assert.Equal(0.25f, NifPath.Sample(line, 0.25f)[0], 4);
    }

    [Fact]
    public void TbcKeysWithNoTensionPassThroughEveryKeySmoothly()
    {
        // Tension, continuity, bias 0: Catmull-Rom. Through the keys, and on a straight run of keys, straight.
        var k = Keys(3, (0, [0f], [0f, 0f, 0f]), (1, [1f], [0f, 0f, 0f]), (2, [2f], [0f, 0f, 0f]), (3, [3f], [0f, 0f, 0f]));
        Assert.Equal(1f, NifPath.Sample(k, 1)[0], 4);
        Assert.Equal(1.5f, NifPath.Sample(k, 1.5f)[0], 4);
        // Tension 1: zero tangents, a smoothstep between keys.
        var tight = Keys(3, (0, [0f], [1f, 0f, 0f]), (1, [1f], [1f, 0f, 0f]));
        Assert.Equal(0.15625f, NifPath.Sample(tight, 0.25f)[0], 4);
    }

    [Fact]
    public void ReadsAKeyGroupWithItsTangents()
    {
        var w = new List<byte>();
        w.AddRange(BitConverter.GetBytes(2u));          // two keys
        w.AddRange(BitConverter.GetBytes(2u));          // quadratic
        foreach (float f in new[] { 0f, 1f, 2f, 3f, 0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f,
                                    1f, 4f, 5f, 6f, 0.7f, 0.8f, 0.9f, 1.0f, 1.1f, 1.2f })
            w.AddRange(BitConverter.GetBytes(f));
        NifPath.Keys k = NifPath.ReadKeys(w.ToArray(), 0, typePrefixed: false, 3);
        Assert.Equal(2u, k.Type);
        Assert.Equal(new[] { 4f, 5f, 6f }, k.Items[1].Value);
        Assert.Equal(new[] { 0.7f, 0.8f, 0.9f, 1.0f, 1.1f, 1.2f }, k.Items[1].Extra);
    }

    // A 10.1 NiPathController + NiPosData + NiFloatData laid out in one buffer, looked up by index.
    private static (byte[] Bytes, Func<int, (string, int)?> Block) PathFile(ushort pathFlags, int followAxis,
        int bankDir = 1, float maxBank = 0, Vector3[]? points = null)
    {
        points ??= [Vector3.Zero, new Vector3(4, 0, 0)];   // a straight path from the origin to (4, 0, 0)
        var w = new List<byte>();
        void F(params float[] fs) { foreach (float f in fs) w.AddRange(BitConverter.GetBytes(f)); }
        void I(int i) => w.AddRange(BitConverter.GetBytes(i));
        void U(uint u) => w.AddRange(BitConverter.GetBytes(u));
        void S(ushort s) => w.AddRange(BitConverter.GetBytes(s));
        int ctl = w.Count;
        I(-1); S(8); F(1, 0, 0, 2); I(-1);              // NiTimeController: start 0, stop 2
        S(pathFlags); I(bankDir); F(maxBank, 0); S((ushort)followAxis); I(1); I(2);
        int pos = w.Count;
        U((uint)points.Length); U(1);                    // linear keys at even path times 0..1
        for (int k = 0; k < points.Length; k++)
            F((float)k / (points.Length - 1), points[k].X, points[k].Y, points[k].Z);
        int pct = w.Count;
        U(2); U(1); F(0, 0); F(2, 1);                   // 0 → 1 over two seconds
        (string, int)[] blocks = [("NiPathController", ctl), ("NiPosData", pos), ("NiFloatData", pct)];
        return (w.ToArray(), i => i >= 0 && i < blocks.Length ? blocks[i] : null);
    }

    [Fact]
    public void SamplesTheControllerIntoTranslationsAndFollowsThePath()
    {
        (byte[] bytes, var block) = PathFile(pathFlags: 16 | 32, followAxis: 1);
        KfaTrack? t = NifPath.Track(bytes, 0, block, typePrefixed: false, "spark", null, Quaternion.Identity);
        Assert.NotNull(t);
        Assert.Equal(61, t.Translations.Length);                       // 30 per second over 2 s, both ends
        Assert.Equal(new Vector3(2, 0, 0), t.Translations[30].Value);   // half way at 1 s
        Assert.Equal(new Vector3(4, 0, 0), t.Translations[^1].Value);
        // Follow axis Y turned onto the path's direction (+X).
        Vector3 y = Vector3.Transform(Vector3.UnitY, t.Rotations[10].Value);
        Assert.True(Vector3.Distance(y, Vector3.UnitX) < 1e-4f, $"follow axis points {y}");
    }

    [Theory]
    [InlineData(8 | 32, 1, 0.1f)]      // banked: leans into the left turn by the max bank angle
    [InlineData(8 | 32, -1, -0.1f)]    // bank dir -1: leans out of it
    [InlineData(32, 1, 0f)]            // no bank flag: stays upright
    public void ABankedNodeLeansIntoItsTurn(int flags, int bankDir, float lean)
    {
        // A quarter circle of radius 4 turning left (counter-clockwise from above), followed along X: half way round the
        // node's top (Z) tilts toward the circle's centre by the bank angle.
        Vector3[] arc = Enumerable.Range(0, 33).Select(k => k * MathF.PI / 2 / 32)
            .Select(a => new Vector3(4 * MathF.Cos(a), 4 * MathF.Sin(a), 0)).ToArray();
        (byte[] bytes, var block) = PathFile((ushort)flags, followAxis: 0, bankDir, maxBank: 0.1f, arc);
        KfaTrack t = NifPath.Track(bytes, 0, block, typePrefixed: false, "moth", null, Quaternion.Identity)!;
        (float time, Quaternion r) = t.Rotations[30];
        Vector3 at = t.Translations[30].Value, top = Vector3.Transform(Vector3.UnitZ, r);
        Vector3 centre = Vector3.Normalize(-at with { Z = 0 });
        Assert.Equal(1f, time, 3);
        Assert.Equal(MathF.Sin(lean), Vector3.Dot(top, centre), 2);
        Assert.Equal(MathF.Cos(lean), top.Z, 2);
    }

    [Fact]
    public void WithoutFollowTheNodeKeepsItsOwnRotation()
    {
        (byte[] bytes, var block) = PathFile(pathFlags: 0, followAxis: 0);
        KfaTrack? t = NifPath.Track(bytes, 0, block, typePrefixed: false, "spark", null, Quaternion.Identity);
        Assert.NotNull(t);
        Assert.Empty(t.Rotations);
    }

    [Fact]
    public void NotAPathControllerGivesNothing()
    {
        (byte[] bytes, var block) = PathFile(0, 0);
        Assert.Null(NifPath.Track(bytes, 1, block, typePrefixed: false, "x", null, Quaternion.Identity));
    }
}
