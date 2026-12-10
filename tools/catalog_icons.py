#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Draw icon-only catalog entries (potions, rings: objects with no 3D model) from the converted icon sheets.

    tools/catalog_icons.py LIST.tsv LIBRARY_DIR OUT_DIR [--size 512]

LIST.tsv: one "<name><TAB><icon>" line each, where <icon> is an icons.csv ID (objects.csv column 3, the number an
item's inventory picture comes from) and <name> the picture's name (e.g. object-99 -> OUT_DIR/object-99.webp).
As the client's inventory draws it (WorldView.Inventory.ItemPicture): icons.csv ID -> baseIconId and borderId; the
base is a 32 x 32 cell of LIBRARY_DIR/icons/<kind>_<first>.bmp (DaocAssets.Ui.IconSheets: 100 to a sheet, ten to a row),
the border a cell of brdr_0.bmp drawn over it with black see-through. A base of -1 draws nothing; another negative one,
or one with no sheet, draws icon 0 (the question mark), as retail does. The cell is enlarged with nearest-neighbour
scaling so the original pixels stay sharp. Existing pictures are kept (rerun to resume). Needs Pillow.
"""
import csv
import os
import re
import sys

from PIL import Image

SIZE, PER_ROW, PER_SHEET = 32, 10, 100
KINDS = ("spl", "cbt", "wpn", "itm", "skl")


def main():
    args = sys.argv[1:]
    if len(args) < 3:
        sys.exit(__doc__)
    listing, library, out = args[:3]
    opt = dict(zip(args[3::2], args[4::2]))
    size = int(opt.get("--size", 512))
    icons = os.path.join(library, "icons")

    sheets = {}
    for f in os.listdir(icons):
        m = re.fullmatch(r"([a-z]+)_(\d+)\.bmp", f.lower())
        if m and m.group(1) in KINDS and int(m.group(2)) % PER_SHEET == 0:
            sheets.setdefault(int(m.group(2)), f)

    table = {}
    with open(os.path.join(icons, "icons.csv"), newline="", encoding="latin-1") as f:
        for row in csv.reader(f):
            if len(row) > 3 and row[0].strip().lstrip("-").isdigit():
                table[int(row[0])] = (int(row[2] or -1), int(row[3] or -1))

    cache = {}

    def sheet(name):
        if name not in cache:
            cache[name] = Image.open(os.path.join(icons, name)).convert("RGBA")
        return cache[name]

    def cell(name, n):
        c = n % PER_SHEET
        x, y = c % PER_ROW * SIZE, c // PER_ROW * SIZE
        return sheet(name).crop((x, y, x + SIZE, y + SIZE))

    os.makedirs(out, exist_ok=True)
    done = skipped = failed = 0
    failures = []
    for line in open(listing):
        parts = line.rstrip("\n").split("\t")
        if len(parts) < 2 or not parts[1].strip().lstrip("-").isdigit():
            continue
        name, icon = parts[0], int(parts[1])
        target = os.path.join(out, name + ".webp")
        if os.path.exists(target):
            skipped += 1
            continue
        base, border = table.get(icon, (-1, -1))
        if base == -1:
            failed += 1
            failures.append(f"{name}\tno icon (icons.csv {icon}: base -1 or no row)")
            continue
        if base < 0 or base // PER_SHEET * PER_SHEET not in sheets:
            base = 0   # retail's question mark
        img = cell(sheets[base // PER_SHEET * PER_SHEET], base)
        if border >= 0 and "brdr_0.bmp" in os.listdir(icons):
            frame = cell("brdr_0.bmp", border)
            # black is see-through in the border frames
            frame.putalpha(frame.convert("L").point(lambda v: 0 if v == 0 else 255))
            img.alpha_composite(frame)
        img.resize((size, size), Image.NEAREST).save(target, "WEBP", lossless=True)
        done += 1
    if failures:
        with open(os.path.join(out, "icon-failures.tsv"), "a") as f:
            f.write("\n".join(failures) + "\n")
    print(f"[icons] {done} drawn, {skipped} already there, {failed} with no icon")


if __name__ == "__main__":
    main()
