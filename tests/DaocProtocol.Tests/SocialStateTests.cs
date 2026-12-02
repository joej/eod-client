// SPDX-License-Identifier: GPL-3.0-or-later
//
// The Community window's type-100 lines, as OpenDAoC-Core @f0aaa1e (GPL-3.0) writes them.

using DaocProtocol.Session;
using Xunit;

namespace DaocProtocol.Tests;

public class SocialStateTests
{
    [Fact]
    public void Guild_info_and_a_member_page()
    {
        var s = new SocialState();
        Assert.Equal(SocialPart.Permissions, s.Apply("P,1,0,0,0,0,0"));
        Assert.True(s.GuildTab);
        Assert.False(s.AllianceTab);
        Assert.Equal(SocialPart.GuildInfo, s.Apply("I,1,0,0,0,0,0,0,2,Missing banner buying permissions,\"Welcome, all\",\"\""));
        Assert.Equal("Welcome, all", s.Guild!.Motd);
        Assert.Equal(2, s.Guild.Online);
        Assert.Equal(SocialPart.GuildMembers, s.Apply("TE,1,12,10"));
        s.Apply("E,1,12,Quitcheck,21,14,9,0,\"Camelot Hills\",\"\"");
        s.Apply("E,2,12,Tradecheck,1,14,9,0,\"Dec 01 2026\",\"alt\"");
        Assert.Equal(2, s.GuildMembers.Count);
        Assert.Equal("Camelot Hills", s.GuildMembers[0].Where);
        Assert.Equal("alt", s.GuildMembers[1].Extra);
        Assert.Equal(2, SocialState.Pages(s.GuildTotal));
        s.Apply("TE,2,12,2");   // a new page replaces the rows
        Assert.Empty(s.GuildMembers);
        Assert.Equal(2, s.GuildPage);
    }

    [Fact]
    public void Friends_news_and_short_lines()
    {
        var s = new SocialState();
        s.Apply("TF");
        Assert.Equal(SocialPart.Friends, s.Apply("F,0,Tradecheck,1,14,\"Camelot Hills\""));
        Assert.Single(s.Friends);
        Assert.Equal(SocialPart.News, s.Apply("N,2,0,3m,\"Quitcheck has slain a dragon, again\""));
        Assert.Equal("Quitcheck has slain a dragon, again", s.News[0].Text);
        Assert.Equal(SocialPart.None, s.Apply("E,1,2,Short"));   // too few fields: dropped
        Assert.Equal(SocialPart.None, s.Apply(""));
        Assert.Equal(SocialPart.None, s.Apply("Q,1"));
    }

    [Fact]
    public void Quoted_fields_keep_their_commas()
    {
        Assert.Equal(["a", "b,c", "", "d"], SocialState.Split("a,\"b,c\",,d"));
    }
}
