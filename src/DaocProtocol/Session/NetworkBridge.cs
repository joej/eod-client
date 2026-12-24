// SPDX-License-Identifier: GPL-3.0-or-later
//
// The seam between the protocol library and a game front end (roadmap M5). The Godot client's
// WorldView drains whole ServerPackets from the connection each frame and hands them here; this routes
// each opcode to a parser and raises a typed event. Nothing above the protocol library touches raw
// bytes, and nothing here touches Godot (it logs through a callback), so it is unit-tested.
//
// It replaces the old "drain and count" loop: opcodes we don't yet interpret are still counted
// (so the status overlay's packet/ping totals keep working) and simply have no subscribers.

using DaocProtocol.Net;
using DaocProtocol.Packets;
using DaocProtocol.World;
namespace DaocProtocol.Session;

/// <summary>
/// Routes incoming server packets to typed events. Construct it once per world session, subscribe
/// to the events you care about, then feed it every drained <see cref="ServerPacket"/>.
/// </summary>
public sealed class NetworkBridge(Action<string>? log = null, DelveCache? delves = null)
{
    /// <summary>The delve records received (0xD8), shared with the session so they outlive this bridge.</summary>
    public DelveCache Delves { get; } = delves ?? new DelveCache();

    /// <summary>A delve record arrived (0xD8): a spell's, style's or ability's details. Already in <see cref="Delves"/>.</summary>
    public event Action<DelveRecord>? DelveArrived;

    /// <summary>An in-view entity moved or changed facing (0xA1 ObjectUpdate, the common case).</summary>
    public event Action<ObjectUpdate>? ObjectMoved;

    /// <summary>An NPC/mob entered view (0xDA NPCCreate).</summary>
    public event Action<NpcCreate>? NpcSpawned;

    /// <summary>Another player entered view (0x4B PlayerCreate).</summary>
    public event Action<PlayerCreate>? PlayerSpawned;

    /// <summary>A living's visible gear (0x15 EquipmentUpdate): other players and NPCs, never us.</summary>
    public event Action<EquipmentUpdate>? EquipmentChanged;

    /// <summary>Another player moved (S→C 0xA9) or turned (0xBA, keyed by session id); both carry its attack
    /// mode (weapons drawn).</summary>
    public event Action<PlayerPosition>? PlayerMoved;
    public event Action<PlayerHeading>? PlayerTurned;

    /// <summary>Our own attack mode as the server has it (S→C 0x74): weapons drawn or put away.</summary>
    public event Action<bool>? AttackModeChanged;

    /// <summary>An NPC's quest glyph changed (0x4C kind 7): object id and the new state.</summary>
    public event Action<ushort, QuestIndicator>? QuestChanged;

    /// <summary>How fast the server lets us run (0xB6): run no faster, or its speed check snaps us back.</summary>
    public event Action<MaxSpeed>? MaxSpeedChanged;

    /// <summary>A door opened or closed (0x99 DoorState).</summary>
    public event Action<DoorState>? DoorChanged;

    /// <summary>The server asks whether one object can see another (0xD0); the client answers with LosCheckReply.</summary>
    public event Action<LosCheck>? LosCheckAsked;

    /// <summary>Area music or a level-up fanfare (0xEF RegionSound).</summary>
    public event Action<RegionSound>? RegionSoundArrived;

    /// <summary>A sound by id, or a crafting result's (0xD3 PlaySound).</summary>
    public event Action<PlaySound>? SoundPlayed;

    /// <summary>A sound by id, at a spot or 2D (0xC9 SoundEffect).</summary>
    public event Action<SoundEffect>? SoundEffectArrived;

    /// <summary>A keep in the region (0x69 KeepInfo), sent for every keep on entering the region.</summary>
    public event Action<KeepInfo>? KeepArrived;

    /// <summary>One component of a keep (0x6C KeepComponentInfo): a wall, gate, tower, ... with its place and state.</summary>
    public event Action<KeepComponentInfo>? KeepComponentArrived;

    /// <summary>A component's height, health or flags changed (0x6D).</summary>
    public event Action<KeepComponentDetail>? KeepComponentChanged;

