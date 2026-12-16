// SPDX-License-Identifier: GPL-3.0-or-later
//
// Incoming server→client packets that describe the OTHER entities in the world: NPCs, mobs,
// other players and world objects appearing, moving and leaving. These are what makes the world
// alive (roadmap M5). Layouts ported (field order only, not code) from OpenDAoC-Core @ master,
// GPL-3.0 — GameServer/packets/Server/PacketLib168.cs (SendObjectUpdate 0xA1, SendObjectRemove
// 0xA2, SendObjectDelete 0xE1), PacketLib171.cs (SendObjectCreate 0xD9), PacketLib1124.cs
// (SendNPCCreate 0xDA, SendPlayerCreate/PlayerCreate172 0x4B). Verified byte-for-byte for 0xA1
// against the RustDAoC 1.127e capture (tests/DaocProtocol.Tests/Fixtures).
//
// Endianness, as the server's PacketOut writes it: WriteShort/WriteInt are big-endian;
// WriteFloatLowEndian is little-endian. So the create packets carry X/Y as BIG-endian u32
// integers, while only the player-position packets (0x20, 0xA9) and 0x4B use little-endian
// float32. Do not conflate them.

using DaocProtocol.Net;

namespace DaocProtocol.Packets;

/// <summary>
/// 0xA1 ObjectUpdate: the high-frequency position+movement update for one in-view entity (NPC,
/// mob or player), the bulk of in-world traffic (1143 of 1886 S→C packets in the 1.127e capture).
/// Written by PacketLib168.SendObjectUpdate and never overridden through 1.130, so a 1.127 client
/// receives this 1.68-era 24-byte layout. All shorts are big-endian.
/// </summary>
/// <remarks>
/// Coordinates are ZONE-LOCAL 16-bit offsets (obj.X − zone.XOffset), NOT the region-global floats
/// of 0x20/0xA9. Add the zone's offsets to recover region-global; the zone is identified by
/// <see cref="ZoneSkinId"/> (its low 8 bits here, 9th bit smuggled into <see cref="Flags"/>).
/// </remarks>
/// <param name="Speed">Packed: bits 0–10 the speed in units/s, 0x800 moving backwards; bit 15 the Z speed's sign and
/// bits 12–14 its high bits (see <see cref="ZSpeed"/>). 0 when stationary.</param>
/// <param name="Heading">Low 12 bits = heading 0–4095; top nibble carries Z-speed bits when moving.</param>
/// <param name="XOffsetInZone">Zone-local X.</param>
/// <param name="YOffsetInZone">Zone-local Y.</param>
/// <param name="Z">Absolute Z (a real height, not an offset).</param>
/// <param name="ObjectId">The in-view entity's object id.</param>
/// <param name="TargetId">The object the NPC faces and follows (the client turns it toward that object every frame and walks
/// it there while it has speed); OpenDAoC sends its attack target when close and standing, 0xFFFF (no object) when an
/// attacker moves, 0 otherwise.</param>
/// <param name="HealthPercent">0 for non-living objects.</param>
/// <param name="Flags">bits 6–7 realm; 0x01 can't-target, 0x02 hide-name, 0x10 underwater, 0x20 flying.</param>
/// <param name="ZoneSkinId">Low 8 bits of the zone's skin id (9th bit is in <see cref="Flags"/>).</param>
public sealed record ObjectUpdate(
    ushort Speed, ushort Heading, ushort XOffsetInZone, ushort YOffsetInZone, ushort Z,
    ushort ObjectId, ushort TargetId, byte HealthPercent, byte Flags, byte ZoneSkinId)
{
    public const byte Code = 0xA1;

    /// <summary>Heading with the Z-speed bits masked off: 0–4095.</summary>
    public ushort HeadingOnly => (ushort)(Heading & 0x0FFF);

    /// <summary>Realm from the flag byte: 0 none, 1 Albion, 2 Midgard, 3 Hibernia.</summary>
    public int Realm => (Flags >> 6) & 0x3;

    /// <summary>Where the NPC is walking to, zone-local in <see cref="DestinationZoneSkin"/> (word 3, 5, 7). The client
    /// walks it there between updates and stops it on arrival.</summary>
    public ushort DestinationX { get; init; }
    public ushort DestinationY { get; init; }
    public ushort DestinationZ { get; init; }

    /// <summary>Low 8 bits of the destination's zone skin (byte 23; its 9th bit is flag 0x08).</summary>
    public byte DestinationZoneSkinId { get; init; }

    /// <summary>A destination is sent: neither its x nor its y is 0 (the client's own test).</summary>
    public bool HasDestination => DestinationX != 0 && DestinationY != 0;

    /// <summary>The zone skin in full: byte 22 plus 256 when flag 0x04 is set.</summary>
    public int ZoneSkin => ZoneSkinId | ((Flags & 0x04) << 6);

    /// <summary>The destination's zone skin in full: byte 23 plus 256 when flag 0x08 is set.</summary>
    public int DestinationZoneSkin => DestinationZoneSkinId | ((Flags & 0x08) << 5);

    /// <summary>Speed in units per second along the heading, negative when moving backwards (bit 0x800).</summary>
    public int UnitsPerSecond => (Speed & 0x800) != 0 ? -(Speed & 0x7FF) : Speed & 0x7FF;

    /// <summary>Vertical speed in units per second: 7 bits (speed bits 12–14 above heading bits 12–15) × 4, negative when
    /// speed bit 15 is set.</summary>
    public int ZSpeed => ((((Speed >> 12) & 0x7) << 4) | (Heading >> 12)) * 4 * ((Speed & 0x8000) != 0 ? -1 : 1);

    /// <summary>Flag 0x10: under water. Flag 0x20: flying. Either way the client leaves its height alone.</summary>
    public bool Underwater => (Flags & 0x10) != 0;
    public bool Flying => (Flags & 0x20) != 0;

    /// <summary>Flag 0x04: the zone number is 256 + the zone byte (daoc-re's delve-and-movement note; 0x04 is the torch only
    /// in 0xDA).</summary>
    public bool HighZone => (Flags & 0x04) != 0;

    public static ObjectUpdate Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort speed = r.U16BE();
        ushort heading = r.U16BE();
        ushort xOffset = r.U16BE();
        ushort destX = r.U16BE();
        ushort yOffset = r.U16BE();
        ushort destY = r.U16BE();
        ushort z = r.U16BE();
        ushort destZ = r.U16BE();
        ushort objectId = r.U16BE();
        ushort targetId = r.U16BE();
        byte health = r.U8();
        byte flags = r.U8();
        byte zoneSkin = r.U8();
        byte destZone = r.U8();
        return new ObjectUpdate(speed, heading, xOffset, yOffset, z, objectId, targetId, health, flags, zoneSkin)
        {
            DestinationX = destX, DestinationY = destY, DestinationZ = destZ, DestinationZoneSkinId = destZone,
        };
    }
}

