# DAoC client protocol 1.127 (as spoken by OpenDAoC)

What a client needs to log in to an [OpenDAoC](https://github.com/OpenDAoC/OpenDAoC-Core)
server, manage characters, enter the world, play there (movement, other players and NPCs, chat, groups, combat,
spells, inventory, trade, merchants, trainers, quests, keeps and siege weapons), stay connected and log out, using the TCP protocol of
DAoC client **1.127**. Everything here is implemented in `src/DaocProtocol` and was checked
against two sources:

- **Server source:** OpenDAoC-Core 2026.09.36 (commit f0aaa1e). Handler and writer names below
  are its class and method names.
- **Traffic:** a recorded 1.127e session from [RustDAoC](https://github.com/latentcollapse/RustDAoC)
  (see `tests/DaocProtocol.Tests/Fixtures/README.md`), and our own client against a live server.

Each section says how it was verified. Unresolved details are tracked in
[open-questions.md](open-questions.md) (referenced as C1, L5, …). Retail (Mythic, EA, Broadsword)
servers may differ; we have not compared against them yet.

Not covered: encryption beyond the short note under Login (OpenDAoC runs without it), UDP (port 10400; we use TCP
only, see L11). The sound packets (0xEF, 0xD3, 0xC9) are described in [sound.md](sound.md).

## Conventions

- **Byte order is mixed.** Header fields and most 16-bit values are big-endian; floats, most 32-bit
  values and string lengths are little-endian. Every layout below names the order; check each field
  against the server's reader or writer before trusting a guess.
- **Strings:**
  - *int-length string*: u32 LE length that **counts a trailing zero byte**, the Latin-1 bytes,
    then the zero. An empty string from the server is length 0; our client writes length 1 + `00`.
  - *byte-length string*: u8 length, then the bytes (no zero).
- **Opcodes:** modern client opcodes are the old ones XOR 0xA8 (the server source notes e.g.
  `0xA9 = 0x01 ^ 168`).
- **Character slots** are numbered across realms: Albion 0–9, Midgard 10–19, Hibernia 20–29.
  The database stores `realm × 100 + slot` (101–109, …). The server converts a slot using the
  account's *current* realm, which is the realm of the last character list requested (C3, C11).

## Framing

TCP port 10300. No encryption: OpenDAoC answers 0xF4 with key length 0 (`PacketLib1115` forces it
off), and a client that never enables encryption needs nothing else.

**Server → client:** 3-byte header, no checksum.

```
u16 BE  payload size (not counting these 3 bytes)
u8      code
...     payload
```

**Client → server:** 10-byte header, payload, 2-byte checksum (`GSPacketIn.HDR_SIZE` = 12).

```
u16 BE  payload size (total on the wire = size + 12)
u16 BE  sequence      starts at 0, +1 per packet
u16 BE  session id    0 until 0x28 SessionID arrives, then the assigned id
u16 BE  parameter     the recorded client mostly sends 0xFFFF (sometimes 0xFFFE or 0); we send 0 and the server accepts it
u16 BE  packet id     low byte = code; the server ignores the high byte
...     payload
u16 BE  checksum      over everything before it, header included
```

**Checksum** (`PacketProcessor.CalculateChecksum`); a mismatch disconnects immediately:

```
val1 = val2 = 0x7E                  (both bytes: every addition wraps at 256)
for each byte b:  val1 += b;  val2 += val1
checksum = (val2 − ((val1 + val2) << 8)) mod 65536     (computed as int, then truncated)
```

Examples: empty input → `0x047E`; `[0x01]` → `0x84FD`. Those two never wrap, so they don't catch a
port that forgets the byte arithmetic; real traffic does.

**Size limit.** OpenDAoC reads client bytes into a 1024-byte buffer (`BaseClient.TCP_RECEIVE_BUFFER_SIZE`)
and disconnects a client whose packet doesn't fit, so one client packet is at most 1024 bytes on the
wire (payload ≤ 1012). `ClientPacket.ToBytes` refuses a longer one. The largest recorded packet, the
second 0xF4, is 272 bytes.

*Verified:* all 171 recorded client packets have valid checksums; all 1,886 recorded server packets
split exactly with the 3-byte header; every packet rebuilds byte for byte (`CaptureFramingTests`).

## Session overview

```
C→S F4 CryptKeyRequest        S→C 22 CryptKey
C→S A7 LoginRequest           S→C 2A LoginGranted | 2C LoginDenied
C→S 10 CharacterSelectRequest S→C 2A LoginGranted (again), 28 SessionID
C→S FC overview, realm 0      S→C FE Realm                       ← character screen
C→S FC overview, realm 1–3    S→C FC CharacterOverview
   (FF create/delete          S→C 2A, then the client lists again)
C→S 9D RegionListRequest      S→C B1 region list
C→S 10 CharacterSelectRequest S→C 2A, 28
C→S D4 WorldInitRequest       S→C burst: … 20 PositionAndObjectID … ends with 4E
C→S E8 PlayerInitRequest      S→C … ends with 2B CharacterInitFinished
C→S BF GameOpenRequest        S→C 2D GameOpenReply                ← in the world
C→S A9 PositionUpdate every 2 s (0.2 s moving), A3 PingRequest every 5 s (S→C 29 PingReply)
C→S AF "&quit"                S→C … A4 Quit after the quit timer
C→S FC overview, realm 1–3    S→C FC CharacterOverview           ← back at the character screen
```

The recorded client sends E8 straight after D4; we wait for the burst first because
OpenDAoC's D4 handler loads the character asynchronously. As retail does, we send BF only once E8's 2B
has arrived, and wait for 2D; 2B's byte means nothing to the client. Retail gives up when either reply takes
more than 10 s ("You cannot enter the game at this time."), and so do we. The recorded client also sends a second
0xF4 (a 256-byte key block, ignored by the server) and pings between steps.

## Login

**0xF4 CryptKeyRequest** (C→S), 7 bytes. The server picks the protocol version from the first TCP
read (`GameClient.CheckVersion`: `buf[11]*1000 + buf[12]*100 + buf[13]`, exact match required).

```
u8  client type | add-ons     recorded 1.127e: 0x36 (logged by OpenDAoC as LabyrinthOfTheMinotaur + add-ons; L1)
u8  major (1)  u8 minor (1)  u8 patch (27)
u8  revision letter ('e')
u8  build high  u8 build low  recorded: 7F 05
```

**0x22 CryptKey** (S→C, `PacketLib1126.SendVersionAndCryptKey`): u32 LE key length (0 = no
encryption), 5-byte version text `"1.127"`, revision byte, build high, build low.

**Second 0xF4** (C→S, recorded 1.127e): u32 LE 256 + a 256-byte block, the client's RC4 session key.
On retail it is RSA-encrypted with the public key from 0x22; OpenDAoC ignores it unless
`client_enable_encryption_rc4` is on, then uses it in the clear (`CryptKeyRequestHandler`). The
cipher is a modified RC4 (`PacketEncoding1110`): standard key schedule, a fresh S-box copy per
packet, second half of the packet before the first, and each plaintext byte added into `j`.
We have not tested encryption.

**0xA7 LoginRequest** (C→S, `LoginRequestHandler`, 1.126+ branch): account, then password, each an
int-length string. **The password is plain text** on the wire; the server only hashes it for
storage. The recorded client appends 13 bytes the server doesn't read (L3). Auto account creation
(on by default) means an unknown account name with any password creates a new account.

**0x2A LoginGranted** (S→C, `PacketLib1127.SendLoginGranted`): byte-length account name,
byte-length server name, server id, server type, trial flag. Server type: 1 when `allow_all_realms`
is on (or for GM accounts), otherwise the server rules' value, where 0 (a normal server) is sent as
7 on 1.127 (C9).

**0x2C LoginDenied** (S→C, `PacketLib168.SendLoginDenied`): reason (OpenDAoC's `eLoginError`,
e.g. 0x01 incorrect password, 0x11 account is in logout procedure), 0x01, two version bytes, 0x00.

*Verified:* live login granted, wrong password denied, recorded 0xF4 and 0xA7 rebuilt byte for byte.

## Character screen

**0x10 CharacterSelectRequest** (C→S): payload `00`. OpenDAoC ignores the content and answers
0x2A again plus **0x28 SessionID** (S→C): u16 **little-endian** session id (the header field it
goes into is big-endian). On 1.127 this packet never carries a character name (L8).

**0xFC CharacterOverviewRequest** (C→S, `CharacterOverviewRequestHandler._HandlePacket1124`): one
realm byte.
- 0 → **0xFE Realm** (S→C): realm byte, 12 zero bytes. 0 = not chosen yet, or all realms allowed.
- 1/2/3 → **0xFC CharacterOverview** (S→C). The server also makes this the account's current
  realm, which later deletes and world entry use.

**0xFC CharacterOverview** (S→C, `PacketLib1126.SendCharacterOverview`): 4 × u32 LE header
(bit 0 of the first = all realms allowed), then 10 slots. An account with no characters gets the
header only. An empty slot is a single `00`; an occupied slot:

```
u8   level (non-zero)
str  name                            int-length string
u32  0x18, u8 1
6    appearance: eye size, lip size, eye colour, hair colour, face, hair style (see below)
2    armour extensions (boots << 4 | gloves; torso << 4 | hood up)
u8   customisation step (1 generated, 2 finished by the player, 3 may customise)   u8 mood
13   zero
str  location, class name, race name int-length strings
u16 LE model   u8 region   u8 expansion zone flag
16   armour models   16 armour colours   8 weapon models
8    stats: str dex con qui int pie emp cha
u8   class id   u8 realm
u8   race/gender: race = (b & 0x0F) | ((b & 0x40) >> 2); female = b & 0x80
2    active weapon slots   3 SI flag, constitution, unknown
```

*Verified:* the recorded overview decodes to one level 50 Highlander Paladin; live accounts with
0, 1 and 2 characters.

**Appearance bytes.** Stored by the server as the client sent them at creation and sent back here and
in 0x4B PlayerCreate (whose order is eye size, lip size, **mood**, eye colour, hair colour, face, hair
style). As the retail client reads them:

| Byte | High half | Low half |
|---|---|---|
| eye size | face slider 0 (Briton: nose) | slider 1 (eyes) |
| lip size | slider 2 (lips) | slider 3 (jaw) |
| mood | mood slider: 0 = neutral (position 4), 1–4 = positions 0–3, 5–8 as they are | 0 |
| eye colour | eye colour | skin tone |
| hair colour | the whole byte: hair colour | |
| face | face | decal (tattoo) |
| hair style | hair style, **from 1** (0 = no hair) | |

Every other index counts from 0; sliders are positions 0–8 with 4 neutral. *Verified:* a Briton made
in the retail 1.130 creator with known choices (face 4, nose and eyes at the ends, lips 2, jaw 6, mood
far left, eye colour 2, darkest skin, hair 3, hair colour 6) stores `08 26 10 17 05 30 30`.

**Model.** A player's model field (here and in 0x4B) holds the model id in its low 11 bits and the body
size in bits 11–12 (1 short, 2 average, 3 tall; OpenDAoC `GamePlayer.Size`). The retail creator sets the
size: its Briton male is 45528 = model 472, average; its kobold male 53777 = model 529, average. A
character made without a size (ours) stores the bare id (32).

**Dyes and emblems.** Each worn item carries one number (the overview's colours; 0x15's colour field,
announced by model bit 0x8000 for a u16 or 0x4000 for a u8): the guild emblem when the item has one,
else its dye (`SendLivingEquipmentUpdate`, `SendCharacterOverview`). A dye is a `tints.csv` row (0–143);
an emblem is `logo << 9 | pattern << 7 | primary << 3 | secondary` (`EmblemDialogReponseHandler`; logo
1–255, pattern 0–3, primary 0–15, secondary 0–7), so any emblem with a logo is 512 or more. A logo above 127
needs a 17th bit: 0x15 sets the slot byte's 0x80 for it (cloak and left hand only); the overview's u16
drops it.

**0xFF CharacterCreateRequest** (C→S, `CharacterCreateRequestHandler.CreationCharacterData`,
1.125+ branch): one character per packet.

```
u8   slot (cross-realm numbering)
str  name                       int-length string
u32  0x18
u8   custom mode (0 = no face customisation; the next six bytes are then ignored)
6    eye size, lip size, eye colour, hair colour, face type, hair style
3    skipped   u8 mood   9 skipped
u8   operation: 1 create, 2 customise, 3 delete
u8   customise type   2 skipped
str  location, class name, race name   int-length strings, skipped (we send empty)
u8   class id   u8 realm
u8   race & 0x1F | female << 7
u16 LE creation model
8    stats: str dex con qui int pie emp cha
43   skipped
u8   "new constitution" (customisation only)   u8 0
```

- **Create:** the name must be at least 3 characters and match `^[A-Z][a-zA-Z]`, or the player is
  disconnected (and banned with `ban_hackers` on; C6). Stats must be the race's base values plus
  exactly 30 points (+1 each, +2 above +10, +3 above +15). A rejected create gets the same 0x2A as
  a successful one (C1); only the next listing tells. OpenDAoC's StartAsBaseClass script turns the
  requested class into its base class (Armsman → Fighter). A class id outside `eCharacterClass`
  (0-62) bans with `ban_hackers` on; our builder accepts only 1-62.
- **Delete:** operation 3, empty name, realm byte **0** (a non-zero realm makes the server apply
  the realm offset twice; C3). Deleting an empty slot gets no answer at all (C2).
- RustDAoC's builder puts a region byte 40 bytes after the stats and new constitution at +44;
  OpenDAoC reads neither the region nor that layout on 1.126+ (C7).

*Verified:* our payloads decode correctly with a port of the server's reader; live create and
delete, confirmed in the database.

**Name check** (`DupNameCheckRequestHandler`, `PacketLib1126.SendDupNameCheckReply`). Before creating, the
client asks whether the name is free:
```
C→S 0xCB  name: 24 bytes, NUL-padded
S→C 0xCC  name: 24 bytes, NUL-padded; u8 result: 0 free, 1 not allowed (invalidnames.txt), 2 taken (any account)
```
OpenDAoC's create (0xFF) checks neither, so a client that skips this can take a name on the invalid list (C4).
The server also has 0xC2 → 0xC3 BadNameCheckReply; the retail client never sends 0xC2 and has no handler for
0xC3, so we use neither. *Verified live 2026-12-16* (`DaocCli --check-name`): Spellcheck taken, a new name free,
a name from the list not allowed.

## Entering the world

**0x9D RegionListRequest** (C→S): the slot byte. The server reads only that byte (the recorded
client sends 28 more; L6) and answers **0xB1** with the region list.

**0xD4 WorldInitRequest** (C→S): the slot byte. The server loads the character and sends a burst
of state packets that includes **0x20** and ends with **0x4E** ControlledHorse.

**0x20 PositionAndObjectID** (S→C, `PacketLib1124.SendPlayerPositionAndObjectID`):

```
f32 LE x, y, z          region-global coordinates
u16 BE object id        the player's object id (not the session id)
u16 BE heading          0–4095 = a full turn; 0 faces +Y (south), 1024 west (OpenDAoC Point2D)
u16 BE, u16 BE          dungeon zone offsets / 8192 (0 outside dungeons)
u16 BE region           the region's "skin": its id, except for instances
u8     flags            0x80 diving enabled, 0x01 underwater
5      unknown / housing server name
```

**0xE8 PlayerInitRequest** (C→S): payload `01` (ignored). **0xBF GameOpenRequest** (C→S): `00`
(1 would confirm a working UDP channel). The server answers **0x2D GameOpenReply** and the
connection is now "playing".

*Verified:* recorded D4, E8, BF match ours byte for byte; recorded 0x20 parses to the position the
recorded client then reported; live entry placed our character at its database position.

## Staying connected

| What | OpenDAoC limit (source) | Our client |
|---|---|---|
| 0xA3 PingRequest | disconnect after **150 s** without one, in every state including the character screen (`ClientService.HARD_TIMEOUT`) | every 5 s from the character screen on |
| 0xA9 PositionUpdate | link death after **5 s** without one while playing (`PlayerMovementComponent.SOFT_LINK_DEATH_THRESHOLD`) | every 2 s in the world standing still, every 0.2 s while moving (turning on the spot: 0xBA instead, below) |
| Idle kick | to the character screen after 60 min, only if `kick_idle_player_status` is on (off by default) | — |
| Server silence (client side) | — | in the world, the connection is dropped after **15 s** with nothing received ("Your client has stopped receiving messages from the server.", as the 1.127/1.130 client; whether its timer counts from the last packet received or sent is inferred); the 0x29 replies to 5 s pings keep it fed |

These are the retail 1.127 client's rates, measured against our server: 0xA9 every 2.07–2.09 s
standing still and every 0.20–0.22 s while moving, turning, jumping or swimming (plus one on each
change of state); 0xA3 every 5.000 s. The keep-alive sends an 0xA9 only when none has gone out for
2 s, so it adds nothing while movement updates flow.

**Turning on the spot: C→S 0xBA PlayerHeadingUpdate** (14 bytes). When only the heading changes (standing on the ground,
same position and state), the retail client sends 0xBA at the 0.2 s tick instead of 0xA9; the 2 s 0xA9 still goes out
between them (it isn't reset by 0xBA).
```
u16 BE session id, u16 BE target, u16 BE heading (0–4095, no ground bit), u8 steed seat (0), u8 action flags (as 0xA9),
u8 0, u8 state = 0xA9's state flags >> 2 without the strafe bits (dead 0x05, sitting 0x04), u8 health (as 0xA9), 3 × 0
```
All 84 0xBA of a recorded retail 1.127 session against our server have this shape. OpenDAoC shifts the state byte back
left by 2 and checks it as it checks 0xA9's (a forged pair bans). *Verified live 2026-12-16:* one 0xBA alone (`DaocCli
!heading 1234`) and the server's `/gloc` said Heading:1234 while our 0xA9s still carried 0. Turning while swimming keeps
0xA9 (ours: the recording has no such turn).

*Verified live:* 2026-11-05, 30 s standing in the world: 0xA9 every 2.00 s, 0xA3 every 5.00 s, every
ping answered, then a clean quit. Earlier, at the old rates (1 s, 10 s): 330 s in the world with 31/31 pings answered; 180 s at the character screen
without pings → disconnected at exactly 150 s; with pings → still connected.

**0xA3 PingRequest** (C→S): 4 bytes the server skips, u32 **BE** timestamp, 4 zero bytes.
**0x29 PingReply** (S→C): the timestamp, 4 zero bytes, the ping's sequence + 1 (u16 BE), 6 zero.

**0xA9 PositionUpdate** (C→S, `PlayerPositionUpdateHandler`, 1.124+ branch; 40 bytes on 1.127):

```
f32 LE x, y, z, speed, vertical speed
u16 BE session id        skipped by the server
u16 BE object id         1.127+, skipped; the recorded client sends 0
u16 BE zone id           must exist or the player is kicked to the character screen
u8     state flags       (mode << 2) | strafe: mode 1 swimming 0x04, 2 jumping 0x08, 4 sitting 0x10,
                         5 dead 0x14 (dead outranks sitting, sitting the movement mode);
                         strafe 0x20 any, 0x40 left, 0x80 right
u8     unknown
u16 BE falling damage     bit 15 = landed (see below); the recorded client sends 0
u16 BE heading           0-4095, plus 0x1000 while on the ground (L7)
u8     action flags      0x80 "torch" in the server's enum (the recorded client sends it); 0x02 underwater
2      unknown
u8     health %          skipped by the server; 0x80 = attack mode
4      zero
```

**State flag pairs the server bans for.** OpenDAoC (`PlayerPositionUpdateHandler.ProcessStateFlags`)
reads two of sitting, jumping and swimming together as a forged state: 0x18 riding (while not mounted)
and 0x0C flying (without permission) ban the account and its IP when `ban_hackers` is on, with no GM
exemption; 0x14 (playing dead while alive) is stripped. All three (0x1C) is climbing and allowed. With
`ban_hackers` off (the default) the bits are stripped instead. `ClientSession.MoveToAsync` refuses
these pairs, so a jump while swimming or sitting can't send both bits.

**Speed.** The server sends the player's allowed run speed in 0xB6 MaxSpeed (`PacketLib168.SendUpdateMaxSpeed`):

```
u16 BE  speed %           of the base run, 191 region units/s (GamePlayer.PLAYER_BASE_SPEED)
u8      turning disabled  1 while stunned or mezzed
u8      water speed       the WaterSpeed property
```

It comes on world entry and whenever buffs, encumbrance or a mount change it (the recording: 125 at
entry, 170 later). The server never trusts 0xA9's speed field; it measures x/y distance between
updates (`PlayerMovementMonitor`) against 1.15 × this speed (the old speed for 750 ms after a
decrease). Six violations within 1.5 s move the player back to where they began; the sixth such move
in a row disconnects (no ban). GMs and players allowed to fly are exempt; Z isn't checked. Our client
runs at the 0xB6 speed; its Shift sprint (×4) is a dev toggle, off by default, for GM accounts.

**Sprint** is the server's: `/sprint` (retail's V key) toggles ×1.3 speed while endurance lasts, and every
change, including the server ending it when endurance runs out, arrives as a new 0xB6.

**Untargetable NPCs.** 0xDA's second flags byte (`PacketLib1124.SendNPCCreate`) has 0x01 can't target, 0x02
name hidden, 0x04 stealthed, 0x08/0x10 quest available/finishable, 0x80 pet. A GM account gets none of 0x01
and 0x02: the server appends "-DOR" and "-NON" to the name instead (OpenDAoC's teleporter indicator, model
1923, reaches a GM as "[]-DOR-NON"). Model 1923's client figure is "Corpse Light Node"; the recording has two
of these indicators and a swarm of flies flagged 0x03 among its 111 NPCs.

**Quest glyphs.** The knot over a quest giver's head comes from 0xDA (`PacketLib1124.SendNPCCreate`): flags2
0x08 available, 0x10 finish; flags3 (the byte after flags2) 0x01 lesson, 0x02 lore, 0x20 pending. It changes
later through **0x4C VisualEffect** (`PacketLib173.SendNPCsQuestEffect`): object id u16 BE, kind u8 = 7, then
the indicator u8 (OpenDAoC's eQuestIndicator: 0x01 available, 0x02 finish, 0x04 lesson, 0x08 lore, 0x10 pending,
0 none) and a u32 0. The recorded session's 0x4C packets are other kinds (5, 9). The client's glyphs are effect
files: moneffects.csv's "Quest Completed/Pending Indicator", "Lore/Lesson Quest Indicator" rows, and
`effects/quest_knot.nif` (gold) for a quest to take; retail shows a gold knot for one to take and a cyan one to
hand in.

**Hidden NPCs.** OpenDAoC hides a creature without removing it (`HideableNpc`: night spawns by day, day
spawns by night) by sending its 0xDA again as **model 1**, can't-target, name hidden and peaceful; it sends
the real model when the creature shows. Model 1 is the client table's "Demon", so a client that draws it
puts demons where nothing should be (Camelot Hills' zombie boars by day). Our client draws nothing for model 1
sent untargetable. What retail 1.127 draws for it is open question W44.

The zone id is the zone containing the position. The real client knows it from its map data; we
look it up in OpenDAoC's zone table (`src/DaocProtocol/World/zones.tsv`, from OpenDAoC-Database,
GPL): zone offsets and sizes × 8192, half-open rectangle, first match. Walking over a zone border
needs no packet from the server: the next 0xA9 simply names the new zone, and OpenDAoC answers the
change with "You have entered …" and the zone's areas (`PlayerPositionUpdateHandler`). In a gap
between zones (no rectangle contains the position) we keep reporting the last zone, which the
server knows; an unknown zone id kicks the player.

*Verified:* all 92 recorded 0xA9 packets rebuild byte for byte; the recorded position falls in the
zone the recorded client reported.

**Falling.** While in the air the client reports its vertical speed (region units per second, falling
negative); the recorded client sends small negative values walking downhill (−17 to −50) and 0 standing.
On the one update that lands from a fall it sets bit 15 of the falling-damage field, and OpenDAoC then
charges fall damage from that update's vertical speed: none up to 500 units/s, otherwise
`min(99, (speed − 501) / 15)` percent, with Safe Fall raising the threshold by 100 per level
(`PlayerPositionUpdateHandler`). The recorded client never sets the bit while standing. GMs take none.

## Being moved by the server

The server moves a player with `GamePlayer.MoveTo` (the GM command `/jump`, teleports, recall).
The client must take the new position over at once: the server believes every 0xA9, so a client
that goes on reporting its old position moves itself straight back. Our client holds 0xA9 back
(pings go on) from sending a `/jump` until the new position is known.

**Within the region: 0x04 CharacterJump** (S→C, `PacketLib168.SendPlayerJump`, all big-endian):

```
u32 BE x, y              region-global, integers (0x20 uses floats)
u16 BE object id
u16 BE z
u16 BE heading
u16 BE house number      0 outside houses
```

x, y and z are all 0 when only the heading changed.

**To another region: 0xB1 + 0xB7 RegionChanged** (S→C, `PacketLib174.SendRegionChanged`). The
server has already taken the player out of the world. 0xB7: u16 BE region skin, u16 BE zone skin,
then `00 00 00 01 0C 00 FF BF`. The client enters the world again from 0xD4: **0xD4** → burst with
**0x20** … **0x4E**, then **0xE8** and **0xBF** → **0x2D**, as at login. The 0xD4 handler accepts
this while "playing" because the player object is inactive; it sets the connection to "world
enter", and only 0xBF sets it back (clearing the server's cache of what we've been sent, so the
new region's objects arrive). No realm check applies to the move (`IsAllowedToZone` is `true` in
every rule set): an Albion character can stand in Hibernia.

**`/jump to X Y Z REGION`** (GM and above; `GMCommands/jump.cs`): X, Y, Z integers; the region's
expansion must not exceed the client's.

*Verified live (2026-11-03):* Camelot Hills → Salisbury Plains (same region) answered by 0x04;
Salisbury Plains → Cursed Forest (region 200) by B1 B7, then our D4 → … 4E, E8, BF → 2D, with the
new region's NPCs arriving; Cursed Forest → Camelot Hills through the Godot client, which loaded each
zone's converted assets by the zone the server reported.

## Jump points

A zone's doorways (city gates, dungeon entrances, portals) are lines in the client's own zone data
(`zonejump.csv`: x1, y1, x2, y2 zone-local, floor and top, and a zone point id). The client notices
when the player walks through one and names its zone point; the server moves the player:

```
C→S 0x90 PlayerRegionChangeRequest   u32 LE zone point id (retail; OpenDAoC reads the first u16 LE)
```

OpenDAoC looks the id up in its zonepoint table (for a player: their realm's or a realm-less row) and
does not check that the player is near the doorway. The move then comes as any other (0x04 within the
region, 0xB1 + 0xB7 to another). *Verified live 2026-11-07 (owner):* Camelot Hills' gate (zone point 6) into
Camelot City. Which way a one-way doorway fires is open question W47.

## Doors

A door is part of a model: a node named `door` + digits (dungeon pieces `door001`…`door009`). Its id is the client's,
built from the node name and where the model stands: in a dungeon zone × 1,000,000 + room × 100 + n (room 0's
`door001` in Hibernia's Darkspire is 98000001, the id OpenDAoC's database has for it). A click on a door asks to open it;
the server tells everyone near it:

```
C→S 0x99 DoorRequest   u32 BE door id, u8 request (1 open; OpenDAoC closes on anything else), 3 zero bytes
S→C 0x99 DoorState     u32 BE door id, u8 state (0 closed, 1 open), u8 sound (0 in dungeons), u8 0xFF, u8 0
```

OpenDAoC keeps a row for a door only when one was added (432 in its database, 2 of them in dungeons); a door it doesn't
know is opened through a stand-in at the player's position and closed again after a while, so every dungeon door can
be opened. *From OpenDAoC's source (DoorRequestHandler, SendDoorState) and the client's model data; not yet seen live.*

## Target and interact

```
C→S 0xB0 PlayerTarget        u16 BE object id, u16 BE flags (retail: e0 00 = examine | in view); clear: 00 00 00 00
C→S 0x7A ObjectInteract      u32 BE player x, u32 BE player y (whole units), u16 BE session, u16 BE object id
```

0xB0's flags: 0x8000 examine (a click, a group-member key or Consider; Target Enemy and Target Friend leave it off),
0x4000 and 0x2000 the target in line of sight, 0x0001 attack mode. OpenDAoC sends the examine text only with 0x8000,
and "Target is not in view." when neither sight bit is set. The client sends 0xB0 only when the target changes; Consider
sends the same target again with 0x8000. Checked live 2026-11-15: Tab sends `60 00` and the server says nothing; F6
then gets "You target [X]." and the examine line.

The server answers a target with chat type 0x1E "You target [X]." and "You examine X. It is friendly
towards you." An interact (a right-click; retail targets first) needs the player within 192 units
(OpenDAoC `INTERACT_DISTANCE`), else "X is too far away!". An NPC's words to the player come as chat
type 0x12 with "##" before the text (the pop-up window); a [keyword] in them is answered by whispering
it: C→S 0xAF `00 "&whis keyword"`. Retail also puts the target in every 0xA9 (offset 22) and sets
action flags 0x80, plus 0x30 while a target is in view. *Verified live 2026-11-07* with Master Visur at
Prydwen Keep (eodtest2): target, examine, his destinations, and [towns] answered with the town list.

### Friends

```
S→C 0xC5 FriendsList         u8 count, then count names (u32 LE length counting a NUL, bytes, NUL); at most 40 read
S→C 0xC6 FriendChange        u8 flag (1 entered the game, 0 left it), one name as above
```

0xC5 replaces the online-friends list; 0xC6 announces one friend with "Your friend X just entered the game." / "…just
left the game." (our client also adds or removes that name; whether the retail client does is not known). The list fills the Mini-Friends window ("Friends Monitor", Interface Elements). The Social window's
friends tab comes separately, as 0xAF type 100 records (`TF` clears it, `F,index,name,level,class,"last played"` adds a
row; see The Community window below). *Built 2026-12-01* (`SocialState`, `WorldView.Social`). See the disagreements
table below for OpenDAoC's use of 0xC5.

### Ground target

```
C→S 0xEC PlayerGroundTarget  u32 BE x, y, z (region), u8 in view (1/0), 3 zero bytes (16 bytes, retail)
                             ours: x, y, z, u16 BE flags 0x100 (in view) or 0 (14 bytes)
S→C 0xEC ChangeGroundTarget  u32 BE x, y, z
```

The client sets its ground target itself: the Ground Target key (F5 in RPG, C in MMO, Alt+A in FPS) and then a left
click on the world, or `/groundset <distance> [height]`. It sends 0xEC and says "Your ground target has been set." at
once; the server doesn't answer an accepted one, and the client is never told of a refusal (OpenDAoC drops points off
its navmesh silently, and says "Your ground target is not visible!" when the in-view bit is clear). A marker shows the
point for about 2 s. While a ground target is set and in line of sight, 0xA9 carries action bit 0x10 and use requests
flag 0x1000, which OpenDAoC reads for ground-targeted spells. S→C 0xEC (the server's /groundassist) sets it within about
4096 units ("Your ground target has been set with GroundAssist."), else "You attempt a GroundAssist, but the target is
out of range!"; it can't clear one. The retail client sends 16 bytes: the in-view byte at +12 and three zero bytes, no
other flag bits (daoc-re's reading of the client, 2026-11-29). OpenDAoC reads a u16 BE at +12 and tests 0x100, so both
layouts read the same there; ours still sends the 14-byte form. Not yet known: how retail's placement mode ends,
the marker's size and blend, and the exact /groundset geometry (ours: along the heading from the feet).

### Quests

- **S→C 0x83 journal line**: index (0 = the task line, quests from 1; OpenDAoC fills up to 25), u8 name length, u16 LE
  description length, u8 goal count, u8 level, the name, the description; reward quests add goals (text, map points, done
  flag, an item). An entry with no name and no text clears the line. The task line is written as index 0, u16 LE length,
  three zero bytes, the text.
- **S→C 0x81 codes 0x22 (offer) and 0x21 (finish)** open the quest window instead of the small dialog: quest id, giver,
  name, summary, story or closing text, steps, money (u32 BE copper), experience %, basic rewards, how many optional rewards
  to choose, the optional rewards (each item as in 0x02, its leading u16 the reward id that a type-29 delve sends back).
  The retail client shows "Story" with the story, then "Summary" with the summary (steps aren't shown), "Choice of N" in an
  offer and "Choose N" in a finish window.
- **Answers, as the retail 1.127 client sends them** (checked against our server, 2026-11-29):
  - offer ACCEPT / DECLINE: 0x82 with quest id, giver, 0, code 0x64, response 1 / 0 (the same answer as the server's
    QuestSubscribe dialog);
  - FINISH: 0x40 = response 1, count, 8 bytes of chosen positions in the optional list, 3 × u16 0, quest id, giver
    (20 bytes); NOT YET: the same with response 0 and nothing chosen;
  - journal REMOVE (after the client's own "Are you sure you want to delete the following quest?"): 0x4F, four u16 BE;
    removing the only quest (line 1) sent `0001 0000 0000 0000`.
- The four words are 1, the journal line − 1, 0, 0: the first is always 1 (daoc-re's reading of the client, 2026-12-03).
  OpenDAoC's 0x4F handler skips the first word and takes the quest from the second, counted from 0, so it removes the line
  chosen. *Built 2026-12-03*: ours sends the same (`RemoveQuestRequest`).

### Trade

- **Opening**: C→S 0xDD with the target slot 1000 + the other player's object id (an item from the backpack, or coins from
  slots 500–504 with a count) opens a trade with them, or adds to the open one. The same move onto an NPC hands it the item,
  which only a script waiting for it accepts.
- **S→C 0xEA trade window**, sent to both sides after every change: 10 bytes of the backpack slots you offer, u16 0 and your
  money (5 × u16 BE, mithril first), u16 0 and the partner's money, u16 0, u8 the partner's item count, u8 1, u8 repair,
  u8 combine, per partner item its slot and the item as in 0x02, then the u8-length title ("Trading with <name>"). The
  server closes the trade with 0xEA of 40 zero bytes (no title).
- **C→S 0xEB**: u8 0 cancel / 1 change / 2 accept, u8 repair, u8 combine, u8 0, 10 slot bytes, u16 0, 5 × u16 BE money
  (26 bytes). A change replaces your whole side (items you no longer have, or can't trade, are left out) and resets both
  accepts; when both have accepted, the server swaps the goods, says "Trade Completed. X items for Y items." to each side and
  closes the window. Checked live 2026-11-30 between two of our clients: an item one way, 50 silver the other.
- **OpenDAoC quirk**: handing over an item that can't be traded opens the trade on the server before refusing the item
  ("You can't trade this item!"), and no 0xEA is sent, so both players are left in a trade they can't see until one of them
  hands the other something, or logs out.

### Pets

- **S→C 0x88 pet window**: u16 BE the pet's object id (0 for none), 2 unused bytes, the action (2 a new pet: open,
  1 update, 0 no pet: close), aggression (1 aggressive, 2 defensive, 3 passive), movement (1 follow, 2 stay, 3 go to
  target, 4 here), an unused byte, then u8 count and that many u16 BE effect icons (spells.csv ids; OpenDAoC sends at most
  8). OpenDAoC sends it when a pet is gained or lost and after every change of stance.
- **C→S 0x8A pet command**: u8 aggression, u8 movement, u8 command (1 attack the owner's target, 2 release), the others 0.
  OpenDAoC acts on the first non-zero field (a Follow also goes on to the command). Without a pet it does nothing.
- The retail client's window is ui/atlantis/minipet_window.xml (Mini-Pet, 135 × 125): name (a click targets the pet),
  health bar, Aggro / Defense / Passive and Follow / Stay / Go Target / Here checkboxes, ATTACK and RELEASE, six effect icons.
  Checked 2026-11-30 against our server with a 0x88 the server sent for an NPC: window, name, health and stance shown,
  commands sent and accepted (no pet, so no effect).

### Keeps

New Frontiers keeps are built by the client from the server's packets (Old Frontiers keeps are zone models). On entering a
region (its 0xE8 PlayerInit) the server sends S→C 0x69 KeepInfo for each keep (u16 BE keep id, x and y as u32, heading,
realm, level, model; no z: the client finds the ground) and a 0x6C per component (see the disagreements table for its
flags); 0x6D changes a component's height, health and flags, 0x67 a keep's realm, level and one byte per component, 0x6A
its realm and level; 0x6B removes a keep and 0x6E one component. All parsed (`KeepPackets.cs`) and drawn
(`WorldView.Keeps`), *built 2026-11-18*.

### Keep hookpoints

```
C→S 0x6F KeepComponentInteract   u16 BE keep, component, response (0 info → 0x61, 1 hookpoints → 0x65, 2 a store → 0x65 + 0x63), hookpoint
S→C 0x65 hookpoints              u16 BE keep, component, u8 count, u8 selected, count × u8 free hookpoint ids (sorted)
S→C 0x63 store (1.127)           u8 count, 0, 1, 1, 1, u16 LE keep, component, hookpoint; per row u8 index, 6 item bytes,
                                 u16 LE weight, u32 LE price (gold), u16 LE icon, u32 LE length + name + NUL
C→S 0x64 BuyHookpoint            u16 BE keep, component, hookpoint, row, u8 currency (1 gold, 2 bounty points), 3 unread bytes
```

Hookpoint ids by type: combatant 1–31, amenity 33+, small siege 65+, large siege 97+, oil 129+, siege tower 161+. The
retail client: Shift+left-click on a keep piece sends 0x6F response 1, then a marker stands at each free hookpoint (the
nodes `!hp_<type>_NN` of the piece's `<model>_hookpoints` model, hung under its `collisionswitch` node and turned about
that node's place: R·(p − T) + T; id = type base + NN); a right click on a marker sends response 2; one 0x6F a second.
Those points match OpenDAoC's `keephookpoint` rows exactly (main keep, 18 of 18). *Checked offline only*: our server has
no New Frontiers keep components.

### The Community window (0xAF type 100)

0xAF lines of type 100 are never chat: they fill the Community ("Social") window. Each is comma-separated, the first field a
key; a field in double quotes may hold commas. OpenDAoC writes:

```
P,guild,alliance,?,lfguild,0,0                           which tabs may show (/gc info 2)
N,type,index,age,"text"                                  a news line, type 0 RvR global / 1 RvR local / 2 PvE (/news)
I,level,bank,dues,bounty,rp,merit,house,online,banner,"motd","officer motd"      (/gc info 1)
TE,page,total,count  then up to 10 × E,position,total,name,level,class,rank,group,"zone or last online","note"
TA,…                 then A,…,"guild" (the alliance)       (/gc who window <sort> <page> <offline> [1])
IA,name,motd,                                             (/gc alliance 1)
TF  then F,index,name,level,class,"zone or last played"   (/friend window)
TL  then L,index,name,level,class,location               (LFGuild; OpenDAoC never sends it)
```

A member page is always followed by 10 lines: the unused ones are empty. Sort ids for `/gc who window`: ±1 name, ±2 level,
±3 class, ±4 rank, ±5 group, ±6 zone, ±7 note, ±8 guild; offline 0 / 1, or 2 for the last setting.
*Checked live 2026-12-01*: the Guild tab of a starter guild (permissions, info, a page of members), an empty friends list.

### Siege weapons

- **Taking control**: interact with the weapon (or summon one with its item, in a frontier zone). The server answers with
  the window, arms the weapon (a catapult: 10 s) and lets go when the controller moves more than 256 units away.
- **S→C 0xF5 siege window**: u8 ammunition type, u8 can move (1/0), u8 0, u8 close (0), u8 the action's time in 100 ms,
  u8 ammunition count, u8 action (0 none, 1 aiming, 2 arming, 3 loading, 4 firing), u8 loaded slot, u16 BE effect, two
  u16 0, u16 BE the weapon's object id, a u8-length title ("catapult (Armed)": name and state as the server writes them),
  then per ammunition stack u8 slot, 11 item bytes (as in the inventory), u16 BE model, u16 BE emblem or colour,
  u16 BE effect, u8-length name. Close: u16 0, u16 1, 13 zero bytes. Sent again on every change of state.
- **S→C 0xE3 siege animation** (to everyone near the weapon): u32 BE the weapon's id; u32 BE x, y, z of what it aims at
  (the target object's, else the ground target's; z + 50 when firing); u32 BE the target object's id (0 for ground);
  u16 BE effect; u16 BE the action's time in ms (a shot: its flight time, 1,500 ms at 1,500 units); u8 action; then
  for aiming, arming and firing u8 the target's health % and u16 BE (aiming: the target's id; else 0), for loading
  3 zero bytes.
- **C→S 0xF5 siege command**: u16 (unread), u8 command (1 load the ammunition in the slot that follows, 2 arm, 3 aim,
  4 fire, 5 move to the ground target, 6 repair, 7 salvage, 8 release, 9 stop, 10 swing a ram), u8 ammunition slot.
- A catapult aims at the controller's target, else the ground target, 1,000–3,000 units away; a ram only at doors.
- The retail client's window is ui/atlantis/siege_window.xml (240 × 210): title, AIM / FIRE / MOVE / RELEASE / REPAIR /
  SALVAGE, the Siege Timer and Siege Condition bars, and the ammunition list (a ram shows three lines of advice instead).
  *Checked live 2026-12-01* with a catapult summoned from its item: control, arming, aim at an NPC 1,500 units away, fire
  (hit for 204), re-arming and release.

### Targets the server sets

```
S→C 0xF6 ChangeTarget        u16 BE object id, u8 mode (OpenDAoC writes a second u16 0, so mode 0)
```

/assist and /target are server commands; the server answers with 0xF6. The client's rules by mode: 0 set the target (id 0
clears it; an unknown id gets "You can't assist with that target!" and one out of sight "That target is not visible to
you!", and the target stays as it was), 1 set the secondary object, 2 clear, 3 set only when there is no target, 4 clear
and stop following. Our client sends the change back as 0xB0 without the examine bit, as for any other change (inferred).
*Checked live 2026-11-28* with packets sent to a test character: modes 0 (a test NPC, then an unknown id), 2 and 3.

### Line of sight

OpenDAoC has no world geometry for sight (its optional navmeshes describe walkable floor and serve NPC pathing), so it
takes the client's word in two ways. It asks a nearby player's client whether one figure can see another before a mob
aggroes (`check_los_before_aggro`, on by default), while an NPC casts or shoots, and at the end of a player's
direct-damage and bolt spells:

```
S→C 0xD0 CheckLOSRequest     u16 BE source object id, u16 BE target object id, u16 0, u16 0
C→S 0xD0 CheckLOSResponse    u16 BE source, u16 BE target (as asked), u8 1 = in sight / 0 = not, 3 bytes 0
```

The server reads the answer's fifth byte as bit 0x100 of a u16 and waits `los_check_timeout` (1.5 s) for it; with no
answer it counts as not in sight, and an NPC asks again. The client answers at once with a ray from 4/5 of the source's
height to 4/5 of the target's (64 units if unknown) through the world: terrain, solid zone models (fixtures.csv's
Collide set), doors and climb surfaces block it; figures, water and trees (the models in `zones/trees/treemap.csv`, even
solid ones) don't. Like the retail client, it doesn't answer when either id isn't a figure
it has loaded (a player, an NPC or itself), answers "in sight" for a figure with no model in the scene yet, and "not in
sight" while the world is loading.

The other way is the client's **target in view** bits: 0x30 in 0xA9's action flags, and 0xA000 in the flag word of the
use requests (0x71, 0x7D, 0xBB; OpenDAoC reads it big-endian and tests 0xA000). OpenDAoC starts a player's spell on them
and allows a range attack only with them. The client sets them only while it has a target and its line-of-sight ray
reaches it (the same ray as above); ourselves, or a target that isn't a loaded figure, count as in view.

### Merchants

A right-click on a merchant (0x7A) makes OpenDAoC send its items, one S→C 0x17 per page that has any (up to 5 pages of
30), all at once. A merchant whose item list is empty gets nothing at all; one with no list gets a single empty page 0.

```
S→C 0x17 MerchantWindow   u8 count, u8 window type (0 normal, 1 bounty points, 2 item currency, 3+ housing), u8 page,
                          then count × item: u8 index on the page, u8 level, u8 value 1, u8 value 2, u8 hand << 6,
                          u8 damage type << 6 | object type, u8 can use (0 = can't), u16 LE weight,
                          u32 LE price (copper), u16 LE model, name (u32 LE length counting a trailing 0, bytes, 0)
                          (an empty page: count 0, type, page 0, then one more 0)
C→S 0x78 BuyRequest       u32 BE x, u32 BE y (whole units), u16 BE session id, u16 BE item = page × 30 + index,
                          u8 how many (1–100; packs for arrows, bolts, poisons and generic stacks), u8 window type
                          (the last 0x17's), 2 bytes the retail client leaves unwritten (we send 0)
C→S 0x79 SellRequest      u32 BE x, u32 BE y, u16 BE session id, u16 BE inventory slot (the selected item's)
C→S 0xE0 AppraiseItem     the same as 0x79
```

Value 1 is a weapon's DPS × 10 or armour's AF, a stack's pack size, a shield's size; value 2 the speed or absorption.
The server reads x, y and the session id and ignores them; it buys from and sells to the player's current target,
checks money and distance, and answers in chat (type 0x14 Merchant: "You just bought …", "… offers you N copper for …",
"… gives you N copper for …"; type 0x12 "You need N copper to buy this."), with 0xFA money and an 0x02 inventory update.
A sale sells the whole stack. Verified live 2026-11-24 (Ydenia Philpott, Cotswold: bought a rowan lute for 80c, appraised
at 40c, sold back for 40c).

How the retail client reads it (daoc-re, from 1.130's code): each 0x17 replaces its page and opens the window; "Page x
of y" takes y from the last 0x17's page + 1, so pages must come in order; a page above 4 overruns the client's table. A
row is "name [price]", the price by window type (coins with zero parts left out and no mithril, "FREE" at 0; "N bp",
"N x", "N gbp", "N m"). The five coin boxes show the player's own money. BUY asks "You cannot use this item. Do you
really wish to buy it?" itself for an unusable item; the server never sends that question. Buy and sell wait 250 ms
after the last one; appraise doesn't. The window closes beyond 256 units of the merchant; closing sends nothing.

### Trainers

A right-click on the character's class trainer (or `/train`, C→S 0x7B with one byte 0) makes OpenDAoC send the trainer
window as a burst of S→C 0x7B, each `u8 count, u8 points, u8 code, u8 0` and then by code (OpenDAoC's order 0, 1, 4…,
3, 5):

```
code 0  count × (u8 index, u8 level, u8 level + 1, pascal name)          the trainable lines
code 1  count × (u8 index, u8 level, u8 cost, pascal name)               realm abilities (the old window's list)
code 4  u8 start index, then count pascal names                          skill names, numbered across all lines
code 3  50 bytes: spec points gained at levels 1–50 (OpenDAoC: 0 then 255s), then count × (u8 line index, u8 n,
        u8 autotrain = free levels, n × (u8 level (0 = 50), u16 BE icon, u8 page, u8 b4, u8 b5,
        [u16 BE when b4 = 200], u16 BE id))                              what each line gives at which level
code 5  count × (u8 level, u8 0, u8 max, max × u8 cost of each level, pascal name)   realm abilities and costs
C→S 0x53 TrainRequest (264 bytes, u32 BE): 8 line indices (code 3's; first unused 0xFFFFFFFF, later 0), 8 target levels
        (absolute; unchanged lines send their current level), 50 realm ability target levels (code 5 order)
```

How the retail client reads it (daoc-re, from 1.130's code): codes 0 and 1 open the window; the points byte is ignored
and the Available figures come from 0x91; a line's current level is code 0's third byte − 1 (an entry with 0 there gets
no slider; at most 8 sliders); code 3 block i pairs with the i-th slider line. A level costs its own number in points,
levels up to the autotrain byte free. TRAIN sends every line, unchecked; the server trains each changed line up to its
target ("You spend N points and specialize further in …"), then sends new points (0x91) and a new window. The
/RESPEC buttons send the chat commands `&respec all` / `realm` / `buy`; clicking a line's name asks 0xD8 type 9 (id the
row, or 50 + a realm ability's index). Verified live 2026-11-24 (Quitcheck at Captain Falron: Crossbows 2 → 3 for 3
points). OpenDAoC's trainer interaction can also hand out a free level (its free-level feature).

### Loot: picking up, dropping, destroying

```
S→C 0xD9 ObjectCreate        an item on the ground is a ground object; its flags as the client reads them (only the low byte
                             of OpenDAoC's u16): 0x01 floating, 0x02 vehicle, 0x04 lootable, 0x08 (a keep banner), 0x10 /
                             0x20 / both realm 1 / 2 / 3, 0x40 attached to a figure, 0x80 raised 1000 units
C→S 0xB5 PickUpRequest       1 byte (meaningless; we send 0): pick up the current target
C→S 0x80 DestroyItemRequest  u16 BE session id, u16 unwritten, u16 BE inventory slot, u16 unwritten
C→S 0xDD PlayerMoveItem      to slot 1 (the ground), from slot, count 0: drop an item
```

How the retail client uses them (daoc-re, from 1.130's code): a double click on the current target, when it is a ground
object (any: an item, a banner, a vehicle), sends 0xB5, and so does the Get key (G), unchecked; the server picks up the
target. OpenDAoC's handler reads x, y and two ids past the packet's end but goes by the target too. Nearest Loot (F7 /
H) targets the nearest ground object with the loot flag (in 0xD9, 0x04 alone: OpenDAoC's drops for their owner count;
in 0x12, 0x04 and 0x08), Target Object (F8 / Shift+H) any ground object but a grave, both within 1500 units 2-D in line
of sight, cycling within 1.5 s. Destroy (Shift+D) asks "Do you really wish to destroy this item?" about the selected
inventory item, weapons and worn items included (the server refuses those); dragging an inventory item out over the
world asks "Do you really wish to drop this item?". Both check the selection again on ACCEPT ("You no longer have the
proper item selected!"). The client says nothing of its own on a pick-up. *Verified live 2026-11-24 (Testjoe, a GM):
dropped a ferrite ram cladding ("You drop the ferrite ram cladding on the ground!"), F7 targeted it 30 units away, G
picked it up ("You get a ferrite ram cladding and put it in your backpack."); Shift+D destroyed two catapult stones
("You destroy the catapult stone.").*

### Boats and siege weapons

OpenDAoC sends every moving object with S→C 0x12 instead of 0xDA when it comes into view: boats (GameBoat, GameTaxiBoat),
siege weapons (ram, catapult, ballista, cauldron) and the master-level fonts, mines and storms (GameFont, GameMine,
GameStorm). As the retail client reads it (daoc-re, from 1.130's code):

```
S→C 0x12 MovingObjectCreate  u16 BE oid, u16 BE object tint/emblem (OpenDAoC 0), u16 BE heading, s16 BE z, u32 BE x, y,
                             u16 BE model (objects.csv row; 0xFFFF none, > 5499 → 0), u8 not read, u8 flags,
                             u16 BE vehicle emblem, u16 BE figurehead (1–14), u8 hull tint, u8 trim tint, u8, u8 (bit 0:
                             emblem + 0x10000), pascal name (≤ 47 bytes), u8 (non-zero: a u32 BE id follows)
flags   0x01 floating (not grounded), 0x02 vehicle, 0x04 + 0x08 lootable (Nearest Loot), 0x10 / 0x20 / 0x40 realm 1 / 2 / 3
```

OpenDAoC writes its flags as a u16, the object's type | realm | level × 0x200, with type 2 for all of them except the ram
(0x9602); the retail client reads only the low byte, so the type and level are lost and the vehicle bit and realm are what
count: every one of them, fonts, mines and storms included, is a vehicle to the client (0xA1 moves it, a repeat is
ignored, the look bytes are read). What
the object is (ship, ram, catapult) comes from its objects.csv row alone (the crafted oaken ram: 2601 "Medium Siege Ram",
`siege_ram_medium`), drawn at scale 1. It is a ground object: a name plate only when the row has Show Name (the rams
don't), click targets (0xB0), right click interacts (0x7A), double click picks up (0xB5); never a Target Enemy / Friend
candidate. With the vehicle bit, 0xA1 moves it like an NPC and resets its realm from 0xA1's realm bits each time. 0xA2
type 0 removes it at once, except a player boat (objects.csv Player Boat Flag), which stays 20 s first. A second 0x12 with
the same oid and model is ignored; another figure with that oid is replaced. *Verified live 2026-11-24 (Testjoe, a GM,
crafting an oaken ram in Cotswold): 0x12 with model 2601, flags word 0x9612 (byte 19: 0x12, vehicle + Albion), emblem 0,
drawn as the medium siege ram, targeted "the oaken ram", friendly.*

### Other players

OpenDAoC doesn't send another player in view by itself (only in a few cases: stealth ending, a player arriving). A
client that gets a player's 0xA9 position or 0xBA heading under a session id it hasn't seen created asks for it:

```
C→S 0xD5 CreatePlayerRequest u16 LE session id (we send it as u32 LE, as 0xBE's object request; the server reads 2
                             bytes). Answered with 0x4B PlayerCreate and the player's 0x15 equipment.
```

The opcode is 0xD5 (0x7D ^ 168); the server's handler describes itself as "0x7C", and a request sent as 0x7C goes
nowhere. *Verified live 2026-11-11: before the request, a player standing 100 units away (Quitcheck, seen from Testjoe)
never appeared; with it, it appears within a second.*

### Emotes

```
S→C 0xF9 EmoteAnimation  u16 BE object id, u8 emote, u8 0. Sent to every player in range, the emoter included (not to
                         one ignoring them); the chat line comes separately.
```

The emote is a row of the client's emote table: an animation slot, played once on the figure (none: the emote is only a
spell overlay, e.g. Level Up, Pray, Bind), and a spell whose effects and sound play over it. A figure moving faster than
32 units/s doesn't play it. Smile and Angry also hold the face's mood for 4 s. 200/201 are a siege weapon's load and fire
(`WorldView.Emotes`; those two aren't built yet; siege weapons are, see Siege weapons). *Checked 2026-11-28 by sending 0xF9 to a test NPC: dance and Level Up.*

### Riding

```
S→C 0x4E ControlledHorse  u16 BE player id, u8 horse id (0 = off the horse), u8 barding (bit 0x80: the next field is a
                          guild emblem), u16 BE barding colour or emblem, u8 saddle, u8 saddle colour. Sent to the rider
                          and everyone in range when they mount or dismount; the world-entry burst also ends with one.
S→C 0xC8 Riding           u16 BE rider id, u16 BE steed id, u8 1 mount / 0 dismount, u8 seat, 2 unused bytes. A steed or
                          seat the server placed: a horse NPC, a gryphon, a boat or siege seat.
```

A player's own horse is drawn by the client: the horse id is a row of the client's horse table, naming the creature model
to draw (an unknown id uses row 1). The rider sits at the horse's `saddle` point playing the Ride Horse animation, and the
horse walks or runs with the rider's speed. On a server steed the rider is placed at the steed's saddle (an object's seat
N at `saddle0<N+1>`) each frame and plays the steed's own ride animation (Boat Ride on an object). The client acts on 0xC8
only when it knows both objects (`WorldView.Riding`). Not built: the horse's coat colour, barding and saddle looks, and
which figure a heavy horse or a unicorn uses. *Checked 2026-11-28 by sending 0x4E and 0xC8 about test NPCs.*

Getting off: **C→S 0xC8 PlayerDismountRequest**, 8 bytes, all zero except byte 6 = 1 when the client itself takes the
player off a vehicle. The client sends it for `/dismount` (its own command, not sent as chat) and when a move key is
pressed while a steed carries the player ("You try to dismount."); we send that at most once a second. OpenDAoC reads
nothing from it: it dismounts the player from whatever they ride, or answers "You are not riding any steed!" (seen live
2026-12-16 on foot).

## Others moving

NPCs and other players get a position update now and then (an NPC about once a second while it walks, a running player
every 0.2 s); the client moves them itself in between.

```
S→C 0xA1 ObjectUpdate  (24 bytes, u16 BE words; OpenDAoC PacketLib168.SendObjectUpdate)
  w0  speed: bits 0-10 units/s, 0x800 backwards; bits 12-14 and 15 = z speed high bits and sign
  w1  heading & 0xFFF; bits 12-15 = z speed low bits (z speed = 7 bits x 4 units/s)
  w2 x, w3 destination x, w4 y, w5 destination y, w6 z, w7 destination z   (zone-local; no destination if its x or y is 0)
  w8  object id
  w9  object it faces and walks to (OpenDAoC: its attack target when standing in reach, 0xFFFF while chasing, else 0)
  b20 health %   b21 flags (0x04 / 0x08 = 9th bit of the zone / destination zone, 0x10 underwater, 0x20 flying,
                  0xC0 realm)   b22 zone   b23 destination zone
```

How our client moves them (retail's rules):
- **Positions are set as sent**, not blended. A grounded one then stands on the floor or terrain under it.
- **An NPC with a destination** faces it every frame and walks there at its speed. It stops within max(16, speed / 10)
  units.
- **An NPC with an object in w9** faces it and walks to within 64 units.
- **Anything else with speed** moves along its heading. Flyers and swimmers also move up or down at their z speed.
- **Headings** turn over 500 ms, the short way round.
- **Players (0xA9):**
  - A moving player sent within 64 units of where we have it keeps our x/y and takes only the new height.
  - Its heading turns over 500 ms only when the previous update came within 500 ms; otherwise it snaps.
  - It strafes sideways at 110 units/s (state flags 0x40 left, 0x80 right).
  - Heading bit 0x1000 = standing on the ground.
  - **Posture** is bits 2-4 of the state byte (0xBA: bits 0-2): 0 normal, 1 swim, 2 jump, 3 fly, 4 sit, 5 dead,
    6 riding, 7 climbing. Swimming strafes at 73 units/s.
- **The clip comes from the posture, then the sent speed:**
  - sit: Sit Down once, then Sit Idle; jump and fly: Jump, held (Land once on coming down standing still); climb: Ladder;
    swim: the figure's swim clips; dead: Death, held (also for a player first seen dead);
  - otherwise run above your own max speed (0xB6, normally 100), walk above 0, back below 0, and strafe left / right
    while standing;
  - played at rate = clamp(speed) / (stride × size / 100), with the figure's strides from the client's monster tables
    (`mpk strides`). Walk, run, back and strafe stop (rate 0) while a player is off the ground: falling mid-stride.
- **Our own posture goes in every 0xA9**, the 2 s keep-alive included: OpenDAoC never sends it itself, it relays the
  player's own byte. The server sits a player down (`/sit`, the quit timer) and says so in 0xAD's sitting byte; the
  client then sends 0x10 until the player moves, which stands them up on both sides.

*Measured live 2026-11-11 (Camelot Hills, `--motion-log`):*
- Wandering NPCs walk at 70 units/s. Over 600 updates, where the client had moved them landed a median 10 units from
  the server's next position (90%: 12). Standing in place instead would be 70-140 units off.
- A running player (191 units/s) landed 4-10 units off.

*Verified live 2026-11-12:* a player's `/sit` and `/stand`, seen by a second client: Normal → Sit (Sit Idle playing) and
back after 12 s, with no stand-up in between from the keep-alives.

## Groups

```
C→S 0x87 InviteToGroup       no payload: invites the current target (a player of our realm in no group; we lead our
                             group or have none). The server answers in chat.
S→C 0x81 Dialog              u8 0, u8 code (5 group invite, 3 guild invite, 6 a server script's question), u16 BE
                             data1 (a group invite: the inviter's session id), data2, data3, u16 BE (not read),
                             u8 type (0 OK, 1 yes/no), u8 wrap (1: wrap; 0: the text has its own line breaks),
                             the text, 0.
C→S 0x82 DialogResponse      u16 BE data1, data2, data3 (echoed), u8 code, u8 answer (1 yes / OK).
S→C 0x16 subcode 6           u8 6, u8 count, then per member: u8-length name, u8-length class ("NPC" for a pet),
                             u16 BE object id, u8 level. Leader first; the order is each member's index. Count 0: no
                             group (at world entry, and on leaving).
S→C 0x70 GroupMemberUpdate   records until a 0 byte. 0x20 | index: health, power, endurance percent, u8 state
                             (0x01 dead, 0x02 mezzed, 0x04 diseased, 0x08 poisoned, 0x10 link dead, 0x20 in another
                             region with the three values 0, 0x40 nearsighted). 0x80 | index: u8 count, then per
                             effect u8 0, u16 BE icon.
C→S 0x9F DisbandFromGroup    no payload: removes the current target if it is in our group and we lead it, else
                             ourselves.
```

*Verified live 2026-11-11 with two of our clients: Testjoe targeted Quitcheck and invited it; Quitcheck got the 0x81
("Testjoe has invited you to join\nhis group. Do you wish to join?", code 5, yes/no), answered yes, and both received
the two-member list (leader first) and 0x70 records; Testjoe's 0x9F with Quitcheck targeted removed it, and both
received count 0. The layouts follow OpenDAoC @f0aaa1e (the 1.127e capture has no group packets).*

## Swimming

The client sends 0xA9 with state flag 0x04 while it swims; other clients see it in the relayed position.
OpenDAoC 2026.09.36 stores the flags for 1.127 clients and doesn't otherwise act on them: its swimming
property, which skips fall damage, is set only by the pre-1.124 handler. So a client that falls into deep
water must not set the landing bit, or the server charges the fall. 0xB6's third byte is the player's
water speed bonus. *Verified live 2026-11-07* (eodtest2: swam in the Camelot Hills river, no complaint from
the server).

## Death and release

```
S→C 0xAE PlayerDeath         u16 BE victim, u16 BE killer (0: none, e.g. a fall), 4 zero bytes
S→C 0xF3 TimerWindow         u16 BE seconds, u8 title length, u8 1, title ("Release Timer", 900 s);
                             close: 00 00 00 00
S→C 0xAD CharacterStatus     health %, mana %, sitting (2), endurance %, concentration %, 0, then u16 BE
                             max mana, max endurance, max concentration, max health, health, endurance,
                             mana, concentration
C→S 0xAF "&release"          (as any command: 00 + text + 00)
S→C 0x89 PlayerRevive        u16 BE object id, 2 zero bytes
```

On death the server sends the kill messages (chat 0x16 "X was just killed!", 0x15 "You have died. Type
/release …"), 0xF3, 0xAE and 0xAD with health 0. While dead the client sends each 0xA9 with state flags
0x14 (sitting + swimming: OpenDAoC's DEAD, accepted only at 0 health), speed 0 and health 0, and doesn't
move; retail also clears its target (0xB0 with 0). After "&release" the server counts down a few seconds,
then closes the timer, says "Your surroundings suddenly change!", moves the player to the bind point (0x04,
or 0xB1 + 0xB7 for another region) and sends 0x89 and an 0xAD at full health. OpenDAoC charges fall
damage of at most 99% of maximum health per landing, so a second big fall kills. *Verified live
2026-11-07* (eodtest2/Quitcheck at Prydwen Keep: two 140 m drops, died, released to the bind point,
revived).

## The character's points, money and identity

```
S→C 0x91 CharacterPoints     u32 BE realm points, u16 BE level progress ‰, u16 BE spec points,
                             u32 BE bounty points, u16 BE realm spec points, u16 BE champion progress ‰,
                             then u64 LITTLE-endian: experience, experience for the next level,
                             champion experience, its next level (OpenDAoC: 0, 0). 48 bytes.
S→C 0xFA MoneyUpdate         u8 copper, u8 silver, u16 BE gold, u16 BE mithril, u16 BE platinum
                             (100 c = 1 s, 100 s = 1 g, 1000 g = 1 p, 1000 p = 1 m)
S→C 0x16 VariousUpdate, 3    head 03 0F 00 00, then fifteen pairs of a byte and a u8-length string:
                             level + name; max health high byte + class; max health low byte + profession;
                             0 + level title; realm level + realm title; realm spec points + base class;
                             house number high byte + guild; house low byte + last name; master level + 1
                             + race; 0 + guild rank; 0 + crafting skill; 0 + crafting title; 0 + master
                             level title; 0 + custom title; champion level + 1 (0 if none) + champion title
```

Realm level 40 is rank 5L0 (rank = level / 10 + 1, the remainder after the L). OpenDAoC writes "None" for a
string the client should hide.

The other 0x16 subcodes at world entry (all four head bytes: subcode, entry count, subtype, a fourth):

```
0x16, 1  usable skills, paged    head 01, count, subtype (99: more pages follow, 3: last), first index;
                                 each: u8 level, u16 BE id, u8 page (0 spec, 1 ability, 2 style, 3 spell,
                                 4 song, 5 ability-spell, 6 realm ability), u16 BE special, u8 bonus,
                                 u16 BE icon, u8-length name. A page starting at index 0 restarts the list.
0x16, 2  list-caster spell lines head 02, entries + 1, 2, line number; the line (u16 LE 0, u16 BE id, u16 BE 0,
                                 name), then each entry: u16 LITTLE-endian level word (low byte the level,
                                 high byte 1 an ability, 2 a style, 0 a spell), u16 BE id, u16 BE icon, name.
                                 Footer: 02 00 63 00 (subtype 99) ends the lines.
0x16, 5  weapon and armour       05 06 00 00, then weapon damage × 100, weapon skill and armour factor, each
                                 as high byte, 0, low byte, 0 (1.126+)
0x16, 8  crafting skills         08, count, 03, 00; each: u16 BE points, u8 icon, u32 BE 1, name
```

"Special" is a spell's specialisation (its index in this list; 0xFF a song, 0xFE none) or a style's opening
requirement; "bonus" a specialisation's added levels or a style's specialisation. The server sends the
skill list again whenever a skill changes. *Checked against the RustDAoC 1.127e capture (a level 50 Paladin: every field
decodes and rebuilds byte for byte) and live 2026-11-09 (eodtest2/Quitcheck at world entry: one 0x16/3,
one 0xFA, three 0x91, XP 0 of 50 at level 1; the skill list twice: 3 specialisations and 7 abilities,
no spell lines, 14 crafting skills). A list caster's spell lines are so far checked only against bytes built
in OpenDAoC's layout.*

Stats and resists share one packet, told apart by the byte at offset 72:

```
S→C 0xFB StatsUpdate (78)    five columns of nine places: base (u16 BE), buffs and debuffs (signed u16 BE),
                             item bonuses (u16 BE), item cap (u8), realm-ability bonus (u8); then u8 kind
                             (00 stats, FF resists), u8 constitution lost to deaths, u16 BE max health
                             (stats only), u16 0.
  stats order                strength, dexterity, constitution, quickness, intelligence, piety, empathy,
                             charisma (ninth place 0)
  resists order              crush, slash, thrust, heat, cold, matter, body, spirit, energy (base = racial)
```

The character has base + buffs + min(items, cap) + realm abilities: the server writes the buff column as what is
left once those are taken off its own total. *Checked against the RustDAoC 1.127e capture (both kinds decode and
rebuild byte for byte; a Briton's racial resists) and live 2026-11-11 (eodtest2/Quitcheck and Spellcheck).*

## Inventory

```
S→C 0x02 InventoryUpdate     count, 0, visibility (0x01 cloak hidden, 0x02 helm hidden), hood (bit 0) | active
                             quiver (bits 4–7), visible weapon slots, window (0 update, 1 all equipment, 2 the rest,
                             3+ a vault, merchant or other window), then count × (u8 slot, item)
  item (1.124+)              u16 0, level, value 1, value 2, hand << 6, damage type << 6 | object type, 0,
                             u16 BE weight (tenths of a pound), condition %, durability %, quality %, bonus %,
                             bonus level, u16 BE model (objects.csv row), extension, u16 BE colour or emblem,
                             flags (0x02 salvage, 0x04 craft, 0x08 / 0x10: a spell follows, u16 BE icon + u8-length
                             name), u16 BE effect, u8-length name. An empty slot: the same 24 bytes, all 0.
  values by object type      weapon: DPS × 10, speed × 10; armour: AF, absorption %; shield: size, DPS × 10;
                             arrows, bolts, poison: count, …; generic items: count (low, high byte)
S→C 0xBD Encumbrance         u16 BE can carry, u16 BE carried (pounds)
C→S 0xDD PlayerMoveItem      u16 0, u16 BE to-slot, u16 BE from-slot, u16 BE count (0: the whole stack)
```

Slots: 10–13 right hand, left hand, two-handed, ranged; 21–37 the armour and jewellery (21 helm, 22 hands, 23 feet,
24 jewellery, 25 torso, 26 cloak, 27 legs, 28 arms, 29 neck, 32 waist, 33/34 wrists, 35/36 rings, 37 mythical);
40–79 the backpack. A move to slot 100 lets the server choose where the item is worn. The server answers a move
with 0x02 for both slots (or a chat line saying why not); moving an item out of a weapon slot sheathes it, into one
wields it. *Checked against the RustDAoC 1.127e capture (both 0x02 packets, a cloak with two spells, and 0xBD decode
and rebuild byte for byte) and live 2026-11-11 (Quitcheck: sword 10 → 41 → 10, helm 21 → 42 → 100 → back on).*

### An item's details

The client's small item window (selected with a right-click) is filled from the 0x02 item data it already holds and
sends nothing. Its INFO, REPAIR, CRAFT and SALVAGE buttons, and its use entries, do:

```
C→S 0xD8 DetailRequest       u16 BE type, 2 bytes (not read), u32 BE id, u32 BE extra (12 bytes). Types: 1 an
                             inventory item (id = slot), 100 repair, 101 self-craft, 102 salvage (id = slot).
                             OpenDAoC reads u16 type, u32, u16 id: the id's low 16 bits.
S→C 0xC4 DetailWindow        u8 mode (0 a description, 1 statistics and titles), u8 more (not 0: the next 0xC4
                             continues this window), u8-length caption, then (u8 line number, u8-length text)
                             pairs, then 0. The lines are shown in order in a scrolling window titled with the caption.
C→S 0x71 UseSlot type 1 / 2  use the item's first or second use spell (type 0: a plain use)
```

Crafting itself is **C→S 0xED CraftRequest**: u16 BE recipe id (a row of the server's crafted-item table); the server
answers in chat and with a progress bar when crafting starts, and only logs an unknown id (`CraftPackets.cs`,
`ClientSession.CraftAsync`).

Salvage and self-craft only apply to backpack items (40–79); the client refuses others itself. *The request's layout
matches the one 0xD8 in the RustDAoC 1.127e capture (a spell delve, type 24); live 2026-11-11, INFO on Quitcheck's
practice sword (slot 10) brought a 13-line 0xC4 titled "practice sword".*

### A spell's or style's details

The item window describes a spell or style too, from its 0x16 entry (name, level, a style's opening) and from a
structured record the server keeps for it:

```
C→S 0xD8 DetailRequest       as above, type 24 spell, 25 style, 26 song, 27 realm ability, 28 ability; id = the
                             thing's id in its 0x16 entry (OpenDAoC's InternalID).
S→C 0xD8 DelveInfo           one string and a 0 byte: (Kind (key "value")(key "value")…). Kinds: Spell, Style,
                             Song, RealmAbility, Ability. No escaping; values may hold line breaks; empty and "0"
                             values are left out. A song is answered with its Song record, then its Spell record.
```

Spell keys (OpenDAoC): Function, Index, Name, cast_timer (the cast time less 2000 ms, only for casts of 2 s or more),
instant, damage_type, level, power_cost (negative: a percentage), cost_type, range, duration (seconds), dur_type,
timer_value (recast, seconds), target, radius, concentration_points, frequency, delve_string. Style keys: Index (as a
signed 16-bit number), OpeningStyle, FollowupStyle, Name, Icon, Level, Fatigue, DefensiveMod, AttackMod, OpeningDamage,
OpeningType, OpeningResult, Hidden, OpeningNumber, Weapon, SpecialNumber (the spell it fires), SpecialType.

OpenDAoC answers each (type, id) once an hour per connection, so the client keeps what it gets (we keep it for the
connection, across region changes). At world entry it sends every ability's, style's and list spell's record unasked.
A style's 0x16 entry gives its opening in its Special word: 0x100 none; a low byte under 100 the result of our last
attack (7: after a style, whose index from the first non-specialisation entry + 100 is the high byte); 100+ the
enemy's last attack; 200+ a position (0 behind, 1 side, 2 front). *The record layout matches the one 0xD8 in the
RustDAoC 1.127e capture (Tornado's Dance, Index 30125, the answer to that capture's type-24 request); live 2026-11-11,
Quitcheck's Stun style (its stun spell came on request, type 24) and Spellcheck's Ruby Shield.*

## Using skills and spells

```
C→S 0xBB UseSkill   x, y, z, speed (f32 LE), u16 BE heading (no on-ground bit), u16 BE flags,
                    u8 index, u8 type, 2 zero bytes. Type 0: a specialisation, index into the whole
                    usable-skill list; otherwise the index counts from the first entry that isn't a
                    specialisation (we send the entry's page as the type; the server only tests > 0).
C→S 0x7D UseSpell   the same, with u8 spell level, u8 spell-line number (list casters' lines, 0x16/2);
                    the server picks the line's first entry of that level.
C→S 0x71 UseSlot    the same, with u8 slot, u8 type (retail: 0).
S→C 0xD6 Disable    u16 BE seconds, u8 count, u8 kind. Kind 1 (skills): count × (u16 BE index from the
                    first non-specialisation, u16 BE seconds). Kind 2 (list spells, one packet per
                    duration): count × (u8 line, u8 entry index). 0 seconds: usable again.
```

Flags as OpenDAoC reads them: 0x4000 strafing, 0x2000 or 0x8000 a target in view, 0x1000 a ground target in
view. Retail 1.127's UseSlot is 24 bytes (the two trailing zeros included) with flags 0 when it has no target;
what it sets with a target is open (C12). We send 0xA000 (both bits, as retail sets them) only while a target is
selected and our line-of-sight ray reaches it (see Target in view above), 0x1000 with a ground target in view, and 0x4000
while moving (retail sets it whenever the player moves). *Verified live
2026-11-09 (eodtest2/Spellcheck, a level 20 Wizard): 0x7D cast Cobalt Shield (Enhanced) ("You begin casting
…", "A crystal shield covers you"), 0xBB used Sprint (index 0, type 1: "You prepare to sprint!"); at world
entry the server sends 0xD6 with 0 seconds for every skill and list spell, both kinds.*

### Casting, effects and concentration

```
S→C 0x72 SpellCastAnimation  u16 BE caster id, u16 BE spell (a spells.csv row), u16 BE cast time (×100 ms; 0 instant), u16 0
S→C 0x73 InterruptSpellCast  u16 BE caster id, u16 BE animation tag (OpenDAoC: 1)
S→C 0x1B SpellEffectAnimation u16 BE caster, spell, target, bolt time (×100 ms), u8 pulse, u8 result (1 hit, 0 resisted,
                             2 hit without buildup, 3 resisted without buildup, 4 resisted, seen twice as far), u16 (unread)
S→C 0x7F UpdateIcons         u8 count, u8 -, u8 redraw (0: stored, not drawn), u8 -, then the changed slots only:
                             u8 slot, u8 source (0xFF: the u16 is an icon id, else a spells.csv row), u8 immunity,
                             u16 BE icon, u16 BE seconds left (0: no timer), u16 BE tooltip id, u8 negative, pascal name
                             (empty: the slot is cleared)
S→C 0x75 ConcentrationList   u8 count, 3 bytes, then per buff u8 index, u8 0, u8 concentration, u16 BE spell, pascal name,
                             pascal owner; each one replaces the list
C→S 0x76 RemoveConcentration 4 bytes: the row (0–49), 3 unwritten
C→S 0xF8 PlayerCancelsEffect 4 bytes: u16 BE tooltip id from 0x7F, 2 unwritten
```

How the retail client uses them (daoc-re, from 1.130's code): there is **no cast bar**: 0x72 plays the spell's
animations, effects and sounds on the caster, ours as anyone's, and the client prints nothing of its own for 0x72, 0x1B
or 0x73 (OpenDAoC's "You begin casting …" lines are its own chat). Before sending 0x7D the client drops a second use of
the same quickbar slot within 250 ms, and refuses a spell whose line's recast has more than 1 s left ("You must wait …
to recast this type of spell."); it has no "already casting" check. The effect icons (slots 0–74, 32 × 32, a grid set
in the options) count down locally from each slot's seconds; Shift + right-click on one sends 0xF8, buffs and debuffs
alike. The concentration window lists each buff's icon and whom it is on, with 0xAD's concentration percent as its bar;
0x75 never opens it.

OpenDAoC sends 0x73 when the caster moves during a cast ("You move and interrupt your spellcast!"), and a cast asked
during another is queued by the server ("You prepare this spell as a follow up!"). *Verified live 2026-11-24
(Spellcheck): 0x72 with 2800 ms for Ruby Shield (Enhanced), its 0x1B (result 1, bolt 0) and a 0x7F slot (1200 s, tooltip
4); moving mid-cast gave 0x73; 0xF8 with tooltip 4 ended the buff ("Your crystal shield fades.") and the server cleared
its slot. At world entry a saved buff comes back as a 0x1B and a 0x7F.*

## Attack mode

**C→S 0x74** (`PlayerAttackRequestHandler`): `u8 start` (1 attack, 0 stop), `u8 asked` (0 when the
player pressed the key, 1 when the client itself stops), then two zero bytes: retail sends 4 bytes (`01 00 00 00` to
start), and OpenDAoC reads the first two. The server starts only an attack the player asked for; with a ranged weapon
readied it refuses melee mode. While in attack mode, our own C→S 0xA9 health byte carries 0x80, as retail's does.

**S→C 0x74 AttackMode** (`PacketLib168.SendAttackMode`): `u8 on`, then 3 zero bytes. Sent when the
server's attack state changes: in answer to the request, and when it ends attack mode itself. No target
is needed ("You enter combat mode but have no target!"). The 1.127e recording has two, both off.

**Other players** carry it in their position and heading updates: bit 0x80 of the health byte (the low
seven bits are the health percent). Both are "UDP" packets that OpenDAoC sends over TCP to a client
that hasn't confirmed UDP (our 0xBF sends 0).

S→C **0xA9 PlayerPosition** (1.127, `PlayerPositionUpdateHandler.CreateOutPak1127`), 40 bytes:

```
f32 LE x, y, z           region-global
f32 LE speed, fall speed
u16 BE session id, object id, zone id
u8 state flags, u8 0, u16 BE steed seat
u16 BE heading           low 12 bits
u8 action flags, u8 roleplay flag, u8 0
u8 health                0x80 = attack mode
u8 mana %, u8 endurance %, u16 0
```

S→C **0xBA PlayerHeading** (1.127, `PlayerHeadingUpdateHandler.CreateOutPak1127`), keyed by session id
(the player's 0x4B gives both ids): `u16 BE session`, `u16 BE target` (0), `u16 BE heading`,
`u8 steed seat`, `u8 action flags`, `u8 0`, `u8 state flags`, `u8 health`, `u8 mana %`,
`u8 endurance %`, `u8 0`. Its state flags are 0xA9's shifted right by 2, without the strafe bits: the posture is the
low 3 bits.

*Verified live (2026-11-05):* our own 0x74 on and off. Other players' bit is from the server's writer,
not yet seen with a second player.

## Combat

**S→C 0xBC CombatAnimation** (`PacketLib186.SendCombatAnimation`), 14 bytes, one per swing to everyone in view:

```
u16 BE attacker id       0: none (a bleed), or out of range / unseen by the defender
u16 BE defender id
u16 BE weapon model      the attacker's (an objects.csv id); 0 for creatures and spells
u16 BE shield model      the defender's; the retail client doesn't read it
u16 LE style             a style id 1-15999, or a code: 0x3E81 left hand, 0x3E82 both hands (dual wield),
                         0x3E80 / 0x3E86 ranged prepare, 0x3E83 / 0x3E87 ranged shoot
u8 time                  ranged only, 100 ms units (the arrow's flight)
u8 result                0 miss, 1 parry, 2 block, 3 evade, 4 fumble, 0x0A hit, 0x0B styled hit;
                         0x14 a hit with no swing (traps, area abilities, siege)
u8 defender health %
u8 0
```

The style is the one little-endian field. What the client draws from it:

- **The attacker's swing:** none without an attacker or for 0x14. Our own swing shows only when the defender is our current target.
- **The swing's clip:** the attacker's weapon picks a set of three swings, and the client chooses one of the three at random. A style plays its own clip instead.
- **The defender's reaction, about 400 ms later:**
  - a parry, block or evade, chosen by the defender's own weapon;
  - a flinch on a hit (0x0A and up).
- **Health:** the defender's health % refreshes its target window.
- **Being hit with no target:** the attacker becomes your target.
- **Death** comes from the death packets, not from 0xBC.

*Verified live (2026-11-16):* a level 20 Armsman against a putrid zombie: our sword (weapon model 3) and the zombie's bare swings
(model 0), results 0 miss, 1 parry, 3 evade and 0x0A hit, style 0, and the defender's health falling with each hit (83% to
15%). A player must face its target: otherwise the server answers "The putrid zombie is not in view!" and sends no 0xBC.

## Logging out

Closing the socket while "playing" makes the character link-dead: it stays in the world for 60 s
and logins in the meantime are refused (0x2C, 0x11 AccountIsInLogoutProcedure). A clean logout:

1. **0xAF CommandRequest** (C→S): `00`, the command text with `&` for `/`, `00`. Here `&quit`.
   (The 1.127 server skips one byte, then reads the text.)
2. Keep sending 0xA9 and 0xA3: the server's quit timer runs **20 s** (up to 60 s after combat;
   immediate for GM accounts or with `disable_quit_timer`, so a GM test account never sees the
   timer or the sitting below; 0xA4 follows the `&quit` at once). It sits the character down
   (0xAD status, sitting byte `02`; chat "You will quit after sitting for 20 seconds", then a
   countdown every 5 s) and also sends the `/stats` summary as a chat line. It refuses to start
   while the last 0xA9 had a speed ("You must be standing still to quit."), and refuses the same way when
   the character is dead, mounted, crafting or in an instance: a refusal is that one chat line and nothing
   else (no sitting, no timer, no 0xA4), so a client waiting only for 0xA4 waits forever. Ours treats a quit
   with neither 0xA4 nor the sitting 0xAD within 3 s as refused (L14). The timer stops on death,
   link death, crafting, or when the character stands up. **Moving stands the character up:** the
   first 0xA9 with a new X/Y (`PlayerMovementComponent.UpdatePosition` → `OnPlayerMove`) gets
   "You stand up." and "You are no longer waiting to quit.", so a client only has to stop waiting.
   A turn or a jump in place (Z only) doesn't. `/stand` or **0xC7 PlayerSitRequest** `00` also
   stands up; sent after moving it only earns "You are not sitting!".
3. **0xA4 Quit** (S→C, `PacketLib168.SendPlayerQuit`): `00` = back to the character screen (`01` =
   leave the game), then the character's level. The character is saved and removed.
4. **Request 0xFC for the realm.** Until then the server still treats the connection as "playing",
   and disconnecting right after 0xA4 still triggers link death (L9). After the listing the
   connection is at the character screen and closing it is a normal logout.

*Verified live* (2026-11-05, player account, `DaocCli --enter 0 --quit-checks`): quit after 20.1 s
and back at the character screen; quit then moving after 5 s calls it off (no 0xA4 in the next 30 s);
a second quit after that works; a quit sent while running is refused at once. An immediate new login
after a quit is accepted. Refusals verified live 2026-12-09 (Godot client, player account): a quit while running and a
quit while dead each got the server's line and play went on; a later quit standing still worked.

## Weather

S→C 0x92 Weather (`Packets/WeatherPackets.cs`; OpenDAoC's `PacketLib168.SendWeather`, sent when a region's storm starts or
stops and to a player entering the region). 16 bytes, all big-endian: front x u32, width u32, fade distance u16, speed u16
(units per real second; 0 clears the weather), intensity u16 (a percentage; OpenDAoC sends up to 120), then a u16 nobody
reads. The packet is ignored in zone 209.

The storm is a band from x − width to x over the whole y axis, moving toward +x at its speed; only the player's x
matters (`Session/Storm.cs`). With d the player's depth into the band from the nearer edge and r = min(d / fade, 1):
- the sky weight r × intensity blends the sky file's clear state into its stormy one (canopy, clouds, lights, fog colour)
  and pulls the view in: a clip over 4000 units moves toward 4000, the fogged share toward all of it;
- past a quarter of the fade, (r − 0.25) × 4/3 × intensity is the precipitation, rain or snow by the zone's temperature
  (`zones.dat [zoneNNN] temperature`, default 40, eased toward at 1° a second): 41–60 rain, 30–40 a mix, below 30 snow,
  61–69 less rain, 70 or more no weather at all.

Ours (not in the note): intensity is capped at 100, and r at 1 for the precipitation too. Not built: rain stopping under
roofs (the models' `.nhd` cover grids).

## Where OpenDAoC and the retail client disagree

Some server packets are written by OpenDAoC differently from how the retail 1.127/1.130 client reads them. The rule
for our client: **read each packet as the retail client does** (fixes are planned on the server side), and tolerate
what the server sends today where that costs nothing. This table maps each known difference to our code; it is static
knowledge, not yet checked live, unless the last column says so. Updated 2026-12-21.

**Short packets.** The retail client reads into a buffer it never clears, so a packet shorter than its layout reads
leftovers rather than failing. Ours never reads past the end: `PayloadReader` throws, and `NetworkBridge` drops the
whole packet and logs `failed to parse`. Parsers that know a writer may stop early read what is there (0x4B's
strings). Next: where a whole dropped packet would hide something visible, give missing trailing fields defaults
instead.

| Packet | Retail client | OpenDAoC today | Ours | Status |
|---|---|---|---|---|
| 0xE1 object delete | Removes **players only**; the second u16 isn't read | Despawns go out as 0xA2. 0xE1 is sent when a player goes stealthed, and as the answer to a target (0xB0) or interact request for an object id the server doesn't have or that is out of range, which can be an NPC's or an object's | Removes any entity (`NetworkBridge` → `ObjectRemoved`) | Different on purpose: for an NPC it drops a figure the server says isn't there; retail keeps it until its own 10 s / 6000-unit removal |
| 0xA2 remove object | Type 0 = removed with the death effect: a near NPC becomes a corpse (its Death clip, any hover height settled to 0 over 1 s, a sound from its sound set) and stays about 20 s, no longer reached by its id (a new NPC with the same id is a new figure; the client's timeouts skip it); players, NPCs beyond about 4000 units and most objects go at once. 1 = remove a non-player at once (not a player or a corpse), 2 = remove a player at once. Every removal clears the target and stops the figure's sounds and effects | Every removal from view (out of range, despawn, an NPC moved by the server); type 2 for a player, 1 for a living NPC, 0 for a dead NPC or an object | Type 0 on an NPC within 4000 units leaves a corpse for 20 s (`WorldView.Entities` `OnObjectRemoved`, `UpdateCorpses`): death clip, settled to the ground, nameplate hidden, out of `_entities` so no id reaches it; everything else is removed at once and the target cleared | ✅ checked 2026-11-15 with two test creatures (`--npc 425,8 --corpse 10`: lying for 20 s, then gone). Not done: the death sound (no audio yet); what retail does when the 20 s end is unknown, so ours just removes it |
| 0x4B player create, mounted | Horse block 5 bytes: horse id, barding, barding colour (u8), saddle, saddle colour | 6 bytes, so the saddle fields arrive shifted | Horse block not read (`PlayerCreate.Parse` stops after the title strings) | Gap: riding is built (0x4E, 0xC8), so a player already mounted when they come into view is drawn without their horse. Next: read the block as 5 bytes |
| 0x70 group icons | The u16 is a **spell id**; the icon comes from the spell table | Writes the effect's `Icon` (a spell's icon id; abilities a fixed icon id) | Reads it as a spell id (`WorldView.Group` → `IconKind.Spell`) | Matches retail |
| 0x88 pet icons | The u16 is a spell id, at most 6 drawn | As 0x70, up to 8 | Spell ids, 6 drawn (`WorldView.Pet`) | Matches retail |
| 0x02 inventory, house vault (window 4) | Caption "House Vault %u" from bytes 2–3 as one big-endian u16 | Byte 2 carries the cloak/helm bits, so the number is wrong | Windows above 2 are ignored (`Inventory.Apply`) | Not built. Read bytes 2–3 as the vault number for window 4 |
| 0xAF types 0xCA/0xCB | Centre-screen text, also added to chat as Say | Used for system messages | Centre text and chat (`ChatRules.Centre`, `WorldView.ChatWindow`) | ✅ matches retail |
| 0x4C visual effect | Sub-codes 1–8 and 0xB–0xF; 9 ignored | Sends 9 for "free level" | Only kind 7 (quest glyph) used; others ignored | ✅ (9 ignored as retail) |
| 0xC5 friends list | Replaces the whole online-friends list (up to 40 names) | Sent with one name when a friend logs in or is added | Replaces the list (`FriendsList`, `WorldView.Friends`), so against OpenDAoC it shows only the latest friend | ✅ live 2026-11-28 (packets sent to a test character) |
| 0xC6 friend | One name; flag 1 adds it ("Your friend %s just entered the game."), 0 removes it ("…just left the game.") | Flag 0 also for `/friend remove` | As retail, both chat lines (`FriendChange`) | ✅ live 2026-11-28 |
| 0x61 keep component interact | Health %, levels shown +1, type bits; guild name in a fixed 32-byte field, then a flag at +0x27 (non-zero: siege-tower window, zero: keep window) | Variable-length name; the packet ends early | Not handled | Not built (RvR) |
| 0x62 keep claim | Levels shown +1 | Raw levels, one too high | Not handled | Not built |
| 0x6C/0x6D keep components | Flag bit 0 broken, bit 1 climbable, bit 2 (tower) raised; 0x6D health 0xC7 = unchanged | A raised tower sent as 0x06, which reads as climbable | Parsed (`KeepComponentInfo`, `KeepComponentDetail`) and drawn (`WorldView.Keeps`); flags read as retail, bit 2 raises a tower | Built 2026-11-18 (M11); follows retail |
| 0xDB model change | Object id, model (u16 BE), size byte, then for NPCs byte 5 bit 0 = torch | Size as a u32 LE (0 for players); torch always 0 | Changes the figure in place: name plate, target and movement kept, pick shape rebuilt; size applied to NPCs only (`WorldView.ModelChange`). Torch read, not drawn; our own figure isn't changed | ✅ checked 2026-11-28 by sending 0xDB to a test NPC |
| 0x8D model type change | Applied to the player's own character only | Sent to everyone in range | Applied to our own character only (`WorldView.ModelChange`) | Matches retail |
| 0xD2 garden | Byte 5 bit 0 = house occupied | 0x80 / 0x00 | Not handled | Not built (housing) |
| 0xE3 siege animation | Sets the target's health % from byte +0x19 | 0 during Loading | Parsed (`SiegeAnimation`); the target's health isn't shown | Not built (target health) |
| 0xF5 siege window (S→C) | Ammo rows from +0x10, the title after them; a row slot byte above 0x13 drops the packet; at most 20 rows | Title first, then the rows (`PacketLib173`) | Reads the server's order (`SiegeWindow.Parse`), no slot check | Retail and OpenDAoC disagree; we follow the server |
| 0xF5 siege command (C→S) | 16 bytes; LOAD's parameter = selected row − 1; one command a second | Reads u16, command, parameter; Load stores the parameter as its ammo slot | 16 bytes, one a second; LOAD sends the slot byte the server wrote | LOAD follows the server's convention |
| 0x7B trainer, champion type 2 | Kind 3 = spell id, 2 = style id, others icon id | Icons for all kinds; link bytes 0 | Not handled | Not built |
| 0x17/0x1F merchant, market | Item names at most 47 bytes; a longer one drops the page | No limit | 0x17 handled (merchant window, M13) | Ours keeps the page and the whole name; 0x1F (market) not handled |
| 0x12 moving object flags | Bytes 18–19 are read raw and only byte 19 is used: 0x01 floating, 0x02 vehicle, 0x04 + 0x08 lootable, 0x10 / 0x20 / 0x40 realm. Byte 18 is never read. What the object is comes from its model (an objects.csv row) | Writes a u16 BE: its type (2 for every moving object, boats, siege weapons and master-level fonts, mines and storms, except 0x9602 for the ram; DOL's comment, not what the code sends: 0x7D42 catapult, 0x9602–0x9622 ballista) \| realm \| level × 0x200, so byte 18 holds the type's high byte or'd with the level, and the type's low bits overlap the realm bits | Reads byte 19 only (`MovingObjectCreate`); keeps byte 18 as `Unread` | ✅ checked 2026-11-24 with a crafted ram (0x9612: vehicle + Albion). Harmless today: OpenDAoC's types all have 0x02 and no realm bits in their low byte. Where DOL's type values came from, and whether any retail server sends byte 18, is open (no retail 0x12 seen) |
| 0x75 concentration list | Each entry's u16 is a **spell id**; the icon comes from that spells.csv row | Writes the effect's `Icon` | Reads it as a spell id (`ConcentrationEntry.Spell`) | Follows retail. Not checked live (no concentration caster yet): with OpenDAoC's icons the window may show other icons until the server sends spell ids |

Client features the server could use later: NPC create (0xDA) flags2 0x40 (face and hair from a number, not the
name) and 0x20 (a water mob, not targetable from above the water), which our `NpcCreate.Flags2` doesn't read yet;
0xEE object data update (name, guild, last name in place; ours applies it, `WorldView.ModelChange`); an "@@" prefix on player chat lines, which `ChatRules`
already reads to find the sender; war-map relic bits.

## Code map

| Topic | Code | Tests |
|---|---|---|
| Framing, checksum | `Net/ClientPacket.cs`, `Net/ServerPacket.cs`, `Net/Checksum.cs` | `CaptureFramingTests`, `ChecksumTests` |
| Login | `Packets/LoginPackets.cs` | `LoginPacketTests` |
| Character screen | `Packets/CharacterPackets.cs` | `CharacterPacketTests`, `CharacterCreateTests` |
| World, keep-alive, server moves, logout | `Packets/WorldPackets.cs`, `World/Zones.cs` | `WorldPacketTests` |
| Attack mode, swings, other players' moves | `Packets/CombatPackets.cs`, `Packets/WorldEntityPackets.cs` | `CombatPacketTests` |
| Groups, dialogs | `Packets/GroupPackets.cs`, `World/GroupState.cs` | `GroupPacketTests` |
| Item, spell and style details | `Packets/DetailPackets.cs`, `World/ItemInfo.cs`, `World/DelveText.cs`, `World/DelveCache.cs` | `DetailPacketTests`, `DelveTests` |
| Chat, friends, the Community window | `Packets/ChatPackets.cs`, `Packets/FriendsPackets.cs`, `Session/SocialState.cs` | `ChatPacketTests`, `FriendsPacketTests`, `SocialStateTests` |
| Vitals, stats, skills, character info | `Packets/VitalsPackets.cs`, `Packets/StatsPackets.cs`, `Packets/SkillPackets.cs`, `Packets/CharacterInfoPackets.cs` | `VitalsPacketTests`, `StatsPacketTests`, `SkillPacketTests`, `CharacterInfoPacketTests` |
| Using skills and spells, casting, effects | `Packets/UsePackets.cs`, `Packets/CastingPackets.cs` | `UsePacketTests`, `CastingPacketTests` |
| Inventory, equipment, loot, trade | `Packets/InventoryPackets.cs`, `Packets/EquipmentPackets.cs`, `Packets/LootPackets.cs`, `Packets/TradePackets.cs` | `InventoryPacketTests`, `LootPacketTests`, `TradePacketTests` |
| Merchants, trainers, crafting, quests | `Packets/MerchantPackets.cs`, `Packets/TrainerPackets.cs`, `Packets/CraftPackets.cs`, `Packets/QuestPackets.cs` | `MerchantPacketTests`, `TrainerPacketTests`, `CraftPacketTests`, `QuestPacketTests` |
| Pets, ground target, doors, moving objects | `Packets/PetPackets.cs`, `Packets/GroundTargetPackets.cs`, `Packets/DoorPackets.cs`, `Packets/MovingObjectPackets.cs` | `PetPacketTests`, `GroundTargetPacketTests`, `DoorPacketTests`, `MovingObjectPacketTests` |
| Keeps, hookpoints, siege weapons | `Packets/KeepPackets.cs`, `Packets/SiegePackets.cs` | `KeepPacketTests`, `KeepReplayTests`, `SiegePacketTests` |
| Sound, time of day | `Packets/SoundPackets.cs`, `Packets/TimePackets.cs` | `SoundPacketTests`, `GameClockTests` |
| Session flow | `Session/ClientSession.cs`, `Net/DaocConnection.cs` | `ClientSessionTests` (against a fake server replaying recorded replies) |
