#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Tests for daoc_gates.py:  python3 tools/gates/test_daoc_gates.py

The offline tests build their own archives and gate lines. The live test reads a real install (DAOC_CLIENT=<folder>)
and checks every zone's gates against eod-client's converted private/zones/zoneNNN/jumps.csv, which the C# archive
reader produced: the two readers must agree line for line. It is skipped when either is missing.
"""

import csv
import os
import struct
import sys
import tempfile
import unittest
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, HERE)
import daoc_gates as g  # noqa: E402


def write_mpk(path, members):
    """A minimal MPAK archive holding {name: bytes}, laid out as the reader expects."""
    name_c = zlib.compress(b"test.mpk")
    data, records, off = b"", b"", 0
    for name, body in members.items():
        c = zlib.compress(body)
        records += name.encode().ljust(256, b"\0") + struct.pack("<7I", 0, 4, 0, len(body), off, len(c), zlib.crc32(c))
        data += c
        off += len(c)
    dir_c = zlib.compress(records)
    header = struct.pack("<4I", zlib.crc32(dir_c), len(dir_c), len(name_c), len(members))
    with open(path, "wb") as f:
        f.write(b"MPAK\x02" + bytes(b ^ i for i, b in enumerate(header)) + name_c + dir_c + data)


class Archive(unittest.TestCase):
    def test_reads_members_case_insensitively(self):
        with tempfile.TemporaryDirectory() as d:
            p = os.path.join(d, "a.mpk")
            write_mpk(p, {"ZONEJUMP.CSV": b"1,Gate,0,0,10,0,0,100,7\n", "other.txt": b"x"})
            a = g.Mpk(p)
            self.assertEqual(a.read("zonejump.csv"), b"1,Gate,0,0,10,0,0,100,7\n")
            self.assertIsNone(a.read("missing.csv"))

    def test_rejects_a_corrupt_member(self):
        with tempfile.TemporaryDirectory() as d:
            p = os.path.join(d, "a.mpk")
            write_mpk(p, {"f": b"hello hello hello"})
            with open(p, "rb") as f:
                raw = bytearray(f.read())
            raw[-3] ^= 0xFF
            with open(p, "wb") as f:
                f.write(raw)
            with self.assertRaises(g.MpkError):
                g.Mpk(p).read("f")

    def test_rejects_a_non_archive(self):
        with tempfile.TemporaryDirectory() as d:
            p = os.path.join(d, "a.mpk")
            with open(p, "wb") as f:
                f.write(b"not an archive at all")
            with self.assertRaises(g.MpkError):
                g.Mpk(p)


class Install(unittest.TestCase):
    def make(self, d):
        """An install with zone 9 in zones/ (gate in csv009) and zone 28 in Tutorial/zones (gate in dat028)."""
        os.makedirs(os.path.join(d, "zones", "ZONE009"))
        os.makedirs(os.path.join(d, "Tutorial", "zones", "zone028"))
        write_mpk(os.path.join(d, "zones", "zones.mpk"), {"zones.dat": (
            "[zone009] ;a comment after the name\r\nregion=1\r\nname=Marsh\r\nregion_offset_x=51\r\n"
            "region_offset_y=75\r\n\r\n[zone028];no space\r\nregion=27\r\nregion_offset_x=1\r\nregion_offset_y=1\r\n"
        ).encode()})
        write_mpk(os.path.join(d, "zones", "ZONE009", "dat009.mpk"), {"terrain.pcx": b""})
        write_mpk(os.path.join(d, "zones", "ZONE009", "csv009.mpk"),
                  {"ZONEJUMP.CSV": b"1,AvalonExp,44155,18011,44338,18018,1713,1906,153,1\n"})
        write_mpk(os.path.join(d, "Tutorial", "zones", "zone028", "dat028.mpk"),
                  {"zonejump.csv": b"row,name,x1,y1,x2,y2,z1,z2,zonepoint\n1,Out,0,0,100,0,0,50,5\n"})
        open(os.path.join(d, "Tutorial", "zones", "zone028", "csv028.mpk"), "wb").close()  # empty placeholder

    def test_places_gates_in_world_coordinates(self):
        with tempfile.TemporaryDirectory() as d:
            self.make(d)
            warnings = []
            lines = g.read_gates(d, g.zone_table_from_install(d), warnings.append)
            self.assertEqual(warnings, [])
            by_id = {l.id: l for l in lines}
            pier = by_id[153]
            self.assertEqual((pier.region, pier.x1, pier.y1, pier.x2, pier.y2), (1, 461947, 632411, 462130, 632418))
            self.assertEqual((pier.zone, pier.zone_name, pier.z1, pier.z2), (9, "Marsh", 1713, 1906))
            self.assertEqual((by_id[5].region, by_id[5].x1, by_id[5].y1), (27, 8192, 8192))


class Checking(unittest.TestCase):
    @staticmethod
    def line(i, x1, y1, x2, y2, region=1, name="L"):
        return g.Line(id=i, name=name, zone=0, zone_name="", region=region, x1=x1, y1=y1, x2=x2, y2=y2, z1=0, z2=100)

    @staticmethod
    def point(i, x, y, region=1, realm=0):
        return {"id": i, "realm": realm, "sregion": region, "sx": x, "sy": y, "sz": 50, "tregion": "", "tx": "",
                "ty": "", "tz": ""}

    def test_distance_is_to_the_segment(self):
        l = self.line(1, 0, 0, 100, 0)
        self.assertEqual(g.seg_dist(50, 30, l), 30)
        self.assertEqual(g.seg_dist(-40, 30, l), 50)

    def test_classes(self):
        primary = [self.line(1, 0, 0, 100, 0), self.line(2, 5000, 0, 5100, 0), self.line(3, 0, 9000, 100, 9000),
                   self.line(4, 20000, 0, 20100, 0), self.line(5, 0, 0, 100, 0, region=2)]
        other = [self.line(3, 30000, 0, 30100, 0)]
        rows = g.check([self.point(1, 50, 10),        # on its line
                        self.point(2, 5050, 600),     # 600 from its line
                        self.point(3, 30050, 0),      # the other install's line, not this one's
                        self.point(6, 20050, 0),      # gate 4's line, and no line 6 anywhere: a copied row
                        self.point(5, 60000, 0),      # its line is in another region
                        self.point(7, 90000, 0)],     # no line anywhere
                       [("mine", primary), ("other", other)])
        self.assertEqual([r[1] for r in rows], ["ok", "near", "other-install", "copied", "elsewhere", "no-line"])
        self.assertEqual(rows[3][3], "4 L")


@unittest.skipUnless(os.environ.get("DAOC_CLIENT") and os.path.isdir(os.path.join(REPO, "private", "zones")),
                     "set DAOC_CLIENT to the install eod-client converted, with private/zones/ present")
class AgainstThePipeline(unittest.TestCase):
    def test_same_lines_as_the_converted_jumps(self):
        table = g.zone_table_from_file(os.path.join(REPO, "src", "DaocProtocol", "World", "zones.tsv"))
        ours = {}
        for l in g.read_gates(os.environ["DAOC_CLIENT"], table, lambda m: None):
            ours.setdefault(l.zone, set()).add((l.id, l.name, round(l.x1), round(l.y1), round(l.x2), round(l.y2)))
        zones_dir = os.path.join(REPO, "private", "zones")
        compared = 0
        for z in sorted(os.listdir(zones_dir)):
            p = os.path.join(zones_dir, z, "jumps.csv")
            if not os.path.isfile(p):
                continue
            n = int(z[4:])
            theirs = {(int(r["zonepoint"]), r["name"], round(float(r["x1"])), round(float(r["y1"])),
                       round(float(r["x2"])), round(float(r["y2"]))) for r in csv.DictReader(open(p, encoding="utf-8"))}
            self.assertEqual(ours.get(n, set()), theirs, f"zone {n:03d}")
            compared += 1
        self.assertGreater(compared, 0)


if __name__ == "__main__":
    unittest.main()
