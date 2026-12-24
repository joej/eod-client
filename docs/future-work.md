# Future work

Ideas and tangents parked so the current goal — a Godot client that logs in, selects a
character and renders a position against OpenDAoC — stays uncluttered. Nothing here is
scheduled; we triage when the MVC is further along. Open a GitHub issue when a item is ready
to pursue.

## Protocol

- **Modern (1.130) encryption and key transport.** The current official client encrypts from
  its first packet; the server sends no key. Understanding the handshake (0x22 layout, the
  client's key-transport message, RSA parameters, the RC4 key schedule) would let OpenDAoC
  negotiate encryption and, eventually, accept a stock modern client. Pure source- and
  own-capture analysis; a large tangent from the MVC. See `docs/open-questions.md` R1, R6, L11.

## OpenDAoC server

- (none yet)

## Asset pipeline

The owner-run track that turns a client install into files the Godot client can load. Output
never enters the repo or a release (CLAUDE.md, "Game client and assets").

The whole sequence is captured in **`tools/pipeline.sh <client-dir> <model.nif|dir> <out-dir>`**:
it builds the `mpk` tool, converts each model to `.glb`, and gathers the `.dds` those models
reference (loose on disk or extracted from the right `.mpk`) into the same folder, which the Godot
client loads from. The individual stages are the `mpk` subcommands below (`convert`, `textures`).

- **MPK/NPK archive reader — done.** `src/DaocAssets` (`MpkArchive`) reads the `MPAK` container
  with random access (parses only the directory on open, inflates one member on demand),
  verifies the directory and per-member CRC-32, and is bounds-checked throughout. `tools/mpk`
  lists and extracts. Format reimplemented from public specs (DOLSharp, RustDAoC) and verified
  against real client archives; no third-party source copied.
- **NIF → glTF — static path done (items + creatures, shapes + strips, multi-mesh).**
  `src/DaocAssets/Nif` reads geometry (vertices, normals, UVs, triangles; plus the external
  base-texture name) from NetImmerse 4.2.x and Gamebryo 10.1.0.0 NIFs — both `NiTriShapeData` and
  `NiTriStripsData`, and NIFs with more than one mesh — and `GltfExporter` emits a `.glb` via
  **SharpGLTF** (MIT), Z-up → Y-up with winding flipped. `tools/mpk convert` runs it; `godot/scenes/ModelViewer.tscn` loads a
  `.glb` at runtime and orbits it. Byte-verified against a real 4.2.2.0 item (golden hashes in the
  tests). Not Blender: the Niftools addon would add a heavy runtime dependency and its
  old-NetImmerse import path is unproven for our files.
  - **Texturing — done (Godot-side).** The `.glb` embeds **no** texture bytes (stays a
    distributable, geometry-only artifact — assets policy); the glTF material is named after the
    texture (e.g. `PSbeamLt_grey`). `godot/scripts/ModelTexturing.cs` loads `<name>.dds` from the
    folder beside the `.glb` (where `tools/pipeline.sh` gathers them) and assigns it as the albedo.
  - **Texture resolution crosses extensions and is case-insensitive (fixed 2026-10-22).** The
    client's zone NIFs name a texture with a `.tga` that was later re-saved to `.dds` on disk (the
    whole `zones/Nifs` surface was converted to DDS), so an exact-name lookup missed most of them and
    zone buildings rendered slate gray. `AssetIndex.ReadTexture` now resolves a texture by **stem**
    across `.dds`/`.tga`/`.bmp` (preferring `.dds`), and `AssetLibrary.GatherTexture` stores the file
    under a **lower-cased** name so the stem-based Godot loader finds it on case-sensitive filesystems
    too (the NIF reference, the on-disk file and the glTF material name disagree on case). Verified
    live: Camelot Hills went from 13 to 30 gathered textures; 45 of 46 distinct zone models textured
    (526 surfaces), no case-mismatch warnings. The lone untextured model (`giant`) has no
    `NiSourceTexture` at all — correctly left untextured.
    Godot's generic `Image.load()` doesn't recognise `.dds`, but `Image.LoadDdsFromBuffer()` does
    (verified against real client textures), so we read the bytes and decode from the buffer. Both
    the model viewer and the live `WorldView` texture their model; a missing/unknown texture leaves
    the model untextured without error. `--textures <dir>` overrides the default folder. Embedding
    the `.dds` as PNG in the `.glb` was rejected: it would bake client pixels into a derived artifact.
  - **Per-shape materials — done (4.x, 2026-10-22).** A multi-part 4.x model wears a different skin on
    each part: the keep uses ten textures (`keepSTONE`, `canvas1`, `Btudorwood`, …) across its 59
    shapes. Each `NiTriShape`/`NiTriStrips` carries a property list; one entry is a
    `NiTexturingProperty` whose base `TexDesc` points at a `NiSourceTexture`. The reader resolves that
    per shape (`ShapeTexture`) instead of applying the model's first texture to everything, falling
    back to the first texture only when a shape names none. `NiTexturingProperty` layout (verified by
    decode against the real keep, cross-checked with `nif.xml`): NiObjectNET, `Flags` u16, `Apply
    Mode` u32, `Texture Count` u32, `Has Base Texture` (1-byte bool), then the base TexDesc whose first
    field is the `Source` ref. The glTF exporter emits one material per distinct texture, so the keep's
    `.glb` now has ten materials. Verified live: Camelot Hills gathered textures jumped 30 -> 119
    (every per-shape skin across the zone's buildings), 45 of 46 distinct models textured, session
    healthy. Golden test: `WELL.NIF` (4.1.0.12, NiTriStrips, two skins across five shapes). The
    scan-based 10.1.0.0 (creature) path still takes one texture per model — creatures are single-skin
    and the graph isn't modelled there; per-shape there is a later step if a multi-skin creature appears.
  - **Versions in this client (verified against the install):** 4.2.2.0 (majority, NetImmerse —
    items), 4.2.1.0, 10.1.0.0 (Gamebryo — creatures). Two different header layouts; the reader
    gates on version. Both `NiTriShapeData` paths are **done** (4.2.x and 10.1.0.0, each
    byte-verified against a real file with golden-hash tests). All are defined in niftools `nif.xml`.
  - **10.1.0.0 header (decoded, verified):** after the Version u32 — User Version u32, Num Blocks
    u32, Num Block Types u16, [SizedString × types], Block Type Index (u16 × blocks). Unlike 4.2.x,
    block bodies carry **no inline type string** (type comes from the index table), and the
    intermediate blocks (NiNode, NiKeyframeController/Data, NiSkin*) have large version-gated
    layouts. Since the goal is geometry, the reader reads the header to bound/validate the file then
    locates each `NiTriShapeData` body by a strict self-validating scan (every field
    consistency-checked). 10.1.0.0 geometry adds Keep/Compress-flags bytes, a leading Data-Flags
    u16, a Consistency-Flags u16, and a Has-Triangles bool vs 4.2.x.
  - **`NiTriStripsData` — done (both 4.x and 10.1.0.0).** Many items (weapons especially) and some
    creatures store triangle **strips** rather than a flat list. Each header layout shares its
    geometry-common read with its `NiTriShapeData`, then parses the strips (`Num Strips`, `Strip
    Lengths`, per-strip points; 10.1.0.0 has a `Has Points` bool, 4.x does not — it is
    `since 10.0.1.3`) and converts to triangles (winding flipped on odd triangles, degenerate stitch
    triangles and the 0xFFFF restart sentinel dropped). **Multi-mesh** NIFs work (e.g. Zombie.NIF
    yields 44 meshes). Byte-verified golden tests for 10.1.0.0 (Skel01) and 4.1.0.12 (a shortbow).
  - **Coverage (measured across figures/items/effects, 4,620 NIFs):** versions 10.1.0.0 (2132),
    4.2.2.0 (1577), 4.2.1.0 (662), 4.1.0.12 (249); all handled by the shape+strips paths. A full
    end-to-end convert of all 617 `figures` NIFs: 614 ok, 3 correctly rejected (no triangle-geometry
    block). The ~410 strips-only 4.x files that used to be rejected now convert.
  - **First proof — done.** 4.2.2.0 item (`bowsprit_alb_01`) and 10.1.0.0 creature
    (`ambrat_black`) both convert and render in Godot. No `.kf` files exist in the client, so no
    skeleton/skinning; creatures are internally rigged (`NiSkinInstance`/`Bip01`) but we take
    bind-pose geometry and defer skin to later.
  - **Licensing:** write from `nif.xml` (GPL-3.0, compatible). Reference only, do not port:
    `dol-leodagan/niflib.net` (DAoC-proven C#, but **GPL-2.0** — version-incompatible to derive
    from) and `niftools/niflib` (NOASSERTION). `BifrostTitan/daoc-niflib` has **no license** —
    off-limits even as reference. SharpGLTF is MIT.
- **Zone static objects — done (placement).** A zone's object placement is plain CSV inside its
  `dat<NNN>.mpk`: `nifs.csv` (NIF index → model file) and `fixtures.csv` (per-object NIF index,
  position, angle, scale, in zone-local coords). `ZoneLayout` joins them and applies the zone's
  region offset (from the OpenDAoC zone table, units of 8192) so positions match a player-position
  packet — verified: Camelot Hills' keep lands ~6 Godot units from Eodarms' spawn. `mpk zone
  <client> <dat.mpk> --offset X Y --out DIR` converts the referenced models (packed one-per-archive
  under `zones/Nifs/`, found by name) and writes `zone.csv` (a placement manifest). `WorldView`
  loads the manifest and instances each object around the character. Verified live: 1,536 Camelot
  Hills objects placed. No reverse engineering — the client ships this as CSV.
  - **Convert-once asset library + install index + override layer — done** (decided & built
    2026-10-20). `mpk index <client> --out index.json` walks the install once and records where every
    `.nif`/`.dds` lives (loose path or archive+member) — archives opened at most once; the index is
    saved under `private/` and doubles as documentation (26,303 assets on the real install). The
    **library** (`AssetLibrary`) is backed by the index: `<lib>/models/<name>.glb` and
    `<lib>/textures/<name>.dds` are produced once per asset, cached on disk, and reused — so a second
    build or a second zone is instant (Camelot Hills went from a >110s whole-install scan to 1s). The
    library is **client-derived content**: owner-local under `private/`, git-ignored, never
    redistributed — it exists so the client loads from it instead of us shipping the originals.
  - **`overrides/` is the path to a redistributable, open asset set.** Unlike the derived library,
    overrides are assets **we or contributors author** (original work, not converted from the
    client), so they are cleanly distributable under their authors' license and can live in a public
    repo. An `overrides/<name>` wins over the converted asset at both build and load time (library
    and Godot both resolve overrides first). Over time the project can populate overrides and invite
    contributions until a player needs no original game files at all — and because a Godot client has
    no 32-bit ceiling (the 2001-era assets do), overrides can be higher-res / remastered. Core
    direction, not polish.
  - `mpk zone` now takes `--index` + `--library` and references the library by name; `WorldView`
    loads zone models from the library (overrides → models, textures from overrides → textures).
    Verified live: Camelot Hills, 1,531 objects placed from the library, session healthy.
- **Zone terrain (ground geometry) — done.** A zone's heightmap is `terrain.pcx` + `offset.pcx`
  (both 256×256 8-bit RLE PCX) in its `dat<NNN>.mpk`, with scale constants in `SECTOR.DAT` (INI:
  `[terrain] scalefactor`, `offsetfactor`). The height formula, verified byte-for-byte against the
  live spawn (Eodarms Z=2896 = terrain 162 × 8 + offset 50 × 32), is
  `Z = terrain[cell] × scalefactor + offset[cell] × offsetfactor`. `Pcx` decodes the maps,
  `ZoneTerrain` reads them + the constants and builds a grid mesh (one vertex per cell, UVs 0..1)
  in region-global coordinates; `mpk terrain <dat.mpk> --offset X Y --out FILE.glb` emits it as a
  .glb (256×256 → 65,536 verts, 130,050 tris). `WorldView` loads it via `--terrain`, at the origin
  scaled 1/100 to match the scene, replacing the flat placeholder. Verified live: Camelot Hills
  terrain + 1,531 objects + character, session healthy.
  - **Ground tile textures — done (2026-10-22).** The painted ground is an **8×8 grid of
    `texRR-CC.dds` tiles** (512×512 DXT1) in the zone's `tex<NNN>.mpk` — verified: assembling the 64
    tiles in `texRR-CC` order (RR=row, CC=col) yields a continuous surface whose roads flow across
    tile seams. `ZoneTerrain.BuildTiledMesh` splits the 256×256 heightmap into one sub-mesh per tile
    (32 cells each, seam cells shared so each tile's UVs stay 0..1) named for its tile, so the glTF
    exporter emits one material per tile and the client textures each from the gathered tile — the
    same per-shape texturing path buildings use. `mpk terrain … --index --library` gathers the 64
    tiles into the library; `WorldView` textures the ground from it (green only where a tile is
    missing). Verified live: Camelot Hills, 64/64 ground tiles textured, session healthy.
    `ter<NNN>.mpk`'s `patch####-LL.dds` (128×128 DXT3, up to 3 layers/patch — the multi-texture
    **blend/detail** layers) and the `grass`/`dense`/`shade`/`water` masks in `dat` are a later
    refinement; the base painted ground is in now.
    - **Open item (needs a windowed check):** within-tile UVs and tile-to-tile continuity are
      correct, but whether the whole grid needs a global flip to align texture-space with world-space
      can only be confirmed visually (headless can't GPU-render). If it reads flipped, it's a one-axis
      UV change in `BuildTiledMesh`.

## Modern look: the wish list

The client draws the world as the classic client does first. Where Godot makes an improvement cheap, it sits behind a
setting with Classic as the default (Settings → Graphics: Modern lighting, Modern particles). Bigger makeovers are
parked here.

- **Manuscript look** (prototype built, Settings → Look): the world painted as an illuminated manuscript.
- **Ground textures, 1.127 or 1.130** (a switch; about half a day): the converter takes the zones from the
  OpenDAoC client (1.127), whose ground layers are the classic set (Camelot Hills: 0.36 MB, 7 layers on a measured
  patch). A current retail install has the later set (3.1 MB, 10 layers there). Read only the ground layers and their
  masks from a retail install into a second set per zone (heights and objects stay 1.127, matching the server), and let a
  setting pick the set on the next zone load. Check each zone exists with the same patch layout first; zones that
  changed later (the New Frontiers RvR zones) keep 1.127. Separate from the classic detail map and 3D grass, which
  make the ground less flat whichever set is used.
- **Particles** (built behind Modern particles: soft edges, a flickering firelight at each fire, glow on the flames):
  - Smoke and mist lit by the sun and lamps instead of drawn unlit; flipbook smoke textures in an asset pack.
  - Sparks and embers that bounce off the ground (particle collision with the terrain).
  - Fire flames keep their colour range: Modern's glow and firelight wash the flames toward white and flatten them
    (owner, live 2026-11-27: Classic "varying colours", Modern "more bright, less depth"; the smoke looks the same in both).
- **Oil-paint look** (a Look choice beside Manuscript): the world painted in thick oil, stroke by stroke, after
  Patch's oil-paint demo (patch.gg/blendi/oil-paint; three.js, MIT, so its dab and brush shaders can be ported with
  credit). Not a filter over the finished frame: every surface is drawn as brush dabs pinned to the world, so the paint
  stays on things as the camera moves.
  - Each dab is pinned to a point on a surface and laid along a world direction (grain, fall of cloth), in one of the
    surface's three paint mixes (light, half-tone, shade) picked by how lit the spot is; far away, fewer and larger dabs.
  - Ground dabs lie flat on the terrain in a fixed order, so overlaps never change as the eye moves.
  - For us: the converter scatters dab points over each model's surfaces once (position, normal, stroke direction, the
    texture's colour there, giving the three mixes), stored beside the model; the terrain gets flat dabs from its ground
    layers. Godot draws each model's dabs as one MultiMesh with the ported dab shader. Models themselves don't change.
  - Hard parts: figures (dabs must follow the skeleton), the dab count over a whole zone (the demo paints one small scene
    with about 1.5 million strokes), and whether low-resolution classic textures give clean colours.
  - First step: a prototype in the model viewer (Cotswold's tavern, two trees and a patch of ground) to judge the look
    before anything bigger. A screen-space painterly filter is the cheap alternative, but it swims as the camera moves.
- **Cloth that flows** (cloaks, robes, banners): cloaks are skinned to the figure's bones, so they only shift with the
  clip's body movement (seen on a bandit lieutenant, 2026-11-27). Behind a Modern setting, a cloth or spring-bone pass
  on the cloak's vertices below the shoulders (Godot's SpringBoneSimulator3D or a vertex shader driven by the figure's
  velocity) would let it swing and trail when the wearer moves or turns.

### Modern interface (to do)

Interface additions the classic client doesn't have, off in Classic.

- **Cast bar.** The classic client shows no casting progress. Our own bar fills over the cast time from 0x72 (caster,
  spell, cast time) and stops early on 0x73 (interrupted); no server change. Then:
  - the next spell's icon beside the bar when a cast is sent during another (OpenDAoC queues one spell; check live how
    it answers a queued cast and when it drops one);
  - a latency mark at the bar's end, from the measured 0xA3/0x29 round trip;
  - small bars on the group window's rows for members casting in view (0x72 arrives for nearby casters; members out of
    range would need the server to send it).
