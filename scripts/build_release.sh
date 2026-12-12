#!/bin/sh
# Builds the release: the game-free dishwasher-nx.nro (bring your own game). Needs no game file at all.
#
#   scripts/build_release.sh <FNA checkout> <terrabuilder-nx checkout> <toolchain dir> <renut_nx_ultimate_base> <out_dir>
#
# Needs the toolchain's .NET 9 SDK on PATH and Docker or Podman with terrabuilder-nx's devkitA64 image.
set -eu
FNA=$(cd "$1" && pwd); TB=$(cd "$2" && pwd); TC=$(cd "$3" && pwd); BASE=$(cd "$4" && pwd); OUT=$5
R=$(cd "$(dirname "$0")/.." && pwd)
B=$(mktemp -d)
(cd "$FNA" && git apply --check "$R/tools/dishwasher/nx/fna-switch.patch" 2>/dev/null && git apply "$R/tools/dishwasher/nx/fna-switch.patch" || true)
dotnet build "$FNA/FNA.Core.csproj" -c Release -p:TargetFramework=net9.0 -o "$B/fna" | grep -E ' error |->' || true
dotnet build "$R/tools/xna360/Xna31Compat" -c Release -p:FnaDll="$B/fna/FNA.dll" -o "$B/compat" | grep -E ' error |->' || true
dotnet build "$R/tools/dishwasher/DishwasherNx" -c Release -p:CecilDir="$TC/cecil" -o "$B/dwnx" | grep -E ' error |->' || true
mkdir -p "$B/runtime"
cp "$B/fna/FNA.dll" "$B/compat/Xna31Compat.dll" "$B/dwnx/DishwasherNx.dll" "$B/runtime/"
python3 "$R/tools/dishwasher/nx/build_nro.py" --variant byo --runtime-dir "$B/runtime" --rexglue "$BASE" \
  --terrabuilder "$TB" --toolchain "$TC" --fna-src "$FNA" --work "$B/nx" --out "$OUT"
