// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using DaocAssets.Zone;

namespace DaocAssets.Tests;

public class SteepMaskTests
{
    // A 50-degree slope rising to the south (+y): its upward normal leans north, downhill.
    private static readonly Vector3 Slope = new(0, -MathF.Sin(50 * MathF.PI / 180), MathF.Cos(50 * MathF.PI / 180));

    [Theory]
    [InlineData(0, 191)]      // straight up (heading 0 faces south): r = 76, not slowed
    [InlineData(2048, 161)]   // straight down: r = -76, speed - trunc(n.z / 4 x speed)
    [InlineData(1024, 161)]   // straight across: r = 0, the same small slow-down
    [InlineData(939, 86)]     // slightly uphill across: r = 9, speed x 9/20 by the integer rule (191 - 11 x 191 / 20)
    public void TheClientsSlopeRule(int heading, int expected) =>
        Assert.Equal(expected, SteepMask.Speed(191, (ushort)heading, Slope));

    [Fact]
    public void JustOffAcrossCrawls()
    {
        // r = 1 is the slowest step of all (1/20 of the speed): the jump daoc-re confirmed in the rule as written.
        Vector3 n = new(0, -0.015f, 0.99989f);   // straight up: r = trunc(1.5) = 1
        Assert.Equal(200 - 19 * 200 / 20, SteepMask.Speed(200, 0, n));
    }

    [Fact]
    public void TheMaskIsOnePixelPer256Units()
    {
        byte[] px = new byte[4 * 4];
        px[1 * 4 + 2] = 1;   // pixel (2, 1)
        Assert.True(SteepMask.Marks(4, 4, px, 2 * 256 + 10, 256 + 255));
        Assert.False(SteepMask.Marks(4, 4, px, 3 * 256, 256));
        Assert.False(SteepMask.Marks(4, 4, px, -1, 0));
    }
}
