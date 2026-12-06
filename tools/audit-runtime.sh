#!/bin/bash
# The full audit's runtime check (make audit-runtime): the client offline at the middle of every converted outdoor zone and
# at the landing spot of every city and dungeon, with --fallbacks, one file per zone (written only when something falls
# back). Then one summary: every fallback kind and detail, with the zones it happened in. Slow (about two hours): it opens
# the client window once per zone; don't play meanwhile.
set -u
cd "$(dirname "$0")/.."
OUT=private/audit/full-audit/6-fallbacks; LOGS=private/build/fallbacks; mkdir -p "$OUT" "$LOGS"
rm -f "$OUT"/zone*.tsv   # zoneonline.tsv too
TSV=src/DaocProtocol/World/zones.tsv
run() {   # zone x y z region extra-args...
  local z=$1 x=$2 y=$3 h=$4 region=$5; shift 5
  godot-mono --path godot --quit-after 450 -- --offline "$x" "$y" "$h" "$region" --zone "private/zones/zone$z/zone.csv" \
    --zones private/zones --library private/library --time 12:00 --no-panels --mute --fallbacks "$PWD/$OUT/zone$z.tsv" "$@" \
    > "$LOGS/zone$z.log" 2>&1
}
grep -E '^zone[0-9]+_KIND := ' private/build/zones.mk | sed -E 's/zone([0-9]+)_KIND := (.*)/\1 \2/' | while read -r z kind; do
  if [ -n "${ONLY:-}" ] && [[ " $ONLY " != *" $z "* ]]; then continue; fi   # ONLY="000 221": just those zones
  n=$((10#$z)); line=$(awk -F'\t' -v z="$n" '$1==z' "$TSV"); [ -z "$line" ] && continue
  read -r _ region ox oy w h _ <<< "$line"
  case "$kind" in
    outdoor) [ -f "private/zones/zone$z/terrain.glb" ] || continue
             run "$z" $(( (ox*2 + w) * 4096 )) $(( (oy*2 + h) * 4096 )) 30000 "$region" --terrain "private/zones/zone$z/terrain.glb" ;;
    city|dungeon) [ -f "private/zones/zone$z/landing.txt" ] || continue
             read -r x y lh < "private/zones/zone$z/landing.txt"; run "$z" "$x" "$y" "$lh" "$region" ;;
  esac
done
# Online (spells, worn gear and icons only show with a server): with AUDIT_ACCOUNT and DAOC_PASSWORD set, that account's
# slot-0 character logs in headless for 25 s, then quits (a player account: Quitcheck, eodtest2). Its file is "online".
if [ -n "${AUDIT_ACCOUNT:-}" ] && [ -n "${DAOC_PASSWORD:-}" ]; then
  godot-mono --headless --path godot -- --autologin "${AUDIT_HOST:-100.64.0.6}" "$AUDIT_ACCOUNT" --enter 0 --stay 25 \
    --fallbacks "$PWD/$OUT/zoneonline.tsv" > "$LOGS/online.log" 2>&1
fi
{
  echo "# Client fallbacks, every zone (make audit-runtime, $(date +%F))"; echo
  echo "| Kind | Detail | Zones |"; echo "|---|---|---|"
  for f in "$OUT"/zone*.tsv; do [ -f "$f" ] || continue; z=$(basename "$f" .tsv); tail -n +2 "$f" | sed "s/\$/\t$z/"; done \
    | sort | awk -F'\t' '{k=$1"\t"$2; z[k]=z[k] (z[k]?", ":"") $3} END{for(k in z){split(k,a,"\t"); print "| " a[1] " | " a[2] " | " z[k] " |"}}' | sort
} > private/audit/full-audit/6-fallbacks.md
echo "UNEXPLAINED-CANDIDATES fallbacks $(($(wc -l < private/audit/full-audit/6-fallbacks.md) - 4)) (see private/audit/full-audit/6-fallbacks.md)"
