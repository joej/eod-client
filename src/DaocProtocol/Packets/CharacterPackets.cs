// SPDX-License-Identifier: GPL-3.0-or-later
//
// Client 1.127 character-screen exchange. Layouts follow OpenDAoC-Core 2026.09.36 (f0aaa1e):
// CharacterSelectRequestHandler, CharacterOverviewRequestHandler._HandlePacket1124,
// PacketLib168.SendSessionID, PacketLib1125.SendRealm, PacketLib1126.SendCharacterOverview.
// Checked against a recorded 1.127e session in the tests.

using DaocProtocol.Net;

namespace DaocProtocol.Packets;

public enum Realm : byte
{
    None = 0,
    Albion = 1,
    Midgard = 2,
    Hibernia = 3,
}

/// <summary>
/// 0x10. On 1.127 the client sends a single zero byte. OpenDAoC ignores the payload and answers
/// with 0x2A LoginGranted and 0x28 SessionId.
/// </summary>
public static class CharacterSelectRequest
{
    public const byte Code = 0x10;

    public static byte[] Payload() => [0];
}

/// <summary>
/// 0xFC (client → server). <see cref="Realm.None"/> asks which realm the account belongs to
/// (answered with 0xFE); a realm asks for that realm's characters (answered with 0xFC).
/// </summary>
public static class CharacterOverviewRequest
{
    public const byte Code = 0xFC;

    public static byte[] Payload(Realm realm) => [(byte)realm];
}

/// <summary>0x28: the session id, to be sent in every following client packet header.</summary>
public static class SessionId
{
    public const byte Code = 0x28;

    /// <summary>Little-endian, unlike the client header field it goes into.</summary>
    public static ushort Parse(ReadOnlySpan<byte> payload) => new PayloadReader(payload).U16LE();
}

/// <summary>0xFE: the account's realm (<see cref="Realm.None"/>: not chosen yet, or characters allowed in all realms), then 12 zero bytes.</summary>
public static class RealmReply
{
    public const byte Code = 0xFE;

    public static Realm Parse(ReadOnlySpan<byte> payload) => (Realm)new PayloadReader(payload).U8();
}

/// <summary>One character on the character screen.</summary>
/// <param name="Slot">0–9 within the realm's page.</param>
public sealed record CharacterSummary(
    int Slot, byte Level, string Name, string Location, string ClassName, string RaceName,
    ushort Model, byte Region, byte ClassId, Realm Realm, byte Race, bool Female)
{
    /// <summary>The character's face and hair (Catacombs appearance).</summary>
    public CharacterLook Look { get; init; }
    /// <summary>1 = generated, 2 = finished by the player, 3 = the player may customise it.</summary>
    public byte CustomisationStep { get; init; }
    /// <summary>The armour worn (helm, gloves, boots, torso, cloak, legs, arms; the server sends the
    /// character's own gear only here, never in 0x15), with the gloves', boots' and torso's extensions.</summary>
    public IReadOnlyList<WornItem> Worn { get; init; } = [];
    /// <summary>The cloak's hood is up.</summary>
    public bool HoodUp { get; init; }
    /// <summary>The weapon slots in use, encoded as 0x15's byte (<see cref="WornSlot.Active"/>).</summary>
    public byte ActiveWeapons { get; init; } = 0xFF;
}

/// <summary>0xFC (server → client): the characters on one realm's page, 1.126+ layout.</summary>
/// <param name="Flags">Bit 0: characters may be created in all realms (realm switcher shown).</param>
public sealed record CharacterOverview(uint Flags, IReadOnlyList<CharacterSummary> Characters)
{
    public const byte Code = 0xFC;
    public const int SlotsPerRealm = 10;