    /// <summary>A keep's realm, level and every component's state (0x67).</summary>
    public event Action<KeepUpdate>? KeepUpdated;

    /// <summary>A keep changed realm or level (0x6A).</summary>
    public event Action<KeepRealm>? KeepRealmChanged;

    /// <summary>A keep was removed (0x6B), or one of its components (0x6E, component id; null for the whole keep).</summary>
    public event Action<ushort, ushort?>? KeepRemoved;

    /// <summary>A static world object entered view (0xD9 ObjectCreate).</summary>
    public event Action<ObjectCreate>? ObjectSpawned;

    /// <summary>An entity left view (0xA2 RemoveObject) or was destroyed (0xE1 ObjectDelete): its object id and the 0xA2
    /// type (<see cref="RemoveObject.WithDeathEffect"/>, <see cref="RemoveObject.NonPlayer"/>, <see cref="RemoveObject.Player"/>).
    /// 0xE1 comes as NonPlayer: remove at once.</summary>
    public event Action<ushort, ushort>? ObjectRemoved;

    /// <summary>An entity's model and size changed in place (0xDB ModelChange: an illusion, a shapechange, a ghost).</summary>
    public event Action<ModelChange>? ModelChanged;
    public event Action<ModelTypeChange>? ModelTypeChanged;

    /// <summary>An object plays an emote (0xF9 EmoteAnimation).</summary>
    public event Action<EmoteAnimation>? EmotePlayed;

    /// <summary>The online friends, replacing the list (0xC5).</summary>
    public event Action<FriendsList>? FriendsListed;

    /// <summary>A friend entered or left the game (0xC6).</summary>
    public event Action<FriendChange>? FriendChanged;

    /// <summary>The server sets our target (0xF6: /assist, /target).</summary>
    public event Action<ChangeTarget>? TargetSetByServer;

    /// <summary>S→C 0xEC: the server sets our ground target (/groundassist).</summary>
    public event Action<GroundTargetChange>? GroundTargetSetByServer;

    /// <summary>A player mounts or leaves their own horse (0x4E ControlledHorse).</summary>
    public event Action<ControlledHorse>? HorseChanged;

    /// <summary>A rider gets on or off a server-placed steed or seat (0xC8 Riding).</summary>
    public event Action<Riding>? RidingChanged;

    /// <summary>An entity's level, guild and name (a player's last name) changed in place (0xEE ObjectDataUpdate).</summary>
    public event Action<LivingDataUpdate>? LivingDataChanged;

    /// <summary>A chat or system message arrived (0xAF Message), for the on-screen chat log.</summary>
    public event Action<ChatMessage>? ChatReceived;

    /// <summary>The server moved the player within its region (0x04 CharacterJump, e.g. /jump).</summary>
    public event Action<CharacterJump>? Jumped;

    /// <summary>
    /// The server moved the player to another region (0xB7). The packets after it belong to the
    /// re-entry (ClientSession.ChangeRegionAsync), so the subscriber must stop draining at once.
    /// </summary>
    public event Action<RegionChanged>? RegionChanged;

    /// <summary>
    /// The server ended our time in the world (0xA4) without ClientSession.QuitAsync waiting for it
    /// (a /quit sent another way). The character is gone; the subscriber stops draining and finishes
    /// the quit (ClientSession.FinishQuitAsync).
    /// </summary>
    public event Action<ServerPacket>? QuitArrived;

    /// <summary>Our own vitals (0xAD): health, mana, endurance, concentration, and whether we sit.</summary>
    public event Action<StatusUpdate>? StatusChanged;

    /// <summary>Our XP, realm and bounty points, specialisation points (0x91).</summary>
    public event Action<PointsUpdate>? PointsChanged;

    /// <summary>Our money (0xFA).</summary>
    public event Action<MoneyUpdate>? MoneyChanged;

    /// <summary>Who we are: level, class, race, guild, titles, realm rank (0x16 subcode 3).</summary>
    public event Action<PlayerInfo>? PlayerInfoChanged;

    /// <summary>The usable-skill list arrived in full (0x16 subcode 1, all pages): <see cref="Skills"/>.</summary>
    public event Action<IReadOnlyList<SkillEntry>>? SkillsChanged;

