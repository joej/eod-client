# Stages: character-screen backdrops

The character screen shows your character in front of a scene. Which scene, and how it is shot, is set by a
**stage**: a small text file. The client ships one stage per realm for the scenes of your own install
(`pregame/charScreenAlb/Mid/Hib`, converted by `make pregame`). Those scene files hold scenery only. The camera,
the spot where the character stands and any extra light come from the stage.

A new backdrop needs no code: put a stage file, and the model it names, in your library's `overrides/` folder. Today
the screens use the first stage (by file name) that serves the realm, so a new backdrop replaces a shipped one by taking
its name (`overrides/stages/retail-albion.stage`); choosing between several stages is not built yet.

## Where stages are read from

In this order; a later stage with the same file name replaces an earlier one:

1. the client's own: `godot/stages/*.stage`;
2. the library: `<library>/stages/*.stage`;
3. the library's overrides: `<library>/overrides/stages/*.stage`.

The scene a stage names is looked up like any model, so `<library>/overrides/models/...` wins over a converted one.
A stage with an error (no scene, a bad number) is skipped; StageView reports why, while the game only finds no stage
for that realm. A stage with no `realm` line serves no realm.

## Format

One directive per line; `#` starts a comment. Positions are in the scene model's own space as converted (about a metre
a unit, Y up), so a model made in Blender uses its own coordinates. Angles are in degrees: yaw and heading 0 look along
-Z and positive turns left; pitch positive looks up. Place values by eye with
`godot-mono --path godot --scene scenes/StageView.tscn -- --library DIR --stage NAME [--model ID] [--look BYTES]
[--camera full|face] [--turn DEGREES] [--shot out.png]`.

| Directive | Meaning |
|---|---|
| `scene NAME` | the model, by its library name without extension (`pregame/charscreenalb`, `packs/mine/tor`) |
| `realm albion\|midgard\|hibernia ...` | the realms it can serve |
| `camera full X Y Z YAW PITCH [FOV]` | the whole-figure view (default FOV 60) |
| `camera face X Y Z YAW PITCH [FOV]` | the face close-up, for the face and hair steps |
| `orbit YAWMIN YAWMAX ZOOMMIN ZOOMMAX` | how far the player may turn and zoom (default -180 180 0.5 1.5) |
| `figure X Y Z HEADING [IDLE]` | where the character stands (its feet), which way it faces, its idle clip |
| `light NAME R G B ENERGY YAW PITCH` | an extra directional light for this stage only (key, fill, rim ...) |
| `sound FILE [VOLUME]` | an ambient sound, volume 0–1 (read, not played yet) |
| `look none\|manuscript` | a post effect over the whole screen (read, not applied yet) |

A directive the client doesn't know is kept and reported, not an error, so a stage written for a newer client still
loads on an older one.

## Example

```
# overrides/stages/retail-albion.stage: a commissioned Albion backdrop in place of the shipped one
scene   packs/mine/tor
realm   albion
camera  full  0 1.1 5    0 -4  50
camera  face  0 1.6 0.9  0  0  35
orbit   -60 60 0.6 1.4
figure  0 0 0  180
light   rim 1 0.9 0.8 0.6 40 -25
```
