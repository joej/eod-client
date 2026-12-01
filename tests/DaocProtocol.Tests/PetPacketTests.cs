// SPDX-License-Identifier: GPL-3.0-or-later
//
// Pet packets, written as OpenDAoC-Core @f0aaa1e (GPL-3.0) writes them (PacketLib181.SendPetWindow) and read back as
// PetWindowHandler reads them.

using DaocProtocol.Net;
using DaocProtocol.Packets;
using Xunit;

namespace DaocProtocol.Tests;

public class PetPacketTests
{
    [Fact]
    public void Pet_window_as_the_server_writes_it()
    {
        byte[] p = new PayloadWriter().U16BE(23180).U8(0).U8(0).U8(2).U8(2).U8(1).U8(0).U8(2).U16BE(1101).U16BE(3201).ToArray();
        PetWindow w = PetWindow.Parse(p);
        Assert.Equal((ushort)23180, w.PetId);
        Assert.Equal(PetWindowAction.Open, w.Action);
        Assert.Equal(PetAggression.Defensive, w.Aggression);
        Assert.Equal(PetWalk.Follow, w.Walk);
        Assert.Equal([(ushort)1101, (ushort)3201], w.Icons);
        Assert.Equal(p, w.ToBytes());
    }

    [Fact]
    public void Close_has_no_pet_and_no_icons()
    {
        // SendPetWindow(null, Close, 0, 0): the enums' zero values are Aggressive and Follow, but the writer maps them to 1;
        // a null pet writes count 0.
        byte[] p = [0, 0, 0, 0, 0, 1, 1, 0, 0];
        PetWindow w = PetWindow.Parse(p);
        Assert.Equal(PetWindowAction.Close, w.Action);
        Assert.Equal((ushort)0, w.PetId);
        Assert.Empty(w.Icons);
    }

    [Fact]
    public void Commands_as_the_server_reads_them()
    {
        Assert.Equal(new byte[] { 3, 0, 0 }, PetCommand.Payload(PetAggression.Passive));
        Assert.Equal(new byte[] { 0, 4, 0 }, PetCommand.Payload(walk: PetWalk.Here));
        Assert.Equal(new byte[] { 0, 0, 1 }, PetCommand.Payload(command: PetCommand.Attack));
        Assert.Equal(new byte[] { 0, 0, 2 }, PetCommand.Payload(command: PetCommand.Release));
    }
}
