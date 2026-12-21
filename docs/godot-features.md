# Godot features for the client

What Godot 4 offers that the client uses, and what it doesn't use yet, mapped to the roadmap and open
questions. Reviewed 2026-11-03 against `godot/project.godot` and `godot/scripts/`, brought up to date 2026-12-21
(Godot 4.8, Forward+).

## In use

- **Window and resolution** (2026-11-03): opens maximized; **F11** toggles fullscreen (saved). The 3D
  view renders at the window's size (1920 x 1080 screens: about twice the pixels of the old fixed
  1280 x 720 window).
- **Anti-aliasing**: FXAA by default (since 2026-12-20; 4x MSAA before), with MSAA 2x or 4x as options in
  Settings (`ClientSettings.Smoothing`, and the graphics presets), and alpha to coverage on cut-out foliage
  (smooths leaf edges instead of stair-stepped, shimmering ones).
- **Texture filtering** (2026-11-03): 16x anisotropic (sharp ground at the chase camera's shallow
  angle); mipmaps generated for textures that have none (`.tga`, `.bmp`: they shimmered at distance).
- **Sun shadows** (2026-11-03): the sun casts shadows out to 250 m in four cascades; a Settings option
  ("Sun shadows", saved), applied with Modern lighting only. Classic lighting, the default, casts none, as
  the original cast none (its ground shading is baked); real shadows are ours.
- glTF import at runtime, standard materials and ShaderMaterials (`shaders/`: the Classic lighting include
  `classic_light.gdshaderinc` with an instance uniform per model, lava, the manuscript look, weapon trails, sky,
  water, and the effect shader built in `ModelTexturing`), distance fog, trimesh collision for the ground and
  the camera spring arm.
- Material **detail layer** (own UV set, multiply): DAoC's dark and detail maps (`ModelTexturing.ApplyLayers`).
- **GPUParticles3D**: the models' particle systems (`NifParticles`).
- **Skeleton3D + AnimationPlayer**: skinned figures and their `.kfa` animations, and models' keyframed nodes.
- **AudioStreamPlayer3D**: positional sound (`GameAudio`).
- **Visibility ranges**, as plain distance cut-offs: the tree draw distance, name plates, the particle cull. Not
  used as HLOD (we keep only a model's near LOD level).
- **Frame rate** in the status line (dev overlay), to judge each of these by its cost.

**Measured 2026-11-03** (owner, live, Apple M2, maximized 1920-wide window, 4x MSAA, sun shadows on,
view distance x4): 60 fps (the display's cap) in towns and open land; 50 fps over Vigilant Rock's
forested hills; 31 fps at the worst spot in dense forest. Playable everywhere; the dense-forest cost
is leaf overdraw, shadow cascades and ~1,800 separate objects, which MultiMesh instancing (below)
addresses, and the x4 view distance (classic is x1).

## Not used yet

| Feature | What it would give us | Where |
|---|---|---|
| **MultiMesh** instancing | hundreds of identical trees and rocks in one draw call; today each of ~1,500 zone objects is its own node copy, many with their own trimesh collider | performance, M8 (streaming zones) |
| **Visibility ranges as HLOD** | swap or fade objects by distance: a native home for DAoC's LOD levels (today we keep only the near level) | performance, M8 |
| **Occlusion culling** | skip what walls hide: cities and dungeons | M11 |
| **Threaded resource loading** | no hitch while a zone loads | M8 |
| **LightmapGI / SDFGI / VoxelGI**, **SSAO** | computed lighting and contact shading: an optional "enhanced" look beside the classic dark maps | M17 |
| **SSR / reflection probes**, normal-mapped water | Shrouded Isles and Reflective water | W24, M17 |
| **GPU particles** for weather | rain and snow (blocked under roofs by the `.nhd` cover grids) | M12 |
| **FogVolume / volumetric fog** | SECTOR.DAT `[forest]` fog regions | M7d, M12 |
| **Decals** | blob shadows, the ground-target spell ring (`stylemap/target.bmp`) | M10 |
| **AnimationTree** | blending figure clips (today AnimationPlayer plays one at a time) | later |