    /// <summary>A list caster's spell lines arrived in full (0x16 subcode 2, through the footer).</summary>
    public event Action<IReadOnlyList<SpellLinePage>>? SpellLinesChanged;

    /// <summary>Weapon damage, weapon skill and armour factor (0x16 subcode 5).</summary>
    public event Action<WeaponStats>? WeaponStatsChanged;

    /// <summary>The crafting skills (0x16 subcode 8).</summary>
    public event Action<CraftingSkills>? CraftingSkillsChanged;

    /// <summary>A cooldown started or ended (0xD6); <see cref="SkillBook.CooldownLeft"/> has the times.</summary>
    public event Action<DisableSkills>? CooldownsChanged;

    /// <summary>The skills and spell lines as last sent in full.</summary>
    public SkillBook Skills { get; } = new();

    /// <summary>A swing or a hit (0xBC): who attacked whom, with what, and how it went.</summary>
    public event Action<CombatAnimation>? CombatAnimated;

    /// <summary>A player died (0xAE): us or one in view.</summary>
    public event Action<PlayerDied>? PlayerDied;

    /// <summary>A player is alive again (0x89): released or resurrected.</summary>
    public event Action<PlayerRevived>? PlayerRevived;

    /// <summary>A countdown window opened or closed (0xF3; after death, the release timer).</summary>
    public event Action<TimerWindow>? TimerChanged;

    /// <summary>The game clock (0x7E): at world entry and every 15 minutes.</summary>
    public event Action<GameTime>? TimeChanged;

    /// <summary>A region's storm front (0x92): when a storm starts or ends, and on entering the region.</summary>
    public event Action<Weather>? WeatherChanged;

    /// <summary>The character's stats or resists (0xFB; <see cref="StatsUpdate.IsResists"/> says which).</summary>
    public event Action<StatsUpdate>? StatsChanged;

    /// <summary>What the character carries (0x02 for its own slots; <see cref="Inventory"/> holds the result).</summary>
    public event Action<Inventory>? InventoryChanged;

    /// <summary>The character's own items, slot by slot.</summary>
    public Inventory Inventory { get; } = new();

    /// <summary>One page of the targeted merchant's items (0x17; OpenDAoC sends every page at once on an interact).</summary>
    public event Action<MerchantPage>? MerchantPageReceived;

    /// <summary>One section of the trainer window (0x7B; a right-click on the class trainer sends several).</summary>
    public event Action<TrainerWindow>? TrainerWindowReceived;

    /// <summary>How much the character carries and can carry (0xBD).</summary>
    public event Action<Encumbrance>? EncumbranceChanged;

    /// <summary>A text window (0xC4): an item's description and the like. The bool is true when the window continues the
    /// previous one (that packet's "more" flag was set), whose lines it adds to.</summary>
    public event Action<DetailWindow, bool>? DetailWindowArrived;
    private bool _detailContinues;

    /// <summary>The group list or a member's state changed (0x16 subcode 6, 0x70); <see cref="Group"/> holds the result.</summary>
    public event Action<GroupState>? GroupChanged;

    /// <summary>Our group, as last sent.</summary>
    public GroupState Group { get; } = new();

    /// <summary>The server asks something (0x81): a group invite, a script's yes/no question, a notice.</summary>
    public event Action<Dialog>? DialogArrived;

    /// <summary>S→C 0x81 codes 0x22 / 0x21: a quest offer or a quest to finish.</summary>
    public event Action<QuestWindow>? QuestWindowArrived;

    /// <summary>S→C 0x83: one journal line (index 0 the task line; an empty entry clears the line).</summary>
    public event Action<QuestEntry>? QuestEntryArrived;

    /// <summary>S→C 0x88: your pet's window opened, changed or closed.</summary>
    public event Action<PetWindow>? PetWindowArrived;
    public event Action<SiegeWindow>? SiegeWindowArrived;
    public event Action<KeepHookpoints>? KeepHookpointsArrived;
    public event Action<HookpointStore>? HookpointStoreArrived;
    public event Action<SiegeAnimation>? SiegeAnimationArrived;

    /// <summary>S→C 0xEA: the trade window opened or changed (or, <see cref="TradeWindow.Closed"/>, closed).</summary>
    public event Action<TradeWindow>? TradeWindowArrived;

