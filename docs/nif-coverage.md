# NIF coverage

What DAoC's model files contain, what our converter (`src/DaocAssets/Nif`) does with each part, and
what it still drops. This replaces finding gaps one visible bug at a time (magenta walls, tan
towers, opaque trees) with a measured list.

## How it is measured

`mpk audit <client-dir> --out FILE.md` (`tools/AssetExtract`) opens every NIF in an install, loose or
inside `.mpk`/`.npk` archives, and records each file's format version, every block type, and the
rendering features those blocks use. Each type gets a coverage status from `NifSurvey.Coverage`,
which must stay in step with the reader: **handled**, **partial** (the note says what is dropped), or
**unhandled**. The report describes the owner's client files, so it is written under `private/` and
never committed. This page holds the findings.

**The understanding check.** NetImmerse 4.x blocks carry no size field: the reader finds block
boundaries by scanning for the next class-name string. For the 26 types the survey decodes (every
type the converter uses, the common render-state properties, the keyframe animation blocks, embedded
pixel data and the particle colliders; `NifSurvey.DecodedTypes4x`), it
decodes each block's whole body from NifTools' `nif.xml` layouts and checks that the decode ends
exactly where the next block begins, or at the file footer. A layout we had wrong would end in the
wrong place. On the 2026-11-02 run, **every decoded block in the install ended exactly on a real
boundary**. The check can fail: a test feeds it a block with one stray byte (`NifSurveyTests`).

Gamebryo 10.1 headers carry an exact block-type table but no block sizes, so the survey decodes a 10.1
file's blocks **in sequence** (69 types, `NifSurvey.Gamebryo.cs`) and checks that the last one ends
exactly at the footer; every reference must point at a real block and every bool must be 0 or 1, so
a wrong layout fails near where it goes wrong. A file with a type we don't decode yet stops there and
counts as unchecked, never as passed. One rule isn't in `nif.xml`: each 10.1 block starts with a u32
zero. On 2026-11-03, **no 10.1 file in the install failed and all but one decode completely to the
footer**: 7,097 files (all 2,892 figures, 1,542 animations, 1,259 items and 303 effects; 959 of 960
zone objects). The one left stops at `NiMeshParticleSystem` (the `NiPSys*` particle family, used by
one zone object: the Darkness Falls room `zones/Nifs/dr_demonroom2b.npk`, block 80 of 464, with 57 of
its 66 shapes after it). Since 2026-11-05 the converter reports that file as unsupported: the old
byte-offset scan that stood in when the tree walk failed is gone. It found 62 of the 66 shapes and
placed them without their nodes' transforms. Decoding the particle blocks (or skipping their subtree)
is still to do: the dungeons are built, and this one room still converts as unsupported. On 2026-11-02 only 6,168 did: 466 zone objects stopped at billboard, LOD, particle,
controller, light and texture-effect blocks. Tests: `NifSurvey1010Tests` (complete, stray byte, missing marker, bad
reference, undecoded type).

Run it after any reader change; the integrity section must stay clean.

## What the install contains (2026-11-01)

The audit also reads the 4,060 `.kfa` animations in `anims/` (NIF files under another name: 2,518
are 4.2.x, 1,542 are 10.1). Besides those, 10,993 files with a `.nif` name. 10,912 are NIFs we can identify; 76 are SpeedTree files under a
`.nif` name (open question W5); 5 are empty.

| Folder | 4.x | 10.1 | 2.x/3.x |
|---|---:|---:|---:|
| zones | 1,970 | 960 | 45 |
| figures | 42 | 2,892 | 0 |
| items | 1,179 | 1,259 | 0 |
| effects | 1,272 | 303 | 0 |
| phousing | 416 | 109 | 0 |
| frontiers | 397 | 28 | 0 |
| other | 35 | 5 | 0 |

## Fixed by the audit itself

