#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""List the zone gates in your own DAoC client install, and check a shard's gate table against them.

A gate (zone jump point) is a line on the ground in the client's world data: walk across it and the client tells
the server "I walked into gate N", and the server moves you wherever its own table says gate N leads. Each zone
keeps its gates in zonejump.csv inside its zone archive. This script reads them from the install you point it at
and writes them out in world coordinates, so you can compare them with a server's gate table.

    python3 daoc_gates.py INSTALL [--out DIR]
    python3 daoc_gates.py INSTALL --zonepoints zonepoint.tsv [--compare LABEL=OTHER_INSTALL ...] [--out DIR]

INSTALL is a client folder (the one holding zones/). It is only read. Output goes to DIR (default ./gates-out):

    gates-<label>.csv        every gate line: id, name, zone, region, end points (x1, y1, x2, y2) and height (z1, z2)
    zonepoints-check.csv     with --zonepoints: each server row, its class and the nearest client line in every install
    missing-<label>.csv      with --zonepoints: client gate ids the server has no row for
    summary.md               counts and the classes explained

The server table: dump OpenDAoC's (or DOLSharp's) zonepoint table as tab-separated text with a header row, e.g.

    mysql -B -e "SELECT Id, Realm, SourceRegion, SourceX, SourceY, SourceZ, TargetRegion, TargetX, TargetY, TargetZ
                 FROM zonepoint ORDER BY Id, Realm" opendaoc > zonepoint.tsv

Zones are placed with the install's own zones.dat (region and offset per zone, 8192 units per offset step).
--zone-table FILE places them with a tab-separated table instead (zone, region, offset x, offset y, ...), such as
the server's own zone table, for the rare zones where an install's zones.dat and the server disagree.