/// <summary>
/// 0xDA NPCCreate (PacketLib1124.SendNPCCreate): an NPC/mob enters view. Variable length; we read
/// through the trailing strings. X/Y are region-global BIG-endian u32 integers.
/// </summary>
/// <param name="Model">The model field as sent: the model id (monsters.csv row) in the low 14 bits, and
/// <see cref="Swimming"/> in bit 15.</param>
public sealed record NpcCreate(
    ushort ObjectId, ushort Speed, ushort Heading, ushort Z, uint X, uint Y,
    ushort Model, byte Size, byte Level, byte Flags, string Name, string GuildName)
{
    public const byte Code = 0xDA;

    /// <summary>The model id: the field's low 14 bits, as the retail client reads it (open question W39).</summary>
    public ushort ModelId => (ushort)(Model & 0x3FFF);

    /// <summary>Bit 15: the NPC is created swimming (retail: swim animations, height from the water
    /// surface; the same state a player's 0xA9 flag 0x04 sets). OpenDAoC stores it on its water and swamp
    /// creatures (1,178 of 97,737 spawns: river sprite 32904 = 136, frogs, eels, crabs).</summary>
    public bool Swimming => (Model & 0x8000) != 0;

    public ushort HeadingOnly => (ushort)(Heading & 0x0FFF);

    /// <summary>Flags 0x20: the NPC flies (PacketLib1124.SendNPCCreate: GameNPC.eFlags.FLYING), so its height is its own,
    /// not the ground's.</summary>
    public bool Flying => (Flags & 0x20) != 0;

    /// <summary>Flags 0x10: a peaceful NPC, one that can't be attacked (PacketLib1124.SendNPCCreate: GameNPC.eFlags.PEACE).</summary>
    public bool Peaceful => (Flags & 0x10) != 0;

    /// <summary>The second flags byte (PacketLib1124.SendNPCCreate): 0x01 can't be targeted, 0x02 name
    /// hidden, 0x04 stealthed, 0x08/0x10 quest available/finishable, 0x80 a pet.</summary>
    public byte Flags2 { get; init; }

    /// <summary>
    /// The NPC can't be targeted: an effect or marker rather than a creature (e.g. OpenDAoC's teleporter
    /// indicator, model 1923, whose figure is the client's "Corpse Light Node"). A GM account gets no bit
    /// for it: the server appends "-DOR" to the name instead (and "-NON" for a hidden name).
    /// </summary>
    public bool Untargetable => (Flags2 & 0x01) != 0 || Name.Contains("-DOR", StringComparison.Ordinal);

    /// <summary>The third flags byte: quest states (0x01 lesson, 0x02 lore, 0x20 pending).</summary>
    public byte Flags3 { get; init; }

    /// <summary>The glyph over the NPC's head (PacketLib1124.SendNPCCreate): flags2 0x08 available, 0x10 finish;
    /// flags3 0x01 lesson, 0x02 lore, 0x20 pending.</summary>
    public QuestIndicator Quest =>
        (Flags2 & 0x08) != 0 ? QuestIndicator.Available
        : (Flags2 & 0x10) != 0 ? QuestIndicator.Finish
        : (Flags3 & 0x01) != 0 ? QuestIndicator.Lesson
        : (Flags3 & 0x02) != 0 ? QuestIndicator.Lore
        : (Flags3 & 0x20) != 0 ? QuestIndicator.Pending
        : QuestIndicator.None;

    public static NpcCreate Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort objectId = r.U16BE();
        ushort speed = r.U16BE();
        ushort heading = r.U16BE();
        ushort z = r.U16BE();
        uint x = r.U32BE();
        uint y = r.U32BE();
        r.Skip(2);              // speedZ (Velocity.Z)
        ushort model = r.U16BE();
        byte size = r.U8();
        byte level = r.U8();
        byte flags = r.U8();
        r.Skip(1);              // maxStickDistance (hardcoded 0x20)
        byte flags2 = r.U8();
        byte flags3 = r.U8();
        r.Skip(2);              // unknown ("new in 1.71")
        string name = r.StringU8();
        string guild = r.StringU8();
        return new NpcCreate(objectId, speed, heading, z, x, y, model, size, level, flags, name, guild) { Flags2 = flags2, Flags3 = flags3 };
    }
}

