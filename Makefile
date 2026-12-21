# SPDX-License-Identifier: GPL-3.0-or-later
#
# Asset conversion: turns your own DAoC install into the files the client loads, redoing only what is
# out of date. Everything it writes is derived from your install and stays under private/ (git-ignored):
# never commit it or hand it to anyone (see CLAUDE.md, "Game client and assets").
#
#   make list               every zone in your install: number, name, kind, converted or not, check result
#   make zone208            convert zone 208 (Cursed Forest): terrain, objects, water, sky, zone check
#                           (zone8 and zone008 are the same zone; several at once: make zone0 zone208)
#   make check-zone208      ... and fail if its zone check has errors
#   make clean-zone208      delete zone 208's converted files (its models stay in the shared library)
#   make zone221            convert dungeon 221 (Muire Tomb): its rooms and props, sky/fog, zone check, dungeon check
#   make dungeons           every dungeon
#   make zones              every outdoor zone, capital city and dungeon, plus private/zones/summary.md
#                           and the figures (make figures: every model id, classic and Catacombs)
#                           and the region loading screens (make loading), maps (make maps) and sounds (make sounds)
#                           and the character screen's realm scenes (make pregame)
#   make check-zones        ... and fail if any zone check has errors
#   make clean-library      delete everything converted into the library (redone on demand); needed before
#                           converting from another install
#   make clean              delete everything this Makefile made
#   make -j8 ...            run up to 8 conversions at once (tools/play.sh passes the core count)
#
# Zone numbers are those of src/DaocProtocol/World/zones.tsv (0 = Camelot Hills); files use three digits.
# The install comes from CLIENT=<dir> or tools/play.sh's saved settings (private/play.conf).
#
# How "out of date" is decided. Each output lists the inputs it is made from: the install's files
# (through the asset index), and the converter source files whose code produces it. Models depend on
# the NIF reader and the library; zone files (terrain, placements, water, sky, the check) on the zone
# code and the command line tool. So a change to the terrain code redoes terrain and leaves the 1,000+
# models alone; a NIF reader change reconverts the models and the zones' placements that use them.
# Steps that write several files, or none (a model the reader doesn't take), have a small result file
# as their target: models/.made/<name>.nif holds that model's outcome. Every step writes its outputs
# completely or not at all, so an interrupted run never leaves a file that looks up to date.

SHELL := /bin/bash
.DELETE_ON_ERROR:
.SUFFIXES:
.DEFAULT_GOAL := help

PRIV    := private
BUILD   := $(PRIV)/build
LIB     := $(PRIV)/library
MADE    := $(LIB)/models/.made
INDEX   := $(PRIV)/asset-index/index.json
ZONEDIR := $(PRIV)/zones
TSV     := src/DaocProtocol/World/zones.tsv
KNOWN   := tools/zonecheck-known.txt
MPK     := tools/AssetExtract/bin/Debug/net10.0/mpk
CLIENT  ?= $(shell . $(PRIV)/play.conf 2>/dev/null; echo "$$CLIENT")
# Optional, for the two zone sound sets (make sounds; ZoneSoundSets): an install from before the cc_ sound tables, with
# sounds/sndfiles.csv (CLASSIC_CLIENT), and a retail install (CURRENT_CLIENT). Without them the client plays this
# install's zone sounds as they are.
CLASSIC_CLIENT ?= $(shell . $(PRIV)/play.conf 2>/dev/null; echo "$$CLASSIC_CLIENT")
CURRENT_CLIENT ?= $(shell . $(PRIV)/play.conf 2>/dev/null; echo "$$CURRENT_CLIENT")

