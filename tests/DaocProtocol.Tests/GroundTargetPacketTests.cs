// SPDX-License-Identifier: GPL-3.0-or-later

using DaocProtocol.Packets;

namespace DaocProtocol.Tests;

/// <summary>0xEC both ways, laid out as OpenDAoC's PlayerGroundTargetHandler reads and SendChangeGroundTarget writes it.</summary>
public sealed class GroundTargetPacketTests
{
    [Fact]
    public void AGroundTargetRequestIsThreeBigEndianIntsAndTheViewFlag()
    {
        byte[] inView = GroundTargetRequest.Payload(574797, 530161, 2896, inView: true);
        Assert.Equal(new byte[] { 0, 0x08, 0xC5, 0x4D, 0, 0x08, 0x16, 0xF1, 0, 0, 0x0B, 0x50, 0x01, 0x00 }, inView);
        byte[] hidden = GroundTargetRequest.Payload(1, 2, 3, inView: false);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0 }, hidden);
    }

    [Fact]
    public void TheServersGroundTargetCarriesAPoint()
    {
        byte[] payload = [0, 0x08, 0xC5, 0x4D, 0, 0x08, 0x16, 0xF1, 0, 0, 0x0B, 0x50];
        Assert.Equal(new GroundTargetChange(574797, 530161, 2896), GroundTargetChange.Parse(payload));
    }

    [Fact]
    public void APositionUpdateCarriesTheGroundTargetBit()
    {
        Assert.Equal(0x10, PositionUpdate.GroundTargetInView);
        Assert.Equal(0x1000, UseRequest.GroundTargetInView);
    }
}