- **The block scanner accepted text as class names.** 3ds Max's exporter writes
  `"NiMAXPSysConverter flag"` into string extra data, and texture names like `Nicicle.tga` occur. The
  scanner took these for blocks: **496 files**, mostly effects but also buildings. Worse than the
  dropped last block it caused, the false entry shifted the index of every later block, so child and
  geometry references past it pointed at the wrong blocks. In Camelot Hills, `bhouse2` (a Tudor house)
  converted to 24 KB of wall fragments; it now converts to 618 KB, a complete textured house, and
  `b-forge1` gained its roof and walls. A class name must now be a plain identifier. Since 2026-12-21 the scanner also knows that `NiHide` (3ds Max's
  hide flag, the text of a string extra data) is no block, which recovered 8 Darkness Falls epic weapons and effects; one
  file (`effects/arrow_fire01_travel.nif`) still contains an identifier-like false match inside a block we don't
  decode, and the report lists it.
- **2.x/3.x files were misreported** as "newer than supported". The reader now names the format.

## What the audit cannot see

It checks that we *read* every block correctly, not that we *assemble* the scene correctly. On
2026-11-01 a live look at Prydwen Keep found an assembly bug it couldn't have caught: far LOD levels,
skipped in the tree walk, were re-added by a fallback without their parents' transforms, so 15 of
Camelot Hills' 46 models drew a shifted second copy (open question W3e). Assembly needs its own checks:
structural tests on real files (e.g. "no shape under a skipped LOD level is emitted") and rendered
comparisons of a sample of models from each family.

## The gaps, ranked

By how much of the world they affect and how directly they block the roadmap (M7 = the world and its
inhabitants look like DAoC).

1. **Gamebryo 10.1 is a geometry scan, not a reader** (W7). 960 zone and 1,259 item files: no node
   tree, so no transforms, helper/hidden rules or per-shape textures (the file's first texture goes on
   every mesh), and no alpha. Multi-part 10.1 world objects are probably assembled wrong today. 2,892
   of 2,934 figure files are 10.1, so M7b needs a real 10.1 reader anyway. Largest single gap.
   **The layouts are now known** (2026-11-02): the survey decodes 10.1 files block by block to the
   footer, so a reader can be built on decodes already checked against the whole install.
   **Since 2026-11-03 every 10.1 file but one decodes completely**, so the converter reads them as a
   node tree (`NifFile.Gamebryo.cs`): per-shape textures, transforms, helper/hidden rules, LOD (the
   nearest level, from `NiRangeLODData`). Before, 466 zone objects fell back to the scan; 24 converted
   models had every mesh painted with one texture (the Darkness Rising town buildings: houses in a fire
   glow, a keep in smoke), now 3 (kelp, genuinely one texture). Particles and controllers are drawn since
   2026-11-26 (particle systems by `NifParticles`; UV, alpha, colour, visibility and path controllers through
   `<model>.anim.json`, see 8); lights and texture effects are still read past, not drawn.
2. **Multi-texturing: base, dark, detail and glow are read and drawn; gloss, bump and decal slots dropped.** Base,
   dark and detail since 2026-11-03 (on 4.x and 10.1), and the glow map on 4.x (added light on the base
   coordinates, drawn by the effect shader). The dark map (else the detail map) is drawn as Godot's detail layer on its own UV
   set, the detail map doubled as retail's MODULATE2X stage does; an ordinary surface with both still loses its
   detail map (the effect shader draws both). The texture slots' UV sets are kept. Before: we read only the base slot. 1,463 files use a **dark map**
   (`NiTexturingProperty` dark slot, almost always on UV set 1): baked lighting, the biggest visual
   difference on buildings and dungeons. Also detail (1,410 files), glow (506), gloss (397), bump (245)
   and decal (127) maps. The second UV sets they need were dropped too (geometry with two or more UV sets
   occurs in about 3,000 files).
3. **Vertex colours: used since 2026-11-03 where `NiVertexColorProperty` says vertex mode 2** (653 converted models); with no property, or mode 0, they stay unused. Before: **vertex colours were dropped** (about 3,200 files, mostly shading baked into zone objects), along
   with `NiVertexColorProperty`, which decides whether they replace or modulate lighting (vertex mode 2
   + lighting mode 1 in 2,366 files).
