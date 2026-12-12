#!/bin/sh
# Builds a game's release: the game-free <id>.nro (bring your own game). Needs no game file at all.
#
#   scripts/build_release.sh <games/<game>> <FNA checkout> <terrabuilder-nx checkout> <toolchain dir> \
#                            <renut_nx_ultimate_base> <out_dir>
#
# Needs the toolchain's .NET 9 SDK on PATH and Docker or Podman with terrabuilder-nx's devkitA64 image.
# FNA, Xna31Compat and XnaNx are the same for every game; the game's folder adds game.json, relink-expected.txt and
# icon.py.
set -eu
G=$(cd "$1" && pwd); FNA=$(cd "$2" && pwd); TB=$(cd "$3" && pwd); TC=$(cd "$4" && pwd); BASE=$(cd "$5" && pwd); OUT=$6
R=$(cd "$(dirname "$0")/.." && pwd)
B=$(mktemp -d)
(cd "$FNA" && git apply --check "$R/engine/nx/fna-switch.patch" 2>/dev/null && git apply "$R/engine/nx/fna-switch.patch" || true)
dotnet build "$FNA/FNA.Core.csproj" -c Release -p:TargetFramework=net9.0 -o "$B/fna" | grep -E ' error |->' || true
dotnet build "$R/engine/xna360/Xna31Compat" -c Release -p:FnaDll="$B/fna/FNA.dll" -o "$B/compat" | grep -E ' error |->' || true
dotnet build "$R/engine/XnaNx" -c Release -p:CecilDir="$TC/cecil" -o "$B/xnanx" | grep -E ' error |->' || true
mkdir -p "$B/runtime"
cp "$B/fna/FNA.dll" "$B/compat/Xna31Compat.dll" "$B/xnanx/XnaNx.dll" "$B/runtime/"
python3 "$R/engine/nx/build_nro.py" --game "$G" --variant byo --runtime-dir "$B/runtime" --rexglue "$BASE" \
  --terrabuilder "$TB" --toolchain "$TC" --fna-src "$FNA" --work "$B/nx" --out "$OUT"