- **Quest journal.** The classic journal's radio button only expands a quest and a row click selects it. Modern: one
  click selects, and each quest has its own REMOVE.

## Tooling

- **A release, tested end to end on a clean machine.** Development runs read installs from wherever they are (a second
  drive, a network share). A release has to work for a player with nothing but their own client install:
  1. bundle the Godot client and the converter as a download (per platform), with no game files in it;
  2. on a machine that has never built the project, point the converter at that player's one install and convert it
     (time it, and check the library it makes against ours: zones, figures, sounds, maps, icons);
  3. run the client from the bundle against a server and play the live-test route.
  Optional sources (the classic and current sound sets, a second install) must be skipped cleanly when absent; the
  sound step crashed on an unmounted share until 2026-12-02.
  - **What the player needs** (decided 2026-12-02): the OpenDAoC client (the world, matching the server) and their own
    current retail install. With both, only the Classic zone sound set is missing (it needs a 2004 install).
  - **What we ship:** the client, the converter and pipeline, our own data, and assets we make or that carry a clear free
    licence. Anything others already distribute is fetched by the player's machine from its own site, when the player
    asks; we never host or repackage it.
  - **The layers, in the order the converter reads them:**
    1. the OpenDAoC client: the world, figures, interface and tables, matching the server;
    2. the player's current retail install: the Current zone sound set, and polish the 1.127 files lack (the keep
       textures' glow layer; later the richer ground layers);
    3. optional packs the player asks the installer to fetch (below);
    4. **our own data, shipped in the bundle,** for anything in neither install: made by us or from GPL / free sources,
       never copied from the game's files. It overlays the install's tables in the same column layout, so an official
       version, if one ever ships in the client, drops in cleanly (theirs wins when present; ours fills the gap).
       First entries: the **siegecraft recipes** (missing from the classic data; built from OpenDAoC's server data, GPL;
       waiting for the server patches to settle and for OpenDAoC's view on client-side data), the doors the server's
       table lacks (for the fork), and optionally a free night marsh insect loop for sound 506 (removed by Mythic
       before 2004; silent in retail too).
  - **Optional sound packs:**
    - **Classic (2004):** the 2004 retail discs from the Internet Archive (two images, about 906 MB; the installer spans
      both). Checked against the item's own `files.xml` checksums; the installer's archive is opened, never run; only
      `sounds/` (83 MB, 1,102 files) and the sound tables are kept, then the images are deleted. Our unpack step for
      it has to become part of the converter and run on every platform.
    - **Insomniax (2002):** downloaded from SourceForge (21 MB, SHA-256 checked), its setup program opened as an
      archive, never run; its sounds and tables overlay the classic numbering, so it needs the Classic set.
    - With all of these, the only silent zone sound is 506.
    - **Music packs (idea):** the same overlay for music, such as a winter or Midwinter set, a set per capital, or new
      region themes, made from royalty-free tracks (Pixabay's library, e.g. its "camelot" and winter searches). Before bundling,
      check what Pixabay's licence (pixabay.com/service/license-summary/) says about redistributing tracks; the
      installer fetching them from the track pages may be the safer route. Each pack would carry a credits file (title, composer, page link,
      licence) that the client shows in Settings. A pack maps tracks to the music slots the server already sends
      (0xEF region music), so no server change is needed. Open: whether to fetch tracks or point players to the pages;
      which slots a pack may replace.
  - **Default sound set:** Classic where the classic set was built (ours plays 51,901 of 51,908 zone sound lines),
    otherwise Current. Insomniax is the default only when the player asked the installer to fetch it. The client offers
    only the sets that exist on the machine.
- **EoD Launcher** (`tools/Launcher/`) — built, not yet run on Windows. Finish validating once
  the client/server loop is proven.
- **pktmon → pcap converter** — our own script (see `docs/open-questions.md`); candidate for
  `tools/` if others would find it useful.
