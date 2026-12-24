// SPDX-License-Identifier: GPL-3.0-or-later
//
// The weather between 0x92 updates, as the client works it out each frame (daoc-re's time-of-day and weather note, RE/79,
// a static reading of game.dll 1.130). A storm is a band along x, covering the whole y axis, that drifts toward +x at its
// speed; only the player's x matters. Inside it, the depth to the nearer edge over the fade distance gives two weights:
// the sky and fog weight (clear to stormy) and, starting a quarter of the way in, the precipitation weight. The zone's
// temperature (zones.dat, default 40, eased toward at 1° a second) splits precipitation into rain and snow, and at 70 or
// more there is no weather at all. "(ours)" marks what the note leaves open.

using DaocProtocol.Packets;

namespace DaocProtocol.Session;

/// <summary>The weather's weights at one moment: <see cref="Sky"/> blends clear to stormy (sky, lights, fog colour and
/// distance), <see cref="Rain"/> and <see cref="Snow"/> scale the drops and flakes drawn (0–1 each).</summary>
public readonly record struct StormWeights(float Sky, float Rain, float Snow)
{
    public static readonly StormWeights None = new(0, 0, 0);
}

public sealed class Storm
{
    /// <summary>The zone where the client ignores 0x92.</summary>
    public const ushort IgnoredZone = 209;

    /// <summary>zones.dat's temperature when a zone has none.</summary>
    public const float DefaultTemperature = 40;

    private Weather? _front;
    private double _frontAt;   // seconds (the caller's clock) when the front was at _front.X
    private float? _temperature;

    /// <summary>The storm the server last sent, or null when the weather is clear.</summary>
    public Weather? Front => _front;

    /// <summary>The eased temperature now, or null before the first <see cref="Advance"/>.</summary>
    public float? Temperature => _temperature;

    /// <summary>A new 0x92 at time <paramref name="now"/> (seconds). Speed 0 clears; zone 209 ignores the packet.</summary>
    public void Apply(Weather weather, double now, ushort zone)
    {
        if (zone == IgnoredZone)
            return;
        (_front, _frontAt) = (weather.Clears ? null : weather, now);
    }

    /// <summary>The front's x at time <paramref name="now"/>: it moves along +x at its speed (units per real second).</summary>
    public double FrontX(double now) => _front is { } f ? f.X + f.Speed * (now - _frontAt) : 0;

    /// <summary>
    /// The weights for a player at region x <paramref name="x"/> in a zone of temperature <paramref name="zoneTemperature"/>,
    /// <paramref name="dt"/> seconds after the last call (the temperature eases toward the zone's at 1° a second; the
    /// first call starts at the zone's, ours).
    /// </summary>
    public StormWeights Advance(double now, float x, float zoneTemperature, float dt)
    {
        _temperature = _temperature is float t
            ? t + Math.Clamp(zoneTemperature - t, -dt, dt)
            : zoneTemperature;
        if (_front is not { } f)
            return StormWeights.None;
        return Weights(FrontX(now), f.Width, f.FogDiffusion, f.Intensity, x, _temperature.Value);
    }

    /// <summary>The weights for a front at <paramref name="frontX"/> (the band runs from frontX − width to frontX).</summary>
    public static StormWeights Weights(double frontX, uint width, ushort fogDiffusion, ushort intensity, float x, float temperature)
    {
        if (temperature >= 70)
            return StormWeights.None;   // too warm: no storm at all, the sky's weight forced to 0 too
        double back = frontX - width;
        if (x < back || x > frontX)
            return StormWeights.None;
        double depth = Math.Min(x - back, frontX - x);
        // Depth over the fade distance, capped at 1 (ours: the note caps the sky weight; the same cap keeps rain at its
        // full strength in the middle rather than growing without end). No fade distance: full strength inside.
        double r = fogDiffusion > 0 ? Math.Min(depth / fogDiffusion, 1) : 1;
        // Intensity is a percentage; OpenDAoC sends up to 120, which we cap at 100 (ours).
        double share = Math.Min(intensity, (ushort)100) / 100.0;
        float sky = (float)(r * share);
        float p = r <= 0.25 ? 0 : (float)((r - 0.25) * 4 / 3 * share);
        (float rain, float snow) = Split(p, temperature);
        return new StormWeights(sky, rain, snow);
    }

    /// <summary>Precipitation <paramref name="p"/> split into rain and snow by the eased temperature (the note's table).</summary>
    public static (float Rain, float Snow) Split(float p, float t) => t switch
    {
        >= 70 => (0, 0),
        > 60 => (p * (70 - t) * 0.1f, 0),
        > 40 => (p, 0),
        >= 30 => (p * (t - 30) * 0.1f, p * (1 - (t - 30) * 0.1f)),
        _ => (0, p),
    };

    /// <summary>
    /// A storm's fog: the zone's clip (view distance, units) pulled toward 4000 and its amount (the fogged share, 0–100)
    /// toward 100 by the sky weight. A clip of 4000 or less stays.
    /// </summary>
    public static (float Clip, float Amount) Fog(float clip, float amount, float sky)
    {
        float s = Math.Clamp(sky, 0, 1) * 100;
        float c = clip > 4000 ? (clip - 4000) * (100 - s) / 100 + 4000 : clip;
        float a = 100 - (100 - amount) * (100 - s) / 100;
        return (c, a);
    }
}
