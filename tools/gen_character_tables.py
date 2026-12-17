#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Writes src/DaocProtocol/Characters/{races,classes}.tsv from an OpenDAoC-Core checkout (GPL-3.0) at a commit:
the rules the server checks a new character against (CharacterCreateRequestHandler.IsCharacterValid):
the classes each realm may create (GlobalConstants.STARTING_CLASSES_DICT), each class's eligible races and base
class (playerclasses/*), the race and class gender constraints, and each race's models and base stats.

    tools/gen_character_tables.py <OpenDAoC-Core checkout> [commit, default f0aaa1e]

Standard library only. Reads with git show, so the checkout's working tree may be at any commit.
"""

import re
import subprocess
import sys

OUT = "src/DaocProtocol/Characters"


def show(repo, commit, path):
    return subprocess.run(["git", "-C", repo, "show", f"{commit}:{path}"], check=True,
                          capture_output=True, text=True).stdout


def ls(repo, commit, path):
    out = subprocess.run(["git", "-C", repo, "ls-tree", "-r", "--name-only", commit, path], check=True,
                         capture_output=True, text=True).stdout
    return out.split()


def uncomment(src):
    src = re.sub(r"/\*.*?\*/", "", src, flags=re.S)
    return re.sub(r"//[^\n]*", "", src)


def enum(src):
    return {m.group(1): int(m.group(2)) for m in re.finditer(r"(\w+)\s*=\s*(\d+)", uncomment(src))}


def block(src, name):
    """The text between the braces of `name = new Dictionary<...>() { ... };`."""
    start = src.index(name)
    open_at = src.index("{", start)
    depth = 0
    for i in range(open_at, len(src)):
        depth += {"{": 1, "}": -1}.get(src[i], 0)
        if depth == 0:
            return src[open_at + 1:i]
    raise ValueError(name)


def main():
    repo = sys.argv[1]
    commit = sys.argv[2] if len(sys.argv) > 2 else "f0aaa1e"
    classes = enum(show(repo, commit, "GameServer/Enums/eCharacterClass.cs"))
    races = enum(show(repo, commit, "GameServer/Enums/eRace.cs"))
    models = enum(show(repo, commit, "GameServer/Enums/eLivingModel.cs"))
    realms = {"Albion": 1, "Midgard": 2, "Hibernia": 3}

    constants = uncomment(show(repo, commit, "GameServer/GlobalConstants.cs"))
    starting = {}
    for m in re.finditer(r"\{\s*eRealm\.(\w+)\s*,\s*new List<eCharacterClass>\(\)\s*\{(.*?)\}\s*\}",
                         block(constants, "STARTING_CLASSES_DICT ="), re.S):
        starting[realms[m.group(1)]] = {classes[c] for c in re.findall(r"eCharacterClass\.(\w+)", m.group(2))}
    race_gender = {races[r]: g for r, g in re.findall(r"eRace\.(\w+)\s*,\s*eGender\.(\w+)",
                                                     block(constants, "RACE_GENDER_CONSTRAINTS_DICT ="))}
    class_gender = {classes[c]: g for c, g in re.findall(r"eCharacterClass\.(\w+)\s*,\s*eGender\.(\w+)",
                                                         block(constants, "CLASS_GENDER_CONSTRAINTS_DICT ="))}

    names = {}
    for gender, key, name in re.findall(r"PlayerRace\.(Male|Female)\.(\w+):\s*(.+)",
                                        show(repo, commit, "GameServer/language/EN/PlayerRaces.txt")):
        names[(gender, key)] = name.strip()

    race_src = uncomment(show(repo, commit, "GameServer/gameobjects/PlayerRace.cs"))
    # The validator's table (CharacterStatValidator reads STARTING_STATS_DICT), in RaceStats' column order.
    order = ["STR", "CON", "DEX", "QUI", "INT", "PIE", "EMP", "CHR"]
    stats = {}
    for race, body in re.findall(r"\{\s*eRace\.(\w+)\s*,\s*new Dictionary<eStat, int>\(\)\s*\{(.*?)\}\s*\}",
                                 block(constants, "STARTING_STATS_DICT ="), re.S):
        values = dict(re.findall(r"eStat\.(\w+)\s*,\s*(\d+)", body))
        stats[races[race]] = [values[k] for k in order]
    # Races the validator has no row for fail every create (its lookup throws; IsCharacterValid catches it): kept,
    # not creatable, with RaceStats' numbers for display.
    race_stats = {int(i): s.replace(" ", "").split(",") for i, s in re.findall(
        r"\{\s*(\d+)\s*,\s*new RaceStats\(([\d,\s]+)\)\s*\}",
        uncomment(show(repo, commit, "GameServer/gameobjects/RaceStats.cs")))}
    race_rows = []
    for name, realm, male, female in re.findall(
            r"new PlayerRace\(\s*eRace\.(\w+)\s*,\s*eRealm\.(\w+)\s*,\s*eDAoCExpansion\.\w+\s*,\s*eLivingModel\.(\w+)\s*,"
            r"\s*eLivingModel\.(\w+)\s*\)", race_src):
        rid = races[name]
        race_rows.append((rid, name, names.get(("Male", name), name), names.get(("Female", name), name), realms[realm],
                          models.get(male, 0), models.get(female, 0), race_gender.get(rid, ""), 1 if rid in stats else 0,
                          *stats.get(rid, race_stats[rid])))

    folders = {"albion": 1, "midgard": 2, "hibernia": 3}
    found = []
    for path in ls(repo, commit, "GameServer/playerclasses"):
        src = uncomment(show(repo, commit, path))
        m = re.search(r'\[CharacterClass(?:Attribute)?\(\(int\)eCharacterClass\.(\w+),\s*"([^"]*)",\s*"([^"]*)"(?:,\s*"([^"]*)")?\)\]', src)
        if not m:
            continue
        cid = classes[m.group(1)]
        eligible = sorted(races[r] for r in re.findall(r"PlayerRace\.(\w+)", src.split("EligibleRaces", 1)[-1]))
        realm = folders.get(path.split("/")[-2], 0)
        if realm == 0:   # a base class (playerclasses/base): its realm is its races'
            realm = next(row[4] for row in race_rows if row[0] == eligible[0])
        found.append((cid, m.group(2), m.group(4) or "", m.group(3), realm, eligible))

    # A class names its base class by display name ("Rogue" is AlbionRogue in Albion, MidgardRogue in Midgard).
    base_ids = {(realm, name): cid for cid, name, _, base, realm, _ in found if name == base}
    class_rows = []
    for cid, name, female, base, realm, eligible in found:
        base_id = 0 if name == base else base_ids[(realm, base)]
        class_rows.append((cid, name, female, base_id, realm, 1 if cid in starting.get(realm, ()) else 0,
                           class_gender.get(cid, ""), ",".join(map(str, eligible))))

    head = (f"# From OpenDAoC-Core (GPL-3.0) @ {commit}: generated by tools/gen_character_tables.py; do not edit.\n")
    with open(f"{OUT}/races.tsv", "w") as f:
        f.write(head + "# race, name, male name, female name, realm, male model, female model, only gender, creatable, "
                       "str, con, dex, qui, int, pie, emp, cha (RaceStats order)\n")
        for row in sorted(race_rows):
            f.write("\t".join(map(str, row)) + "\n")
    with open(f"{OUT}/classes.tsv", "w") as f:
        f.write(head + "# class, name, female name, base class (0 = is a base class), realm, creatable "
                       "(STARTING_CLASSES_DICT), only gender, eligible races\n")
        for row in sorted(class_rows):
            f.write("\t".join(map(str, row)) + "\n")
    print(f"{len(race_rows)} races, {len(class_rows)} classes -> {OUT}")


if __name__ == "__main__":
    main()