/// <summary>
/// 0x4B PlayerCreate (PacketLib1124, PlayerCreate172): another player enters view. X/Y/Z are
/// region-global LITTLE-endian float32 (like 0x20/0xA9). We read the fixed head, the appearance and
/// the name; the guild, title strings and horse block are skipped.
/// </summary>
public sealed record PlayerCreate(
    float X, float Y, float Z, ushort SessionId, ushort ObjectId, ushort Heading,
    ushort Model, byte Level, byte Flags, string Name)
{
    /// <summary>The player's face and hair (Catacombs appearance).</summary>
    public CharacterLook Look { get; init; }

    public const byte Code = 0x4B;

    public ushort HeadingOnly => (ushort)(Heading & 0x0FFF);

    /// <summary>The strings after the name (PacketLib1124.SendPlayerCreate): guild, last name, prefix (a realm
    /// rank title such as "Sir"), and title (1.74+). Empty when not sent.</summary>
    public string GuildName { get; init; } = "";
    public string LastName { get; init; } = "";
    public string Prefix { get; init; } = "";
    public string Title { get; init; } = "";

    public static PlayerCreate Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        float x = r.F32LE(), y = r.F32LE(), z = r.F32LE();
        ushort sessionId = r.U16BE();
        ushort objectId = r.U16BE();
        ushort heading = r.U16BE();
        ushort model = r.U16BE();
        byte level = r.U8();
        byte flags = r.U8();
        // Appearance, in this packet's order: eye size, lip size, mood, eye colour, hair colour, face, hair style.
        byte eyeSize = r.U8(), lipSize = r.U8(), mood = r.U8(), eyeColor = r.U8(), hairColor = r.U8();
        byte faceType = r.U8(), hairStyle = r.U8();
        r.Skip(3);              // "new in 1.74" + 2 unknown
        string name = r.StringU8();
        // Older writers stop after the name; read what is there.
        string Next(ref PayloadReader reader) => reader.Remaining > 0 ? reader.StringU8() : "";
        string guild = Next(ref r), lastName = Next(ref r), prefix = Next(ref r), title = Next(ref r);
        return new PlayerCreate(x, y, z, sessionId, objectId, heading, model, level, flags, name)
        {
            Look = new CharacterLook(eyeSize, lipSize, eyeColor, hairColor, faceType, hairStyle, mood),
            GuildName = guild, LastName = lastName, Prefix = prefix, Title = title,
        };
    }
}

