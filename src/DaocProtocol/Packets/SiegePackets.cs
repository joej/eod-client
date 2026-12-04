// SPDX-License-Identifier: GPL-3.0-or-later
//
// Siege weapons (work list B2): the control window (S→C 0xF5), the weapon's timer and animation (S→C 0xE3) and the
// controller's commands (C→S 0xF5). Field order from OpenDAoC-Core @f0aaa1e, GPL-3.0: PacketLib173.SendSiegeWeaponInterface,
// PacketLib168.SendSiegeWeaponCloseInterface, PacketLib1124.SendSiegeWeaponAnimation / SendSiegeWeaponFireAnimation and
// SiegeWeaponActionHandler. A player takes control by interacting with the weapon (GameSiegeWeapon.Interact).

using DaocProtocol.Net;

namespace DaocProtocol.Packets;

/// <summary>What the weapon is doing (the server's SiegeTimer.eAction).</summary>
public enum SiegeAction : byte { None = 0, Aiming = 1, Arming = 2, Loading = 3, Fire = 4 }

/// <summary>One ammunition stack in the siege window: its slot (the value a load command sends back) and its name.</summary>
public sealed record SiegeAmmo(byte Slot, ushort Model, string Name);

/// <summary>
/// S→C 0xF5 SiegeWeaponInterface. Open or refresh: u8 ammo type, u8 can move (1/0), u8 0, u8 close (0), u8 timer in
/// 100 ms, u8 ammo count, u8 action, u8 loaded ammo slot, u16 BE effect, two u16 0, u16 BE the weapon's object id, a
/// pascal title ("&lt;name&gt; (&lt;state&gt;)"), then per ammo stack: u8 slot, 9 item bytes, u16 BE model, u16 BE
/// emblem or colour, u16 BE effect, a pascal name ("&lt;count&gt; &lt;name&gt;" when more than one).
/// Close: u16 0, u16 1 (close byte = 1), 13 zero bytes.
/// </summary>
public sealed record SiegeWindow(
    bool Closed, byte AmmoType, bool CanMove, byte Tenths, SiegeAction Action, byte LoadedSlot, ushort Effect,
    ushort WeaponId, string Title, IReadOnlyList<SiegeAmmo> Ammo)
{
    public const byte Code = 0xF5;

    public static readonly SiegeWindow Close = new(true, 0, false, 0, SiegeAction.None, 0, 0, 0, "", []);

    public static SiegeWindow Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        byte ammoType = r.U8();
        bool canMove = r.U8() != 0;
        r.Skip(1);
        if (r.U8() != 0)
            return Close;
        byte tenths = r.U8();
        int count = r.U8();
        var action = (SiegeAction)r.U8();
        byte loaded = r.U8();
        ushort effect = r.U16BE();
        r.Skip(4);
        ushort weapon = r.U16BE();
        string title = r.StringU8();
        var ammo = new List<SiegeAmmo>(count);
        for (int i = 0; i < count && r.Remaining >= 19; i++)
        {
            byte slot = r.U8();
            r.Skip(9);   // level, dps/af, speed/absorb, hand, damage and object type, weight (u16), condition, durability
            r.Skip(2);   // quality, bonus
            ushort model = r.U16BE();
            r.Skip(4);   // emblem or colour, effect
            ammo.Add(new SiegeAmmo(slot, model, r.StringU8()));
        }
        return new SiegeWindow(false, ammoType, canMove, tenths, action, loaded, effect, weapon, title, ammo);
    }

    public byte[] ToBytes()
    {
        if (Closed)
            return [0, 0, 0, 1, .. new byte[13]];
        var w = new PayloadWriter().U8(AmmoType).U8((byte)(CanMove ? 1 : 0)).U8(0).U8(0).U8(Tenths).U8((byte)Ammo.Count)
            .U8((byte)Action).U8(LoadedSlot).U16BE(Effect).U16BE(0).U16BE(0).U16BE(WeaponId).StringU8(Title);
        foreach (SiegeAmmo a in Ammo)
            w.U8(a.Slot).Bytes(new byte[11]).U16BE(a.Model).U16BE(0).U16BE(0).StringU8(a.Name);
        return w.ToArray();
    }
}

/// <summary>
/// S→C 0xE3 SiegeWeaponAnimation, to every player near the weapon: u32 BE the weapon's object id; u32 BE x, y, z of its
/// target (the target object's, else the ground target's; 0 when there is none; z + 50 when firing); u32 BE the target
/// object's id (0 = ground); u16 BE effect; u16 BE the action's time in ms (for a shot: the flight time); u8 action;
/// then, for aiming, arming and firing, u8 the target's health % and u16 BE the aimed-at id (aiming only, else 0), and
/// for loading 3 zero bytes. Other actions end after the action byte.
/// </summary>
public sealed record SiegeAnimation(
    uint WeaponId, int X, int Y, int Z, uint TargetId, ushort Effect, ushort Milliseconds, SiegeAction Action, byte TargetHealth)
{
    public const byte Code = 0xE3;

    public static SiegeAnimation Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        uint weapon = r.U32BE();
        int x = (int)r.U32BE(), y = (int)r.U32BE(), z = (int)r.U32BE();
        uint target = r.U32BE();
        ushort effect = r.U16BE();
        ushort ms = r.U16BE();
        var action = (SiegeAction)r.U8();
        byte health = r.Remaining > 0 ? r.U8() : (byte)0;
        return new SiegeAnimation(weapon, x, y, z, target, effect, ms, action, health);
    }
}

/// <summary>
/// C→S 0xF5 SiegeWeaponCommand: u16 (unread), u8 command, u8 parameter, padded to retail's 16 bytes (daoc-re's siege
/// answer). For <see cref="Load"/> retail sends the selected row − 1; we send the ammo slot byte, which OpenDAoC's Load reads
/// (ours: the server's convention). OpenDAoC checks that the sender controls a weapon within 256 units and isn't hidden,
/// sitting or incapacitated.
/// </summary>
public static class SiegeCommand
{
    public const byte Code = 0xF5;
    public const byte Load = 1, Arm = 2, Aim = 3, Fire = 4, Move = 5, Repair = 6, Salvage = 7, Release = 8, Stop = 9, Swing = 10;

    public static byte[] Payload(byte command, byte ammoSlot = 0) => [0, 0, command, ammoSlot, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
}