    /// <summary>A boat or siege weapon comes into view (0x12).</summary>
    public event Action<MovingObjectCreate>? MovingObjectSpawned;

    /// <summary>A figure starts casting (0x72): the cast bar when it's the character, the cast animation for anyone.</summary>
    public event Action<SpellCast>? SpellCastStarted;

    /// <summary>A figure's cast was interrupted (0x73).</summary>
    public event Action<SpellInterrupt>? SpellInterrupted;

    /// <summary>A spell landed or was resisted (0x1B).</summary>
    public event Action<SpellEffect>? SpellLanded;

    /// <summary>The character's concentration buffs (0x75, the whole list each time).</summary>
    public event Action<ConcentrationList>? ConcentrationChanged;

    /// <summary>The character's effect icons changed (0x7F with its redraw flag set); <see cref="Effects"/> holds the slots.</summary>
    public event Action<IReadOnlyDictionary<byte, EffectIcon>>? EffectsChanged;

    /// <summary>The character's effect icons by slot, as last sent (0x7F sends only the slots that changed).</summary>
    public IReadOnlyDictionary<byte, EffectIcon> Effects => _effects;
    private readonly SortedDictionary<byte, EffectIcon> _effects = new();

    /// <summary>The server answered a keep-alive (0x29), echoing our timestamp (Environment.TickCount when sent): for the
    /// overlay's count and the lag meter's round trip (PingRequest.RoundTrip).</summary>
    public event Action<uint>? PingReplied;

    /// <summary>Every packet, handled or not, for the overlay's running total.</summary>
    public int PacketCount { get; private set; }

    /// <summary>Opcodes with no handler yet, for a one-line "what are we ignoring" summary.</summary>
    public IReadOnlyDictionary<byte, int> UnhandledCounts => _unhandled;

    private readonly Dictionary<byte, int> _unhandled = new();

    /// <summary>Packets that failed to parse, by code: how many, and the last reason (never their bytes).</summary>
    public IReadOnlyDictionary<byte, (int Count, string LastReason)> BadPackets => _bad;
    private readonly Dictionary<byte, (int Count, string LastReason)> _bad = new();
    private readonly Dictionary<byte, (long LoggedAt, int Since)> _badLog = new();

    /// <summary>One log line per code at most this often (ms); failures in between are counted into the next line.</summary>
    public const long BadPacketLogInterval = 10_000;

    /// <summary>The clock for <see cref="BadPacketLogInterval"/> (ms); tests set it.</summary>
    public Func<long> Clock { get; set; } = () => Environment.TickCount64;

    private void BadPacket(byte code, int length, string reason)
    {
        int count = _bad.GetValueOrDefault(code).Count + 1;
        _bad[code] = (count, reason);
        long now = Clock();
        if (_badLog.TryGetValue(code, out var last) && now - last.LoggedAt < BadPacketLogInterval)
        {
            _badLog[code] = (last.LoggedAt, last.Since + 1);
            return;
        }
        int skipped = last.Since;
        _badLog[code] = (now, 0);
        log?.Invoke($"[bridge] 0x{code:X2} ({length} bytes) failed to parse: {reason}" +
                    (skipped > 0 ? $" ({skipped} more since the last line, {count} in all)" : count > 1 ? $" ({count} in all)" : ""));
    }

    // 0x16 carries several lists, by its first byte. Subcodes not read yet count as unhandled.
    private void VariousUpdate(ServerPacket packet)
    {
        switch (packet.Payload.Length > 0 ? packet.Payload[0] : -1)
        {
            case SkillListPage.Subcode:
                if (Skills.Add(SkillListPage.Parse(packet.Payload)))
                    SkillsChanged?.Invoke(Skills.Skills);
                break;
            case SpellLinePage.Subcode:
                if (Skills.Add(SpellLinePage.Parse(packet.Payload)))
                    SpellLinesChanged?.Invoke(Skills.SpellLines);
                break;
            case PlayerInfo.Subcode:
                PlayerInfoChanged?.Invoke(PlayerInfo.Parse(packet.Payload));
                break;
            case WeaponStats.Subcode:
                WeaponStatsChanged?.Invoke(WeaponStats.Parse(packet.Payload));
                break;
            case CraftingSkills.Subcode:
                CraftingSkillsChanged?.Invoke(CraftingSkills.Parse(packet.Payload));
                break;
            case GroupWindow.Subcode:
                Group.Set(GroupWindow.Parse(packet.Payload));
                GroupChanged?.Invoke(Group);
                break;
            default:
                _unhandled[packet.Code] = _unhandled.GetValueOrDefault(packet.Code) + 1;
                break;
        }
    }

