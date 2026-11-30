// SPDX-License-Identifier: GPL-3.0-or-later
//
// Quests (work list B1): the journal (S→C 0x83), the quest offer and finish windows (S→C 0x81 Dialog codes 0x22 and 0x21),
// the reward choice (C→S 0x40) and removing a quest (C→S 0x4F). Field order from OpenDAoC-Core @f0aaa1e, GPL-3.0:
// PacketLib1124.SendQuestPacket, PacketLib184.SendTaskInfo, PacketLib173 (journal index offset 1), PacketLib187.
// WriteTemplateData, PacketLib194.SendQuestWindow / WriteQuestRewards, QuestRewardChosenHandler, QuestRemoveRequestHandler
// and DialogResponseHandler (QuestSubscribe). What retail 1.127 sends was checked against our server on 2026-11-29
// (0x82, 0x40, 0x4F); its reading of 0x83 isn't traced (asked of daoc-re). The window layouts are retail's ui/new_quest_window.xml, new_quest_finish_window.xml and new_quest_journal_window.xml.

using System.Text;
using DaocProtocol.Net;

namespace DaocProtocol.Packets;

/// <summary>
/// One step of a journal entry written in the goal form (OpenDAoC's reward quests): the text (ends in '\r'), two map
/// points (zone, x, y; zone 0 = none) and the goal type, whether it's done, and an item it hands over (or null).
/// </summary>
public sealed record QuestGoal(string Text, ushort Zone2, ushort X2, ushort Y2, ushort Type, ushort Zone1, ushort X1, ushort Y1,
    bool Achieved, InventoryItem? Item);

/// <summary>
/// S→C 0x83 QuestEntry: one journal line. Index 0 is the task line (personal task, missions); quests start at 1. Layout:
/// index, u8 name length, u16 LE description length, u8 goal count, u8 level, the name, the description, then when there are
/// goals a u8-length text and per goal: u16 LE length + text, 9 × u16 LE (zone2, x2, y2, 0, type, 0, zone1, x1, y1), achieved,
/// u8 item flag (non-zero: the item's template follows). An entry whose name and text are empty clears the line.
/// The task line is index 0, u16 LE length, 3 zero bytes, the text (PacketLib184).
/// </summary>
public sealed record QuestEntry(byte Index, string Name, string Description, byte Level, IReadOnlyList<QuestGoal> Goals)
{
    public const byte Code = 0x83;

    /// <summary>The journal lines a server fills, task line included (OpenDAoC: 25 quests from index 1).</summary>
    public const int MaxIndex = 25;

    public bool IsEmpty => Name.Length == 0 && Description.Length == 0 && Goals.Count == 0;

    public static QuestEntry Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        byte index = r.U8();
        if (index == 0)
        {
            int length = r.Remaining >= 2 ? r.U16LE() : 0;
            r.Skip(Math.Min(3, r.Remaining));
            string task = Latin1(r.Bytes(Math.Min(length, r.Remaining)));
            return new QuestEntry(0, task, "", 0, []);
        }
        if (r.Remaining < 5)
            return new QuestEntry(index, "", "", 0, []);
        int nameLength = r.U8(), descLength = r.U16LE(), goalCount = r.U8();
        byte level = r.U8();
        string name = Latin1(r.Bytes(nameLength)), description = Latin1(r.Bytes(descLength));
        var goals = new List<QuestGoal>();
        if (goalCount > 0)
        {
            string text = r.StringU8();
            if (description.Length == 0)
                description = text;
            for (int i = 0; i < goalCount; i++)
            {
                string goal = Latin1(r.Bytes(r.U16LE()));
                ushort zone2 = r.U16LE(), x2 = r.U16LE(), y2 = r.U16LE();
                r.Skip(2);
                ushort type = r.U16LE();
                r.Skip(2);
                ushort zone1 = r.U16LE(), x1 = r.U16LE(), y1 = r.U16LE();
                bool achieved = r.U8() != 0;
                InventoryItem? item = r.U8() != 0 ? ReadTemplate(ref r) : null;
                goals.Add(new QuestGoal(goal.TrimEnd('\r'), zone2, x2, y2, type, zone1, x1, y1, achieved, item));
            }
        }
        return new QuestEntry(index, name, description, level, goals);
    }

    // PacketLib187.WriteTemplateData: level, two values, hand << 6, damage type << 6 | object type, u16 BE weight,
    // condition, durability, quality, bonus, u16 BE model, extension, u16 BE colour (or emblem), flags, u8 effect, name.
    private static InventoryItem ReadTemplate(ref PayloadReader r)
    {
        byte level = r.U8(), v1 = r.U8(), v2 = r.U8(), hand = r.U8(), type = r.U8();
        ushort weight = r.U16BE();
        byte con = r.U8(), dur = r.U8(), qua = r.U8(), bonus = r.U8();
        ushort model = r.U16BE();
        byte ext = r.U8();
        ushort colour = r.U16BE();
        byte flags = r.U8(), effect = r.U8();
        string name = r.StringU8();
        return new InventoryItem(level, v1, v2, (byte)(hand >> 6), (byte)(type >> 6), (byte)(type & 0x3F), weight, con, dur, qua,
            bonus, 0, model, ext, colour, flags, 0, "", 0, "", effect, name);
    }

    internal static string Latin1(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);
}

/// <summary>A reward in a quest window: its id (echoed by delve type 29) and the item.</summary>
public sealed record QuestReward(ushort Id, InventoryItem Item);

