#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Turn a model catalog (catalog.json: kind, id, nif) into a jobs file for the CatalogRenderer scene.

    tools/catalog_jobs.py CATALOG.json LIBRARY_DIR JOBS.tsv [--kinds npc,item,spell,moneffect] [--client 1.127]
                          [--convert-list LIST.tsv] [--armour]

One line per picture: "<kind>-<id><TAB><glb path under the library><TAB><texture scope>".
- npc: monsters.csv id (OpenDAoC's NPC Model) -> models/model<id>.glb (the converted figure); an id the figure
  converter leaves out (an unskinned figure: the CSR robes) -> its NIF, models/figures/<nif>.glb or models/<nif>.glb.
- item, spell, moneffect: the row's NIF -> models/items|effects/<nif>.glb, else models/<nif>.glb (names compared
  without case).
- object rows show their item model's picture (field "model" = an item id), so they get no job of their own; creature
  rows (monnifs figure ids) are covered by the npc rows.
- An item whose NIF names a texture the library doesn't have (a placeholder) gets column 4 "skin=<texture>": its first
  object's skin from models/cata_gear.json, as the world draws it.
- --armour: object rows with no model of their own (model 0/1) that are worn armour or cloaks (models/cata_items.json)
  or helms, Catacombs and full helms (models/cata_gear.json) -> object-<id>, dressed on a plain Catacombs figure of a male of the realm's base
  race (Briton, Norseman, Celt; the realm guessed from the name, else Albion), job column 4 "dress=<model id>:<slot>:<id>".
