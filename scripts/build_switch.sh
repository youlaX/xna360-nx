#!/bin/sh
# Builds everything after scripts/prepare.sh: FNA with the Switch patches, Xna31Compat, the relinked game, the desktop
# launcher, and dishwasher-nx.nro with its SD card folder.
#
#   scripts/build_switch.sh <work_dir> <FNA checkout> <terrabuilder-nx checkout> <toolchain dir> <out_dir>
#
# Needs: the .NET 9 SDK on PATH (the toolchain's own: export PATH=<toolchain>/dotnet:$PATH DOTNET_ROOT=<toolchain>/dotnet),
# Docker or Podman with the devkitA64 image of terrabuilder-nx (terrabuilder_pkg/containers.py BUILD_IMAGE), and
# ImageMagick (the NRO icon). Builds offline: no NuGet packages (Mono.Cecil comes from the toolchain).
# FNA: commit ee5f78d (FNA 26.12) with tools/dishwasher/nx/fna-switch.patch applied; the toolchain's FNA3D/FAudio
# export every entry point it imports (docs/dishwasher-notes.md, 2026-12-12).
set -eu
W=$(cd "$1" && pwd); FNA=$(cd "$2" && pwd); TB=$(cd "$3" && pwd); TC=$(cd "$4" && pwd); OUT=$5
R=$(cd "$(dirname "$0")/.." && pwd)
X=$R/tools/xna360
B=$W/build
mkdir -p "$B"

echo "== FNA (net9.0, Switch patches)"
(cd "$FNA" && git apply --check "$R/tools/dishwasher/nx/fna-switch.patch" 2>/dev/null && git apply "$R/tools/dishwasher/nx/fna-switch.patch" || true)
dotnet build "$FNA/FNA.Core.csproj" -c Release -p:TargetFramework=net9.0 -o "$B/fna" | grep -E ' error |->' || true

echo "== Xna31Compat, XnaRelink, XnaLauncher"
dotnet build "$X/Xna31Compat" -c Release -p:FnaDll="$B/fna/FNA.dll" -o "$B/compat" | grep -E ' error |->' || true
dotnet build "$X/XnaRelink" -c Release -p:CecilDir="$TC/cecil" -o "$B/relink" | grep -E ' error |->' || true
dotnet build "$X/XnaLauncher" -c Release -o "$B/launcher" | grep -E ' error |->' || true

echo "== relink"
dotnet "$B/relink/XnaRelink.dll" "$W/assemblies/DishwasherGame.dll" "$B/fna/FNA.dll" "$B/compat/Xna31Compat.dll" \
  "$W/title/DishwasherGame.dll" "$R/tools/dishwasher/relink-expected.txt" | tail -2
cp "$B/fna/FNA.dll" "$B/compat/Xna31Compat.dll" "$W/title/"
cp "$B"/launcher/XnaLauncher.* "$W/title/"

echo "== Switch build"
python3 "$R/tools/dishwasher/nx/build_nro.py" --title "$W/title" --terrabuilder "$TB" --toolchain "$TC" \
  --fna-src "$FNA" --work "$W/nx" --out "$OUT"
