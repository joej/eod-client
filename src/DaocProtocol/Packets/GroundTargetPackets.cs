// SPDX-License-Identifier: GPL-3.0-or-later
//
// The ground target (work list B2). The client sets it itself, says "Your ground target has been set." right after
// sending 0xEC, and is never told the server refused it (daoc-re, remove-object note). Field order as OpenDAoC-Core
// @f0aaa1e reads and writes them (PlayerGroundTargetHandler, PacketLib168.SendChangeGroundTarget; GPL-3.0, layout only).

using DaocProtocol.Net;

namespace DaocProtocol.Packets;

/// <summary>
/// C→S 0xEC PlayerGroundTarget: x, y, z (region-global, u32 BE), then a u16 BE flag word. OpenDAoC takes bit 0x100 as
/// "the ground target is in view" and otherwise answers "Your ground target is not visible!". The rest of the word
/// isn't known (asked of daoc-re; we send 0x100 or 0).
/// </summary>
public static class GroundTargetRequest
{
    public const byte Code = 0xEC;

    public const ushort InView = 0x100;

    public static byte[] Payload(uint x, uint y, uint z, bool inView) =>
        new PayloadWriter().U32BE(x).U32BE(y).U32BE(z).U16BE(inView ? InView : (ushort)0).ToArray();
}

/// <summary>
/// S→C 0xEC ChangeGroundTarget (the server's /groundassist): x, y, z as u32 BE. The client takes it within about 4096
/// units ("Your ground target has been set with GroundAssist."), else refuses ("You attempt a GroundAssist, but the
/// target is out of range!"). A server can't clear a ground target with it.
/// </summary>
public sealed record GroundTargetChange(uint X, uint Y, uint Z)
{
    public const byte Code = 0xEC;

    public static GroundTargetChange Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new GroundTargetChange(r.U32BE(), r.U32BE(), r.U32BE());
    }
}
