#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Turn a model catalog (catalog.json: kind, id, nif) into a jobs file for the CatalogRenderer scene.

    tools/catalog_jobs.py CATALOG.json LIBRARY_DIR JOBS.tsv [--kinds npc,item,spell,moneffect] [--client 1.127]
                          [--convert-list LIST.tsv]

One line per picture: "<kind>-<id><TAB><glb path under the library><TAB><texture scope>".
- npc: monsters.csv id (OpenDAoC's NPC Model) -> models/model<id>.glb (the converted figure); an id the figure
  converter leaves out (an unskinned figure: the CSR robes) -> its NIF, models/figures/<nif>.glb or models/<nif>.glb.
- item, spell, moneffect: the row's NIF -> models/items|effects/<nif>.glb, else models/<nif>.glb (names compared
  without case).
- object rows show their item model's picture (field "model" = an item id), so they get no job of their own; creature
  rows (monnifs figure ids) are covered by the npc rows.
Rows with no converted model are counted as skipped (no file in the library) and listed in JOBS.tsv.missing.
--convert-list LIST.tsv writes those rows' models as "<scope><TAB><nif>" lines for `mpk model @LIST.tsv`: the world's
converters build only what the game tables use, so most of a catalog's extra rows were never converted. Run it, then
this script again.
"""
import collections
import json
import os
import sys


def main():
    args = sys.argv[1:]
    if len(args) < 3:
        sys.exit(__doc__)
    catalog, library, out = args[:3]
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


if __name__ == "__main__":
    main()
