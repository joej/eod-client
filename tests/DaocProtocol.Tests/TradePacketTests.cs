// SPDX-License-Identifier: GPL-3.0-or-later
//
// Trade packets, written as OpenDAoC-Core @f0aaa1e (GPL-3.0) writes them (PacketLib1109.SendTradeWindow, PacketLib168.
// SendCloseTradeWindow) and read back as PlayerModifyTradeHandler reads them.

using DaocProtocol.Net;
using DaocProtocol.Packets;
using Xunit;

namespace DaocProtocol.Tests;

public class TradePacketTests
{
    private static InventoryItem Item(string name, ushort model) =>
        new(10, 0, 0, 0, 0, 32, 10, 100, 100, 90, 0, 0, model, 0, 0, 0, 0, "", 0, "", 0, name);

    // PacketLib1109.SendTradeWindow, written field by field.
    private static byte[] ServerWindow()
    {
        var w = new PayloadWriter().U8(40).U8(52);
        for (int i = 0; i < 8; i++)
            w.U8(0);
        w.U16BE(0).U16BE(0).U16BE(1).U16BE(23).U16BE(45).U16BE(67);   // 1p 23g 45s 67c
        w.U16BE(0).U16BE(0).U16BE(0).U16BE(0).U16BE(5).U16BE(0);      // 5s
        w.U16BE(0).U8(2).U8(1).U8(0).U8(1);
        w.U8(41);
        Item("boots", 101).Write(w);
        w.U8(77);
        Item("gloves", 102).Write(w);
        return w.StringU8("Trading with Spellcheck").ToArray();
    }

    [Fact]
    public void Trade_window_as_the_server_writes_it()
    {
        TradeWindow t = TradeWindow.Parse(ServerWindow());
        Assert.False(t.Closed);
        Assert.Equal([40, 52], t.OwnSlots);
        Assert.Equal(Coins.Platinum + 23 * Coins.Gold + 45 * Coins.Silver + 67, t.OwnMoney);
        Assert.Equal(5 * Coins.Silver, t.PartnerMoney);
        Assert.False(t.Repair);
        Assert.True(t.Combine);
        Assert.Equal([(byte)41, (byte)77], t.PartnerItems.Select(p => p.Slot));
        Assert.Equal(["boots", "gloves"], t.PartnerItems.Select(p => p.Item.Name));
        Assert.Equal("Trading with Spellcheck", t.Title);
        Assert.Equal(ServerWindow(), t.ToBytes());
    }

    [Fact]
    public void Forty_zero_bytes_close_the_trade()
    {
        TradeWindow t = TradeWindow.Parse(TradeWindow.CloseBytes);
        Assert.True(t.Closed);
        Assert.Equal(TradeWindow.CloseBytes, t.ToBytes());
        Assert.False(TradeWindow.Parse(ServerWindow()).Closed);
    }

    [Fact]
    public void Modify_as_the_server_reads_it()
    {
        long money = 2 * Coins.Mithril + 999 * Coins.Platinum + 3 * Coins.Gold + 4;
        byte[] p = ModifyTrade.Payload(ModifyTrade.Change, [44, 45, 79], money, repair: true);
        Assert.Equal(26, p.Length);
        var r = new PayloadReader(p);
        Assert.Equal((1, 1, 0), (r.U8(), r.U8(), r.U8()));
        r.Skip(1);
        Assert.Equal([44, 45, 79, 0, 0, 0, 0, 0, 0, 0], r.Bytes(10).ToArray());
        r.Skip(2);
        Assert.Equal((2, 999, 3, 0, 4), (r.U16BE(), r.U16BE(), r.U16BE(), r.U16BE(), r.U16BE()));
        Assert.Throws<ArgumentException>(() => ModifyTrade.Payload(ModifyTrade.Change, new byte[11], 0));
    }

    [Fact]
    public void Accept_and_cancel_carry_the_code_first()
    {
        Assert.Equal(ModifyTrade.Accept, ModifyTrade.Payload(ModifyTrade.Accept, [], 0)[0]);
        Assert.Equal(ModifyTrade.Cancel, ModifyTrade.Payload(ModifyTrade.Cancel, [], 0)[0]);
    }

    [Fact]
    public void Coins_split_and_join()
    {
        Assert.Equal((ushort)3, Coins.Split(3 * Coins.Mithril).Mithril);
        Assert.Equal(((ushort)0, (ushort)1, (ushort)0, (ushort)0, (ushort)1), Coins.Split(Coins.Platinum + 1));
        Assert.Equal(123_456_789L, Coins.Join(0, 12, 345, 67, 89));
        Assert.Equal(((ushort)0, (ushort)12, (ushort)345, (ushort)67, (ushort)89), Coins.Split(123_456_789));
    }

    [Fact]
    public void Giving_to_an_object_adds_1000()
    {
        Assert.Equal((ushort)1812, ModifyTrade.GiveTo(812));
        Assert.Null(ModifyTrade.GiveTo(64536));
    }
}
