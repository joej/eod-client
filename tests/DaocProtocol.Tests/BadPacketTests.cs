// SPDX-License-Identifier: GPL-3.0-or-later
//
// A packet that fails to parse is counted, and logged at most once per code every 10 s with the count since.

using DaocProtocol.Net;
using DaocProtocol.Packets;
using DaocProtocol.Session;
using Xunit;

namespace DaocProtocol.Tests;

public class BadPacketTests
{
    [Fact]
    public void Failures_are_counted_and_the_log_is_rate_limited()
    {
        var lines = new List<string>();
        long now = 0;
        var bridge = new NetworkBridge(lines.Add) { Clock = () => now };
        bridge.ModelChanged += _ => { };   // with no handler the payload is never parsed
        var tooShort = new ServerPacket(ModelChange.Code, [0x12]);   // 0xDB needs at least 5 bytes
        bridge.Dispatch(tooShort);
        for (int i = 0; i < 5; i++)
        {
            now += 1000;
            bridge.Dispatch(tooShort);
        }
        Assert.Single(lines);   // the first only, within 10 s
        now += 10_000;
        bridge.Dispatch(tooShort);
        Assert.Equal(2, lines.Count);
        Assert.Contains("5 more since the last line, 7 in all", lines[1]);
        Assert.DoesNotContain("12", lines[1].Split(':')[0]);   // no bytes, just the code and length
        Assert.Equal(7, bridge.BadPackets[ModelChange.Code].Count);
    }
}