# --- what each output is made from -----------------------------------------------------------------
A          := src/DaocAssets
COMMON_SRC := $(wildcard $(A)/Mpk/*.cs $(A)/Library/*.cs) $(A)/TextureResolver.cs $(A)/DaocAssets.csproj
MODEL_SRC  := $(COMMON_SRC) $(wildcard $(A)/Nif/*.cs)
# The command line tool's shared part (entry, option parsing); each output adds its commands' file.
X          := tools/AssetExtract
CLI_SRC    := $(X)/Program.cs $(X)/Options.cs $(X)/GlobalUsings.cs $(X)/AssetExtract.csproj
# Zone files: the zone code (all of it but the world audit, which writes nothing here), the glTF
# writer the terrain and water meshes go through, and the zone command, which holds the glue.
ZONE_SRC   := $(COMMON_SRC) $(filter-out $(A)/Zone/ZoneAudit.cs,$(wildcard $(A)/Zone/*.cs)) \
              $(A)/Nif/GltfExporter.cs $(A)/Nif/NifMesh.cs $(A)/Nif/NifReader.cs \
              $(CLI_SRC) $(X)/Cli.Zone.cs \
              $(wildcard $(CLIENT)/zones/trees/tree_clusters.mpk) \
              $(wildcard $(CLIENT)/zones/textures/LIGHTDEF.CSV $(CLIENT)/zones/textures/lightdef.csv)
# A zone's sky file: the zone code and the sky command, plus zones.dat (which sky, override_time) and the skies.
SKY_SRC    := $(ZONE_SRC) $(X)/Cli.Sky.cs $(wildcard $(CLIENT)/zones/zones.mpk $(CLIENT)/zones/sky/sky.mpk)
GRASS_SRC  := $(ZONE_SRC) $(X)/Cli.Grass.cs $(A)/Zone/Grass.cs $(A)/Zone/Pcx.cs $(wildcard $(CLIENT)/zones/zones.mpk $(CLIENT)/zones/textures/grass*)
TOOL_SRC   := $(shell find $(A) tools/AssetExtract -name '*.cs' -not -path '*/obj/*' -not -path '*/bin/*') \
              $(A)/DaocAssets.csproj tools/AssetExtract/AssetExtract.csproj

# --- which goals need the install --------------------------------------------------------------------
NO_INSTALL := help clean clean-library $(filter clean-zone%,$(MAKECMDGOALS))
NEEDS_INSTALL := $(filter-out $(NO_INSTALL),$(MAKECMDGOALS))

ifneq ($(NEEDS_INSTALL),)
ifeq ($(wildcard $(CLIENT)/zones),)
$(error no DAoC install: pass CLIENT=<dir> (the folder holding game.dll and zones/), or run tools/play.sh --client <dir> once)
endif
# Which install the outputs come from: a different CLIENT (another install, or this one moved)
# redoes the index and the zone table, which hold its paths. Rewritten only when it changes.
CLIENT_FILE := $(BUILD)/client
$(shell mkdir -p $(BUILD); [ "$$(cat $(CLIENT_FILE) 2>/dev/null)" = "$(CLIENT)" ] || echo "$(CLIENT)" > $(CLIENT_FILE))
# The library remembers the install it was made from. Another install's leftovers would otherwise stay: a model the
# new install scopes differently (dnifs/ versus the top folder), or a texture it doesn't gather again, still looks
# up to date and is picked over the new one. So a library made from another install must be cleaned first.
LIB_CLIENT := $(shell cat $(LIB)/.client 2>/dev/null)
ifneq ($(LIB_CLIENT),)
ifneq ($(LIB_CLIENT),$(CLIENT))
$(error the library in $(LIB) was made from $(LIB_CLIENT), not $(CLIENT): run make clean-library first)
endif
else
$(shell mkdir -p $(LIB); echo "$(CLIENT)" > $(LIB)/.client)
endif
-include $(BUILD)/zones.mk
# Only the zones asked for get their model lists read (and made, on first use).
ifneq ($(filter zones check-zones,$(MAKECMDGOALS)),)
WANT := $(ZONES) $(CITIES) $(DUNGEONS)
else ifneq ($(filter dungeons,$(MAKECMDGOALS)),)
WANT := $(DUNGEONS)
else
# zone8, zone08 and zone008 all mean zone 008.
WANT := $(filter $(ZONES) $(CITIES) $(DUNGEONS),$(shell printf '%s\n' $(patsubst check-zone%,%,$(patsubst zone%,%,$(NEEDS_INSTALL))) \
          | grep -E '^[0-9]+$$' | while read -r n; do printf '%03d ' $$(expr $$n + 0); done))
endif
-include $(foreach z,$(WANT),$(ZONEDIR)/zone$(z)/models.mk)
endif

# --- the tool and the index --------------------------------------------------------------------------
# The tool is rebuilt when any of its source changes; outputs wait for it (order-only, after the |) but
# are redone only when their own inputs above changed.
TOOL := $(BUILD)/mpk.built
$(TOOL): $(TOOL_SRC)
	@mkdir -p $(@D)
	dotnet build tools/AssetExtract/AssetExtract.csproj -v q --nologo
	@touch $@

# The index (where every model and texture lives in the install) is rewritten only when its content
# changes, so re-indexing an unchanged install doesn't make 1,000 models look out of date.
$(BUILD)/index.done: $(A)/Library/AssetIndex.cs $(CLIENT_FILE) | $(TOOL)
	@mkdir -p $(@D) $(dir $(INDEX))
	$(MPK) index $(CLIENT) --out $(INDEX).tmp
	@if cmp -s $(INDEX).tmp $(INDEX); then rm $(INDEX).tmp; else mv $(INDEX).tmp $(INDEX); fi
	@touch $@
$(INDEX): $(BUILD)/index.done
	@[ -f $@ ] || { rm -f $<; echo "$@ is missing: run make again to rebuild it" >&2; exit 1; }

$(BUILD)/zones.mk: $(TSV) tools/lib/zones-mk.sh $(CLIENT_FILE) | $(TOOL)
	@mkdir -p $(@D)
	@echo "listing the install's zones…"
	@tools/lib/zones-mk.sh $(CLIENT) $(MPK) $(TSV) > $@.tmp && mv $@.tmp $@

# --- models: one target per model, shared by every zone that places it ------------------------------
$(MADE)/%: $(INDEX) $(MODEL_SRC) | $(TOOL)
	@mkdir -p $(@D)
	@r=$$($(MPK) model $* --index $(INDEX) --library $(LIB)) && echo "$$r" > $@ && echo "  model $*: $$r"

# --- zones ------------------------------------------------------------------------------------------
# $(1) = three-digit zone number. zone<N>_DAT/_POS come from zones.mk, zone<N>_MODELS from models.mk.
define ZONE_RULES
$(ZONEDIR)/zone$(1)/models.mk: $$(zone$(1)_DAT) $$(zone$(1)_CSV) $(INDEX) $(ZONE_SRC) | $(TOOL)
	@mkdir -p $$(@D)
	@$(MPK) zonedeps $$(zone$(1)_DAT) --index $(INDEX) --var zone$(1)_MODELS > $$@.tmp && mv $$@.tmp $$@

$(ZONEDIR)/zone$(1)/terrain.glb: $$(zone$(1)_DAT) $$(zone$(1)_CSV) $$(zone$(1)_TEX) $$(zone$(1)_EDGEDAT) $(INDEX) $(ZONE_SRC) | $(TOOL)
	@mkdir -p $$(@D)
	$(MPK) terrain $$(zone$(1)_DAT) $$(zone$(1)_POS) $$(zone$(1)_EDGES) --index $(INDEX) --library $(LIB) --out $$@

$(ZONEDIR)/zone$(1)/zone.csv: $$(zone$(1)_DAT) $$(zone$(1)_CSV) $$(zone$(1)_ST) $(INDEX) $(ZONE_SRC) $(if $(filter dungeon,$(zone$(1)_KIND)),$(MODEL_SRC)) \
	  $$(addprefix $(MADE)/,$$(zone$(1)_MODELS)) | $(TOOL)
	@mkdir -p $$(@D)
	$(MPK) zone $$(zone$(1)_DAT) $$(zone$(1)_POS) --index $(INDEX) --library $(LIB) --out $$(@D)

$(ZONEDIR)/zone$(1)/water.done: $$(zone$(1)_DAT) $$(zone$(1)_CSV) $(INDEX) $(ZONE_SRC) | $(TOOL)
	@mkdir -p $$(@D)
	$(MPK) water $$(zone$(1)_DAT) $$(zone$(1)_POS) --index $(INDEX) --library $(LIB) --out $$(@D)
	@touch $$@

$(ZONEDIR)/zone$(1)/sky.csv: $$(zone$(1)_DAT) $$(zone$(1)_CSV) $(INDEX) $(SKY_SRC) | $(TOOL)
	@mkdir -p $$(@D)
	$(MPK) sky $$(zone$(1)_DAT) --index $(INDEX) --library $(LIB) --out $$(@D)

# Grass tufts (outdoor zones): the maps and ground heights as grass.bin, the region's set as grass.txt, the set's
# table and texture in $(LIB)/grass/. A zone without grass maps gets neither, so the stamp is grass.done.
$(ZONEDIR)/zone$(1)/grass.done: $$(zone$(1)_DAT) $(GRASS_SRC) | $(TOOL)
	@mkdir -p $$(@D)
	$(MPK) grass $$(zone$(1)_DAT) --library $(LIB) --out $$(@D)
	@touch $$@

# A dungeon's rooms placed as the client places them: do the doorways of each portals.csv link meet (mpk dungeoncheck)?
# It also moves the landing spot (travel, --goto) onto a floor of the rooms when the exit doorway's isn't on one.
$(ZONEDIR)/zone$(1)/dungeoncheck.md: $(ZONEDIR)/zone$(1)/zone.csv | $(TOOL)
	@$(MPK) dungeoncheck $$(zone$(1)_DAT) --index $(INDEX) --landing $(ZONEDIR)/zone$(1)/landing.txt --out $$@.tmp >/dev/null && mv $$@.tmp $$@
	@echo "zone $(1) $$(zone$(1)_NAME): $$$$(sed -n 3p $$@)"

# The report is kept whatever it finds (exit 1 = errors found); check-zone<N> is what fails on them.
$(ZONEDIR)/zone$(1)/zonecheck.md: $(ZONEDIR)/zone$(1)/zone.csv $(KNOWN) $(ZONE_SRC) | $(TOOL)
	@$(MPK) zonecheck $$(zone$(1)_DAT) --zone $$(@D) --library $(LIB) $$(zone$(1)_POS) --known $(KNOWN) --out $$@.tmp >/dev/null; \
	  rc=$$$$?; [ $$$$rc -le 1 ] || exit $$$$rc; mv $$@.tmp $$@
	@echo "zone $(1) $$(zone$(1)_NAME): $$$$(sed -n 3p $$@)"

.PHONY: zone$(1) check-zone$(1)
# A capital city is all models: no terrain, and no water in its SECTOR.DAT. A dungeon is its rooms, props and water
# planes (dungeon.water).
zone$(1): $(addprefix $(ZONEDIR)/zone$(1)/,$(if $(filter city,$(zone$(1)_KIND)),zone.csv sky.csv zonecheck.md,$(if \
	$(filter dungeon,$(zone$(1)_KIND)),zone.csv water.done sky.csv zonecheck.md dungeoncheck.md,terrain.glb zone.csv water.done sky.csv grass.done zonecheck.md)))

ifneq ($(2),$(1))
.PHONY: zone$(2) check-zone$(2)
zone$(2): zone$(1)
check-zone$(2): check-zone$(1)
endif

check-zone$(1): zone$(1)
	@echo "zone $(1) $$(zone$(1)_NAME): $$$$(sed -n 3p $(ZONEDIR)/zone$(1)/zonecheck.md)"
	@grep -q ': 0 error(s)' $(ZONEDIR)/zone$(1)/zonecheck.md || \
	  { echo "zone $(1) $$(zone$(1)_NAME): zone check found errors, see $(ZONEDIR)/zone$(1)/zonecheck.md" >&2; exit 1; }
endef
$(foreach z,$(WANT),$(eval $(call ZONE_RULES,$(z),$(shell expr $(z) + 0))))

# --- speffects: the spell effects (models/speffects.csv) and each effect model with its particles ---------------
SPEFFECTS := $(LIB)/models/speffects.csv
.PHONY: speffects
speffects: $(SPEFFECTS)
$(SPEFFECTS): $(INDEX) $(MODEL_SRC) $(wildcard $(A)/Effects/*.cs) $(CLI_SRC) $(X)/Cli.SpEffects.cs \
              $(wildcard $(CLIENT)/gamedata.mpk) $(wildcard $(CLIENT)/stylemap/*) | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) speffects --gamedata $(CLIENT)/gamedata.mpk --index $(INDEX) --library $(LIB)

# --- figures: every model id as its classic figure (models/model<id>.glb, figures.csv: NPCs) and its ----
# --- Catacombs version (models/cata<id>.glb, catacombs.csv: players) --------------------------------------
FIGURES := $(LIB)/models/.figures.done
.PHONY: figures
figures: $(FIGURES)
$(FIGURES): $(INDEX) $(MODEL_SRC) $(wildcard $(A)/Figures/*.cs) \
            $(CLI_SRC) $(X)/Cli.Figures.cs $(X)/CataConverter.cs | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) figures --gamedata $(CLIENT)/gamedata.mpk --index $(INDEX) --library $(LIB)
	@touch $@

# --- creatures: figure rows no model uses, for a model catalog's pictures (models/creatures/; the world never loads them) ---
CREATURES := $(LIB)/models/creatures/creatures.csv
.PHONY: creatures
creatures: $(CREATURES)
$(CREATURES): $(INDEX) $(MODEL_SRC) $(wildcard $(A)/Figures/*.cs) $(CLI_SRC) $(X)/Cli.Figures.cs $(X)/CataConverter.cs | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) creatures --gamedata $(CLIENT)/gamedata.mpk --index $(INDEX) --library $(LIB)

# --- server objects: the models a server-placed object (0xD9: carts, banners, items on the ground) can name ------
OBJECTS := $(LIB)/models/objects.csv
.PHONY: objects
objects: $(OBJECTS)
$(OBJECTS): $(INDEX) $(MODEL_SRC) $(A)/Figures/WorldObjects.cs $(A)/Nif/KfaClip.cs $(CLI_SRC) $(X)/Cli.Figures.cs \
    $(wildcard $(CLIENT)/anims/seige_*.kfa $(CLIENT)/anims/siege_*.kfa $(CLIENT)/anims/Boat_*.kfa $(CLIENT)/anims/PS*.kfa) \
    $(CLIENT)/figures/animnode.dat | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) objects --gamedata $(CLIENT)/gamedata.mpk --index $(INDEX) --library $(LIB)

# --- strides: each model id's run/walk/back/strafe stride (monnifs.csv), for the clips' playback speed -----------
STRIDES := $(LIB)/models/strides.csv
.PHONY: strides
strides: $(STRIDES)
$(STRIDES): $(CLIENT)/gamedata.mpk $(A)/Figures/MonsterFigure.cs $(A)/Figures/FigureTable.cs $(CLI_SRC) $(X)/Cli.Figures.cs | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) strides --gamedata $(CLIENT)/gamedata.mpk --out $@

# --- keeps: every frontier keep piece model (fr_tiers x fr_pieces in frontiers.mpk), keeps/pieces.csv, the keep textures
# (fr_textures, into textures/keeps) and keeps/materials.csv (fr_materials), for the
# keeps a server sends (0x69/0x6C; New Frontiers). Old Frontiers keeps are zone fixtures and come with their zones.
KEEPS := $(LIB)/keeps/pieces.csv
.PHONY: keeps
keeps: $(KEEPS)
$(KEEPS): $(INDEX) $(MODEL_SRC) $(A)/Keeps/KeepPieces.cs $(A)/Keeps/KeepMaterials.cs $(CLI_SRC) $(X)/Cli.Keeps.cs | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) keepmodels $(CLIENT) --index $(INDEX) --library $(LIB)

# --- loading screens: the pictures, tips, bar and font the client shows while it loads a region ----------
LOADING := $(LIB)/loading/loading.csv
.PHONY: loading
loading: $(LOADING)
$(LOADING): $(CLIENT)/gamedata.mpk $(A)/Zone/LoadingScreens.cs $(A)/Zone/IniFile.cs $(CLI_SRC) $(X)/Cli.Loading.cs | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) loading $(CLIENT) --out $(@D)

# --- trees: the install's tree model names (treemap.csv), which the client's line-of-sight ray passes through (M13) --
TREES := $(LIB)/trees.txt
.PHONY: trees
trees: $(TREES)
$(TREES): $(CLIENT)/zones/trees/treemap.mpk $(A)/Zone/TreeMap.cs $(CLI_SRC) $(X)/Cli.Trees.cs $(X)/Cli.Loading.cs | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) trees $(CLIENT) --out $(@D)

# --- maps: the zone and region map pictures and their layout (ui/maps), for the map window (M) -------------
# --- sounds: the install's sound files, their tables, each zone's sounds.dat and zones.dat, copied (M12) ---------------
# The classic and current sound sets (CLASSIC_CLIENT, CURRENT_CLIENT) are optional: an install that isn't there (an
# unmounted share, a player with one install) is left out, not an error.
SOUNDS := $(LIB)/sounds/.sounds.done
# Tested in the shell: the paths may hold spaces ("Dark Age of Camelot"), which make's wildcard splits.
HAVE_CLASSIC := $(if $(CLASSIC_CLIENT),$(shell test -f "$(CLASSIC_CLIENT)/sounds/sndfiles.csv" && echo 1))
HAVE_CURRENT := $(if $(CURRENT_CLIENT),$(shell test -f "$(CURRENT_CLIENT)/sounds/cc_sounds.csv" && echo 1))
.PHONY: sounds
sounds: $(SOUNDS)
$(SOUNDS): $(CLIENT)/sounds/cc_sounds.csv $(CLIENT)/zones/zones.mpk $(CLIENT)/gamedata.mpk $(wildcard $(A)/Sound/*.cs) $(CLI_SRC) $(X)/Cli.Sounds.cs $(X)/Cli.Loading.cs \
            $(if $(CLASSIC_CLIENT),$(wildcard $(CLASSIC_CLIENT)/sounds/sndfiles.csv)) $(if $(CURRENT_CLIENT),$(wildcard $(CURRENT_CLIENT)/sounds/cc_sounds.csv)) | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) sounds $(CLIENT) --out $(@D) $(if $(HAVE_CLASSIC),--classic "$(CLASSIC_CLIENT)") $(if $(HAVE_CURRENT),--current "$(CURRENT_CLIENT)")
	@touch $@

MAPS := $(LIB)/maps/.maps.done
.PHONY: maps
maps: $(MAPS)
$(MAPS): $(CLIENT)/ui/maps/regions.dat $(A)/Zone/MapLayout.cs $(A)/Zone/IniFile.cs $(CLI_SRC) $(X)/Cli.Maps.cs $(X)/Cli.Loading.cs | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) maps $(CLIENT) --out $(@D)
	@touch $@

# --- icons: the spell, style, item and skill icon sheets (icons/*.bmp), for the quickbars --------------------
ICONS := $(LIB)/icons/.icons.done
.PHONY: icons
icons: $(ICONS)
$(ICONS): $(wildcard $(CLIENT)/icons/*.bmp $(CLIENT)/icons/*.BMP $(CLIENT)/Icons/*.bmp $(CLIENT)/Icons/*.BMP $(CLIENT)/ui/atlantis/compass.bmp) $(CLIENT)/gamedata.mpk $(A)/Ui/IconSheets.cs $(A)/Ui/IconTable.cs $(CLI_SRC) $(X)/Cli.Icons.cs | $(TOOL)
	@mkdir -p $(@D)
	$(MPK) icons $(CLIENT) --out $(@D)
	@touch $@

# --- pregame: the character screen's per-realm scenes (pregame/charScreen{Alb,Mid,Hib}.npk) -------------------
# Scenery only: the camera, where the figure stands, extra lights and sound come from our stage files (godot/stages).
PREGAME := $(LIB)/models/pregame/.pregame.done
# Also the creation screen's texts (race/class descriptions, realm descriptions), read at run time from the library.
# The pregame windows' own layouts and art (pregame/*.xml, pregame*.mpk) go to pregame/ui; random names from names.dat.
PREGAME_UI := asset.xml styles.xml uimain.xml character_creation.xml character_customize.xml character_customize_basic.xml \
  character_customize_stats.xml \
  character_location.xml login.xml realm_selection.xml character_selection.xml delete_confirm.xml ok.xml confirm.xml
PREGAME_SRC := $(wildcard $(CLIENT)/pregame/charScreen*.npk) $(CLIENT)/charman/summary.mpk $(CLIENT)/pregame/pregame.mpk \
  $(CLIENT)/pregame/pregame002.mpk $(CLIENT)/charman/names.dat $(CLIENT)/charman/startlocs.mpk \
  $(addprefix $(CLIENT)/pregame/,$(PREGAME_UI)) $(CLIENT)/ui/atlantis/atlantis_01.tga
.PHONY: pregame
pregame: $(PREGAME)
$(PREGAME): $(INDEX) $(MODEL_SRC) $(PREGAME_SRC) $(CLI_SRC) $(X)/Cli.Nif.cs | $(TOOL)
	@mkdir -p $(@D)
	$(foreach r,alb mid hib,$(MPK) model charscreen$(r).nif --index $(INDEX) --library $(LIB) &&) true
	@mkdir -p $(LIB)/pregame
	$(MPK) extract $(CLIENT)/charman/summary.mpk summary.txt --out $(LIB)/pregame
	$(MPK) extract $(CLIENT)/pregame/pregame.mpk realmdesc.txt --out $(LIB)/pregame
	$(MPK) extract $(CLIENT)/charman/startlocs.mpk startlocs.txt --out $(LIB)/pregame
	cp $(CLIENT)/charman/names.dat $(LIB)/pregame/names.dat
	@mkdir -p $(LIB)/pregame/ui
	$(MPK) extract $(CLIENT)/pregame/pregame.mpk --out $(LIB)/pregame/ui
	$(MPK) extract $(CLIENT)/pregame/pregame002.mpk --out $(LIB)/pregame/ui
	cp $(addprefix $(CLIENT)/pregame/,$(PREGAME_UI)) $(LIB)/pregame/ui/
	@# The login dialog's check box draws from the game's own interface sheet (asset.xml: page1).
	cp $(CLIENT)/ui/atlantis/atlantis_01.tga $(LIB)/pregame/ui/
	@# The OpenDAoC installer's creation picture has a freeshard's planner address painted into its heading; a retail
	@# install's (CURRENT_CLIENT) is the same picture without it, so that one is used when there is one.
	if [ -f "$(CURRENT_CLIENT)/pregame/pregame.mpk" ]; then \
	  $(MPK) extract "$(CURRENT_CLIENT)/pregame/pregame.mpk" character_creation.tga --out $(LIB)/pregame/ui; fi
	@touch $@

# --- every zone ----------------------------------------------------------------------------------------
.PHONY: dungeons
dungeons: $(foreach z,$(DUNGEONS),zone$(z))

.PHONY: zones check-zones
zones: $(foreach z,$(ZONES) $(CITIES) $(DUNGEONS),zone$(z)) $(ZONEDIR)/summary.md $(FIGURES) $(SPEFFECTS) $(OBJECTS) $(STRIDES) $(KEEPS) $(LOADING) $(MAPS) $(ICONS) $(SOUNDS) $(TREES) $(PREGAME)

$(ZONEDIR)/summary.md: $(foreach z,$(ZONES) $(CITIES) $(DUNGEONS),$(ZONEDIR)/zone$(z)/zonecheck.md)
	@{ echo "# Zone check, every converted zone (outdoor, cities and dungeons)"; echo; \
	   echo "| Zone | Name | Result |"; echo "|---:|---|---|"; \
	   $(foreach z,$(sort $(ZONES) $(CITIES) $(DUNGEONS)),echo "| $(z) | $(zone$(z)_NAME) | $$(sed -n 3p $(ZONEDIR)/zone$(z)/zonecheck.md) |";) \
	 } > $@.tmp && mv $@.tmp $@
	@echo "summary -> $@ ($$(grep -c ': [1-9][0-9]* error(s)' $@) zone(s) with errors)"

check-zones: zones
	@! grep -q '^| [0-9].*: [1-9][0-9]* error(s)' $(ZONEDIR)/summary.md || \
	  { grep '^| [0-9].*: [1-9][0-9]* error(s)' $(ZONEDIR)/summary.md >&2; echo "zone checks found errors" >&2; exit 1; }

# --- audit: the full audit's rerunnable checks (private/audit/full-audit) ---------------------------------------------
# Every NIF block and extra-data key the converter leaves unused, and every converted model against its NIF, each finding
# either explained in tools/audit-known.txt or counted as UNEXPLAINED. Before handing a converter or rendering change to
# the owner the counts should not grow. Reads the install and the current library (run make zones first).
AUDIT := $(PRIV)/audit/full-audit
.PHONY: audit
audit: | $(TOOL)
	@mkdir -p $(AUDIT)
	$(MPK) blockuse "$(CLIENT)" --known tools/audit-known.txt --out $(AUDIT)/1-nif-blocks.md --tsv $(AUDIT)/1-nif-blocks-unused.tsv --extra $(AUDIT)/2-nif-extra.md | grep -E 'UNEXPLAINED|NIFs'
	$(MPK) modelloss --index $(INDEX) --library $(LIB) --known tools/audit-known.txt --out $(AUDIT)/4-model-loss.md | grep -E 'UNEXPLAINED|models'

# audit-runtime: the client offline in every zone with --fallbacks (about two hours; opens the client window per zone).
.PHONY: audit-runtime
audit-runtime:
	tools/audit-runtime.sh

# --- usage: install files a full conversion never opens ----------------------------------------------
# Converts everything again into a scratch library and zones folder with every read logged (DAOC_FILE_LOG,
# InstallFiles), then lists the install against the log: what is never opened, grouped, each group either
# explained in tools/usage-known.txt or listed for review. Slow (a full conversion); the scratch folder is removed.
USAGE := $(BUILD)/usage
.PHONY: usage
usage: | $(TOOL)
	rm -rf $(USAGE) && mkdir -p $(USAGE)
	DAOC_FILE_LOG=$(abspath $(USAGE))/opened.tsv $(MAKE) zones LIB=$(USAGE)/library ZONEDIR=$(USAGE)/zones > $(USAGE)/make.log
	$(MPK) usage "$(CLIENT)" --log $(USAGE)/opened.tsv --known tools/usage-known.txt --out $(PRIV)/audit/usage.md
	rm -rf $(USAGE)/library $(USAGE)/zones

# --- cleaning ----------------------------------------------------------------------------------------
.PHONY: clean clean-library help list
clean-zone%:
	rm -rf $(ZONEDIR)/zone$$(printf %03d $$(expr $* + 0))

# One line per zone in the install, in zone order: outdoor zones and cities with their state (not
# converted, or the zone check's result), then the kinds we don't convert yet (dungeons: roadmap M11).
list:
	@$(foreach z,$(sort $(ZONES) $(CITIES) $(DUNGEONS) $(OTHERS)),r=$$(sed -n 3p $(ZONEDIR)/zone$(z)/zonecheck.md 2>/dev/null); \
	  k="$(zone$(z)_KIND)"; if [ "$$k" = outdoor ]; then s="$${r:-not converted}"; \
	  elif [ "$$k" = city ] || [ "$$k" = dungeon ]; then s="$$k: $${r:-not converted}"; else s="$$k: not convertible yet"; fi; \
	  printf '%4d  %-30s %s\n' $$(expr $(z) + 0) "$(zone$(z)_NAME)" "$$s";)

clean-library:
	rm -rf $(LIB)/models $(LIB)/textures $(LIB)/loading $(LIB)/maps $(LIB)/icons $(LIB)/sounds $(LIB)/keeps \
	  $(LIB)/trees.txt $(LIB)/.client

clean: clean-library
	rm -rf $(BUILD) $(wildcard $(ZONEDIR)/zone[0-9][0-9][0-9]) $(ZONEDIR)/summary.md

help:
	@sed -n '3,19p' $(firstword $(MAKEFILE_LIST)) | sed 's/^# \{0,1\}//'