Standard library only (Python 3.8+). Written for eod-client (https://github.com/joej/eod-client); the archive reader
follows the MPAK layout described in src/DaocAssets/Mpk/MpkArchive.cs there.
"""

import argparse
import csv
import io
import math
import os
import re
import struct
import sys
import zlib
from collections import defaultdict

AT = 256      # a server source this close to a client line (in world units) is "at" the gate
NEAR = 1024   # within this, "near"
Z_SLACK = 128

# ---------------------------------------------------------------------------------------------------------------
# MPAK archives (.mpk): "MPAK", 0x02, a 16-byte header XORed with its byte index (four little-endian uint32: CRC-32
# of the compressed directory, compressed directory size, compressed name size, member count), then three regions
# of zlib streams: the archive's name, the directory (284-byte records), and one stream per member.
# Each record: name[256], timestamp, 4, unused offset, uncompressed size, compressed offset, compressed size, CRC-32.


class MpkError(Exception):
    pass


class Mpk:
    RECORD = 284

    def __init__(self, path):
        self.path = path
        with open(path, "rb") as f:
            head = f.read(21)
            if len(head) < 21 or head[:4] != b"MPAK":
                raise MpkError(f"{path}: not an MPK archive")
            if head[4] != 2:
                raise MpkError(f"{path}: unexpected byte 0x{head[4]:02x} after the magic")
            h = bytes(b ^ i for i, b in enumerate(head[5:21]))
            dir_crc, dir_csize, name_csize, count = struct.unpack("<4I", h)
            f.seek(21 + name_csize)
            dir_comp = f.read(dir_csize)
        if len(dir_comp) != dir_csize or zlib.crc32(dir_comp) != dir_crc:
            raise MpkError(f"{path}: directory failed its CRC check")
        directory = zlib.decompress(dir_comp)
        if len(directory) < count * self.RECORD:
            raise MpkError(f"{path}: directory is short")
        self.data_start = 21 + name_csize + dir_csize
        self.members = {}
        for k in range(count):
            rec = directory[k * self.RECORD:(k + 1) * self.RECORD]
            name = rec[:256].split(b"\0", 1)[0].decode("utf-8", "replace")
            _ts, _four, _off, usize, coff, csize, crc = struct.unpack("<7I", rec[256:284])
            self.members[name.lower()] = (name, usize, coff, csize, crc)

    def names(self):
        return [m[0] for m in self.members.values()]

    def read(self, name):
        """A member's bytes by name (case-insensitive), or None if the archive has no such member."""
        m = self.members.get(name.lower())
        if m is None:
            return None
        stored, usize, coff, csize, crc = m
        with open(self.path, "rb") as f:
            f.seek(self.data_start + coff)
            comp = f.read(csize)
        if len(comp) != csize or zlib.crc32(comp) != crc:
            raise MpkError(f"{self.path}: member {stored} failed its CRC check")
        data = zlib.decompress(comp)
        if len(data) != usize:
            raise MpkError(f"{self.path}: member {stored} is {len(data)} bytes, directory says {usize}")
        return data


# ---------------------------------------------------------------------------------------------------------------
# The install


def ifind(base, *parts):
    """base/parts..., matching each part case-insensitively (installs differ: Zone000 vs zone001, ZONEJUMP.CSV)."""
    cur = base
    for p in parts:
        if not os.path.isdir(cur):
            return None
        hit = [e for e in os.listdir(cur) if e.lower() == p.lower()]
        if not hit:
            return None
        cur = os.path.join(cur, hit[0])
    return cur


# Where a zone's archives are: the tutorial, New Frontiers and housing copies come before zones/ (the client prefers
# them; some zones exist only there). The same rule as eod-client's asset pipeline (tools/lib/zones-mk.sh).
ZONE_ROOTS = [("tutorial", "zones"), ("frontiers", "zones"), ("phousing", "zones"), ("zones",)]


def zone_folders(install):
    """{zone number: folder} for every zone folder that has its datNNN.mpk, by the rule above."""
    found = {}
    for root in ZONE_ROOTS:
        d = ifind(install, *root)
        if not d:
            continue
        for e in os.listdir(d):
            m = re.fullmatch(r"zone(\d+)", e, re.I)
            if not m:
                continue
            n = int(m.group(1))
            if n in found:
                continue
            folder = os.path.join(d, e)
            if ifind(folder, f"dat{n:03d}.mpk"):
                found[n] = folder
    return found


def parse_ini(text):
    sections, cur = {}, None
    for line in text.splitlines():
        line = line.strip().lstrip("﻿")
        if not line or line.startswith(";"):
            continue
        m = re.match(r"\[([^\]]+)\]", line)  # "[zone249];Darkness Falls ..." carries a comment after the name
        if m:
            cur = sections.setdefault(m.group(1).strip().lower(), {})
        elif cur is not None and "=" in line:
            k, v = line.split("=", 1)
            cur[k.strip().lower()] = v.strip()
    return sections


def zone_table_from_install(install):
    """{zone: (region, x offset, y offset, name)} from zones/zones.mpk -> zones.dat."""
    path = ifind(install, "zones", "zones.mpk")
    if not path:
        raise SystemExit(f"{install}: no zones/zones.mpk (is this a DAoC client folder?)")
    data = Mpk(path).read("zones.dat")
    if data is None:
        raise SystemExit(f"{path}: no zones.dat inside")
    table = {}
    for sec, kv in parse_ini(data.decode("latin-1")).items():
        m = re.fullmatch(r"zone(\d+)", sec)
        if not m:
            continue
        try:
            table[int(m.group(1))] = (int(kv["region"]), int(kv["region_offset_x"]) * 8192,
                                      int(kv["region_offset_y"]) * 8192, kv.get("name", ""))
        except (KeyError, ValueError):
            pass
    return table


def zone_table_from_file(path):
    table = {}
    for line in open(path, encoding="utf-8"):
        if not line.strip() or line.startswith("#"):
            continue
        c = line.rstrip("\n").split("\t")
        try:
            table[int(c[0])] = (int(c[1]), int(c[2]) * 8192, int(c[3]) * 8192, c[6] if len(c) > 6 else "")
        except (IndexError, ValueError):
            continue  # a header row
    return table


class Line:
    __slots__ = ("id", "name", "zone", "zone_name", "region", "x1", "y1", "x2", "y2", "z1", "z2")

    def __init__(self, **kw):
        for k, v in kw.items():
            setattr(self, k, v)


def read_gates(install, zone_table, warn):
    """Every gate line in the install, in world coordinates."""
    lines = []
    for n, folder in sorted(zone_folders(install).items()):
        text = None
        for arch in (f"csv{n:03d}.mpk", f"dat{n:03d}.mpk"):
            p = ifind(folder, arch)
            if not p or os.path.getsize(p) == 0:  # some installs carry empty placeholder archives
                continue
            try:
                data = Mpk(p).read("zonejump.csv")
            except MpkError as e:
                warn(str(e))
                continue
            if data is not None:
                text = data.decode("latin-1")
                break
        if text is None:
            continue
        if n not in zone_table:
            warn(f"zone {n:03d} has gates but no entry in the zone table: skipped")
            continue
        region, ox, oy, zname = zone_table[n]
        # Rows: row, name, x1, y1, x2, y2, z1, z2, gate id[, ...]; x/y zone-local.
        for row in csv.reader(io.StringIO(text)):
            if len(row) < 9 or not row[8].strip().isdigit():
                continue
            try:
                x1, y1, x2, y2, z1, z2 = (float(row[i]) for i in range(2, 8))
            except ValueError:
                continue
            lines.append(Line(id=int(row[8]), name=row[1].strip(), zone=n, zone_name=zname, region=region,
                              x1=ox + x1, y1=oy + y1, x2=ox + x2, y2=oy + y2, z1=z1, z2=z2))
    return lines


# ---------------------------------------------------------------------------------------------------------------
# Comparing with a server's zonepoint table


def seg_dist(px, py, l):
    dx, dy = l.x2 - l.x1, l.y2 - l.y1
    d2 = dx * dx + dy * dy
    t = 0.0 if d2 == 0 else max(0.0, min(1.0, ((px - l.x1) * dx + (py - l.y1) * dy) / d2))
    return math.hypot(px - (l.x1 + t * dx), py - (l.y1 + t * dy))


def nearest(lines, region, x, y):
    best = None
    for l in lines:
        if l.region != region:
            continue
        d = seg_dist(x, y, l)
        if best is None or d < best[0]:
            best = (d, l)
    return best


def read_zonepoints(path):
    text = open(path, encoding="utf-8-sig").read()
    dialect = "excel-tab" if "\t" in text.splitlines()[0] else "excel"
    rows = []
    for r in csv.DictReader(io.StringIO(text), dialect=dialect):
        r = {k.strip().lower(): (v or "").strip() for k, v in r.items() if k}
        try:
            rows.append({
                "id": int(r["id"]), "realm": int(r.get("realm") or 0) if r.get("realm", "NULL") != "NULL" else 0,
                "sregion": int(r["sourceregion"]), "sx": float(r["sourcex"]), "sy": float(r["sourcey"]),
                "sz": float(r["sourcez"]), "tregion": r.get("targetregion", ""), "tx": r.get("targetx", ""),
                "ty": r.get("targety", ""), "tz": r.get("targetz", "")})
        except (KeyError, ValueError) as e:
            raise SystemExit(f"{path}: needs columns Id, Realm, SourceRegion, SourceX, SourceY, SourceZ ({e})")
    return rows


CLASSES = [
    ("ok", "The client has a line with this id at the server's source (within %d units)." % AT),
    ("near", "The client's line with this id is close to the server's source (%d-%d units), not on it." % (AT + 1, NEAR)),
    ("other-install", "This install has the gate elsewhere, but a --compare install has it at or near the source:"
                      " the server's location follows that install's data."),
    ("copied", "The server's source sits on a different gate's line (named in on_gate): probably a copied row."),
    ("elsewhere", "The client has this id, but far from the source or in another region."),
    ("no-line", "No install has a line with this id (a gate the client can never report)."),
]


def check(points, installs):
    """installs: [(label, lines)], the first one primary. Returns rows of (point, class, per-install, on_gate)."""
    by_id = [(label, _group(lines)) for label, lines in installs]
    out = []
    for p in points:
        per = []
        for label, groups in by_id:
            ls = groups.get(p["id"], [])
            if not ls:
                per.append(("none", None, None, None))
                continue
            b = nearest(ls, p["sregion"], p["sx"], p["sy"])
            if b is None:
                per.append(("other-region", None, ls[0], sorted({l.region for l in ls})))
                continue
            d, l = b
            word = "at" if d <= AT else "near" if d <= NEAR else "far"
            per.append((word, d, l, l.z1 - Z_SLACK <= p["sz"] <= l.z2 + Z_SLACK))
        on_gate = ""
        b = nearest([l for l in installs[0][1] if l.id != p["id"]], p["sregion"], p["sx"], p["sy"])
        if b and b[0] <= AT:
            on_gate = f"{b[1].id} {b[1].name}"
        primary = per[0][0]
        others = [x[0] for x in per[1:]]
        if primary == "at":
            cls = "ok"
        elif primary == "near":
            cls = "near"
        elif any(w in ("at", "near") for w in others):
            cls = "other-install"
        elif on_gate:
            cls = "copied"
        elif primary == "none" and all(w == "none" for w in others):
            cls = "no-line"
        else:
            cls = "elsewhere"
        out.append((p, cls, per, on_gate))
    return out


def _group(lines):
    g = defaultdict(list)
    for l in lines:
        g[l.id].append(l)
    return g


# ---------------------------------------------------------------------------------------------------------------


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("install", help="your DAoC client folder (the one holding zones/)")
    ap.add_argument("--label", default="install", help="a name for it in the output (default: install)")
    ap.add_argument("--zonepoints", help="the server's zonepoint table, tab-separated with a header row")
    ap.add_argument("--compare", action="append", default=[], metavar="LABEL=PATH",
                    help="another client install to check the server rows against (repeatable)")
    ap.add_argument("--zone-table", help="place zones with this tab-separated table instead of each install's zones.dat")
    ap.add_argument("--out", default="gates-out", help="output folder (default: ./gates-out)")
    a = ap.parse_args(argv)

    warnings = []
    os.makedirs(a.out, exist_ok=True)
    installs = [(a.label, a.install)]
    for c in a.compare:
        if "=" not in c:
            ap.error(f"--compare wants LABEL=PATH, got {c!r}")
        installs.append(tuple(c.split("=", 1)))

    loaded = []
    for label, path in installs:
        table = zone_table_from_file(a.zone_table) if a.zone_table else zone_table_from_install(path)
        lines = read_gates(path, table, lambda m, label=label: warnings.append(f"{label}: {m}"))
        loaded.append((label, lines))
        with open(os.path.join(a.out, f"gates-{label}.csv"), "w", newline="") as f:
            w = csv.writer(f)
            w.writerow(["id", "name", "zone", "zone_name", "region", "x1", "y1", "x2", "y2", "z1", "z2"])
            for l in sorted(lines, key=lambda l: (l.id, l.zone, l.name)):
                w.writerow([l.id, l.name, l.zone, l.zone_name, l.region, *(round(v) for v in (l.x1, l.y1, l.x2, l.y2)),
                            round(l.z1), round(l.z2)])
        print(f"{label}: {len(lines)} gate lines, {len({l.id for l in lines})} gate ids, "
              f"{len({l.zone for l in lines})} zones with gates")

    summary = ["# Gate check\n"]
    for label, lines in loaded:
        summary.append(f"- **{label}**: {len(lines)} gate lines, {len({l.id for l in lines})} gate ids")
    if a.zonepoints:
        points = read_zonepoints(a.zonepoints)
        rows = check(points, loaded)
        with open(os.path.join(a.out, "zonepoints-check.csv"), "w", newline="") as f:
            w = csv.writer(f)
            head = ["id", "realm", "source_region", "source_x", "source_y", "source_z", "target_region", "target_x",
                    "target_y", "target_z", "class", "on_gate"]
            for label, _ in loaded:
                head += [f"{label}_line", f"{label}_distance", f"{label}_z_ok"]
            w.writerow(head)
            for p, cls, per, on_gate in rows:
                r = [p["id"], p["realm"], p["sregion"], round(p["sx"]), round(p["sy"]), round(p["sz"]), p["tregion"],
                     p["tx"], p["ty"], p["tz"], cls, on_gate]
                for word, d, l, extra in per:
                    if word == "none":
                        r += ["", "", ""]
                    elif word == "other-region":
                        r += [f"{l.name} (region {'/'.join(map(str, extra))})", "other region", ""]
                    else:
                        r += [l.name, round(d), "yes" if extra else "no"]
                w.writerow(r)
        counts = defaultdict(list)
        for p, cls, _, _ in rows:
            counts[cls].append(f"{p['id']}" + (f"/{p['realm']}" if p["realm"] else ""))
        summary.append(f"\nServer rows: {len(points)} ({len({p['id'] for p in points})} gate ids). "
                       f"Checked against **{loaded[0][0]}**" +
                       (f", with {', '.join(l for l, _ in loaded[1:])} for comparison." if len(loaded) > 1 else "."))
        summary.append("")
        for cls, text in CLASSES:
            if counts[cls]:
                summary.append(f"- **{cls}** ({len(counts[cls])}): {text} {', '.join(counts[cls])}")
        server_ids = {p["id"] for p in points}
        for label, lines in loaded:
            g = _group(lines)
            miss = sorted(i for i in g if i not in server_ids)
            with open(os.path.join(a.out, f"missing-{label}.csv"), "w", newline="") as f:
                w = csv.writer(f)
                w.writerow(["id", "name", "zone", "zone_name", "region", "lines"])
                for i in miss:
                    l = g[i][0]
                    w.writerow([i, l.name, l.zone, l.zone_name, l.region, len(g[i])])
            summary.append(f"\n**{label}**: {len(miss)} of its {len(g)} gate ids have no server row "
                           f"(missing-{label}.csv).")
    if warnings:
        summary.append("\n## Warnings\n")
        summary += [f"- {w}" for w in warnings]
    with open(os.path.join(a.out, "summary.md"), "w") as f:
        f.write("\n".join(summary) + "\n")
    print("\n".join(summary[1:]))
    print(f"\nWritten to {a.out}/")


if __name__ == "__main__":
    sys.exit(main())
