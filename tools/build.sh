#!/bin/zsh
# Builds EndlessMode.dll, packs localization into EndlessMode.pck with the game's own
# Godot runtime, and assembles dist/EndlessMode/. Pass --deploy to copy it into the
# game's local mods folder (a local mod with a higher version than the Workshop copy
# wins, so the Workshop "Endless Mode" is disabled automatically).
set -euo pipefail

ROOT="${0:A:h:h}"
ID="EndlessMode"
GAME_APP="${STS2_GAME_APP:-$HOME/Library/Application Support/Steam/steamapps/common/Slay the Spire 2/SlayTheSpire2.app}"
GAME_BIN="$GAME_APP/Contents/MacOS/Slay the Spire 2"
GAME_DATA="$GAME_APP/Contents/Resources/data_sts2_macos_arm64"
MODS_DIR="$GAME_APP/Contents/MacOS/mods"
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet-sdk/dotnet")}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_ROOT="${DOTNET_ROOT:-${DOTNET:h}}"

DEPLOY=0
for arg in "$@"; do
  case "$arg" in
    --deploy) DEPLOY=1 ;;
    *) print -u2 "unknown argument: $arg"; exit 2 ;;
  esac
done

STAGE="$ROOT/.build/pck-src"
DIST="$ROOT/dist/$ID"
rm -rf "$ROOT/.build" "$ROOT/dist"
mkdir -p "$STAGE" "$DIST"

print "== dotnet build"
"$DOTNET" build "$ROOT/src/$ID.csproj" -c Release -nologo -v q "-p:GameDataDir=$GAME_DATA"
OUT="$ROOT/src/bin/Release/net9.0"
extra=("$OUT"/*.dll(N))
for dll in "${extra[@]}"; do
  [[ "${dll:t}" == "$ID.dll" ]] && continue
  print -u2 "unexpected dependency in build output: ${dll:t} (mods must ship as a single DLL)"
  exit 1
done

print "== pack $ID.pck"
cp "$ROOT/assets/$ID.json" "$STAGE/$ID.json"
cp -R "$ROOT/assets/localization" "$STAGE/localization"
find "$STAGE" \( -name ".DS_Store" -o -name "._*" \) -delete
"$GAME_BIN" --headless --path "$ROOT/tools" -s res://pack_mod.gd -- "$STAGE/$ID.json" "$DIST/$ID.pck" 2>&1 | grep -v -E "^\s*$" | tail -5
[[ -s "$DIST/$ID.pck" ]] || { print -u2 "pck was not produced"; exit 1; }

cp "$OUT/$ID.dll" "$DIST/$ID.dll"
cp "$ROOT/assets/$ID.json" "$DIST/$ID.json"
print "== built $DIST"
ls -l "$DIST"

if (( DEPLOY )); then
  rm -rf "$MODS_DIR/$ID"
  mkdir -p "$MODS_DIR/$ID"
  cp "$DIST"/* "$MODS_DIR/$ID/"
  print "== deployed to $MODS_DIR/$ID"
fi
