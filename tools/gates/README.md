# daoc_gates.py: the zone gates in your own client, and a shard's gate table checked against them

A **gate** (zone jump point) is a line on the ground in the client's world data. Walk across it and the client tells
the server "I walked into gate N"; the server moves you wherever its own table (`zonepoint`) says gate N leads. Each
zone keeps its gates in `zonejump.csv` inside its zone archive.

This script reads those lists from **your own install** and writes them out in world coordinates. Optionally, it checks
a shard's `zonepoint` table against them. It only reads the install, and everything it writes stays on your machine.
It needs Python 3.8 or later and nothing else.

## List the gates in an install

```sh
python3 daoc_gates.py "/path/to/Dark Age of Camelot" --label opendaoc --out gates-out
```

`gates-out/gates-opendaoc.csv` has one row per gate line, with these columns:

| Column | Meaning |
|---|---|
| `id` | the gate number |
| `name` | the gate's name in the client data |
| `zone`, `zone_name` | the zone it's in |
| `region` | the region it's in |
| `x1`, `y1`, `x2`, `y2` | the line's ends, in region coordinates |
| `z1`, `z2` | the height range it covers |

## Check a shard's gate table

Dump the server's table as tab-separated text with a header row:

```sh
mysql -B -e "SELECT Id, Realm, SourceRegion, SourceX, SourceY, SourceZ, TargetRegion, TargetX, TargetY, TargetZ
             FROM zonepoint ORDER BY Id, Realm" opendaoc > zonepoint.tsv
```

Then run:

```sh
python3 daoc_gates.py "/path/to/OpenDAoC client" --label opendaoc --zonepoints zonepoint.tsv \
    --compare retail="/path/to/a current retail client" --out gates-out
```

`--compare` is optional and can be repeated. Each row's source (where the server thinks the gate is) is measured to the
nearest client line with the same id in the same region. Each row gets a class:

| Class | Meaning |
|---|---|
| `ok` | The first install has the gate at the server's source (within 256 units). |
| `near` | The gate is close (257–1024 units), but not on the server's source. |
| `other-install` | The first install has the gate elsewhere, but a `--compare` install has it at the source. The server's location follows that install's data. |
| `copied` | The server's source sits on a *different* gate's line (named in `on_gate`). This is probably a copied row. |
| `elsewhere` | The client has this id, but far from the source or in another region. |
| `no-line` | No install has a line with this id. |

The output files:

| File | What it holds |
|---|---|
| `zonepoints-check.csv` | Every server row, with its class and the nearest line in each install (name, distance, and whether the source's height is within the line's range ± 128). |
| `missing-<label>.csv` | Gate ids the client has that the server has no row for. Walking into one of those does nothing. |
| `summary.md` | The counts. |

## Placement

Zones are placed with each install's own `zones.dat` (region, and offset × 8192 units).

A few zones in some installs have gates but no `zones.dat` entry, and those are listed as warnings. To place them too,
for example to match the server exactly, pass `--zone-table` with a tab-separated table: zone, region, offset x,
offset y, and optionally width, height and name. eod-client's `src/DaocProtocol/World/zones.tsv` has that layout. It
comes from OpenDAoC-Database.

Zone archives are picked as the game does: `tutorial/zones`, `frontiers/zones` and `phousing/zones` before `zones/`.

## Tests

```sh
python3 test_daoc_gates.py                          # offline: builds its own archives
DAOC_CLIENT=/path/to/install python3 test_daoc_gates.py
```

The second line also checks every zone against eod-client's converted `private/zones/zoneNNN/jumps.csv`, which comes
from the C# archive reader. The two readers must agree line for line.
