#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
#
# perf.sh: the world benchmark. Runs fixed pose sets (tools/shots/*.txt) offline with --perf, so each pose is held for a
# few seconds with vsync off and measured (frame times, render CPU and GPU time, draw calls, objects, primitives, video
# memory, repeated meshes; WorldView.Perf). Results per set in private/perf/<label>/<set>/perf.tsv and perf-repeats.tsv,
# and a summary of every set's poses in private/perf/<label>/summary.tsv. Run before and after a rendering change and
# compare. Opens a window (a GPU is measured): close nothing while it runs.
#
#   tools/perf.sh [label] [seconds per pose] [set ...]   (defaults: a timestamp, 5, camhills camelot salisbury vanern)
set -euo pipefail
REPO=$(cd -- "$(dirname -- "$0")/.." && pwd)
LABEL=${1:-$(date +%Y-%m-%d_%H-%M-%S)}
SECONDS_PER_POSE=${2:-5}
shift $(( $# > 2 ? 2 : $# ))
[ $# -gt 0 ] && SETS=("$@") || read -r -a SETS <<< "camhills camelot salisbury vanern"
OUT="$REPO/private/perf/$LABEL"
mkdir -p "$OUT"
for set in "${SETS[@]}"; do
    echo "== $set"
    # shots.sh writes to private/progress/shots/<label>; the perf run keeps its own folder.
    SHOTS_ARGS="--perf $SECONDS_PER_POSE ${SHOTS_ARGS:-}" "$REPO/tools/shots.sh" "../../perf/$LABEL/$set" "$REPO/tools/shots/$set.txt"
done
# One table of every pose: set, then perf.tsv's columns.
first=1
for set in "${SETS[@]}"; do
    f="$OUT/$set/perf.tsv"
    [ -f "$f" ] || continue
    if [ $first = 1 ]; then { printf 'set\t'; head -1 "$f"; } > "$OUT/summary.tsv"; first=0; fi
    tail -n +2 "$f" | sed "s/^/$set\t/" >> "$OUT/summary.tsv"
done
[ -f "$OUT/summary.tsv" ] && column -t -s $'\t' "$OUT/summary.tsv" | cut -c1-200
echo "perf -> $OUT"
