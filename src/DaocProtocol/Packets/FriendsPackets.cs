// SPDX-License-Identifier: GPL-3.0-or-later
//
// The online-friends list (S→C 0xC5, 0xC6). Field order from OpenDAoC-Core @f0aaa1e, GPL-3.0: PacketLib1126.SendAddFriends
// and SendRemoveFriends (names as u32 LE length + bytes + NUL). How the client applies them is the retail client's
// behaviour: 0xC5 replaces the whole list (up to 40 names), 0xC6 carries one name with a flag, 1 = entered the game
// (added, with a chat line) and 0 = left it (removed, with a chat line). OpenDAoC sends 0xC5 with a single name when a
// friend logs in or is added, so against it the list holds only the latest one; it uses 0xC6 flag 0 for logouts and
// /friend remove.

using DaocProtocol.Net;

namespace DaocProtocol.Packets;

/// <summary>S→C 0xC5: the online friends, replacing the list. Names past the packet's end are not read.</summary>
public sealed record FriendsList(IReadOnlyList<string> Names)
{
    public const byte Code = 0xC5;
    public const int MaxNames = 40;

    public static FriendsList Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        var names = new List<string>();
        if (r.Remaining < 1)
            return new FriendsList(names);
        int count = r.U8();
        for (int i = 0; i < count && names.Count < MaxNames && r.Remaining >= 4; i++)
            names.Add(r.StringIntLE());
        return new FriendsList(names);
    }

    public bool Equals(FriendsList? other) => other is not null && Names.SequenceEqual(other.Names);

    public override int GetHashCode() => Names.Count;
}

/// <summary>S→C 0xC6: one friend entered (flag 1) or left (flag 0) the game.</summary>
public sealed record FriendChange(string Name, bool Online)
{
    public const byte Code = 0xC6;

    public static FriendChange Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        bool online = r.Remaining >= 1 && r.U8() != 0;
        return new FriendChange(r.Remaining >= 4 ? r.StringIntLE() : "", online);
    }
}