/// <summary>
/// 0xD9 ObjectCreate (PacketLib171.SendObjectCreate): a ground object (an item lying on the ground, a banner, a cart, a
/// door that isn't part of a zone model) enters view: u16 BE oid, u16 BE emblem (a GameStaticItem's), u16 BE heading, u16
/// BE z, u32 BE x, y, u16 BE model (an objects.csv row), u16 BE flags, u32 (OpenDAoC 0, "new in 1.71"), pascal name, then
/// a byte, and when it isn't 0 a u32 BE id (OpenDAoC: 4 and the door id, for a door). OpenDAoC's flags: realm × 0x10,
/// 0x01 underwater, 0x04 an item the player may pick up (a GameStaticItemTimed it owns: a mob's drop), 0x08 a keep banner.
/// </summary>
public sealed record ObjectCreate(
    ushort ObjectId, ushort Heading, ushort Z, uint X, uint Y, ushort Model, string Name)
{
    public const byte Code = 0xD9;

    public ushort Emblem { get; init; }

    /// <summary>The flags as written (OpenDAoC: a u16). The retail client reads only the low byte, <see cref="FlagsByte"/>.</summary>
    public ushort Flags { get; init; }

    /// <summary>Bytes 20–23 (OpenDAoC 0); the retail client reads only byte 20's 0x02 (the emblem's 0x10000).</summary>
    public uint Unknown { get; init; }

    /// <summary>The flags byte as retail reads it (daoc-re RE/99): 0x01 floating, 0x02 vehicle, 0x04 lootable, 0x08 (a keep
    /// banner; not loot), 0x10 / 0x20 / both realm 1 / 2 / 3, 0x40 attached to a figure, 0x80 raised 1000 units.</summary>
    public byte FlagsByte => (byte)Flags;

    public bool Lootable => (FlagsByte & 0x04) != 0;

    public int Realm => (FlagsByte >> 4) & 0x3;

    /// <summary>The id after the name (a door's), when its flag byte isn't 0.</summary>
    public uint? ExtraId { get; init; }

    public static ObjectCreate Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort objectId = r.U16BE();
        ushort emblem = r.U16BE();
        ushort heading = r.U16BE();
        ushort z = r.U16BE();
        uint x = r.U32BE();
        uint y = r.U32BE();
        ushort model = r.U16BE();
        ushort flags = r.U16BE();
        uint unknown = r.U32BE();   // present on 171+
        string name = r.StringU8();
        uint? extra = r.Remaining > 0 && r.U8() != 0 && r.Remaining >= 4 ? r.U32BE() : null;
        return new ObjectCreate(objectId, heading, z, x, y, model, name)
        {
            Emblem = emblem, Flags = flags, Unknown = unknown, ExtraId = extra,
        };
    }

    public byte[] ToBytes()
    {
        var w = new PayloadWriter().U16BE(ObjectId).U16BE(Emblem).U16BE(Heading).U16BE(Z).U32BE(X).U32BE(Y).U16BE(Model)
            .U16BE(Flags).U32BE(Unknown).StringU8(Name);
        if (ExtraId is uint id)
            w.U8(4).U32BE(id);
        else
            w.U8(0);
        return w.ToArray();
    }
}

