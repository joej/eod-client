// SPDX-License-Identifier: GPL-3.0-or-later
//
// Quest packets, written as OpenDAoC-Core @f0aaa1e (GPL-3.0) writes them: PacketLib1124.SendQuestPacket, PacketLib184.
// SendTaskInfo, PacketLib187.WriteTemplateData, PacketLib194.SendQuestWindow; read back as QuestRewardChosenHandler and
// QuestRemoveRequestHandler read.

using System.Text;
using DaocProtocol.Net;
using DaocProtocol.Packets;
using Xunit;

namespace DaocProtocol.Tests;

public class QuestPacketTests
{
    private static byte[] L(string s) => Encoding.Latin1.GetBytes(s);

    [Fact]
    public void Journal_entry_of_a_data_quest()
    {
        string name = "Lost Seed (Level 5)", desc = "[Step #2]: Speak to Ainrebh.";
        byte[] p = new PayloadWriter().U8(3).U8((byte)name.Length).U16LE((ushort)desc.Length).U8(0).U8(0).Bytes(L(name)).Bytes(L(desc)).ToArray();
        QuestEntry e = QuestEntry.Parse(p);
        Assert.Equal(3, e.Index);
        Assert.Equal(name, e.Name);
        Assert.Equal(desc, e.Description);
        Assert.Empty(e.Goals);
        Assert.False(e.IsEmpty);
    }

    [Fact]
    public void Cleared_journal_line()
    {
        QuestEntry e = QuestEntry.Parse([4, 0, 0, 0, 0, 0]);
        Assert.Equal(4, e.Index);
        Assert.True(e.IsEmpty);
    }

    [Fact]
    public void Task_line_longer_than_255()
    {
        string task = new string('x', 300);
        byte[] p = new PayloadWriter().U8(0).U16LE((ushort)task.Length).U8(0).U8(0).U8(0).Bytes(L(task)).ToArray();
        QuestEntry e = QuestEntry.Parse(p);
        Assert.Equal(0, e.Index);
        Assert.Equal(task, e.Name);
    }

    [Fact]
    public void Journal_entry_of_a_reward_quest_with_a_goal_item()
    {
        string name = "Wolf Pelts", goal = "Kill 3 wolves\r";
        var w = new PayloadWriter().U8(1).U8((byte)name.Length).U16BE(0).U8(1).U8(7).Bytes(L(name)).StringU8("Hunt wolves.")
            .U16LE((ushort)goal.Length).Bytes(L(goal))
            .U16LE(5).U16LE(100).U16LE(200).U16LE(0).U16LE(3).U16LE(0).U16LE(6).U16LE(300).U16LE(400).U8(1).U8(1);
        // WriteTemplateData: level, v1, v2, hand, type, weight, con, dur, qual, bonus, model, ext, colour, flag, effect, name
        w.U8(10).U8(1).U8(0).U8(0).U8(41).U16BE(5).U8(100).U8(100).U8(85).U8(0).U16BE(512).U8(0).U16BE(0).U8(0).U8(0).StringU8("wolf pelt");
        QuestEntry e = QuestEntry.Parse(w.ToArray());
        Assert.Equal(name, e.Name);
        Assert.Equal("Hunt wolves.", e.Description);
        Assert.Equal(7, e.Level);
        QuestGoal g = Assert.Single(e.Goals);
        Assert.Equal("Kill 3 wolves", g.Text);
        Assert.Equal((5, 100, 200, 3, 6, 300, 400), (g.Zone2, g.X2, g.Y2, g.Type, g.Zone1, g.X1, g.Y1));
        Assert.True(g.Achieved);
        Assert.Equal("wolf pelt", g.Item!.Name);
        Assert.Equal(512, g.Item.Model);
        Assert.Equal(41, g.Item.ObjectType);
    }

    // PacketLib194.WriteQuestRewardItem: the item as in 0x02, its leading u16 overwritten with 1 + its position.
    private static void WriteItem(PayloadWriter w, ushort id, string name, ushort model)
    {
        var item = new PayloadWriter();
        new InventoryItem(5, 0, 0, 0, 0, 32, 10, 100, 100, 90, 0, 0, model, 0, 0, 0, 0, "", 0, "", 0, name).Write(item);
        byte[] b = item.ToArray();
        (b[0], b[1]) = ((byte)(id >> 8), (byte)id);
        w.Bytes(b);
    }