    /// <summary>Parses the whole payload; throws <see cref="InvalidDataException"/> if it is short or has bytes left over.</summary>
    public static CharacterOverview Parse(ReadOnlySpan<byte> payload)
    {
        var reader = new PayloadReader(payload);
        uint flags = reader.U32LE();
        reader.Skip(12);

        var characters = new List<CharacterSummary>();
        // An account without characters gets the 16-byte header only. Otherwise all ten slots
        // follow, so a payload that runs out early is truncated, not short of characters.
        if (reader.Remaining == 0)
            return new CharacterOverview(flags, characters);

        for (int slot = 0; slot < SlotsPerRealm; slot++)
        {
            byte level = reader.U8();
            if (level == 0)
                continue; // empty slot
            characters.Add(ReadCharacter(ref reader, slot, level));
        }

        if (reader.Remaining != 0)
            throw new InvalidDataException($"{reader.Remaining} unexpected bytes after the character slots.");

        return new CharacterOverview(flags, characters);
    }

    private static CharacterSummary ReadCharacter(ref PayloadReader reader, int slot, byte level)
    {
        string name = reader.StringIntLE();
        reader.Skip(4 + 1);  // u32 0x18, u8 1
        // Appearance (PacketLib1126): eye size, lip size, eye colour, hair colour, face, hair style, then
        // boots/gloves extensions, torso extension and hood, customisation step, mood.
        byte eyeSize = reader.U8(), lipSize = reader.U8(), eyeColor = reader.U8(), hairColor = reader.U8();
        byte faceType = reader.U8(), hairStyle = reader.U8();
        byte bootsGloves = reader.U8(), torsoHood = reader.U8();
        byte step = reader.U8(), mood = reader.U8();
        reader.Skip(13);     // zero fill
        string location = reader.StringIntLE();
        string className = reader.StringIntLE();
        string raceName = reader.StringIntLE();
        ushort model = reader.U16LE();
        byte region = reader.U8();
        reader.Skip(1);      // expansion zone flag
        // Armour models then colours, u16 LE each: helm, gloves, boots, (right-hand colour / left-hand
        // colour), torso, cloak, legs, arms.
        var models = new ushort[8];
        for (int i = 0; i < 8; i++) models[i] = reader.U16LE();
        var colours = new ushort[8];
        for (int i = 0; i < 8; i++) colours[i] = reader.U16LE();
        var worn = new List<WornItem>();
        void Wear(byte slot, int i, int extension)
        {
            if (models[i] != 0) worn.Add(new WornItem(slot, models[i], (byte)extension, colours[i]));
        }
        Wear(WornSlot.Helm, 0, 0);
        Wear(WornSlot.Hands, 1, bootsGloves & 0x0F);
        Wear(WornSlot.Feet, 2, bootsGloves >> 4);
        Wear(WornSlot.Torso, 4, torsoHood >> 4);
        Wear(WornSlot.Cloak, 5, 0);
        Wear(WornSlot.Legs, 6, 0);
        Wear(WornSlot.Arms, 7, 0);
        // Weapon models, u16 LE: right hand, left hand, two-hand, ranged. Their colours: the right hand's
        // sits in the armour models' fourth place, the left hand's in the colours' fourth.
        for (int i = 0; i < 4; i++)
        {
            ushort weapon = reader.U16LE();
            ushort colour = i == 0 ? models[3] : i == 1 ? colours[3] : (ushort)0;
            if (weapon != 0) worn.Add(new WornItem((byte)(WornSlot.RightHand + i), weapon, 0, colour));
        }
        reader.Skip(8);      // stats: str dex con qui int pie emp cha
        byte classId = reader.U8();
        var realm = (Realm)reader.U8();
        // ((race & 0x10) << 2) + (race & 0x0F), gender in bit 7
        byte raceGender = reader.U8();
        byte race = (byte)((raceGender & 0x0F) | ((raceGender & 0x40) >> 2));
        bool female = (raceGender & 0x80) != 0;
        // Active weapon slots: right then left, 0/1 (that hand), 2 two-hand, 3 ranged, 0xFF none.
        byte activeRight = reader.U8(), activeLeft = reader.U8();
        byte activeWeapons = (byte)(((activeLeft > 3 ? 0xF : activeLeft) << 4) | (activeRight > 3 ? 0xF : activeRight));
        reader.Skip(3);      // SI flag, constitution, unknown
        return new CharacterSummary(slot, level, name, location, className, raceName, model, region, classId, realm, race, female)
        {
            Look = new CharacterLook(eyeSize, lipSize, eyeColor, hairColor, faceType, hairStyle, mood),
            CustomisationStep = step,
            Worn = worn,
            HoodUp = (torsoHood & 0x01) != 0,
            ActiveWeapons = activeWeapons,
        };
    }
}