/// <summary>
/// 0xA2 RemoveObject (PacketLib168.SendObjectRemove): an entity leaves view. 4-byte payload.
/// </summary>
/// <param name="ObjectType">OpenDAoC writes 2 for a player, 1 for a living NPC, 0 for a dead NPC or an object. The retail
/// client reads 0 as "remove with the death effect" (a near NPC stays as a corpse), 1 as "remove a non-player now",
/// 2 as "remove a player now" (docs/protocol.md "Where OpenDAoC and the retail client disagree").</param>
public sealed record RemoveObject(ushort ObjectId, ushort ObjectType)
{
    public const byte Code = 0xA2;
    public const ushort WithDeathEffect = 0, NonPlayer = 1, Player = 2;

    public static RemoveObject Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new RemoveObject(r.U16BE(), r.U16BE());
    }
}

/// <summary>
/// 0xE1 ObjectDelete (PacketLib168.SendObjectDelete): an entity is destroyed. 4-byte payload; the
/// second short is a constant 1.
/// </summary>
public sealed record ObjectDelete(ushort ObjectId)
{
    public const byte Code = 0xE1;

    public static ObjectDelete Parse(ReadOnlySpan<byte> payload) =>
        new(new PayloadReader(payload).U16BE());
}

/// <summary>
/// S→C 0xA9 PlayerPosition (1.127 layout, OpenDAoC PlayerPositionUpdateHandler.CreateOutPak1127): another
/// player's position, relayed from its own 0xA9. Sent "by UDP", which OpenDAoC delivers over TCP while the
/// client hasn't confirmed UDP (our 0xBF says it hasn't). 40 bytes; X/Y/Z region-global little-endian
/// float32 like our own 0xA9, shorts big-endian.
/// </summary>
/// <param name="Health">Health byte: the low 7 bits are the percent, bit 0x80 attack mode (weapons drawn).</param>
public sealed record PlayerPosition(float X, float Y, float Z, float Speed, float FallSpeed, ushort SessionId,
    ushort ObjectId, ushort ZoneId, byte StateFlags, ushort Heading, byte ActionFlags, byte Health)
{
    public const byte Code = 0xA9;

    public ushort HeadingOnly => (ushort)(Heading & 0x0FFF);
    public bool InCombat => (Health & 0x80) != 0;
    public byte HealthPercent => (byte)(Health & 0x7F);

    /// <summary>Strafing sideways: state flag 0x40 left, 0x80 right (0x20 full speed).</summary>
    public int Strafe => (StateFlags & 0x40) != 0 ? -1 : (StateFlags & 0x80) != 0 ? 1 : 0;

    /// <summary>Action flag 0x40: the player was moved (teleported), so the client snaps it rather than keeping its own x/y.</summary>
    public bool Teleported => (ActionFlags & 0x40) != 0;

    /// <summary>What the player is doing: bits 2-4 of the state byte (0x04 swim, 0x08 jump, 0x10 sit and their pairs).</summary>
    public PlayerPosture Posture => (PlayerPosture)((StateFlags >> 2) & 7);

    public static PlayerPosition Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        float x = r.F32LE(), y = r.F32LE(), z = r.F32LE(), speed = r.F32LE(), fall = r.F32LE();
        ushort session = r.U16BE(), objectId = r.U16BE(), zone = r.U16BE();
        byte state = r.U8();
        r.Skip(1);
        r.Skip(2);                 // steed seat
        ushort heading = r.U16BE();
        byte action = r.U8();
        r.Skip(2);                 // roleplay flag, 0
        byte health = r.U8();
        return new PlayerPosition(x, y, z, speed, fall, session, objectId, zone, state, heading, action, health);
    }
}

/// <summary>
/// S→C 0xBA PlayerHeading (1.127 layout, OpenDAoC PlayerHeadingUpdateHandler.CreateOutPak1127): another
/// player turned, or its state changed while standing. Keyed by session id, not object id (the player's
/// 0x4B carries both). Also delivered over TCP without UDP.
/// </summary>
/// <param name="StateFlags">0xA9's state byte shifted right by 2 (no strafe bits): the posture is its low 3 bits.</param>
/// <param name="Health">As in <see cref="PlayerPosition"/>: bit 0x80 attack mode.</param>
public sealed record PlayerHeading(ushort SessionId, ushort Heading, byte ActionFlags, byte StateFlags, byte Health)
{
    public const byte Code = 0xBA;

    public ushort HeadingOnly => (ushort)(Heading & 0x0FFF);
    public bool InCombat => (Health & 0x80) != 0;
    public PlayerPosture Posture => (PlayerPosture)(StateFlags & 7);

