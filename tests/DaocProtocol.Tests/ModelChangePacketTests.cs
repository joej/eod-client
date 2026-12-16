// SPDX-License-Identifier: GPL-3.0-or-later

using DaocProtocol.Packets;

namespace DaocProtocol.Tests;

/// <summary>0xDB, 0xEE and 0xF9, laid out as OpenDAoC's SendModelAndSizeChange, SendLivingDataUpdate and SendEmoteAnimation
/// write them.</summary>
public sealed class ModelChangePacketTests
{
    [Fact]
    public void AModelTypeChangeIsTheObjectAndItsType()
    {
        // SendPlayerModelTypeChange for a stealth: object id, type 3, then 8.
        ModelTypeChange m = ModelTypeChange.Parse([0x5A, 0x8E, 0x03, 0x08]);
        Assert.Equal((ushort)0x5A8E, m.ObjectId);
        Assert.Equal(ModelTypeChange.Stealthed, m.Type);
    }

    [Fact]
    public void AModelChangeCarriesModelSizeAndTheTorchBit()
    {
        // oid 0x1234, model 1676, WriteIntLowEndian(size 60) = 3C 00 00 00
        ModelChange m = ModelChange.Parse([0x12, 0x34, 0x06, 0x8C, 0x3C, 0x00, 0x00, 0x00]);
        Assert.Equal(new ModelChange(0x1234, 1676, 60, false), m);
        Assert.True(ModelChange.Parse([0x00, 0x01, 0x00, 0x10, 0x32, 0x01, 0x00, 0x00]).Torch);
    }

    [Fact]
    public void AnNpcLevelUpdateHasNoStrings()
    {
        LivingDataUpdate u = LivingDataUpdate.Parse([0x00, 0x2A, 0x00, 0x15, 0xFF]);
        Assert.Equal(new LivingDataUpdate(0x2A, 21, null, null), u);
    }

    [Fact]
    public void APlayerUpdateHasGuildThenLastName()
    {
        byte[] payload = [0x00, 0x07, 0x00, 0x14, 4, (byte)'C', (byte)'l', (byte)'a', (byte)'n', 3, (byte)'T', (byte)'o', (byte)'p'];
        Assert.Equal(new LivingDataUpdate(7, 20, "Clan", "Top"), LivingDataUpdate.Parse(payload));
        Assert.Equal(new LivingDataUpdate(7, 20, "", ""), LivingDataUpdate.Parse([0x00, 0x07, 0x00, 0x14, 0, 0]));
    }

    [Fact]
    public void AnEmoteNamesTheObjectAndTheEmote()
    {
        // oid 0x0102, emote 10 (dance), trailing zero
        Assert.Equal(new EmoteAnimation(0x0102, 10), EmoteAnimation.Parse([0x01, 0x02, 0x0A, 0x00]));
    }

    [Fact]
    public void AServerTargetCarriesTheObjectAndMode()
    {
        // OpenDAoC's SendChangeTarget: oid 0x0203, then a zero u16 (mode 0)
        Assert.Equal(new ChangeTarget(0x0203, ChangeTarget.Set), ChangeTarget.Parse([0x02, 0x03, 0x00, 0x00]));
        Assert.Equal(new ChangeTarget(0x0203, ChangeTarget.ClearAndStopFollowing), ChangeTarget.Parse([0x02, 0x03, 0x04]));
        Assert.Equal(new ChangeTarget(0, ChangeTarget.Set), ChangeTarget.Parse([0x00, 0x00]));
    }

    [Fact]
    public void AHorsePacketCarriesTheHorseAndItsLooks()
    {
        // OpenDAoC SendControlledHorse: oid, id 3, barding 2, colour 0x0105, saddle 1, saddle colour 7
        Assert.Equal(new ControlledHorse(0x0102, 3, 2, 0x0105, 1, 7), ControlledHorse.Parse([0x01, 0x02, 3, 2, 0x01, 0x05, 1, 7]));
        ControlledHorse off = ControlledHorse.Parse([0x01, 0x02, 0, 0, 0, 0, 0, 0]);   // dismounted: 6 zero bytes
        Assert.False(off.Mounted);
    }

    [Fact]
    public void ARidingPacketNamesRiderSteedAndSeat()
    {
        Assert.Equal(new Riding(0x0010, 0x0020, true, 2), Riding.Parse([0x00, 0x10, 0x00, 0x20, 1, 2, 0, 0]));
        Assert.False(Riding.Parse([0x00, 0x10, 0x00, 0x20, 0, 0, 0, 0]).Mount);
    }

    [Fact]
    public void ADismountRequestIsEightBytesWithTheForcedFlagInByteSix()
    {
        // daoc-re RE/80: 8 zero bytes, byte 6 = 1 when the client itself takes you off a vehicle.
        Assert.Equal(new byte[8], DismountRequest.Payload());
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 1, 0 }, DismountRequest.Payload(forced: true));
    }
}
