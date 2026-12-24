// SPDX-License-Identifier: GPL-3.0-or-later

using DaocProtocol.Packets;
using DaocProtocol.Session;

namespace DaocProtocol.Tests;

/// <summary>0x92 Weather and the storm the client works out from it (daoc-re's weather note, RE/79).</summary>
public class StormTests
{
    [Fact]
    public void TheWeatherPacketIsBigEndianInOpenDaocsOrder()
    {
        // PacketLib168.SendWeather: x, width (u32), then fogdiffusion, speed, intensity, 0 (u16).
        byte[] payload = [0x00, 0x01, 0x86, 0xA0, 0x00, 0x00, 0x75, 0x30, 0x3E, 0x80, 0x00, 0xC8, 0x00, 0x50, 0x00, 0x00];
        Weather w = Weather.Parse(payload);
        Assert.Equal(new Weather(100_000, 30_000, 16_000, 200, 80), w);
        Assert.False(w.Clears);
        Assert.Equal(payload, w.ToBytes());
        Assert.True(new Weather(0, 0, 0, 0, 0).Clears);
    }

    [Fact]
    public void TheFrontMovesAlongXAtItsSpeed()
    {
        var storm = new Storm();
        storm.Apply(new Weather(100_000, 30_000, 16_000, 200, 80), now: 10, zone: 0);
        Assert.Equal(100_000, storm.FrontX(10));
        Assert.Equal(102_000, storm.FrontX(20));
    }

    [Fact]
    public void SpeedZeroClearsAndZone209IgnoresThePacket()
    {
        var storm = new Storm();
        storm.Apply(new Weather(100_000, 30_000, 16_000, 200, 80), 0, 0);
        storm.Apply(new Weather(0, 0, 0, 0, 0), 0, Storm.IgnoredZone);
        Assert.NotNull(storm.Front);
        storm.Apply(new Weather(0, 0, 0, 0, 0), 0, 0);
        Assert.Null(storm.Front);
        Assert.Equal(StormWeights.None, storm.Advance(1, 90_000, 40, 0.1f));
    }

    [Theory]
    // A band from 0 to 64000, fade distance 16000, intensity 100: outside, at the edge, a quarter in, half in, the middle.
    [InlineData(-1f, 0f, 0f)]
    [InlineData(0f, 0f, 0f)]
    [InlineData(4_000f, 0.25f, 0f)]        // the sky turns first; rain starts only past a quarter of the fade
    [InlineData(10_000f, 0.625f, 0.5f)]    // (0.625 − 0.25) × 4/3 = 0.5
    [InlineData(16_000f, 1f, 1f)]
    [InlineData(32_000f, 1f, 1f)]
    [InlineData(60_000f, 0.25f, 0f)]       // the far edge fades the same way
    [InlineData(64_001f, 0f, 0f)]
    public void DepthIntoTheBandGivesTheSkyAndRainWeights(float x, float sky, float rain)
    {
        StormWeights w = Storm.Weights(64_000, 64_000, 16_000, 100, x, 50);
        Assert.Equal(sky, w.Sky, 3);
        Assert.Equal(rain, w.Rain, 3);
        Assert.Equal(0f, w.Snow);
    }

    [Fact]
    public void IntensityScalesBothWeightsAndIsCappedAtFullStrength()
    {
        Assert.Equal(new StormWeights(0.5f, 0.5f, 0), Storm.Weights(64_000, 64_000, 16_000, 50, 32_000, 50));
        Assert.Equal(new StormWeights(1f, 1f, 0), Storm.Weights(64_000, 64_000, 16_000, 120, 32_000, 50));
    }

    [Theory]
    [InlineData(75f, 0f, 0f)]      // 70 or more: no weather
    [InlineData(70f, 0f, 0f)]
    [InlineData(65f, 0.5f, 0f)]    // (70 − 65) × 0.1
    [InlineData(50f, 1f, 0f)]
    [InlineData(40f, 1f, 0f)]      // (40 − 30) × 0.1 = 1: all rain at the default
    [InlineData(35f, 0.5f, 0.5f)]
    [InlineData(30f, 0f, 1f)]
    [InlineData(15f, 0f, 1f)]
    public void TemperatureSplitsRainAndSnow(float t, float rain, float snow)
    {
        var (r, s) = Storm.Split(1, t);
        Assert.Equal(rain, r, 3);
        Assert.Equal(snow, s, 3);
    }

    [Fact]
    public void AWarmZoneHasNoStormAtAll()
    {
        Assert.Equal(StormWeights.None, Storm.Weights(64_000, 64_000, 16_000, 100, 32_000, 70));
    }

    [Fact]
    public void TheTemperatureEasesAtOneDegreeASecond()
    {
        var storm = new Storm();
        storm.Advance(0, 0, 40, 0.1f);
        Assert.Equal(40f, storm.Temperature);   // the first zone: at once (ours)
        storm.Advance(1, 0, 30, 2f);
        Assert.Equal(38f, storm.Temperature);
        storm.Advance(2, 0, 30, 100f);
        Assert.Equal(30f, storm.Temperature);
    }

    [Theory]
    [InlineData(16_000f, 15f, 0f, 16_000f, 15f)]
    [InlineData(16_000f, 15f, 1f, 4_000f, 100f)]
    [InlineData(16_000f, 15f, 0.5f, 10_000f, 57.5f)]
    [InlineData(3_000f, 15f, 1f, 3_000f, 100f)]    // a short clip stays
    public void AStormPullsTheFogInTowardFourThousandUnits(float clip, float amount, float sky, float c, float a)
    {
        var (fc, fa) = Storm.Fog(clip, amount, sky);
        Assert.Equal(c, fc, 1);
        Assert.Equal(a, fa, 1);
    }
}