/// <summary>Starting stats in the order the create packet carries them.</summary>
public readonly record struct CharacterStats(
    byte Strength, byte Dexterity, byte Constitution, byte Quickness,
    byte Intelligence, byte Piety, byte Empathy, byte Charisma);

/// <summary>A character to create. The server checks class, race, gender and stats and silently ignores an invalid request.</summary>
/// <param name="Slot">0–9 within the realm's page.</param>
/// <param name="ClassId">eCharacterClass, e.g. 2 = Armsman.</param>
/// <param name="Race">eRace, e.g. 1 = Briton.</param>
/// <param name="Model">eLivingModel for the race and gender, e.g. 32 = Briton male.</param>
/// <param name="Stats">Race base stats plus 30 bonus points (CharacterStatValidator: each point
/// above base costs 1, above +10 costs 2, above +15 costs 3).</param>
public sealed record NewCharacter(
    string Name, Realm Realm, int Slot, byte ClassId, byte Race, bool Female, ushort Model, CharacterStats Stats)
{
    /// <summary>The appearance, stored as sent (custom mode 1). Default: the retail creator's starting
    /// look, every slider mid, hair style 1, mood neutral. A player's bytes are drawn as they are, so all
    /// zeros would mean sliders at their low ends and no hair (open question W30).</summary>
    public CharacterLook Look { get; init; } = CharacterLook.CreatorDefault;

    /// <summary>Body size, 1 short, 2 average, 3 tall: bits 11-12 of the model field, as the retail
    /// creator sends it (OpenDAoC bans a player account that customises with size 0 when BAN_HACKERS is on).</summary>
    public int Size { get; init; } = 2;
}

/// <summary>
/// 0xFF: create or delete a character (the server also handles customisation, not built here).
/// 1.126+ layout read by CharacterCreateRequestHandler.CreationCharacterData. The server answers
/// a change with 0x2A LoginGranted; the client then asks for the overview again.
/// </summary>
public static class CharacterCreateRequest
{
    public const byte Code = 0xFF;

    private const byte OperationCreate = 1;
    private const byte OperationDelete = 3;

    /// <summary>The highest class id OpenDAoC knows (eCharacterClass, 2026.09.36).</summary>
    public const byte MaxClassId = 62;

    /// <summary>
    /// Throws <see cref="ArgumentException"/> for a name a player account may not use: the server
    /// disconnects (and with BAN_HACKERS on, bans) a player sending a non-empty name that is
    /// shorter than 3 or doesn't start with an upper-case then a lower- or upper-case letter.
    /// We also reject anything but ASCII letters, which is stricter than the server.
    /// </summary>
    public static byte[] CreatePayload(NewCharacter character)
    {
        string name = character.Name;
        if (name.Length < 3 || !char.IsAsciiLetterUpper(name[0]) || !name.All(char.IsAsciiLetter))
            throw new ArgumentException($"Name '{name}' must be 3+ ASCII letters starting with a capital.", nameof(character));
        CharacterStats s = character.Stats;
        // eCharacterClass runs 0 (unknown) to 62; an id past it bans a player with BAN_HACKERS on.
        if (character.ClassId is < 1 or > MaxClassId)
            throw new ArgumentOutOfRangeException(nameof(character), $"Class id {character.ClassId} is not a class (1-{MaxClassId}).");
        if (character.Size is < 1 or > 3)
            throw new ArgumentOutOfRangeException(nameof(character), "Size must be 1 (short), 2 (average) or 3 (tall).");
        return Body(CharacterSlot.ToWire(character.Realm, character.Slot), name, OperationCreate, character.Look)
            .U8(character.ClassId)
            .U8((byte)character.Realm)
            .U8((byte)((character.Race & 0x1F) | (character.Female ? 0x80 : 0)))
            .U16LE((ushort)(PlayerModel.Id(character.Model) | character.Size << 11))
            .U8(s.Strength).U8(s.Dexterity).U8(s.Constitution).U8(s.Quickness)
            .U8(s.Intelligence).U8(s.Piety).U8(s.Empathy).U8(s.Charisma)
            .Zeros(43)
            .U8(s.Constitution) // "new constitution": only read when customising stats
            .U8(0)
            .ToArray();
    }

