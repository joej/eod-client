// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: player trade (work list B3). Retail draws the trade window itself on trade.bmp (384 × 256); ours keeps its
// layout (window-layouts note, skin.dat [new-tradewindow]; the buttons from the later notes) in our plain style:
// - title at (28, 3) ("Trading with <name>", from the server);
// - two lists of 10 rows, y = 26 + 18r, 16 high: the left one at x 10 (yours, inferred), the right one at x 204 (the
//   partner's); each row a 16 × 16 icon and the name from x + 17;
// - Repair (5–50 × 205–217) and Combine (55–100 × 205–217) checkboxes;
// - money at y 225: platinum, gold, silver, copper at x 40/70/105/135 (yours) and 260/290/325/355 (theirs); the
//   mithril box shows no value;
// - Accept (162–220 × 215–231; lit while you've accepted) and Cancel (162–220 × 235–251).
// Protocol (OpenDAoC): a trade opens when an item is dropped on a player (C→S 0xDD to 1000 + its id); the server answers
// both sides with S→C 0xEA, again after every change, and closes it with 0xEA of 40 zero bytes. C→S 0xEB sends your side
// (all of it: slots, money, repair, combine), an accept, or a cancel. Any change resets both accepts on the server; retail
// redraws Accept unlit whenever the window is refilled.
// Ours (retail's way not traced yet, asked of daoc-re 2026-11-30): adding by dropping a backpack item on your list (sent as
// your whole side in 0xEB), a click on your row takes it back, money typed into your boxes (Enter or leaving the box sends
// it), a second Accept click withdraws it (0xEB with your side unchanged, which resets both accepts), Esc / ✕ / a change of
// target cancel (0xEB 0), where the window opens, no trade timer.

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private HudWindow? _tradeWindow;
    private Label? _tradeTitle;
    private Button? _tradeAccept;
    private CheckBox? _tradeRepair, _tradeCombine;
    private readonly List<TradeRow> _tradeOwnRows = [], _tradePartnerRows = [];
    private readonly LineEdit?[] _tradeOwnCoins = new LineEdit?[4];
    private readonly Label?[] _tradePartnerCoins = new Label?[4];
    private TradeWindow? _trade;
    private bool _tradeAccepted;
    private long _devTradeMoney;   // --trade-money

    private static readonly float[] TradeOwnCoinX = [40, 70, 105, 135], TradePartnerCoinX = [260, 290, 325, 355];
    private static readonly string[] TradeCoinNames = ["Platinum", "Gold", "Silver", "Copper"];

    private void BuildTradeWindow(CanvasLayer overlay)
    {
        float s = UiScale;
        _tradeOwnRows.Clear();
        _tradePartnerRows.Clear();
        var w = new HudWindow("trade", new Vector2(384, 256), s, screen => new Vector2(screen.X / 2 - 192, screen.Y / 2 - 170))   // (ours)
        {
            Visible = false,
        };
        _tradeTitle = w.Label(new Vector2(28, 3), new Vector2(330, 14), 10);
        w.Arrow("✕", new Vector2(368, 2), new Vector2(14, 14), CancelTrade);
        for (int r = 0; r < TradeWindow.MaxItems; r++)
        {
            var own = new TradeRow(this, own: true, s) { Position = new Vector2(10, 26 + 18 * r) * s };
            var theirs = new TradeRow(this, own: false, s) { Position = new Vector2(204, 26 + 18 * r) * s };
            w.AddChild(own);
            w.AddChild(theirs);
            _tradeOwnRows.Add(own);
            _tradePartnerRows.Add(theirs);
        }
        _tradeRepair = TradeCheck(w, s, "Repair", new Vector2(5, 205));
        _tradeCombine = TradeCheck(w, s, "Combine", new Vector2(55, 205));
        for (int i = 0; i < 4; i++)
        {
            var box = new LineEdit
            {
                Position = new Vector2(TradeOwnCoinX[i] - 2, 220) * s, MaxLength = i == 0 ? 4 : 3, TooltipText = TradeCoinNames[i],
                ContextMenuEnabled = false, SelectAllOnFocus = true,
            };
            box.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(8 * s));
            box.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.45f), ContentMarginLeft = 2 * s });
            box.AddThemeStyleboxOverride("focus", new StyleBoxFlat
            {
                BgColor = new Color(0, 0, 0, 0.6f), ContentMarginLeft = 2 * s, BorderColor = new Color(0.55f, 0.85f, 1f, 0.5f),
                BorderWidthBottom = 1,
            });
            FixSize(box, new Vector2(i == 0 ? 28 : 26, 13) * s);
            box.TextSubmitted += _ => { box.ReleaseFocus(); };
            box.FocusExited += SendTradeMoney;
            w.AddChild(box);
            _tradeOwnCoins[i] = box;
            _tradePartnerCoins[i] = w.Label(new Vector2(TradePartnerCoinX[i], 220), new Vector2(28, 13), 8);
            _tradePartnerCoins[i]!.TooltipText = TradeCoinNames[i];
        }
        _tradeAccept = w.Button("Accept", new Vector2(162, 215), 58, ToggleTradeAccept, height: 16);
        w.Button("Cancel", new Vector2(162, 235), 58, CancelTrade, height: 16);
        _tradeWindow = w;
        overlay.AddChild(w);
        if (_trade is TradeWindow open)
            ShowTrade(open);
    }

    private CheckBox TradeCheck(HudWindow w, float s, string text, Vector2 at)
    {
        var c = new CheckBox { Text = text, Position = at * s, FocusMode = Control.FocusModeEnum.None };
        c.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(8 * s));
        c.AddThemeConstantOverride("icon_max_width", Mathf.RoundToInt(10 * s));
        FixSize(c, new Vector2(46, 13) * s);
        c.Toggled += _ =>
        {
            if (_trade is TradeWindow t && (c.ButtonPressed != (c == _tradeRepair ? t.Repair : t.Combine)))
                SendTradeSide(t.OwnSlots, t.OwnMoney);
        };
        w.AddChild(c);
        return c;
    }

    // S→C 0xEA: the trade opened, changed, or (40 zero bytes) closed.
    private void OnTradeWindow(TradeWindow t)
    {
        if (t.Closed)
        {
            Log.Print("[trade] closed");
            _trade = null;
            _tradeAccepted = false;
            if (_tradeWindow is not null && IsInstanceValid(_tradeWindow))
                _tradeWindow.Visible = false;
            return;
        }
        Log.Print($"[trade] {t.Title}: ours [{string.Join(", ", t.OwnSlots)}] + {t.OwnMoney} copper; theirs "
            + $"[{string.Join(", ", t.PartnerItems.Select(p => $"{p.Slot} {p.Item.Name}"))}] + {t.PartnerMoney} copper"
            + (t.Repair ? ", repair" : "") + (t.Combine ? ", combine" : ""));
        ShowTrade(t);
        if (_devTradeMoney > 0 && t.OwnMoney != _devTradeMoney)
        {
            SendTradeSide(t.OwnSlots, _devTradeMoney);
            return;
        }
        if (_acceptDialogs && (t.OwnSlots.Count > 0 || t.OwnMoney > 0 || t.PartnerItems.Count > 0 || t.PartnerMoney > 0))
            ToggleTradeAccept();
    }

    private void ShowTrade(TradeWindow t)
    {
        _trade = t;
        _tradeAccepted = false;   // retail: refilling the window redraws Accept unlit
        if (_tradeWindow is null || !IsInstanceValid(_tradeWindow))
            return;
        _tradeTitle!.Text = t.Title;
        for (int r = 0; r < TradeWindow.MaxItems; r++)
        {
            byte? slot = r < t.OwnSlots.Count ? t.OwnSlots[r] : null;
            _tradeOwnRows[r].Show(slot, slot is byte b ? _bridge.Inventory[b] : null);
            (byte Slot, InventoryItem Item)? theirs = r < t.PartnerItems.Count ? t.PartnerItems[r] : null;
            _tradePartnerRows[r].Show(theirs?.Slot, theirs?.Item);
        }
        _tradeRepair!.SetPressedNoSignal(t.Repair);
        _tradeCombine!.SetPressedNoSignal(t.Combine);
        var own = Coins.Split(t.OwnMoney);
        var theirsMoney = Coins.Split(t.PartnerMoney);
        ushort[] ownParts = [own.Platinum, own.Gold, own.Silver, own.Copper], partnerParts = [theirsMoney.Platinum, theirsMoney.Gold, theirsMoney.Silver, theirsMoney.Copper];
        for (int i = 0; i < 4; i++)
        {
            if (!_tradeOwnCoins[i]!.HasFocus())
                _tradeOwnCoins[i]!.Text = ownParts[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
            _tradePartnerCoins[i]!.Text = partnerParts[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        ShowTradeAccept();
        _tradeWindow.Visible = true;
    }

    private void ShowTradeAccept()
    {
        if (_tradeAccept is not null && IsInstanceValid(_tradeAccept))
            _tradeAccept.Modulate = _tradeAccepted ? new Color(1f, 0.95f, 0.45f) : Colors.White;
    }

    // C→S 0xEB 1: your whole side; the server replaces your offer with it and resets both accepts.
    private void SendTradeSide(IReadOnlyList<byte> slots, long money)
    {
        if (_session is not { } session || _trade is null)
            return;
        bool repair = _tradeRepair?.ButtonPressed == true, combine = _tradeCombine?.ButtonPressed == true;
        Log.Print($"[trade] our side: [{string.Join(", ", slots)}] + {money} copper{(repair ? ", repair" : "")}{(combine ? ", combine" : "")}");
        _ = Send(() => session.ModifyTradeAsync(ModifyTrade.Change, slots, money, repair, combine), "trade");
    }

    // An inventory item dropped on your list: added to your side (backpack items only, at most 10).
    private void AddTradeItem(byte slot)
    {
        if (_trade is not TradeWindow t || t.OwnSlots.Contains(slot) || t.OwnSlots.Count >= TradeWindow.MaxItems
            || slot is < InventorySlot.FirstBackpack or > InventorySlot.LastBackpack || _bridge.Inventory[slot] is null)
            return;
        SendTradeSide([.. t.OwnSlots, slot], t.OwnMoney);
    }

    private void RemoveTradeItem(byte slot)
    {
        if (_trade is TradeWindow t && t.OwnSlots.Contains(slot))
            SendTradeSide([.. t.OwnSlots.Where(s => s != slot)], t.OwnMoney);
    }

    // Leaving a money box (or Enter in it): your money as the four boxes read, with any mithril kept.
    private void SendTradeMoney()
    {
        if (_trade is not TradeWindow t)
            return;
        long[] scale = [Coins.Platinum, Coins.Gold, Coins.Silver, 1];
        long money = Coins.Split(t.OwnMoney).Mithril * Coins.Mithril;
        for (int i = 0; i < 4; i++)
            if (long.TryParse(_tradeOwnCoins[i]!.Text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long n))
                money += n * scale[i];
        if (money != t.OwnMoney)
            SendTradeSide(t.OwnSlots, money);
        else
            ShowTrade(t);   // put back what doesn't parse
    }

    private void ToggleTradeAccept()
    {
        if (_session is not { } session || _trade is not TradeWindow t)
            return;
        if (_tradeAccepted)
        {
            Log.Print("[trade] accept withdrawn");
            SendTradeSide(t.OwnSlots, t.OwnMoney);
        }
        else
        {
            Log.Print("[trade] accepted");
            _ = Send(() => session.ModifyTradeAsync(ModifyTrade.Accept, t.OwnSlots, t.OwnMoney), "trade accept");
        }
        _tradeAccepted = !_tradeAccepted;
        ShowTradeAccept();
    }

    private void CancelTrade()
    {
        if (_trade is TradeWindow t && _session is { } session)
        {
            Log.Print("[trade] cancelled");
            _ = Send(() => session.ModifyTradeAsync(ModifyTrade.Cancel, t.OwnSlots, t.OwnMoney), "trade cancel");
        }
        _trade = null;
        _tradeAccepted = false;
        if (_tradeWindow is not null && IsInstanceValid(_tradeWindow))
            _tradeWindow.Visible = false;
    }

    // An inventory item let go over a player or NPC in the world: C→S 0xDD to 1000 + its id. To a player that opens a trade
    // (or adds to it); an NPC takes it only when a script expects it (a quest). Retail's own way isn't traced (inferred).
    private void GiveItem(byte slot, ushort objectId)
    {
        if (_session is not { } session || ModifyTrade.GiveTo(objectId) is not ushort to || _bridge.Inventory[slot] is null)
            return;
        string name = _entities.TryGetValue(objectId, out Entity? e) ? e.Name : objectId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Log.Print($"[trade] giving slot {slot} to {name}");
        _ = Send(() => session.MoveItemAsync(to, slot), "give");
    }

    // --trade-demo: made-up data in the server's shapes (offline layout check only).
    private void TradeDemo()
    {
        static InventoryItem Item(string name, ushort model, byte type = 32) =>
            new(10, 0, 0, 0, 0, type, 20, 100, 100, 90, 0, 0, model, 0, 0, 0, 0, "", 0, "", 0, name);
        byte[] own = [.. Enumerable.Range(InventorySlot.FirstBackpack, 40).Select(i => (byte)i).Where(i => _bridge.Inventory[i] is not null).Take(2)];
        OnTradeWindow(new TradeWindow(own, 12 * Coins.Gold + 50 * Coins.Silver, Coins.Platinum + 3 * Coins.Gold + 7, false, true,
            [(41, Item("leather boots", 1232)), (44, Item("short sword", 1, 3)), (52, Item("wolf pelt", 512, 41))],
            "Trading with Spellcheck"));
        ToggleTradeAccept();
    }

    // One row of a trade list: a 16 × 16 icon and the item's name. Your rows take inventory items dropped on them, and a
    // click on a filled one takes it back.
    private sealed partial class TradeRow : Panel
    {
        private readonly WorldView _view;
        private readonly bool _own;
        private readonly TextureRect _icon;
        private readonly Label _name;
        private byte? _slot;

        public TradeRow(WorldView view, bool own, float s)
        {
            (_view, _own) = (view, own);
            Size = new Vector2(138, 16) * s;
            MouseFilter = MouseFilterEnum.Stop;
            AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = new Color(0, 0, 0, 0.25f), BorderColor = new Color(0.55f, 0.85f, 1f, 0.12f), BorderWidthBottom = 1,
            });
            _icon = new TextureRect
            {
                Size = new Vector2(16, 16) * s, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore,
            };
            _name = new Label
            {
                Position = new Vector2(17, 0) * s, ClipText = true, VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            _name.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(8 * s));
            FixSize(_name, new Vector2(120, 16) * s);
            AddChild(_icon);
            AddChild(_name);
        }

        public void Show(byte? slot, InventoryItem? item)
        {
            _slot = slot;
            _icon.Texture = item is null ? null : _view.ItemPicture(item).Icon;
            _name.Text = item?.Name ?? (slot is null ? "" : $"(slot {slot})");
            TooltipText = item is null ? "" : Describe(item);
        }

        public override void _GuiInput(InputEvent e)
        {
            if (_own && e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && _slot is byte slot)
            {
                _view.RemoveTradeItem(slot);
                AcceptEvent();
            }
        }

        public override bool _CanDropData(Vector2 atPosition, Variant data) =>
            _own && data.VariantType == Variant.Type.String && data.AsString().StartsWith("slot:");

        public override void _DropData(Vector2 atPosition, Variant data)
        {
            if (byte.TryParse(data.AsString()[5..], out byte from))
                _view.AddTradeItem(from);
        }
    }
}
