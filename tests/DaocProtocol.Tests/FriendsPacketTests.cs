// SPDX-License-Identifier: GPL-3.0-or-later

using DaocProtocol.Packets;

namespace DaocProtocol.Tests;

/// <summary>0xC5 and 0xC6, laid out as OpenDAoC's PacketLib1126 SendAddFriends and SendRemoveFriends write them.</summary>
public sealed class FriendsPacketTests
{
    private static byte[] Name(string s) => [(byte)(s.Length + 1), 0, 0, 0, .. System.Text.Encoding.ASCII.GetBytes(s), 0];

    [Fact]
    public void AFriendsListCarriesItsNames()
    {
        byte[] payload = [2, .. Name("Spellcheck"), .. Name("Quitcheck")];
        Assert.Equal(["Spellcheck", "Quitcheck"], FriendsList.Parse(payload).Names);
        Assert.Empty(FriendsList.Parse([0]).Names);
        Assert.Empty(FriendsList.Parse([]).Names);
    }

    [Fact]
    public void AShortFriendsListStopsAtTheEnd()
    {
        byte[] payload = [3, .. Name("Spellcheck")];
        Assert.Equal(["Spellcheck"], FriendsList.Parse(payload).Names);
    }

    [Fact]
    public void AFriendChangeCarriesTheFlagAndOneName()
    {
        Assert.Equal(new FriendChange("Spellcheck", false), FriendChange.Parse([0, .. Name("Spellcheck")]));
        Assert.Equal(new FriendChange("Quitcheck", true), FriendChange.Parse([1, .. Name("Quitcheck"), .. Name("Other")]));
    }
}