/// <summary>
/// S→C 0x81 Dialog with code 0x22 (a quest offer: ACCEPT / DECLINE) or 0x21 (a quest to finish: FINISH / NOT YET).
/// Layout (PacketLib194): u16 code, u16 quest id, u16 the giver's object id, 4 bytes, u8 mode (2 offer, 1 finish), u8 wrap,
/// u8-length name, u8-length summary, u16 BE length + story (offer) or closing text (finish), u16 quest id, u8 goal count and
/// u8-length goals (each ends in '\r'), u32 BE money in copper, u8 experience %, u8 basic reward count and the items,
/// u8 how many optional rewards to choose, u8 optional reward count and the items (each item as in 0x02, its leading u16 the
/// reward's id).
/// </summary>
public sealed record QuestWindow(bool Offer, ushort QuestId, ushort GiverId, string Name, string Summary, string Story,
    IReadOnlyList<string> Goals, uint Money, byte ExperiencePercent, IReadOnlyList<QuestReward> Rewards, byte ChoiceOf,
    IReadOnlyList<QuestReward> OptionalRewards)
{
    public const byte OfferCode = 0x22, FinishCode = 0x21;

    /// <summary>Whether an 0x81 payload is a quest window rather than the small dialog.</summary>
    public static bool Is(ReadOnlySpan<byte> payload) => payload.Length >= 2 && payload[1] is OfferCode or FinishCode;

    public static QuestWindow Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        bool offer = r.U16BE() == OfferCode;
        ushort questId = r.U16BE(), giver = r.U16BE();
        r.Skip(4 + 2);
        string name = r.StringU8(), summary = r.StringU8();
        string story = QuestEntry.Latin1(r.Bytes(r.U16BE()));
        r.Skip(2);
        int goalCount = r.U8();
        var goals = new List<string>(goalCount);
        for (int i = 0; i < goalCount; i++)
            goals.Add(r.StringU8().TrimEnd('\r'));
        uint money = r.U32BE();
        byte xp = r.U8();
        List<QuestReward> rewards = Items(ref r, r.U8());
        byte choiceOf = r.U8();
        List<QuestReward> optional = Items(ref r, r.U8());
        return new QuestWindow(offer, questId, giver, name, summary, story, goals, money, xp, rewards, choiceOf, optional);
    }

    private static List<QuestReward> Items(ref PayloadReader r, int count)
    {
        var items = new List<QuestReward>(count);
        for (int i = 0; i < count; i++)
        {
            InventoryItem item = InventoryItem.Read(ref r, out ushort id);
            items.Add(new QuestReward(id, item));
        }
        return items;
    }

    /// <summary>
    /// The answer to an offer: C→S 0x82 as for the server's QuestSubscribe dialog (0x64): quest id, giver, 0, code 0x64,
    /// 1 accept / 0 decline. Retail 1.127 against our server, ACCEPT: 7FF0 2EC9 0000 64 01 (2026-11-29).
    /// </summary>
    public Dialog AcceptDialog => new(QuestSubscribe, QuestId, GiverId, 0, YesNo: true, Wrap: true, Name);

    public const byte QuestSubscribe = 0x64;
}

/// <summary>
/// C→S 0x40 QuestRewardChosen, from a finish window: u8 response (1 FINISH, 0 NOT YET; the server ignores anything but 1),
/// u8 how many optional rewards were chosen, 8 bytes of their positions in the optional list, 3 × u16 0, u16 BE quest id,
/// u16 BE the giver's object id. 20 bytes. Retail 1.127 against our server (2026-11-29): FINISH with the second optional
/// reward 01 01 01 00…00 7FF0 2EC9; NOT YET 00 00 00…00 7FF0 2EC9 (nothing chosen is sent).
/// </summary>
public static class QuestRewardChosen
{
    public const byte Code = 0x40;
    public const int MaxChoices = 8;

    public static byte[] Payload(bool finish, IReadOnlyList<byte> chosen, ushort questId, ushort giverId)
    {
        if (chosen.Count > MaxChoices)
            throw new ArgumentException($"At most {MaxChoices} rewards.", nameof(chosen));
        var w = new PayloadWriter().U8((byte)(finish ? 1 : 0)).U8((byte)chosen.Count);
        for (int i = 0; i < MaxChoices; i++)
            w.U8(i < chosen.Count ? chosen[i] : (byte)0);
        return w.U16BE(0).U16BE(0).U16BE(0).U16BE(questId).U16BE(giverId).ToArray();
    }
}

/// <summary>
/// C→S 0x4F RemoveQuestRequest, 4 × u16 BE. Retail 1.127 removing the only quest (journal line 1) against our server
/// (2026-11-29) sent 0001 0000 0000 0000: the journal line first. OpenDAoC skips that word and takes the quest from the
/// second, counted from 0 in its own list, so retail removes its first quest whatever line is chosen (if the second word is
/// always 0; not seen with two quests). Ours: the line first as retail, then line − 1 in the second word, which matches the
/// one retail packet seen and removes the right quest on OpenDAoC.
/// </summary>
public static class RemoveQuestRequest
{
    public const byte Code = 0x4F;

    public static byte[] Payload(byte journalIndex) =>
        new PayloadWriter().U16BE(journalIndex).U16BE((ushort)Math.Max(0, journalIndex - 1)).U16BE(0).U16BE(0).ToArray();
}