    private static byte[] Window(byte code)
    {
        var w = new PayloadWriter().U16BE(code).U16BE(4001).U16BE(812).U8(0).U8(0).U8(0).U8(0).U8((byte)(code == 0x22 ? 2 : 1)).U8(1)
            .StringU8("Rat Problem").StringU8("Kill rats.");
        string story = "The cellar is full of them.";
        w.U16BE((ushort)story.Length).Bytes(L(story)).U16BE(4001).U8(2).StringU8("Kill 5 rats\r").StringU8("Return\r")
            .U32BE(1_234_567).U8(40).U8(1);
        WriteItem(w, 1, "cap", 100);
        w.U8(1).U8(2);
        WriteItem(w, 2, "boots", 101);
        WriteItem(w, 3, "gloves", 102);
        return w.ToArray();
    }

    [Fact]
    public void Quest_offer_window()
    {
        byte[] p = Window(0x22);
        Assert.True(QuestWindow.Is(p));
        QuestWindow q = QuestWindow.Parse(p);
        Assert.True(q.Offer);
        Assert.Equal((4001, 812), (q.QuestId, q.GiverId));
        Assert.Equal("Rat Problem", q.Name);
        Assert.Equal("Kill rats.", q.Summary);
        Assert.Equal("The cellar is full of them.", q.Story);
        Assert.Equal(["Kill 5 rats", "Return"], q.Goals);
        Assert.Equal(1_234_567u, q.Money);
        Assert.Equal(40, q.ExperiencePercent);
        Assert.Equal("cap", Assert.Single(q.Rewards).Item.Name);
        Assert.Equal(1, q.Rewards[0].Id);
        Assert.Equal(1, q.ChoiceOf);
        Assert.Equal(["boots", "gloves"], q.OptionalRewards.Select(r => r.Item.Name));
        Assert.Equal([2, 3], q.OptionalRewards.Select(r => (int)r.Id));
    }

    [Fact]
    public void Finish_window_and_the_small_dialog_are_told_apart()
    {
        Assert.False(QuestWindow.Parse(Window(0x21)).Offer);
        Assert.False(QuestWindow.Is(new Dialog(QuestWindow.QuestSubscribe, 1, 2, 0, true, true, "Will you help?").ToBytes()));
    }

    [Fact]
    public void Offer_answer_goes_as_the_quest_subscribe_response()
    {
        QuestWindow q = QuestWindow.Parse(Window(0x22));
        byte[] p = q.AcceptDialog.Response(true);
        // DialogResponseHandler: data1 (quest id), data2 (giver), data3 (0 subscribe), code, response.
        var r = new PayloadReader(p);
        Assert.Equal((4001, 812, 0, 0x64, 1), (r.U16BE(), r.U16BE(), r.U16BE(), r.U8(), r.U8()));
    }

    [Fact]
    public void Reward_choice_as_the_server_reads_it()
    {
        byte[] p = QuestRewardChosen.Payload(true, [1], 4001, 812);
        Assert.Equal(20, p.Length);
        var r = new PayloadReader(p);
        Assert.Equal(1, r.U8());
        Assert.Equal(1, r.U8());
        Assert.Equal([1, 0, 0, 0, 0, 0, 0, 0], r.Bytes(8).ToArray());
        r.Skip(6);
        Assert.Equal((4001, 812), (r.U16BE(), r.U16BE()));
        Assert.Throws<ArgumentException>(() => QuestRewardChosen.Payload(true, new byte[9], 1, 1));
    }

    [Fact]
    public void Remove_matches_retail_for_line_1_and_gives_the_server_its_index()
    {
        // Retail 1.127 removing journal line 1, as our server received it.
        Assert.Equal(Convert.FromHexString("0001000000000000"), RemoveQuestRequest.Payload(1));
        var r = new PayloadReader(RemoveQuestRequest.Payload(3));
        Assert.Equal((1, 2), (r.U16BE(), r.U16BE()));   // the first word is always 1; QuestRemoveRequestHandler reads the second
    }

    [Fact]
    public void Finish_and_not_yet_match_retail()
    {
        Assert.Equal(Convert.FromHexString("010101000000000000000000000000007FF02EC9"), QuestRewardChosen.Payload(true, [1], 0x7FF0, 0x2EC9));
        Assert.Equal(Convert.FromHexString("000000000000000000000000000000007FF02EC9"), QuestRewardChosen.Payload(false, [], 0x7FF0, 0x2EC9));
    }

    [Fact]
    public void Offer_accept_matches_retail()
    {
        QuestWindow q = QuestWindow.Parse(Window(0x22)) with { QuestId = 0x7FF0, GiverId = 0x2EC9 };
        Assert.Equal(Convert.FromHexString("7FF02EC900006401"), q.AcceptDialog.Response(true));
    }
}
