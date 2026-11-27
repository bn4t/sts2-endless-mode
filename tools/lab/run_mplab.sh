#!/bin/zsh
# Co-op end-to-end test: two local game clients (--fastmp host/join over 127.0.0.1) loop through the Architect twice.
# The host jumps the party with networked console commands; both players vote; a Test Subject fight in loop 1
# checks enemy scaling (and revives) on both peers. Afterwards the two logs are compared.
#
# Same isolation as run_lab.sh: Steam disabled, throwaway HOMEs, only EndlessMode and the driver loaded.
set -euo pipefail

ROOT="${0:A:h:h:h}"
GAME_APP="${STS2_GAME_APP:-$HOME/Library/Application Support/Steam/steamapps/common/Slay the Spire 2/SlayTheSpire2.app}"
GAME_BIN="$GAME_APP/Contents/MacOS/Slay the Spire 2"
GAME_DIR="${GAME_BIN:h}"
MODS_DIR="$GAME_DIR/mods"
LAB_MOD_DIR="$MODS_DIR/EndlessLab"
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet-sdk/dotnet")}"
export DOTNET_ROOT="${DOTNET_ROOT:-${DOTNET:h}}" DOTNET_CLI_TELEMETRY_OPTOUT=1
TIMEOUT="${TIMEOUT:-420}"

OUT="${ENDLESS_LAB_OUT:-${TMPDIR:-/tmp}/endless-mplab-$(date +%Y%m%d-%H%M%S)}"
mkdir -p "$OUT"
print "output: $OUT"
[[ -f "$MODS_DIR/EndlessMode/EndlessMode.dll" ]] || { print -u2 "EndlessMode is not deployed; run tools/build.sh --deploy first"; exit 1; }

# Without Steam the profile folder is the local player id: 1 for the host, --clientId for the client.
for side in host:1 client:1001; do
  dir="$OUT/${side%%:*}-home/Library/Application Support/SlayTheSpire2/default/${side##*:}"
  mkdir -p "$dir"
  python3 -I - "$dir/settings.save" <<'PY'
import json, sys
mods = [{"id": m, "is_enabled": True, "source": "mods_directory"} for m in ("EndlessMode", "EndlessLab")]
json.dump({"schema_version": 4, "fps_limit": 60, "skip_intro_logo": True, "seen_ea_disclaimer": True,
           "mod_settings": {"mods_enabled": True, "mod_list": mods}}, open(sys.argv[1], "w"))
PY
done

"$DOTNET" build "$ROOT/tools/lab/EndlessLab/EndlessLab.csproj" -c Release -nologo -v q > "$OUT/build.log" 2>&1 \
  || { grep -E "error" "$OUT/build.log" >&2; exit 1; }
mkdir -p "$LAB_MOD_DIR"
cp "$ROOT/tools/lab/EndlessLab/bin/Release/net9.0/EndlessLab.dll" "$ROOT/tools/lab/EndlessLab/EndlessLab.json" "$LAB_MOD_DIR/"

host_pid="" client_pid=""
cleanup() {
  for p in "$host_pid" "$client_pid"; do [[ -n "$p" ]] && kill "$p" 2>/dev/null || true; done
  sleep 1
  for p in "$host_pid" "$client_pid"; do [[ -n "$p" ]] && kill -9 "$p" 2>/dev/null || true; done
  rm -rf "$LAB_MOD_DIR"
}
trap cleanup EXIT

launch() { # role, extra args...
  local role="$1"; shift
  ( cd "$GAME_DIR"
    HOME="$OUT/$role-home" ENDLESS_LAB=1 ENDLESS_LAB_ROLE="$role" \
      exec "$GAME_BIN" --headless --force-steam=off "$@" --log-file "$OUT/$role.log" > "$OUT/$role.stdout" 2>&1 ) &
}
launch host --fastmp=host_standard; host_pid=$!
sleep 12
launch client --fastmp=join --clientId=1001; client_pid=$!

elapsed=0
while (( elapsed < TIMEOUT )) && { kill -0 "$host_pid" 2>/dev/null || kill -0 "$client_pid" 2>/dev/null; }; do
  sleep 5; elapsed=$((elapsed + 5))
done
print "== finished after ${elapsed}s"

fail=0
for side in host client; do
  f="$OUT/$side.log"; [[ -s "$f" ]] || f="$OUT/$side.stdout"
  print -r -- "-- $side"
  grep -a "\[EndlessLab\]\|\[EndlessMode\]" "$f" | sed 's/^.*\[Endless/[Endless/' | cut -c1-420 | tail -40 || true
  print -r -- "-- $side errors"
  grep -a -E "ERROR|Exception|LAB-FAIL|divergence|mismatch|Desync" "$f" | grep -v "Generating checksum" | cut -c1-300 | sort | uniq -c | sort -rn | head -25 || true
  grep -q "LAB-DONE" "$f" || { print -r -- "!! $side did not finish"; fail=1; }
  grep -a -q -E "LAB-FAIL|divergence|mismatch" "$f" && fail=1
done

# Both peers must have started every loop in exactly the same state.
strip() { grep -a "LOOP-STARTED" "$1" | sed -E 's/^.*LOOP-STARTED//; s/ room=[A-Za-z]+//' ; }
if ! diff <(strip "$OUT/host.log") <(strip "$OUT/client.log") > "$OUT/loop-diff.txt"; then
  print -r -- "!! loop state differs between host and client:"; cat "$OUT/loop-diff.txt"; fail=1
fi
# Enemy max HP (scaling, Test Subject revive phases) must go through the same values on both peers. Each side samples
# at its own moments, so compare the sequence of distinct values.
hp_seq() { grep -a "MAXHP" "$1" | sed -E 's/^.*MAXHP //'; }
hp_seq "$OUT/host.log" > "$OUT/enemies-host.txt"; hp_seq "$OUT/client.log" > "$OUT/enemies-client.txt"
print -r -- "-- enemy max HP sequence (host)"; cat "$OUT/enemies-host.txt"
diff "$OUT/enemies-host.txt" "$OUT/enemies-client.txt" > /dev/null || { print -r -- "!! enemy HP differs between peers"; diff "$OUT/enemies-host.txt" "$OUT/enemies-client.txt" || true; fail=1; }

(( fail == 0 )) && { print "== PASS"; exit 0; }
print "== FAIL"; exit 1
