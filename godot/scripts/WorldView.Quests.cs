// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: quests (work list B1): the quest offer and finish windows (S→C 0x81 codes 0x22 / 0x21) and the quest journal
// (S→C 0x83), laid out as retail's ui/new_quest_window.xml, new_quest_finish_window.xml and new_quest_journal_window.xml.
// - Offer (300 × 400): title, text area, 8 basic reward slots, experience, money, "Optional Rewards" and 8 more slots,
//   ACCEPT / DECLINE. Finish: the same with FINISH / NOT YET, and the optional rewards can be clicked to choose.
// - Checked against retail 1.127 on our server (2026-11-29, windows pushed with the admin host): the text area is "Story",
//   the story (offer) or closing text (finish), then "Summary" and the summary; the steps aren't shown. The count reads
//   "Choice of N" in the offer, "Choose N" in the finish window. Coins read "M 0", "P 0", "G 123"…; 35% experience lights
//   3 of 10 bubbles. A chosen reward's icon is tinted yellow; once the choice is full, other clicks are ignored. ACCEPT /
//   DECLINE send C→S 0x82 for QuestSubscribe (0x64); FINISH sends C→S 0x40 with the chosen positions, NOT YET a 0x40 with
//   response 0. The close box sends nothing (ours).
// - Journal (512 × 256, opened by J, the menu bar's JOURNAL, the command window and Interface Elements): "Current quests:",
//   the quests as a tree (name, then its text and steps), REMOVE and the selected quest's name ("No Quest Selected").
//   REMOVE asks "Are you sure you want to delete\nthe following quest?\n\n\n<name>" first ("Bad Quest Slot" for a row with
//   no name; retail's client-side question), then sends C→S 0x4F. Line 0 (the task line) can't be removed; rows 1–48.
// Ours: the fine experience bar (the percentage's last digit), right click on a reward = delve type 29 (retail: the delve
// key or a Delve click), the tree's text for the task line, one click selecting a journal row (retail: the radio button only
// expands a quest; a click on its row selects it).

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private HudWindow? _questWindow, _journalWindow;
    private Label? _questTitle, _questChooseCount, _journalSelected;
    private RichTextLabel? _questText;
    private HudBar? _questXpCoarse, _questXpFine;
    private Button? _questYes, _questNo;
    private readonly Label?[] _questCoins = new Label?[5];
    private readonly List<(Panel Frame, TextureRect Icon)> _questBasicSlots = [], _questOptionalSlots = [];
    private QuestWindow? _quest;
    private readonly List<byte> _questChosen = [];
    private Tree? _journalTree;
    private readonly SortedDictionary<byte, QuestEntry> _journal = [];
    private bool _showJournal;

    private const float QuestSlotPitch = 34, QuestSlotX = 13;

    private void BuildQuestWindows(CanvasLayer overlay)
    {
        float s = UiScale;
        _questBasicSlots.Clear();
        _questOptionalSlots.Clear();
        var w = new HudWindow("new_quest", new Vector2(300, 400), s, screen => new Vector2(screen.X / 2 - 150, screen.Y / 2 - 220))
        {
            Visible = false,
        };
        _questTitle = w.Label(new Vector2(15, 5), new Vector2(270, 15), 11, centred: true);
        w.Arrow("✕", new Vector2(283, 2), new Vector2(15, 14), CloseQuestWindow);
        _questText = new RichTextLabel
        {
            Position = new Vector2(7, 22) * s, Size = new Vector2(282, 192) * s, BbcodeEnabled = true, ScrollActive = true,
            FocusMode = Control.FocusModeEnum.None, MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _questText.AddThemeFontSizeOverride("normal_font_size", Mathf.RoundToInt(9 * s));
        _questText.AddThemeStyleboxOverride("normal", new StyleBoxFlat
        {
            BgColor = new Color(0, 0, 0, 0.4f), ContentMarginLeft = 4 * s, ContentMarginTop = 3 * s, ContentMarginRight = 4 * s,
        });
        w.AddChild(_questText);
        w.Label(new Vector2(15, 221), new Vector2(256, 15), 11).Text = "Basic Rewards";
        for (int i = 0; i < 8; i++)
            _questBasicSlots.Add(QuestSlot(w, s, new Vector2(QuestSlotX + i * QuestSlotPitch, 239), optional: false, i));
        w.Label(new Vector2(12, 276), new Vector2(18, 17), 9).Text = "Exp";
        _questXpCoarse = new HudBar(90 * s, 6 * s, new Color(0.95f, 0.8f, 0.2f)) { Position = new Vector2(30, 278) * s };
        _questXpFine = new HudBar(90 * s, 4 * s, new Color(0.3f, 0.55f, 1f)) { Position = new Vector2(30, 286) * s };
        w.AddChild(_questXpCoarse);
        w.AddChild(_questXpFine);
        string[] coins = ["Mithril", "Platinum", "Gold", "Silver", "Copper"];
        float[] coinX = [48, 93, 138, 186, 228];
        for (int i = 0; i < 5; i++)
        {
            _questCoins[i] = w.Label(new Vector2(coinX[i], 300), new Vector2(35, 16), 9);
            _questCoins[i]!.TooltipText = coins[i];
        }
        w.Label(new Vector2(15, 316), new Vector2(180, 15), 11).Text = "Optional Rewards";
        _questChooseCount = w.Label(new Vector2(200, 316), new Vector2(95, 15), 11);
        for (int i = 0; i < 8; i++)
            _questOptionalSlots.Add(QuestSlot(w, s, new Vector2(QuestSlotX + i * QuestSlotPitch, 334), optional: true, i));
        _questYes = w.Button("ACCEPT", new Vector2(90, 400 - 9 - 17), 58, () => AnswerQuest(true));
        _questNo = w.Button("DECLINE", new Vector2(152, 400 - 9 - 17), 58, () => AnswerQuest(false));
        _questWindow = w;
        overlay.AddChild(w);
        if (_quest is QuestWindow open)
            ShowQuestWindow(open);
        BuildJournalWindow(overlay);
    }

    private (Panel, TextureRect) QuestSlot(HudWindow w, float s, Vector2 at, bool optional, int index)
    {
        var frame = new Panel { Position = at * s, Size = new Vector2(32, 32) * s, MouseFilter = Control.MouseFilterEnum.Stop };
        frame.AddThemeStyleboxOverride("panel", SlotStyle());
        var icon = new TextureRect
        {
            Position = new Vector2(2, 2) * s, Size = new Vector2(28, 28) * s, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        frame.AddChild(icon);
        frame.GuiInput += e =>
        {
            if (e is not InputEventMouseButton { Pressed: true } b)
                return;
            if (b.ButtonIndex == MouseButton.Left && optional)
                ChooseQuestReward(index);
            else if (b.ButtonIndex == MouseButton.Right)
                DelveQuestReward(optional, index);
            frame.AcceptEvent();
        };
        w.AddChild(frame);
        return (frame, icon);
    }

    private static StyleBoxFlat SlotStyle() => new()
    {
        BgColor = new Color(0, 0, 0, 0.45f), BorderColor = new Color(0.55f, 0.85f, 1f, 0.3f),
        BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
    };

    // S→C 0x81 code 0x22 / 0x21. A new one replaces the open window (ours).
    private void ShowQuestWindow(QuestWindow q)
    {
        _quest = q;
        _questChosen.Clear();
        Log.Print($"[quest] {(q.Offer ? "offer" : "finish")} {q.QuestId} \"{q.Name}\" from {q.GiverId}: {q.Rewards.Count} rewards, "
            + $"choose {q.ChoiceOf} of {q.OptionalRewards.Count}, {q.Money} copper, {q.ExperiencePercent}% xp");
        if (_questWindow is null || !IsInstanceValid(_questWindow))
            return;
        _questTitle!.Text = q.Name;
        _questText!.Text = $"Story\n\n{Escape(q.Story)}\n\nSummary\n\n{Escape(q.Summary)}";
        _questText.ScrollToLine(0);
        FillQuestSlots(_questBasicSlots, q.Rewards);
        FillQuestSlots(_questOptionalSlots, q.OptionalRewards);
        int xp = Mathf.Min(100, (int)q.ExperiencePercent);
        _questXpCoarse!.Set(xp / 10 * 10);    // ten bubbles
        _questXpFine!.Set(xp % 10 * 10);
        uint m = q.Money;
        long[] parts = [0, m / 10_000_000, m / 10_000 % 1000, m / 100 % 100, m % 100];
        for (int i = 0; i < 5; i++)
            _questCoins[i]!.Text = $"{"MPGSC"[i]} {parts[i].ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        _questChooseCount!.Text = q.ChoiceOf > 0 && q.OptionalRewards.Count > 0 ? (q.Offer ? $"Choice of {q.ChoiceOf}" : $"Choose {q.ChoiceOf}") : "";
        _questYes!.Text = q.Offer ? "ACCEPT" : "FINISH";
        _questNo!.Text = q.Offer ? "DECLINE" : "NOT YET";
        ShowChosenRewards();
        _questWindow.Visible = true;
        if (_acceptDialogs)
        {
            for (byte i = 0; i < q.ChoiceOf && i < q.OptionalRewards.Count; i++)
                _questChosen.Add(i);
            AnswerQuest(true);
        }
    }

    private static string Escape(string s) => s.Replace("[", "[lb]");

    private void FillQuestSlots(List<(Panel Frame, TextureRect Icon)> slots, IReadOnlyList<QuestReward> rewards)
    {
        _iconTable ??= LoadIconTable();
        for (int i = 0; i < slots.Count; i++)
        {
            (Panel frame, TextureRect icon) = slots[i];
            QuestReward? r = i < rewards.Count ? rewards[i] : null;
            icon.Texture = r is not null && _iconTable.Resolve(DaocAssets.Ui.IconKind.Item, r.Item.Model) is { } p ? IconTexture(p.Base) : null;
            frame.TooltipText = r?.Item.Name ?? "";
            frame.Visible = true;
        }
    }

    // A click on an optional reward in the finish window: chosen, or no longer; once as many as allowed are chosen, others
    // are ignored (retail).
    private void ChooseQuestReward(int index)
    {
        if (_quest is not { Offer: false } q || index >= q.OptionalRewards.Count)
            return;
        if (_questChosen.Remove((byte)index))
        {
        }
        else if (_questChosen.Count < Mathf.Min(q.ChoiceOf, QuestRewardChosen.MaxChoices))
            _questChosen.Add((byte)index);
        ShowChosenRewards();
    }

    private void ShowChosenRewards()
    {
        for (int i = 0; i < _questOptionalSlots.Count; i++)
            _questOptionalSlots[i].Icon.Modulate = _questChosen.Contains((byte)i) ? new Color(1f, 0.95f, 0.2f) : Colors.White;
    }

    // Delve type 29: the reward's id as the window gave it (OpenDAoC: 1 + its position, basic rewards first).
    private void DelveQuestReward(bool optional, int index)
    {
        if (_quest is not QuestWindow q || _session is not { } session)
            return;
        IReadOnlyList<QuestReward> list = optional ? q.OptionalRewards : q.Rewards;
        if (index >= list.Count)
            return;
        Log.Print($"[quest] delve reward {list[index].Id} ({list[index].Item.Name})");
        _ = Send(() => session.RequestDetailAsync(29, list[index].Id), "quest reward delve");
    }

    private void AnswerQuest(bool yes)
    {
        if (_quest is not QuestWindow q)
            return;
        if (q.Offer)
        {
            Log.Print($"[quest] offer {q.QuestId} {(yes ? "accepted" : "declined")}");
            if (_session is { } session)
                _ = Send(() => session.AnswerDialogAsync(q.AcceptDialog, yes), "quest offer");
        }
        else
        {
            byte[] chosen = yes ? [.. _questChosen.Order()] : [];
            Log.Print(yes ? $"[quest] finish {q.QuestId}, rewards chosen: {string.Join(", ", chosen)}" : $"[quest] finish {q.QuestId}: not yet");
            if (_session is { } session)
                _ = Send(() => session.ChooseQuestRewardAsync(yes, chosen, q.QuestId, q.GiverId), "quest finish");
        }
        CloseQuestWindow();
    }

    private void CloseQuestWindow()
    {
        _quest = null;
        _questChosen.Clear();
        if (_questWindow is not null && IsInstanceValid(_questWindow))
            _questWindow.Visible = false;
    }

    // ----- the journal -----

    private void BuildJournalWindow(CanvasLayer overlay)
    {
        float s = UiScale;
        var w = new HudWindow("new_quest_journal", new Vector2(512, 256), s, screen => new Vector2(30, 280))   // (ours: retail's default place isn't known)
        {
            Visible = _showJournal,
        };
        Label title = w.Label(new Vector2(192, 3), new Vector2(128, 16), 11, centred: true);
        title.Text = "Quest Journal";
        w.Arrow("✕", new Vector2(495, 2), new Vector2(15, 14), ToggleJournal);
        w.Label(new Vector2(13, 25), new Vector2(272, 18), 11).Text = "Current quests:";
        _journalTree = new Tree
        {
            Position = new Vector2(14, 46) * s, Size = new Vector2(484, 172) * s, HideRoot = true, FocusMode = Control.FocusModeEnum.None,
            SelectMode = Tree.SelectModeEnum.Row,
        };
        _journalTree.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(9 * s));
        _journalTree.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.4f) });
        _journalTree.ItemSelected += ShowJournalSelection;
        w.AddChild(_journalTree);
        w.Button("REMOVE", new Vector2(30, 256 - 15 - 17), 58, RemoveSelectedQuest);
        _journalSelected = w.Label(new Vector2(99, 256 - 11 - 18), new Vector2(300, 18), 11);
        _journalWindow = w;
        overlay.AddChild(w);
        ShowJournal();
    }

    private void ToggleJournal()
    {
        _showJournal = !_showJournal;
        if (_journalWindow is not null && IsInstanceValid(_journalWindow))
            _journalWindow.Visible = _showJournal;
        ApplyElementWindows();
    }

    private bool QuestJournalKey(InputEvent e)
    {
        if (!KeyBindings.Pressed(e, ControlAction.QuestJournal) || ChatInputActive)
            return false;
        ToggleJournal();
        return true;
    }

    // S→C 0x83: one line; an empty one clears it.
    private void OnQuestEntry(QuestEntry e)
    {
        if (e.IsEmpty)
            _journal.Remove(e.Index);
        else
            _journal[e.Index] = e;
        Log.Print($"[quest] journal {e.Index}: {(e.IsEmpty ? "(cleared)" : e.Name)}");
        ShowJournal();
    }

    private void ShowJournal()
    {
        if (_journalTree is null || !IsInstanceValid(_journalTree))
            return;
        _journalTree.Clear();
        TreeItem root = _journalTree.CreateItem();
        foreach ((byte index, QuestEntry e) in _journal)
        {
            TreeItem item = _journalTree.CreateItem(root);
            item.SetMetadata(0, index);
            if (index == 0)
            {
                // The task line: "[name] text.\n" per task or mission (ours: a heading, one child per line).
                item.SetText(0, "Tasks");
                foreach (string line in e.Name.Split('\n', System.StringSplitOptions.RemoveEmptyEntries))
                    Child(item, line);
            }
            else
            {
                item.SetText(0, e.Level > 0 ? $"{e.Name} (Level {e.Level})" : e.Name);
                if (e.Description.Length > 0)
                    Child(item, e.Description);
                foreach (QuestGoal g in e.Goals)
                    Child(item, (g.Achieved ? "✓ " : "") + g.Text + (g.Item is { } it ? $" [{it.Name}]" : ""));
            }
            item.Collapsed = false;
        }
        ShowJournalSelection();
    }

    private void Child(TreeItem parent, string text)
    {
        TreeItem c = _journalTree!.CreateItem(parent);
        c.SetText(0, text);
        c.SetAutowrapMode(0, TextServer.AutowrapMode.WordSmart);
        c.SetMetadata(0, parent.GetMetadata(0));
    }

    // Every row carries its journal line (children too).
    private byte? SelectedJournalIndex() =>
        _journalTree?.GetSelected() is TreeItem sel && sel.GetMetadata(0).VariantType == Variant.Type.Int ? (byte)sel.GetMetadata(0).AsInt32() : null;

    private void ShowJournalSelection()
    {
        if (_journalSelected is null)
            return;
        _journalSelected.Text = SelectedJournalIndex() is byte i && i > 0 && _journal.TryGetValue(i, out QuestEntry? e)
            ? e.Name : "No Quest Selected";
    }

    private void RemoveSelectedQuest()
    {
        // Rows 0–48 only (retail); row 0 is the task line.
        if (SelectedJournalIndex() is not byte index || index == 0 || index > 48 || !_journal.TryGetValue(index, out QuestEntry? e))
            return;
        AskYesNo("Are you sure you want to delete\nthe following quest?\n\n\n" + (e.Name.Length > 0 ? e.Name : "Bad Quest Slot"), () =>
        {
            Log.Print($"[quest] remove journal line {index} ({e.Name})");
            if (_session is { } session)
                _ = Send(() => session.RemoveQuestAsync(index), "remove quest");
        });
    }

    private bool QuestWindowsHave(Vector2 at) =>
        new[] { _questWindow, _journalWindow }.Any(w => w is { Visible: true } && IsInstanceValid(w) && w.GetGlobalRect().HasPoint(at));

    // --quest-demo: made-up data in the server's shapes (offline layout check only).
    private void QuestDemo()
    {
        static InventoryItem Item(string name, ushort model, byte type = 32) =>
            new(10, 0, 0, 0, 0, type, 20, 100, 100, 90, 0, 0, model, 0, 0, 0, 0, "", 0, "", 0, name);
        ShowQuestWindow(new QuestWindow(false, 4001, 0, "A Rat Problem",
            "Clear the cellar of the Crimson Tankard of its rats.",
            "Well done! The cellar is quiet at last. Take one of these for your trouble.",
            ["Kill 5 cellar rats", "Return to Innkeeper Gwen"], 1_234_567, 35,
            [new QuestReward(1, Item("cap", 1231))], 1,
            [new QuestReward(2, Item("leather boots", 1232)), new QuestReward(3, Item("leather gloves", 1233)),
             new QuestReward(4, Item("short sword", 1, 3))]));
        ChooseQuestReward(1);
        OnQuestEntry(new QuestEntry(0, "You have no current personal task.\n", "", 0, []));
        OnQuestEntry(new QuestEntry(1, "A Rat Problem (Level 3)", "[Step #2]: Return to Innkeeper Gwen in Cotswold.", 0, []));
        OnQuestEntry(new QuestEntry(2, "Wolf Pelts", "Bring wolf pelts to the tanner.", 6,
            [new QuestGoal("Kill 3 young wolves", 0, 0, 0, 3, 0, 0, 0, true, null),
             new QuestGoal("Bring the pelts to Farmer Asma", 0, 0, 0, 1, 0, 0, 0, false, Item("wolf pelt", 512, 41))]));
        if (!_showJournal)
            ToggleJournal();
    }
}
