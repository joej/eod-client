// SPDX-License-Identifier: GPL-3.0-or-later
//
// Siege packets, written as OpenDAoC-Core @f0aaa1e (GPL-3.0) writes them (PacketLib173.SendSiegeWeaponInterface,
// PacketLib168.SendSiegeWeaponCloseInterface, PacketLib1124.SendSiegeWeaponAnimation) and read back as
// SiegeWeaponActionHandler reads them.

using DaocProtocol.Net;
using DaocProtocol.Packets;
using Xunit;

namespace DaocProtocol.Tests;

public class SiegePacketTests
{
    [Fact]
    public void Window_as_the_server_writes_it()
    {
        // flag = (EnableToMove ? 1 : 0) | AmmoType << 8, written as a big-endian short: ammo type first.
        var w = new PayloadWriter().U16BE(0x2601).U8(0).U8(0).U8(35).U8(1).U8(2).U8(40).U16BE(0).U16BE(0).U16BE(0)
            .U16BE(23180).StringU8("light ram (Inactive)")
            .U8(40).U8(1).U8(0).U8(0).U8(0).U8(0).U16BE(10).U8(100).U8(100).U8(85).U8(0).U16BE(2930).U16BE(0).U16BE(0)
            .StringU8("3 stones");
        byte[] p = w.ToArray();
        SiegeWindow s = SiegeWindow.Parse(p);
        Assert.False(s.Closed);
        Assert.Equal((byte)0x26, s.AmmoType);
        Assert.True(s.CanMove);
        Assert.Equal((byte)35, s.Tenths);
        Assert.Equal(SiegeAction.Arming, s.Action);
        Assert.Equal((byte)40, s.LoadedSlot);
        Assert.Equal((ushort)23180, s.WeaponId);
        Assert.Equal("light ram (Inactive)", s.Title);
        SiegeAmmo a = Assert.Single(s.Ammo);
        Assert.Equal((byte)40, a.Slot);
        Assert.Equal((ushort)2930, a.Model);
        Assert.Equal("3 stones", a.Name);
        Assert.Equal(s, SiegeWindow.Parse(s.ToBytes()) with { Ammo = s.Ammo });
    }

    [Fact]
    public void Close_is_the_close_byte()
    {
        byte[] p = new PayloadWriter().U16BE(0).U16BE(1).Bytes(new byte[13]).ToArray();
        Assert.True(SiegeWindow.Parse(p).Closed);
        Assert.Equal(p, SiegeWindow.Close.ToBytes());
    }

    [Fact]
    public void Animation_for_aiming_and_for_none()
    {
        byte[] aim = new PayloadWriter().U32BE(23180).U32BE(574797).U32BE(530161).U32BE(2896).U32BE(23190).U16BE(0)
            .U16BE(4500).U8(1).U8(80).U16BE(23190).ToArray();
        SiegeAnimation a = SiegeAnimation.Parse(aim);
        Assert.Equal(23180u, a.WeaponId);
        Assert.Equal((574797, 530161, 2896), (a.X, a.Y, a.Z));
        Assert.Equal(23190u, a.TargetId);
        Assert.Equal((ushort)4500, a.Milliseconds);
        Assert.Equal(SiegeAction.Aiming, a.Action);
        Assert.Equal((byte)80, a.TargetHealth);

        byte[] none = new PayloadWriter().U32BE(23180).U32BE(0).U32BE(0).U32BE(0).U32BE(0).U16BE(0).U16BE(0).U8(0).ToArray();
        Assert.Equal(SiegeAction.None, SiegeAnimation.Parse(none).Action);
    }

    [Fact]
    public void Commands_as_the_server_reads_them()
    {
        Assert.Equal(new byte[] { 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, SiegeCommand.Payload(SiegeCommand.Aim));   // 16 bytes
        Assert.Equal(41, SiegeCommand.Payload(SiegeCommand.Load, 41)[3]);
    }
}