    public static PlayerHeading Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort session = r.U16BE();
        r.Skip(2);                 // current target (0 from OpenDAoC)
        ushort heading = r.U16BE();
        r.Skip(1);                 // steed seat
        byte action = r.U8();
        r.Skip(1);
        byte state = r.U8();
        byte health = r.U8();
        return new PlayerHeading(session, heading, action, state, health);
    }
}

/// <summary>A quest giver's glyph state; the values are OpenDAoC's eQuestIndicator, which 0x4C sends as is.</summary>
public enum QuestIndicator : byte
{
    None = 0x00,
    /// <summary>A quest to take (retail: a gold knot).</summary>
    Available = 0x01,
    /// <summary>A quest to hand in (a cyan knot).</summary>
    Finish = 0x02,
    Lesson = 0x04,
    Lore = 0x08,
    /// <summary>Taken, not finished yet (a grey knot).</summary>
    Pending = 0x10,
}

/// <summary>
/// 0x4C (server → client): a visual effect on an object. Object id u16 BE, kind u8, then the kind's data.
/// Kind 7 (PacketLib173.SendNPCsQuestEffect) changes an NPC's quest glyph: indicator u8, then u32 0. The
/// recorded session has only kinds 5 and 9.
/// </summary>
public sealed record VisualEffect(ushort ObjectId, byte Kind, byte[] Data)
{
    public const byte Code = 0x4C;
    public const byte QuestKind = 0x07;

    /// <summary>The new glyph when this is a quest effect, else null.</summary>
    public QuestIndicator? Quest => Kind == QuestKind && Data.Length > 0 ? (QuestIndicator)Data[0] : null;

    public static VisualEffect Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort id = r.U16BE();
        byte kind = r.U8();
        return new VisualEffect(id, kind, payload[3..].ToArray());
    }
}

/// <summary>
/// A player's posture, bits 2-4 of 0xA9's state byte (0xBA: bits 0-2). The three flags swim (0x04), jump (0x08) and
/// sit (0x10) combine: swim + jump is flying, sit + swim dead, sit + jump riding, all three climbing (OpenDAoC StateFlags).
/// </summary>
public enum PlayerPosture : byte { Normal, Swim, Jump, Fly, Sit, Dead, Ride, Climb }

/// <summary>
/// 0xDB ModelChange (PacketLib168.SendModelAndSizeChange): an entity's model and size change in place (an illusion, a
/// shapechange, a kicked player's ghost). 8 bytes: object id and model (u16 BE), then the size as a u32 little-endian,
/// of which the client reads byte 4 as the size and bit 0 of byte 5 as an NPC's torch, written every time (daoc-re
/// RE/86; OpenDAoC always writes 0 there). OpenDAoC sends size 0 for players.
/// </summary>
public sealed record ModelChange(ushort ObjectId, ushort Model, byte Size, bool Torch)
{
    public const byte Code = 0xDB;

    public static ModelChange Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort id = r.U16BE(), model = r.U16BE();
        byte size = r.U8();
        bool torch = r.Remaining > 0 && (r.U8() & 0x01) != 0;
        return new ModelChange(id, model, size, torch);
    }
}

/// <summary>
/// 0xEE ObjectDataUpdate (PacketLib171.SendLivingDataUpdate): an entity's level, and its guild and name, change in place.
/// Object id (u16 BE), a zero byte, the level, then either 0xFF (no strings: an NPC's level only) or two strings with a
/// u8 length: the guild, then the last name for a player or the name for an NPC. The client ignores its own id
/// (daoc-re RE/86).
/// </summary>
public sealed record LivingDataUpdate(ushort ObjectId, byte Level, string? Guild, string? Name)
{
    public const byte Code = 0xEE;

    public static LivingDataUpdate Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort id = r.U16BE();
        r.Skip(1);
        byte level = r.U8();
        if (r.Remaining == 0 || payload[r.Position] == 0xFF)
            return new LivingDataUpdate(id, level, null, null);
        string guild = r.StringU8();
        string name = r.Remaining > 0 ? r.StringU8() : "";
        return new LivingDataUpdate(id, level, guild, name);
    }
}

