# eod-client

An open-source client for Dark Age of Camelot: a C# protocol library with no engine
dependency, and a Godot 4 (.NET) front end, tested against the
[OpenDAoC](https://github.com/OpenDAoC/OpenDAoC-Core) server emulator.

**Status: playable in parts, not yet a full game.** No releases yet; you run it from source (see
[Quick start](#quick-start)). You can create a character, log in and play in the DAoC world as it looks
in the game: textured terrain, buildings, water, sky and grass, animated and dressed characters and
creatures, cities, keeps and dungeons, with its sound and music. You can fight, cast, trade, train,
buy and sell, loot, group and chat. Milestones M0–M11 are done (the "walk the DAoC world" MVP was M7);
M12 (atmosphere: spell effects, day and night, sound) is under way, and M13 (play a character from
level 1 to 20 with nothing but this client) is the next goal. See [`docs/roadmap.md`](docs/roadmap.md)
for where this is and where it's going. Progress is logged at
[eveofdarkness.org](https://eveofdarkness.org), named for Ben Falk's Eve of Darkness server (see
Acknowledgements).

## Quick start

You need the .NET 10 SDK, the Godot 4 **.NET** build, your own DAoC client install (1.127, e.g.
OpenDAoC's), and an OpenDAoC server you can reach (one is in `server/`). Then, from a fresh clone:

```sh
tools/play.sh --client /path/to/DAoC
```

`tools/play.sh` converts your install (zones, cities, dungeons, keeps, figures, effects, sounds) into `private/` (git-ignored: it is the game's
content, never commit it), builds the solution, and starts the client. It remembers the install folder
in `private/play.conf`, so later runs are just `tools/play.sh`, and it redoes only what changed in your
install or the converter. `tools/play.sh assets`, `build` and `play` run one step; `--zone <n>` takes the
character to that zone once in the world (the account must be a GM); `tools/play.sh --help` lists the rest.

The client keeps your logins as **profiles** on its first screen: server, port, account, and what to do
when it starts (wait, log in to the character list, or log in and enter the character you played last).
On macOS it can remember the password in your Keychain; it never writes it to a file. Pick a realm above
the character list to see that realm's characters.

## Progress

Tested against our own OpenDAoC server (version pinned in `server/`); about 1,200 tests across the
libraries, plus converter audits that measure what the converted world keeps and drops.

- **Protocol library** (`src/DaocProtocol`, C#, no engine dependency): framing and checksum, login, the
  character screen (list, create with the server's name check, delete), entering the world and region
  changes, keep-alive, movement, and the in-world packets: players, NPCs, objects, doors and keeps,
  equipment, vitals, combat, casting and effects, chat, groups, trade, merchants, trainers, quests,
  loot, pets and a clean logout. Verified byte-for-byte against a recorded 1.127 session and live
  against OpenDAoC; [`docs/packet-coverage.md`](docs/packet-coverage.md) lists what's handled.
- **Asset pipeline** (`src/DaocAssets` + `tools/AssetExtract`, driven by the `Makefile`): reads the
  client's MPK/NPK archives and converts its NIF models to glTF: static models, skinned and animated
  creatures and characters (classic and Catacombs figures, dressed in their gear), doors, keeps and
  their damage states, particle effects and spell effects. It builds each zone's terrain, water, sky,
  lights, grass and placed objects, assembles cities and dungeons room by room, and reads the sound
  tables. It follows the retail client's rules (hidden helper geometry, collision and climb volumes,
  far LOD levels, texture lookup). Audits (`make audit`, `make check-zones`) check every model and
  placement against its source. A convert-once library caches the results, with an overrides layer
  for author-made content.
- **Godot client** (`godot/`): login profiles, a character creation screen on the game's own
  scenes, and the world: walking, running, jumping, swimming and climbing with a chase camera, solid
  buildings, zone streaming and region changes. Characters and creatures are animated, NPCs fight
  and die, doors open, spells show their effects. The interface is built from the install's own
  window layouts and art: vitals, targeting, quickbars, inventory and paper doll, stats, chat with
  tabs, the map, and the merchant, trainer, trade, quest, group and pet windows. Zone ambience,
  music and combat sounds play as the client plays them. Classic lighting matches the original
  client's look; a Modern setting uses Godot's lighting instead. A development overlay inspects any
  surface, and a model viewer orbits any converted model.
- **Tests** (`tests/`): framing and checksum against the recorded session, packet builders and
  parsers, a fake server that replays recorded replies, and the asset readers (MPK, NIF, textures,
  zone, terrain, sound) against golden fixtures. Tests that need files from your own client install
  (git-ignored `private/*-fixtures`) are reported as skipped without them;
  `DAOC_REQUIRE_FIXTURES=1 dotnet test` makes a missing one fail. CI builds and tests every push.
- **Command-line tools** (`tools/`): `DaocCli` runs login, character create/delete, world entry and
  quit without a window, for testing; `AssetExtract` (`mpk`) is the asset converter CLI; an EoD
  `Launcher` (Windows, built but not yet validated) points a real client at a server.

**Not yet:** weather, the intro movie, a full day/night pass and the rest of M12; then what M13's
level 1–20 run still needs (see [`docs/roadmap.md`](docs/roadmap.md)). Later: the official 1.130
client's servers (M14), RvR and the frontiers in play (M16), and optional higher-quality asset packs (M17).

## Scope

- Client protocol version **1.127** against the **OpenDAoC** server (encryption off); see
  [Versions](https://eveofdarkness.org/versions/). Supporting the current official **1.130** client
  is a later goal of the same project (see [`docs/roadmap.md`](docs/roadmap.md)); 1.130 protocol
  research is already underway on the server/analysis side.
- No game assets are included or distributed. Everything that needs game data loads it from your
  own DAoC installation and is converted locally; converted assets never enter the repo or a release.

## Documentation

- [`docs/roadmap.md`](docs/roadmap.md): what's done and the stepwise milestones toward a minimally
  playable client.
- [`docs/protocol.md`](docs/protocol.md): the packets we use, field by field, and how each was
  verified.
- [`docs/open-questions.md`](docs/open-questions.md): oddities and unconfirmed behaviour, with
  sources and next steps.
- [`docs/nif-coverage.md`](docs/nif-coverage.md): what the game's model files contain, what the
  converter reads, and the measured gaps.
- [`docs/world-coverage.md`](docs/world-coverage.md): what the game's zone and world data contains
  (water, sky, dungeons, lights, …) and what the converter reads of it.
- [`docs/godot-features.md`](docs/godot-features.md): the Godot features the client uses, and the
  ones it doesn't use yet, mapped to the roadmap.
- [`docs/packet-coverage.md`](docs/packet-coverage.md): every packet the server can send or take,
  and whether the client handles it, by playable tier.
- [`docs/ui-windows.md`](docs/ui-windows.md): the retail interface's windows and how far ours are.
- [`docs/controls.md`](docs/controls.md): the original client's key bindings, which ours follow.
- [`docs/sound.md`](docs/sound.md): how the game's sound tables map to events.
- [`docs/stages.md`](docs/stages.md): the character-screen scene format, for making your own backdrops.
- [`docs/nif-conversion-lessons.md`](docs/nif-conversion-lessons.md): converting DAoC's 3D assets:
  scale, transforms, and what the file format leaves unsaid.
- `CLAUDE.md`: working notes, with sources for each claim.
- `server/`: a pinned OpenDAoC test server (podman or Docker compose).

## Acknowledgements

- **[Ben Falk](https://github.com/benfalk)**'s [Eve of Darkness](https://github.com/Eve-of-Darkness/eve-of-darkness),
  a DAoC server in Elixir, inspired this effort. Its tested packet definitions are among the clearest
  public descriptions of the login protocol. eveofdarkness.org was its home page; we are not that
  project and are not affiliated with it.
- **[BifrostTitan](https://github.com/BifrostTitan)**'s work on a UE5 DAoC client and asset pipeline,
  and his [DAoC-Client-Lib](https://github.com/BifrostTitan/DAoC-Client-Lib), showed what a modern
  client can look like.
- [OpenDAoC](https://github.com/OpenDAoC/OpenDAoC-Core), [Dawn of Light](https://github.com/Dawn-of-Light/DOLSharp)
  and [RustDAoC](https://github.com/latentcollapse/RustDAoC): the server code and recorded session
  every layout here is checked against.
- Developed with [Claude Code](https://claude.com/claude-code); `CLAUDE.md` holds the shared
  working notes it reads.

## License

GPL-3.0-or-later. See [LICENSE](LICENSE).