4. **2.x/3.x NIFs are unreadable** (W6). 45 zone files. Some are in zones' NIF tables (barrows in 8
   zones, rush clumps in 4), so those objects are missing from the world.
5. **Animation: built.** Keyframe controllers (2,344 files: doors, windmills, flags; figures) become glTF
   animations, skinning (2,939) is exported for figures (`Figures/`), UV scrolling (768: water, fire) goes to
   `<model>.anim.json`, and morphs (1,242, mostly figures) are exported as morph targets.
6. **Billboards** (`NiBillboardNode`, 877 files): shapes that turn to face the camera (lamp and torch glows,
   effect sprites, some foliage). Built 2026-11-27: each becomes a `bb<mode>__` node in its NIF node's own frame,
   which the client turns every frame (+Z at the viewer, +Y up; mode 1 turns about the model's up). Not on
   figures (a plain joint there), and a patch's donated billboard stays as stored.
7. **Render state**: emissive materials (1,530 files) are used (2026-12-12), and the apply mode on additive
   surfaces (2026-12-14). `NiZBufferProperty` (z-write off on 1,892 files, usually blended effects) is read onto
   each mesh since 2026-12-07 but not drawn yet; texture apply modes REPLACE/HILIGHT2 elsewhere (155 files) and
   non-wrapping clamp modes (about 1,000 files) are still dropped.
8. **Smaller**: embedded `NiPixelData` textures (16 files) are decoded since 2026-11-26 (`NifPixels`);
   `NiTextureEffect` environment or projected maps (667 files) and lights inside models are not drawn. Particle systems (fire, smoke, mist, sparks: 1,417 files) are drawn since
   2026-11-26: the converter writes each model's systems beside its .glb (`<model>.particles.json`) and the client runs
   them as Godot GPU particles (`NifParticles`), with their timing, bombs (approximate) and mesh particles. Models' own
   animation plays since 2026-11-26 too: keyframed nodes as glTF animations (a world object's `anim…` nodes loop, an
   effect plays all of them), and fades, colour changes, scrolling textures and blinking (`<model>.anim.json`).

**LOD by range (done 2026-11-03):** 4.x `NiLODNode` stores its real distance ranges, and the survey
decodes them exactly (567 blocks). The reader now keeps the level with the smallest near extent (by
name only for a node without ranges). Going by name had kept every level of nodes named neither near
nor far: 50 converted models drew their far version over the near one (whole buildings twice, e.g.
`camwall` 36 meshes to 18, and a flat card picture over trees such as Cursed Forest's birches).

**Confirmed safe:** no 4.x scene object in the install carries the optional bounding box, so the
reader's bail-out on that field never triggers.

## Figures and animation (M7b, audited 2026-11-02)

What the client builds characters and creatures from, and what the 10.1 decode found in them.

**Two kinds of figure.** The client's model tables (in `gamedata.mpk`) go: `monsters.csv` (the
server's model id → a NIF number, part skins, scale) → `monnifs.csv` (NIF name, animation set, stride
speeds for run/walk/back/strafe, and a figure version) → for figure version 3 ("Catacombs", 234 rows), a
`fig3map.csv` index. So there are two kinds:

- **Classic figures** (version 0/1, 610 rows): one self-contained file such as `figures/bcommonm.nif`
  (the Briton male), holding its own skeleton and every body-part variant. In the audit, 1,026 figure
  files have skins whose bones are distinct nodes in the same file.
- **Catacombs figures**: assembled at run time from a skeleton (`figures/fig3/sfigNNN.mpk`, e.g.
  `Bri_m_skeleton.nif`; 71 skeletons) plus one part per slot (`figNNN.mpk`, 2,245 part and head
  files). `fig3map.csv` lists, per figure, the part ids for each slot (head, body, lower body, legs,
  boots, arms, gloves, cloak, hair) and `fig3parts.csv` resolves an id to a file name and archive. A
  part's skin bones aren't nodes in the part: its bone pointers repeat (1,773 files), and its
  `bonelist` string list (2,094 files) names the skeleton bones in skin order (`Bip01 L UpperArm`, …),
  so parts bind to the skeleton **by name**. Faces, hair, skin and eye colours come from
  `fig3facemap`, `fig3haircolormap`, `fig3skincolormap`, `fig3eyecolormap` and `fig3tints`; textures
  from `skins.csv`/`pskins.csv`/`mskins.csv` and the `figures/skins` and `Mskins` archives.

Which kind the client draws is open question W13, mostly answered: players are Catacombs figures, NPCs classic ones
(still open: whether retail draws other players as Catacombs figures too).

**Skinning, as the files have it (complete 10.1 files):**
- 2,793 files have `NiSkinInstance` + `NiSkinData`, almost always with per-vertex weights in the skin
  data. Most vertices take 1 to 4 bones; 221 skins have a vertex with more (up to 14), so a glTF
  export needs to keep the top 4 and renormalise.
- `NiSkinPartition` is present on every skin (one partition on 96% of them, 3 or 4 weights per vertex):
  hardware-skinning data we can ignore in favour of `NiSkinData`.
- 789 figure files carry `NiGeomMorpherController` + `NiMorphData` (2–30 morph targets), probably
  facial morphs (`figtofig3main.csv` has four morph columns per face; unconfirmed).
- Mesh data: up to 6 UV sets (heads use more than one; see the OfflineDAoC notes on UV set 1),
  vertex colours on 1,647 files, `NiVertexColorProperty` vertex mode 2 on 1,348.

**Animation.** Clips are `.kfa` files in `anims/`. `anims.csv` gives each animation set's clip per
action (Walk, Back, Run, Turn, Jump, Idle, Death, Slide Left/Right, Crawl, …) and `canims.csv` the combat
ones, as ids into `animnifs.csv` (`.kfa` file, frames, fps, loop or clamp, hit time). A clip's root
`NiNode` has one `NiStringExtraData` per animated bone (named `NiStringED#`) alongside a
`NiKeyframeController` chain; the strings index `figures/animnode.dat`, a list of 175 bone names
(`Bip01`, `Bip01 Pelvis`, …; first from OfflineDAoC's notes, confirmed: `KfaClip` reads it). Key types
seen: rotations LINEAR, TBC, XYZ (Euler: three float key groups) and a few QUADRATIC; translations
mostly LINEAR or QUADRATIC; scales QUADRATIC. All of them decode exactly in both 4.x and 10.1.

**What M7b needs, in order:** a 10.1 reader that builds the node tree (from the survey's decodes);
skin export (`NiSkinData` weights, top 4, inverse bind matrices); one classic figure end to end
(`bcommonm.nif`); `.kfa` clips via `animnode.dat` and `animnifs.csv`; then Catacombs assembly by bone
name; then the model-id tables for NPCs. **All done by 2026-11-04** (`Figures/MonsterFigure.cs`,
`Figures/CatacombsFigure.cs`; 10.1 clips read by `KfaClip`). A Catacombs part is bound by name whenever its
file carries a bone list (NiStringsExtraData) covering every skin bone: some parts' bone pointers look
self-contained but reach the file's own root (`dwa_f_Hair01`).

## Not yet audited

The same treatment is due for the other inputs the pipeline reads, starting with textures:

- **Texture resolution.** NIFs often name a `.tga` that the client ships only as `.dds`. The asset
  library resolves these, but `mpk textures` reported 14 of 30 references for `bhouse2`/`b-forge1` as
  missing when the `.dds` sat loose in `zones/Nifs`: two code paths disagree. `tools/reconvert-zone.sh`
  also rebuilds models without gathering the textures that newly recovered geometry needs.
- DDS formats, alpha and mipmaps; and the zone data files (`nifs.csv`,
  `fixtures.csv`, the heightmap and terrain textures).
