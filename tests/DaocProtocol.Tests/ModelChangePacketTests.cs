// SPDX-License-Identifier: GPL-3.0-or-later

using DaocProtocol.Packets;

namespace DaocProtocol.Tests;

/// <summary>0xDB and 0xEE, laid out as OpenDAoC's SendModelAndSizeChange and SendLivingDataUpdate write them.</summary>
public sealed class ModelChangePacketTests
{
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
}
