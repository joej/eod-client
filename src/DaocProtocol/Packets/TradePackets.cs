// SPDX-License-Identifier: GPL-3.0-or-later
//
// Player trade (work list B3): the trade window (S→C 0xEA) and the client's changes, accept and cancel (C→S 0xEB). Field
// order from OpenDAoC-Core @f0aaa1e, GPL-3.0: PacketLib1109.SendTradeWindow, PacketLib168.SendCloseTradeWindow,
// PlayerModifyTradeHandler, PlayerTradeWindow and PlayerMoveItemRequestHandler (a trade starts when an item or money is
// moved onto a player: 0xDD to 1000 + the player's object id). The size and order of retail's own 0xEB aren't confirmed.

using DaocProtocol.Net;

namespace DaocProtocol.Packets;

/// <summary>Money as the five coin counts the trade packets carry. 100 copper = 1 silver, 100 silver = 1 gold,
/// 1000 gold = 1 platinum, 1000 platinum = 1 mithril (OpenDAoC's Money).</summary>
public static class Coins
{
    public const long Silver = 100, Gold = 100 * Silver, Platinum = 1000 * Gold, Mithril = 1000 * Platinum;

    public static long Join(ushort mithril, ushort platinum, ushort gold, ushort silver, ushort copper) =>
        mithril * Mithril + platinum * Platinum + gold * Gold + silver * Silver + copper;

    public static (ushort Mithril, ushort Platinum, ushort Gold, ushort Silver, ushort Copper) Split(long copper)
    {
        copper = Math.Max(0, copper);
        return ((ushort)Math.Min(ushort.MaxValue, copper / Mithril), (ushort)(copper / Platinum % 1000), (ushort)(copper / Gold % 1000),
            (ushort)(copper / Silver % 100), (ushort)(copper % 100));
    }

    internal static long Read(ref PayloadReader r) => Join(r.U16BE(), r.U16BE(), r.U16BE(), r.U16BE(), r.U16BE());

    internal static PayloadWriter Write(PayloadWriter w, long copper)
    {
        var (m, p, g, s, c) = Split(copper);
        return w.U16BE(m).U16BE(p).U16BE(g).U16BE(s).U16BE(c);
    }
}

/// <summary>
/// S→C 0xEA TradeWindow: 10 bytes of the backpack slots you're offering (0 = none), u16 0 and the money you offer (5 × u16
/// BE, mithril first), u16 0 and the partner's money, u16 0, u8 how many items the partner offers, u8 1, u8 repair, u8
/// combine, then per partner item its slot (in the partner's backpack) and the item as in 0x02, then the u8-length title
/// ("Trading with &lt;name&gt;", or "Selfcrafting"). The server closes the window with the same packet as 40 zero bytes
/// and no title.
/// </summary>
public sealed record TradeWindow(IReadOnlyList<byte> OwnSlots, long OwnMoney, long PartnerMoney, bool Repair, bool Combine,
    IReadOnlyList<(byte Slot, InventoryItem Item)> PartnerItems, string Title)
{
    public const byte Code = 0xEA;
    public const int MaxItems = 10;

    /// <summary>The server's close: no title follows the fixed part.</summary>
    public bool Closed { get; private init; }

    public static TradeWindow Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        var own = new List<byte>(MaxItems);
        for (int i = 0; i < MaxItems; i++)
            if (r.U8() is var slot and not 0)
                own.Add(slot);
        r.Skip(2);
        long ownMoney = Coins.Read(ref r);
        r.Skip(2);
        long partnerMoney = Coins.Read(ref r);
        r.Skip(2);
        int count = r.U8();
        r.Skip(1);
        bool repair = r.U8() != 0, combine = r.U8() != 0;
        if (r.Remaining == 0)
            return new TradeWindow([], 0, 0, false, false, [], "") { Closed = true };
        var items = new List<(byte, InventoryItem)>(count);
        for (int i = 0; i < count; i++)
        {
            byte slot = r.U8();
            items.Add((slot, InventoryItem.Read(ref r)));
        }
        return new TradeWindow(own, ownMoney, partnerMoney, repair, combine, items, r.StringU8());
    }

    public byte[] ToBytes()
    {
        var w = new PayloadWriter();
        for (int i = 0; i < MaxItems; i++)
            w.U8(i < OwnSlots.Count ? OwnSlots[i] : (byte)0);
        Coins.Write(w.U16BE(0), OwnMoney);
        Coins.Write(w.U16BE(0), PartnerMoney);
        w.U16BE(0);
        if (Closed)
            return w.U32BE(0).ToArray();
        w.U8((byte)PartnerItems.Count).U8(1).U8((byte)(Repair ? 1 : 0)).U8((byte)(Combine ? 1 : 0));
        foreach ((byte slot, InventoryItem item) in PartnerItems)
        {
            w.U8(slot);
            item.Write(w);
        }
        return w.StringU8(Title).ToArray();
    }

    /// <summary>The 40 zero bytes OpenDAoC sends to close a trade.</summary>
    public static byte[] CloseBytes => new byte[40];
}

/// <summary>
/// C→S 0xEB ModifyTrade: u8 what (0 cancel, 1 your side changed, 2 accept), u8 repair, u8 combine, u8 0, 10 bytes of the
/// backpack slots you offer, u16 0, 5 × u16 BE the money you offer (mithril first). 26 bytes. OpenDAoC reads the rest only
/// for 1: the list replaces your offer (items you no longer have, or can't trade, are left out), the money replaces your
/// money, and both sides' accepts are reset.
/// </summary>
public static class ModifyTrade
{
    public const byte Code = 0xEB;
    public const byte Cancel = 0, Change = 1, Accept = 2;

    public static byte[] Payload(byte what, IReadOnlyList<byte> slots, long money, bool repair = false, bool combine = false)
    {
        if (slots.Count > TradeWindow.MaxItems)
            throw new ArgumentException($"At most {TradeWindow.MaxItems} items.", nameof(slots));
        var w = new PayloadWriter().U8(what).U8((byte)(repair ? 1 : 0)).U8((byte)(combine ? 1 : 0)).U8(0);
        for (int i = 0; i < TradeWindow.MaxItems; i++)
            w.U8(i < slots.Count ? slots[i] : (byte)0);
        return Coins.Write(w.U16BE(0), money).ToArray();
    }

    /// <summary>The target of 0xDD that hands an item (or coins, from slots 500–504) to a player or NPC: 1000 + its
    /// object id. To a player this opens a trade, or adds to the open one. Null above object id 64535, which the u16
    /// can't carry.</summary>
    public static ushort? GiveTo(ushort objectId) => objectId <= ushort.MaxValue - 1000 ? (ushort)(1000 + objectId) : null;
}