    /// <summary>
    /// Parse one packet and raise its event. A malformed payload is swallowed rather than killing the frame (one bad
    /// packet must not stop the world from updating) and counted in <see cref="BadPackets"/>; the log gets one line per
    /// code at most every <see cref="BadPacketLogInterval"/> ms, with the count and the last reason, never the bytes.
    /// </summary>
    public void Dispatch(ServerPacket packet)
    {
        PacketCount++;
        try
        {
            switch (packet.Code)
            {
                case ObjectUpdate.Code:
                    ObjectMoved?.Invoke(ObjectUpdate.Parse(packet.Payload));
                    break;
                case NpcCreate.Code:
                    NpcSpawned?.Invoke(NpcCreate.Parse(packet.Payload));
                    break;
                case PlayerCreate.Code:
                    PlayerSpawned?.Invoke(PlayerCreate.Parse(packet.Payload));
                    break;
                case PlayerPosition.Code:
                    PlayerMoved?.Invoke(PlayerPosition.Parse(packet.Payload));
                    break;
                case PlayerHeading.Code:
                    PlayerTurned?.Invoke(PlayerHeading.Parse(packet.Payload));
                    break;
                case AttackMode.Code:
                    AttackModeChanged?.Invoke(AttackMode.IsOn(packet.Payload));
                    break;
                case VisualEffect.Code:
                    if (VisualEffect.Parse(packet.Payload) is { Quest: { } quest } effect)
                        QuestChanged?.Invoke(effect.ObjectId, quest);
                    else
                        _unhandled[packet.Code] = _unhandled.GetValueOrDefault(packet.Code) + 1;
                    break;
                case MaxSpeed.Code:
                    MaxSpeedChanged?.Invoke(MaxSpeed.Parse(packet.Payload));
                    break;
                case ObjectCreate.Code:
                    ObjectSpawned?.Invoke(ObjectCreate.Parse(packet.Payload));
                    break;
                case EquipmentUpdate.Code:
                    EquipmentChanged?.Invoke(EquipmentUpdate.Parse(packet.Payload));
                    break;
                case RemoveObject.Code:
                    RemoveObject removed = RemoveObject.Parse(packet.Payload);
                    ObjectRemoved?.Invoke(removed.ObjectId, removed.ObjectType);
                    break;
                case DoorState.Code:
                    DoorChanged?.Invoke(DoorState.Parse(packet.Payload));
                    break;
                case LosCheck.Code:
                    LosCheckAsked?.Invoke(LosCheck.Parse(packet.Payload));
                    break;
                case RegionSound.Code:
                    RegionSoundArrived?.Invoke(RegionSound.Parse(packet.Payload));
                    break;
                case PlaySound.Code:
                    SoundPlayed?.Invoke(PlaySound.Parse(packet.Payload));
                    break;
                case SoundEffect.Code:
                    SoundEffectArrived?.Invoke(SoundEffect.Parse(packet.Payload));
                    break;
                case KeepInfo.Code:
                    KeepArrived?.Invoke(KeepInfo.Parse(packet.Payload));
                    break;
                case KeepComponentInfo.Code:
                    KeepComponentArrived?.Invoke(KeepComponentInfo.Parse(packet.Payload));
                    break;
                case KeepComponentDetail.Code:
                    KeepComponentChanged?.Invoke(KeepComponentDetail.Parse(packet.Payload));
                    break;
                case KeepUpdate.Code:
                    KeepUpdated?.Invoke(KeepUpdate.Parse(packet.Payload));
                    break;
                case KeepRealm.Code:
                    KeepRealmChanged?.Invoke(KeepRealm.Parse(packet.Payload));
                    break;
                case KeepRemove.Code:
                    KeepRemoved?.Invoke(KeepRemove.Parse(packet.Payload), null);
                    break;
                case KeepRemove.ComponentCode:
                    (ushort keep, ushort component) = KeepRemove.ParseComponent(packet.Payload);
                    KeepRemoved?.Invoke(keep, component);
                    break;
                case ObjectDelete.Code:
                    ObjectRemoved?.Invoke(ObjectDelete.Parse(packet.Payload).ObjectId, RemoveObject.NonPlayer);
                    break;
                case ModelChange.Code:
                    ModelChanged?.Invoke(ModelChange.Parse(packet.Payload));
                    break;
                case ModelTypeChange.Code:
                    ModelTypeChanged?.Invoke(ModelTypeChange.Parse(packet.Payload));
                    break;
                case FriendsList.Code:
                    FriendsListed?.Invoke(FriendsList.Parse(packet.Payload));
                    break;
                case FriendChange.Code:
                    FriendChanged?.Invoke(FriendChange.Parse(packet.Payload));
                    break;
                case GroundTargetChange.Code:
                    GroundTargetSetByServer?.Invoke(GroundTargetChange.Parse(packet.Payload));
                    break;
                case ChangeTarget.Code:
                    TargetSetByServer?.Invoke(ChangeTarget.Parse(packet.Payload));
                    break;
                case EmoteAnimation.Code:
                    EmotePlayed?.Invoke(EmoteAnimation.Parse(packet.Payload));
                    break;
                case ControlledHorse.Code:
                    HorseChanged?.Invoke(ControlledHorse.Parse(packet.Payload));
                    break;
                case Riding.Code:
                    RidingChanged?.Invoke(Riding.Parse(packet.Payload));
                    break;
                case LivingDataUpdate.Code:
                    LivingDataChanged?.Invoke(LivingDataUpdate.Parse(packet.Payload));
                    break;
                case ChatMessage.Code:
                    ChatReceived?.Invoke(ChatMessage.Parse(packet.Payload));
                    break;
                case CharacterJump.Code:
                    Jumped?.Invoke(CharacterJump.Parse(packet.Payload));
                    break;
                case DaocProtocol.Packets.RegionChanged.Code:
                    RegionChanged?.Invoke(DaocProtocol.Packets.RegionChanged.Parse(packet.Payload));
                    break;
                case StatusUpdate.Code:
                    StatusChanged?.Invoke(StatusUpdate.Parse(packet.Payload));
                    break;
                case PointsUpdate.Code:
                    PointsChanged?.Invoke(PointsUpdate.Parse(packet.Payload));
                    break;
                case DisableSkills.Code:
                {
                    DisableSkills d = DisableSkills.Parse(packet.Payload);
                    Skills.Apply(d, Environment.TickCount64);
                    CooldownsChanged?.Invoke(d);
                    break;
                }
                case MoneyUpdate.Code:
                    MoneyChanged?.Invoke(MoneyUpdate.Parse(packet.Payload));
                    break;
                case PlayerInfo.Code:
                    VariousUpdate(packet);
                    break;
                case DaocProtocol.Packets.PlayerDied.Code:
                    PlayerDied?.Invoke(DaocProtocol.Packets.PlayerDied.Parse(packet.Payload));
                    break;
                case DaocProtocol.Packets.PlayerRevived.Code:
                    PlayerRevived?.Invoke(DaocProtocol.Packets.PlayerRevived.Parse(packet.Payload));
                    break;
                case CombatAnimation.Code:
                    CombatAnimated?.Invoke(CombatAnimation.Parse(packet.Payload));
                    break;
                case TimerWindow.Code:
                    TimerChanged?.Invoke(TimerWindow.Parse(packet.Payload));
                    break;
                case GameTime.Code:
                    TimeChanged?.Invoke(GameTime.Parse(packet.Payload));
                    break;
                case Weather.Code:
                    WeatherChanged?.Invoke(Weather.Parse(packet.Payload));
                    break;
                case StatsUpdate.Code:
                    StatsChanged?.Invoke(StatsUpdate.Parse(packet.Payload));
                    break;
                case InventoryUpdate.Code:
                    if (Inventory.Apply(InventoryUpdate.Parse(packet.Payload)))
                        InventoryChanged?.Invoke(Inventory);
                    break;
                case TrainerWindow.PacketCode:
                    TrainerWindowReceived?.Invoke(TrainerWindow.Parse(packet.Payload));
                    break;
                case MerchantPage.Code:
                    MerchantPageReceived?.Invoke(MerchantPage.Parse(packet.Payload));
                    break;
                case Encumbrance.Code:
                    EncumbranceChanged?.Invoke(Encumbrance.Parse(packet.Payload));
                    break;
                case DetailWindow.Code:
                    DetailWindow window = DetailWindow.Parse(packet.Payload);
                    DetailWindowArrived?.Invoke(window, _detailContinues);
                    _detailContinues = window.More != 0;
                    break;
                case GroupMemberUpdate.Code:
                    Group.Apply(GroupMemberUpdate.Parse(packet.Payload));
                    GroupChanged?.Invoke(Group);
                    break;
                case DelveRecord.Code:
                    DelveRecord record = DelveRecord.Parse(packet.Payload);
                    Delves.Add(record);
                    DelveArrived?.Invoke(record);
                    break;
                case MovingObjectCreate.Code:
                    MovingObjectSpawned?.Invoke(MovingObjectCreate.Parse(packet.Payload));
                    break;
                case SpellCast.Code:
                    SpellCastStarted?.Invoke(SpellCast.Parse(packet.Payload));
                    break;
                case SpellInterrupt.Code:
                    SpellInterrupted?.Invoke(SpellInterrupt.Parse(packet.Payload));
                    break;
                case SpellEffect.Code:
                    SpellLanded?.Invoke(SpellEffect.Parse(packet.Payload));
                    break;
                case ConcentrationList.Code:
                    ConcentrationChanged?.Invoke(ConcentrationList.Parse(packet.Payload));
                    break;
                case EffectIcons.Code:
                {
                    EffectIcons icons = EffectIcons.Parse(packet.Payload);
                    foreach (EffectIcon icon in icons.Changed)
                        if (icon.IsEmpty)
                            _effects.Remove(icon.Slot);
                        else
                            _effects[icon.Slot] = icon;
                    if (icons.Redraw)   // retail keeps the slots but redraws nothing when the flag is 0
                        EffectsChanged?.Invoke(_effects);
                    break;
                }
                case Dialog.Code when QuestWindow.Is(packet.Payload):
                    QuestWindowArrived?.Invoke(QuestWindow.Parse(packet.Payload));
                    break;
                case Dialog.Code:
                    DialogArrived?.Invoke(Dialog.Parse(packet.Payload));
                    break;
                case PetWindow.Code:
                    PetWindowArrived?.Invoke(PetWindow.Parse(packet.Payload));
                    break;
                case KeepHookpoints.Code:
                    KeepHookpointsArrived?.Invoke(KeepHookpoints.Parse(packet.Payload));
                    break;
                case HookpointStore.Code:
                    HookpointStoreArrived?.Invoke(HookpointStore.Parse(packet.Payload));
                    break;
                case SiegeWindow.Code:
                    SiegeWindowArrived?.Invoke(SiegeWindow.Parse(packet.Payload));
                    break;
                case SiegeAnimation.Code:
                    SiegeAnimationArrived?.Invoke(SiegeAnimation.Parse(packet.Payload));
                    break;
                case TradeWindow.Code:
                    TradeWindowArrived?.Invoke(TradeWindow.Parse(packet.Payload));
                    break;
                case QuestEntry.Code:
                    QuestEntryArrived?.Invoke(QuestEntry.Parse(packet.Payload));
                    break;
                case PingRequest.ReplyCode:
                    PingReplied?.Invoke(PingRequest.ParseReply(packet.Payload));
                    break;
                case QuitReply.Code:
                    QuitArrived?.Invoke(packet);
                    break;
                default:
                    _unhandled[packet.Code] = _unhandled.GetValueOrDefault(packet.Code) + 1;
                    break;
            }
        }
        catch (InvalidDataException e)
        {
            BadPacket(packet.Code, packet.Payload.Length, e.Message);
        }
    }
}