Rows with no converted model are counted as skipped (no file in the library) and listed in JOBS.tsv.missing.
--convert-list LIST.tsv writes those rows' models as "<scope><TAB><nif>" lines for `mpk model @LIST.tsv`: the world's
converters build only what the game tables use, so most of a catalog's extra rows were never converted. Run it, then
this script again.
"""
import collections
import json
import os
import re
import sys


def main():
    args = sys.argv[1:]
    if len(args) < 3:
        sys.exit(__doc__)
    catalog, library, out = args[:3]
    armour = "--armour" in args
    if armour:
        args.remove("--armour")
    opt = dict(zip(args[3::2], args[4::2]))
    kinds = opt.get("--kinds", "npc,item,spell,moneffect").split(",")
    client = opt.get("--client")

    models = os.path.join(library, "models")
    index = {}
    for sub in ("", "items", "effects", "figures"):
        folder = os.path.join(models, sub)
        if not os.path.isdir(folder):
            continue
        for f in os.listdir(folder):
            if f.lower().endswith(".glb"):
                index.setdefault((sub, f[:-4].lower()), os.path.join("models", sub, f) if sub else os.path.join("models", f))

    def find(nif, first):
        nif = (nif or "").lower()
        for sub in (first, ""):
            if (sub, nif) in index:
                return index[(sub, nif)]
        return None

    rows = json.load(open(catalog))["models"]
    counts = collections.Counter()
    jobs, missing, seen = [], [], set()
    convert = {}
    for r in rows:
        kind = r["kind"]
        if kind not in kinds:
            continue
        if client and not r.get("clients", {}).get(client, {}).get("row"):
            continue
        if kind == "object":
            continue   # objects: their item's picture, or with --armour a dressed figure (armour_jobs)
        name = f"{kind}-{r['id']}"
        if kind == "npc":
            path, scope = os.path.join("models", f"model{r['id']}.glb"), "figures"
            path = path if os.path.exists(os.path.join(library, path)) else find(r.get("nif"), "figures")
        elif kind == "item":
            path, scope = find(r.get("nif"), "items"), "items"
        else:
            path, scope = find(r.get("nif"), "effects"), "effects"
        if path is None:
            counts[kind, "missing"] += 1
            missing.append(f"{name}\t{r.get('nif', '')}")
            if (r.get("nif") or "").strip() and r["nif"].lower() not in ("unused", "not_implimented"):
                convert.setdefault(r["nif"].lower(), (scope, r["nif"]))
            continue
        if name in seen:
            continue
        seen.add(name)
        counts[kind, "job"] += 1
        jobs.append(f"{name}\t{path}\t{scope}")

    skins = placeholder_skins(library, [j for j in jobs if j.startswith("item-")])
    jobs = [j + "\tskin=" + skins[os.path.splitext(os.path.basename(j.split("\t")[1]))[0].lower()]
            if j.startswith("item-") and os.path.splitext(os.path.basename(j.split("\t")[1]))[0].lower() in skins else j
            for j in jobs]
    if skins:
        print(f"items: {sum(1 for j in jobs if '\tskin=' in j)} wear their object's skin (placeholder textures)")
    if armour:
        jobs += armour_jobs(rows, models, counts)
        kinds = kinds if "object" in kinds else kinds + ["object"]
    with open(out, "w") as f:
        f.write("\n".join(jobs) + "\n")
    with open(out + ".missing", "w") as f:
        f.write("\n".join(missing) + "\n")
    if "--convert-list" in opt:
        with open(opt["--convert-list"], "w") as f:
            f.write("".join(f"{sc}\t{nif}\n" for sc, nif in convert.values()))
        print(f"{len(convert)} model(s) to convert: {opt['--convert-list']}")
    for kind in kinds:
        print(f"{kind}: {counts[kind, 'job']} jobs, {counts[kind, 'missing']} with no converted model")


# A plain male of each realm's base race (catacombs.csv model id, its fig3 figure); the realm from words in the name.
FIGURES = {"alb": (8, 1), "mid": (153, 15), "hib": (302, 33)}
REALM_WORDS = [("mid", ("midgard", "(mid)", " mid ", "norse", "viking", "savage", "troll", "kobold", "valkyn", "dwarf",
                        "skald", "thane", "berserker", "warrior")),
               ("hib", ("hibern", "(hib)", " hib ", "celt", "elf", "lurikeen", "firbolg", "sylvan", "shar", "hero",
                        "champion", "blademaster", "warden"))]
SLOTS = [("body", 25), ("legs", 27), ("arms", 28), ("gloves", 22), ("boots", 23), ("cloak", 26)]


def armour_jobs(rows, models, counts):
    items = json.load(open(os.path.join(models, "cata_items.json")))
    gear_path = os.path.join(models, "cata_gear.json")
    gear = json.load(open(gear_path)).get("items", {}) if os.path.exists(gear_path) else {}
    jobs = []
    for r in rows:
        if r["kind"] != "object" or r.get("model") not in (0, 1, None):
            continue
        key = str(r["id"])
        slot = None
        if key in items:
            parts = set(items[key].get("m", {})) | set(items[key].get("f", {}))
            slot = next((n for part, n in SLOTS if part in parts), None)
        elif key in gear and (gear[key].get("helms") or gear[key].get("full_helm") is not None):
            slot = 21
        if slot is None:
            continue
        name = " " + r.get("name", "").lower() + " "
        realm = next((k for k, words in REALM_WORDS if any(w in name for w in words)), "alb")
        row, fig3 = FIGURES[realm]
        counts["object", "job"] += 1
        jobs.append(f"object-{r['id']}\tmodels/cata_fig{fig3}.glb\tfigures\tdress={row}:{slot}:{r['id']}")
    return jobs


# An item NIF whose material names a texture that isn't in the library (a placeholder such as "toa_helms_plate01")
# wears its object's skin in the world: cata_gear.json's helm_texture (per-race helm NIFs) or texture (held items),
# from the first object (lowest id) that uses it. Returns {glb stem (lower case): texture}.
TEX_DIRS = ["overrides", "textures/items", "textures/figures", "textures", ""]
SKIP_MAT = re.compile(r"^(eod|mesh\d+(_\d+)?$|cloakpattern)", re.I)


def placeholder_skins(library, jobs):
    import struct
    gear_path = os.path.join(library, "models", "cata_gear.json")
    if not os.path.exists(gear_path):
        return {}
    skins = {}
    for oid, g in sorted(json.load(open(gear_path)).get("items", {}).items(), key=lambda kv: int(kv[0])):
        for nif in (g.get("helms") or {}).values():
            if g.get("helm_texture"):
                skins.setdefault(os.path.splitext(nif)[0].lower(), g["helm_texture"])
        if g.get("nif") and g.get("texture"):
            skins.setdefault(os.path.splitext(g["nif"])[0].lower(), g["texture"])
    have = set()
    for d in TEX_DIRS:
        p = os.path.join(library, d)
        if os.path.isdir(p):
            have |= {os.path.splitext(f)[0].lower() for f in os.listdir(p)
                     if os.path.splitext(f)[1].lower() in (".dds", ".tga", ".bmp", ".png")}
    out = {}
    for job in jobs:
        glb = os.path.join(library, job.split("\t")[1])
        stem = os.path.splitext(os.path.basename(glb))[0].lower()
        if stem not in skins or not os.path.exists(glb):
            continue
        b = open(glb, "rb").read()
        mats = [m.get("name", "") for m in json.loads(b[20:20 + struct.unpack_from("<I", b, 12)[0]]).get("materials", [])]
        if any(m and not SKIP_MAT.match(m) and m.lower() not in have for m in mats):
            out[stem] = skins[stem]
    return out


if __name__ == "__main__":
    main()