    /// <summary>
    /// Deletes the character in <paramref name="slot"/> of the account's realm page. The realm
    /// byte stays 0: the server converts the slot with the account's realm (the realm last
    /// requested with 0xFC), and a realm byte
    /// would make it subtract the realm offset a second time: on Midgard/Hibernia the slot then
    /// matches no character and nothing is deleted.
    /// </summary>
    public static byte[] DeletePayload(Realm accountRealm, int slot)
    {
        return Body(CharacterSlot.ToWire(accountRealm, slot), string.Empty, OperationDelete)
            .Zeros(1 + 1 + 1 + 2 + 8 + 43 + 1 + 1) // class, realm, race, model, stats, fill, new con, end
            .ToArray();
    }

    // look: stored with custom mode 1 (as the retail creator sends a new character); null for custom mode
    // 0, whose look bytes the server ignores (a delete).
    private static PayloadWriter Body(byte wireSlot, string name, byte operation, CharacterLook? look = null) =>
        new PayloadWriter()
            .U8(wireSlot)
            .StringIntLE(name)
            .U32LE(0x18)          // constant the server skips
            .U8((byte)(look is null ? 0 : 1))
            .U8(look?.EyeSize ?? 0).U8(look?.LipSize ?? 0).U8(look?.EyeColor ?? 0)
            .U8(look?.HairColor ?? 0).U8(look?.FaceType ?? 0).U8(look?.HairStyle ?? 0)
            .Zeros(3)
            .U8(look?.MoodType ?? 0)
            .Zeros(9)
            .U8(operation)
            .U8(0)                // customise type (face/attributes), only for customisation
            .Zeros(2)
            .StringIntLE(string.Empty)  // location, class name, race name: skipped by the server
            .StringIntLE(string.Empty)
            .StringIntLE(string.Empty);
}

/// <summary>How the server judged a name in 0xCC (OpenDAoC DupNameCheckRequestHandler).</summary>
public enum NameCheckResult : byte
{
    Free = 0,
    /// <summary>On the server's invalid-names list (invalidnames.txt).</summary>
    NotAllowed = 1,
    /// <summary>A character of that name exists, on any account.</summary>
    Taken = 2,
}

/// <summary>
/// C→S 0xCB DuplicateNameCheck, from the character screen: the name as a 24-byte field, NUL-padded (1.126+;
/// OpenDAoC reads ReadString(24)). The retail 1.130 client sends it (daoc-re RE/101). OpenDAoC answers with 0xCC
/// only; its 0xC3 BadNameCheckReply answers 0xC2, which retail never sends and has no handler for.
/// </summary>
public static class NameCheckRequest
{
    public const byte Code = 0xCB;
    public const int NameLength = 24;

    public static byte[] Payload(string name)
    {
        byte[] bytes = System.Text.Encoding.ASCII.GetBytes(name);
        if (bytes.Length >= NameLength)
            throw new ArgumentException($"Name '{name}' is longer than {NameLength - 1} characters.", nameof(name));
        return new PayloadWriter().Bytes(bytes).Zeros(NameLength - bytes.Length).ToArray();
    }
}

/// <summary>S→C 0xCC DupNameCheckReply (PacketLib1126): the name as a 24-byte field, then the result byte.</summary>
public sealed record NameCheckReply(string Name, NameCheckResult Result)
{
    public const byte Code = 0xCC;

    public static NameCheckReply Parse(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        ReadOnlySpan<byte> field = r.Bytes(NameCheckRequest.NameLength);
        int end = field.IndexOf((byte)0);
        string name = System.Text.Encoding.ASCII.GetString(end < 0 ? field : field[..end]);
        return new NameCheckReply(name, (NameCheckResult)r.U8());
    }
}
