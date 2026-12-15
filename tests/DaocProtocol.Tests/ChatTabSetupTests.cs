// SPDX-License-Identifier: GPL-3.0-or-later

using DaocProtocol.Packets;
using DaocProtocol.Session;
using Xunit;

namespace DaocProtocol.Tests;

public class ChatTabSetupTests
{
    [Fact]
    public void DefaultsAreRetailsTwoTabsWithSystemOnMainToo()
    {
        IReadOnlyList<ChatTab> tabs = ChatTabSetup.Defaults();
        Assert.Equal(["Main", "Combat"], tabs.Select(t => t.Name));
        Assert.True(tabs[0].Has(ChatType.System));   // ours: a command's reply shows where it was typed
        Assert.True(tabs[0].Has(ChatType.Say) && !tabs[0].Has(ChatType.Spell));
        Assert.True(tabs[1].Has(ChatType.System) && tabs[1].Has(ChatType.Spell));
        Assert.False(ChatRules.Main.Has(ChatType.System));   // retail's own default is unchanged
    }

    [Fact]
    public void ATabSurvivesSavingAndLoading()
    {
        ChatTab craft = ChatTabSetup.With(ChatTabSetup.With(ChatTabSetup.New("Craft"), ChatType.Important, true), ChatType.Action, true);
        craft = craft with { Colours = new Dictionary<ChatType, int> { [ChatType.Action] = 17 }, Opacity = 0.25f };
        IReadOnlyList<ChatTab> back = ChatTabSetup.Load([ChatTabSetup.Save(ChatTabSetup.Defaults()[0]), ChatTabSetup.Save(craft)]);
        Assert.Equal(2, back.Count);
        Assert.Equal("Craft", back[1].Name);
        Assert.Equal(new HashSet<ChatType> { ChatType.Important, ChatType.Action }, back[1].Shows);
        Assert.Equal(17, back[1].ColourIndex(ChatType.Action));
        Assert.Equal(0.25f, back[1].Opacity);
        Assert.Equal(ChatTabSetup.Defaults()[0].Shows.Order(), back[0].Shows.Order());
    }

    [Fact]
    public void ANewTabShowsOnlyStaffUntilChosen()
    {
        ChatTab t = ChatTabSetup.New("  My | tab  ");
        Assert.Equal("My   tab", t.Name);
        Assert.True(t.Has(ChatType.Staff));
        Assert.False(t.Has(ChatType.Say) || t.Has(ChatType.System));
    }

    [Theory]
    [InlineData("Main|0.5|Say|zz|")]          // bad type
    [InlineData("Main|x|Say|01|")]            // bad opacity
    [InlineData("|0.5|Say|01|")]              // no name
    [InlineData("Main|0.5|Say|01|12:99")]     // colour outside the palette
    [InlineData("Main|0.5|Say")]              // short
    public void DamagedSettingsFallBackToTheDefaults(string line) =>
        Assert.Equal(["Main", "Combat"], ChatTabSetup.Load([line]).Select(t => t.Name));

    [Fact]
    public void TooManyOrNoTabsFallBackToTheDefaults()
    {
        string one = ChatTabSetup.Save(ChatTabSetup.New("T"));
        Assert.Equal(2, ChatTabSetup.Load([]).Count);
        Assert.Equal(2, ChatTabSetup.Load(Enumerable.Repeat(one, ChatTabSetup.MaxTabs + 1)).Count);
        Assert.Equal(ChatTabSetup.MaxTabs, ChatTabSetup.Load(Enumerable.Repeat(one, ChatTabSetup.MaxTabs)).Count);
    }

    [Fact]
    public void EveryShownTypeIsInTheFilterWindow()
    {
        var listed = ChatTabSetup.Filters.SelectMany(g => g.Types).Select(t => t.Type).ToHashSet();
        foreach (ChatTab t in ChatTabSetup.Defaults())
            Assert.Subset(listed, t.Shows.ToHashSet());
        Assert.Equal(listed.Count, ChatTabSetup.Filters.SelectMany(g => g.Types).Count());   // no duplicates
    }
}
