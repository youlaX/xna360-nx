#!/bin/sh
# Builds everything after scripts/prepare.sh for one game: FNA with the Switch patches, Xna31Compat, the relinked game,
# the desktop launcher (in work_dir/title), and the personal full-game NRO. The NRO holds the game: never share it.
#
#   scripts/build_full.sh <games/<game>> <work_dir> <FNA checkout> <terrabuilder-nx checkout> <toolchain dir> <out_dir>
#
# Needs: the .NET 9 SDK on PATH (the toolchain's own: export PATH=<toolchain>/dotnet:$PATH DOTNET_ROOT=<toolchain>/dotnet),
# Docker or Podman with the devkitA64 image of terrabuilder-nx (terrabuilder_pkg/containers.py BUILD_IMAGE), and
# ImageMagick (the NRO icon). Builds offline: no NuGet packages (Mono.Cecil comes from the toolchain).
# FNA: commit ee5f78d (FNA 26.12) with engine/nx/fna-switch.patch applied; the toolchain's FNA3D/FAudio export every
# entry point it imports (games/dishwasher/docs/notes.md, 2026-12-12).
#
# Without games/<game>/relink-expected.txt the relink accepts any counts (nothing unresolved) and writes them to
# work_dir/reports/relink-expected.txt: check them, then copy that file into the game's folder.
set -eu
G=$(cd "$1" && pwd); W=$(cd "$2" && pwd); FNA=$(cd "$3" && pwd); TB=$(cd "$4" && pwd); TC=$(cd "$5" && pwd); OUT=$6
R=$(cd "$(dirname "$0")/.." && pwd)
X=$R/engine/xna360
B=$W/build
ASM=$(python3 -I -c "import json,sys;print(json.load(open(sys.argv[1]))['assembly'])" "$G/game.json")
mkdir -p "$B"

echo "== FNA (net9.0, Switch patches)"
(cd "$FNA" && git apply --check "$R/engine/nx/fna-switch.patch" 2>/dev/null && git apply "$R/engine/nx/fna-switch.patch" || true)
dotnet build "$FNA/FNA.Core.csproj" -c Release -p:TargetFramework=net9.0 -o "$B/fna" | grep -E ' error |->' || true

echo "== Xna31Compat, XnaRelink, XnaLauncher"
dotnet build "$X/Xna31Compat" -c Release -p:FnaDll="$B/fna/FNA.dll" -o "$B/compat" | grep -E ' error |->' || true
dotnet build "$X/XnaRelink" -c Release -p:CecilDir="$TC/cecil" -o "$B/relink" | grep -E ' error |->' || true
dotnet build "$X/XnaLauncher" -c Release -o "$B/launcher" | grep -E ' error |->' || true

echo "== relink"
EXP=""
[ -f "$G/relink-expected.txt" ] && EXP="$G/relink-expected.txt"
dotnet "$B/relink/XnaRelink.dll" "$W/assemblies/$ASM.dll" "$B/fna/FNA.dll" "$B/compat/Xna31Compat.dll" \
  "$W/title/$ASM.dll" $EXP > "$W/reports/relink.txt" || { grep -E '^(BAD|unresolved)' "$W/reports/relink.txt"; exit 1; }
tail -2 "$W/reports/relink.txt"
if [ -z "$EXP" ]; then
  { echo "# Calls XnaRelink must rewrite in $ASM.dll, from scripts/build_full.sh on $(date +%F)."
    sed -n 's/^ok  *\([0-9][0-9]*\) (expected ?) \(.*\)$/\1 \2/p' "$W/reports/relink.txt"; } > "$W/reports/relink-expected.txt"
  echo "no relink-expected.txt yet: see $W/reports/relink-expected.txt"
fi
cp "$B/fna/FNA.dll" "$B/compat/Xna31Compat.dll" "$W/title/"
cp "$B"/launcher/XnaLauncher.* "$W/title/"

echo "== Switch build (full)"
python3 "$R/engine/nx/build_nro.py" --game "$G" --variant full --title "$W/title" --terrabuilder "$TB" --toolchain "$TC" \
  --fna-src "$FNA" --work "$W/nx" --out "$OUT"