/// <summary>
/// 0xF9 EmoteAnimation (PacketLib168.SendEmoteAnimation): an object plays an emote. Object id (u16 BE), the emote
/// (emotes.csv row; 200/201 a siege weapon's load and fire), a zero byte. The chat line comes separately.
/// </summary>
/// <summary>
/// 0xF6 ChangeTarget: the server sets the player's target (/assist, /target). Retail reads u16 object id, u8 mode:
/// 0 set (id 0 clears), 1 the secondary object, 2 clear, 3 set only with no target, 4 clear and stop following.
/// OpenDAoC (SendChangeTarget) writes the id and a zero u16, so its mode is always 0.
/// </summary>
public sealed record ChangeTarget(ushort ObjectId, byte Mode)
{
    public const byte Code = 0xF6;

    public const byte Set = 0, Secondary = 1, Clear = 2, SetIfNone = 3, ClearAndStopFollowing = 4;

    public static ChangeTarget Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort id = r.U16BE();
        return new ChangeTarget(id, payload.Length > 2 ? r.U8() : Set);
    }
}

public sealed record EmoteAnimation(ushort ObjectId, byte Emote)
{
    public const byte Code = 0xF9;

    public static EmoteAnimation Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new EmoteAnimation(r.U16BE(), r.U8());
    }
}

/// <summary>
/// 0x4E ControlledHorse (PacketLib180.SendControlledHorse): a player mounts or leaves their own horse, sent to them and to
/// everyone in range. Player object id (u16 BE), horse id (horsemap.csv; 0 = not mounted), barding (bit 0x80: the next
/// field is a guild emblem), barding colour or emblem (u16 BE), saddle, saddle colour (daoc-re RE/80). The world-init
/// burst ends with one too (ClientSession consumes that one).
/// </summary>
public sealed record ControlledHorse(ushort PlayerId, byte HorseId, byte Barding, ushort BardingColour, byte Saddle, byte SaddleColour)
{
    public const byte Code = 0x4E;

    public bool Mounted => HorseId != 0;

    public static ControlledHorse Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ushort id = r.U16BE();
        byte horse = r.Remaining > 0 ? r.U8() : (byte)0;
        if (horse == 0 || r.Remaining < 5)
            return new ControlledHorse(id, horse, 0, 0, 0, 0);
        return new ControlledHorse(id, horse, r.U8(), r.U16BE(), r.U8(), r.U8());
    }
}

/// <summary>
/// 0xC8 Riding (PacketLib168.SendRiding): a rider gets on or off a steed the server placed (a horse NPC, a gryphon, a boat
/// or siege seat). Rider id, steed id (u16 BE), 1 mount / 0 dismount, the seat, 2 unused bytes. The client acts only when
/// it knows both (daoc-re RE/80).
/// </summary>
public sealed record Riding(ushort RiderId, ushort SteedId, bool Mount, byte Seat)
{
    public const byte Code = 0xC8;

    public static Riding Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new Riding(r.U16BE(), r.U16BE(), r.U8() != 0, r.U8());
    }
}

/// <summary>
/// C→S 0xC8 PlayerDismountRequest: 8 bytes, all zero except byte 6 = 1 when the client itself takes you off a vehicle
/// (daoc-re RE/80). Retail sends it for /dismount (a client command, not chat) and from its movement tick when you move
/// while a steed carries you ("You try to dismount."). OpenDAoC reads nothing: it dismounts whatever steed you ride, or
/// says "You are not riding any steed!".
/// </summary>
public static class DismountRequest
{
    public const byte Code = 0xC8;

    public static byte[] Payload(bool forced = false) => [0, 0, 0, 0, 0, 0, (byte)(forced ? 1 : 0), 0];
}

/// <summary>
/// 0x8D PlayerModelTypeChange (PacketLib168.SendPlayerModelTypeChange): u16 BE object id, u8 type, u8 (8 with type 3, else
/// 0). OpenDAoC sends 3 when a player stealths and 2 when the stealth ends (StealthECSEffect), 1 / 0 for wireframe on / off
/// (GamePlayer.IsWireframe), to everyone in range; the retail client applies it only to its own character (daoc-re RE/86).
/// </summary>
public sealed record ModelTypeChange(ushort ObjectId, byte Type)
{
    public const byte Code = 0x8D;
    public const byte Normal = 0, Wireframe = 1, Unstealthed = 2, Stealthed = 3;

    public static ModelTypeChange Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new ModelTypeChange(r.U16BE(), r.U8());
    }
}
