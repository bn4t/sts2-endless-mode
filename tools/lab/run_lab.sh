#!/bin/zsh
# Unattended end-to-end test: the game's AutoSlay bot plays an endless run through the Architect.
#
# Safety: the game runs with Steam disabled (--force-steam=off: no Steam Cloud, no achievements, no Workshop
# mods, crash reporting shuts itself off) and with HOME pointed at a throwaway directory, so neither your saves
# nor your settings are read or written. Only EndlessMode and the test driver are loaded. The driver mod is
# copied into the game's mods folder for the run and removed afterwards.
#
# Usage: tools/lab/run_lab.sh [--start-loop N] [--max-loops N] [--seed S] [--timeout SEC] [--spear P] [--shield P]
set -euo pipefail

ROOT="${0:A:h:h:h}"
GAME_APP="${STS2_GAME_APP:-$HOME/Library/Application Support/Steam/steamapps/common/Slay the Spire 2/SlayTheSpire2.app}"
GAME_BIN="$GAME_APP/Contents/MacOS/Slay the Spire 2"
GAME_DIR="${GAME_BIN:h}"
MODS_DIR="$GAME_DIR/mods"
LAB_MOD_DIR="$MODS_DIR/EndlessLab"
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet-sdk/dotnet")}"
export DOTNET_ROOT="${DOTNET_ROOT:-${DOTNET:h}}" DOTNET_CLI_TELEMETRY_OPTOUT=1

START_LOOP=0 MAX_LOOPS=2 SEED=ENDLESSLAB1 TIMEOUT=1800 SPEAR=50 SHIELD=75
while (( $# )); do
  case "$1" in
    --start-loop) START_LOOP="$2"; shift 2 ;;
    --max-loops) MAX_LOOPS="$2"; shift 2 ;;
    --seed) SEED="$2"; shift 2 ;;
    --timeout) TIMEOUT="$2"; shift 2 ;;
    --spear) SPEAR="$2"; shift 2 ;;
    --shield) SHIELD="$2"; shift 2 ;;
    *) print -u2 "unknown argument: $1"; exit 2 ;;
  esac
done

OUT="${ENDLESS_LAB_OUT:-${TMPDIR:-/tmp}/endless-lab-$(date +%Y%m%d-%H%M%S)-$SEED}"
LAB_HOME="$OUT/home"
mkdir -p "$OUT" "$LAB_HOME/Library/Application Support/SlayTheSpire2/default/1"
print "output: $OUT"

[[ -f "$MODS_DIR/EndlessMode/EndlessMode.dll" ]] || { print -u2 "EndlessMode is not deployed; run tools/build.sh --deploy first"; exit 1; }

# Fresh settings that enable exactly EndlessMode and the driver.
python3 -I - "$LAB_HOME/Library/Application Support/SlayTheSpire2/default/1/settings.save" <<'PY'
import json, sys
mods = [{"id": m, "is_enabled": True, "source": "mods_directory"} for m in ("EndlessMode", "EndlessLab")]
json.dump({"schema_version": 4, "fps_limit": 60, "skip_intro_logo": True, "seen_ea_disclaimer": True,
           "mod_settings": {"mods_enabled": True, "mod_list": mods}}, open(sys.argv[1], "w"))
PY

print "== build driver"
"$DOTNET" build "$ROOT/tools/lab/EndlessLab/EndlessLab.csproj" -c Release -nologo -v q > "$OUT/build.log" 2>&1 \
  || { grep -E "error" "$OUT/build.log" >&2; exit 1; }
mkdir -p "$LAB_MOD_DIR"
cp "$ROOT/tools/lab/EndlessLab/bin/Release/net9.0/EndlessLab.dll" "$ROOT/tools/lab/EndlessLab/EndlessLab.json" "$LAB_MOD_DIR/"

pid=""
cleanup() {
  [[ -n "$pid" ]] && kill "$pid" 2>/dev/null || true
  sleep 1
  [[ -n "$pid" ]] && kill -9 "$pid" 2>/dev/null || true
  rm -rf "$LAB_MOD_DIR"
}
trap cleanup EXIT

print "== run (seed=$SEED start-loop=$START_LOOP max-loops=$MAX_LOOPS, timeout ${TIMEOUT}s)"
(
  cd "$GAME_DIR"
  HOME="$LAB_HOME" ENDLESS_LAB=1 ENDLESS_LAB_SEED="$SEED" ENDLESS_LAB_START_LOOP="$START_LOOP" ENDLESS_LAB_MAX_LOOPS="$MAX_LOOPS" \
  ENDLESS_LAB_SPEAR="$SPEAR" ENDLESS_LAB_SHIELD="$SHIELD" ENDLESS_LAB_AUTOSLAY_LOG="$OUT/autoslay.log" \
    exec "$GAME_BIN" --headless --force-steam=off --autoslay --log-file "$OUT/game.log" > "$OUT/stdout.log" 2>&1
) &
pid=$!

elapsed=0
while kill -0 "$pid" 2>/dev/null && (( elapsed < TIMEOUT )); do
  sleep 5; elapsed=$((elapsed + 5))
done
code=0
if kill -0 "$pid" 2>/dev/null; then
  print -u2 "timed out after ${TIMEOUT}s"; code=124
else
  wait "$pid" || code=$?
fi
pid=""
print "== exit $code after ${elapsed}s"

LOG="$OUT/game.log"; [[ -s "$LOG" ]] || LOG="$OUT/stdout.log"
print -r -- "-- lab"
grep -a "\[EndlessLab\]" "$LOG" | sed 's/^.*\[EndlessLab\]/ /' | cut -c1-400 | tail -60 || true
print -r -- "-- EndlessMode"
grep -a "\[EndlessMode\]" "$LOG" | sed 's/^.*\[EndlessMode\]/ /' | cut -c1-300 | tail -40 || true
print -r -- "-- errors"
grep -a -E "ERROR|Exception|LAB-FAIL|divergence" "$LOG" | grep -v -E "Generating checksum" | cut -c1-300 | sort | uniq -c | sort -rn | head -40 || true
grep -q "LAB-DONE" "$LOG" && ! grep -q "LAB-FAIL" "$LOG" && { print "== PASS"; exit 0; }
print "== FAIL"; exit 1
