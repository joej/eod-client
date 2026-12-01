// SPDX-License-Identifier: GPL-3.0-or-later
//
// Pets (work list B4): the pet window (S→C 0x88) and the owner's commands (C→S 0x8A). Field order from OpenDAoC-Core
// @f0aaa1e, GPL-3.0: PacketLib181.SendPetWindow (sent by CharacterClassBase when a pet is set or removed, and by
// ControlledMobBrain on every change of stance) and PetWindowHandler. The size of retail's own 0x8A isn't confirmed.

using DaocProtocol.Net;

namespace DaocProtocol.Packets;

/// <summary>A pet's aggression as both packets carry it (0 = none / leave as is).</summary>
public enum PetAggression : byte { None = 0, Aggressive = 1, Defensive = 2, Passive = 3 }

/// <summary>A pet's movement as both packets carry it (0 = none / leave as is).</summary>
public enum PetWalk : byte { None = 0, Follow = 1, Stay = 2, GoTarget = 3, Here = 4 }

/// <summary>What 0x88 does to the window: 0 close (no pet), 1 update, 2 open (a new pet).</summary>
public enum PetWindowAction : byte { Close = 0, Update = 1, Open = 2 }

/// <summary>
/// S→C 0x88 PetWindow: u16 BE the pet's object id (0 when there's none), 2 unused bytes, the action, aggression, walk, an
/// unused byte, then u8 count and that many u16 BE effect icons (spells.csv ids, at most 8; OpenDAoC leaves out the pet's
/// own pet effect and immunities). A close has no pet and a count of 0.
/// </summary>
public sealed record PetWindow(ushort PetId, PetWindowAction Action, PetAggression Aggression, PetWalk Walk, IReadOnlyList<ushort> Icons)
{
    public const byte Code = 0x88;

    public static PetWindow Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort pet = r.U16BE();
        r.Skip(2);
        var action = (PetWindowAction)r.U8();
        var aggression = (PetAggression)r.U8();
        var walk = (PetWalk)r.U8();
        r.Skip(1);
        int count = r.Remaining > 0 ? r.U8() : 0;
        var icons = new List<ushort>(count);
        for (int i = 0; i < count && r.Remaining >= 2; i++)
            icons.Add(r.U16BE());
        return new PetWindow(pet, action, aggression, walk, icons);
    }

    public byte[] ToBytes()
    {
        var w = new PayloadWriter().U16BE(PetId).U8(0).U8(0).U8((byte)Action).U8((byte)Aggression).U8((byte)Walk).U8(0).U8((byte)Icons.Count);
        foreach (ushort icon in Icons)
            w.U16BE(icon);
        return w.ToArray();
    }
}

/// <summary>
/// C→S 0x8A PetCommand: u8 aggression, u8 walk, u8 command (1 attack the owner's target, 2 release), each 0 to leave it.
/// OpenDAoC acts on the first non-zero field only (a walk of Follow also reads on to the command).
/// </summary>
public static class PetCommand
{
    public const byte Code = 0x8A;
    public const byte Attack = 1, Release = 2;

    public static byte[] Payload(PetAggression aggression = PetAggression.None, PetWalk walk = PetWalk.None, byte command = 0) =>
        [(byte)aggression, (byte)walk, command];
}
