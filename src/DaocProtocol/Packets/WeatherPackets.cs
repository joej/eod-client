// SPDX-License-Identifier: GPL-3.0-or-later
//
// S→C 0x92 Weather (OpenDAoC-Core, GPL-3.0: PacketLib168.SendWeather and WeatherManager; field order only). Sent when a
// region's storm starts or stops and to a player entering the region. The client's reading (daoc-re's time-of-day and
// weather note, RE/79): every field big-endian; speed 0 clears the weather; the packet is ignored in zone 209.

using DaocProtocol.Net;

namespace DaocProtocol.Packets;

/// <summary>
/// A storm front: <see cref="X"/> is the front's region x (u32 BE) and the storm covers x − <see cref="Width"/> to x along
/// the whole y axis; <see cref="FogDiffusion"/> (u16 BE) is the fade distance inside each edge; <see cref="Speed"/> (u16
/// BE) moves the front along +x in units per real second, and 0 clears the weather; <see cref="Intensity"/> (u16 BE) is a
/// percentage (OpenDAoC sends up to 120). A last u16 is unused.
/// </summary>
public sealed record Weather(uint X, uint Width, ushort FogDiffusion, ushort Speed, ushort Intensity)
{
    public const byte Code = 0x92;

    public bool Clears => Speed == 0;

    public static Weather Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new Weather(r.U32BE(), r.U32BE(), r.U16BE(), r.U16BE(), r.U16BE());
    }

    public byte[] ToBytes() =>
        new PayloadWriter().U32BE(X).U32BE(Width).U16BE(FogDiffusion).U16BE(Speed).U16BE(Intensity).U16BE(0).ToArray();
}
