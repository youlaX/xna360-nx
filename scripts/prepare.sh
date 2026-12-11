#!/bin/sh
# Prepares everything the FNA port needs from the player's own XBLA package, in a work folder outside the repo.
# Nothing it writes may be committed: it is all the game's data, or made from it.
#
#   scripts/prepare.sh <package file from 58410A21/000D0000> <work_dir> [<renut_nx_ultimate_base dir>]
#
# Needs: python3 with numpy and cryptography, ffmpeg with the xma2 decoder, libtheora and libvorbis encoders, a C
# compiler. The third argument (a checkout of ChanseyIsTheBest/renut_nx_ultimate_base) is only for the effect
# disassembly; without it that step is skipped.
#
# work_dir afterwards:
#   game/        the extracted package, as it is
#   assemblies/  DishwasherGame.dll and the runtime's assemblies, taken out of their XEX stubs
#   content/     the package's Content tree with every XNB decompressed, the wave banks rebuilt (MS-ADPCM/PCM)
#                and the trailer as .ogv next to the .wmv: what FNA loads
#   reports/     audio report, API survey (refs.md, refs.json), effect dumps (fx/*.md)
set -eu
PKG="$1"; W="$2"; BASE="${3:-}"
T=$(cd "$(dirname "$0")/../tools/xna360" && pwd)
mkdir -p "$W/bin" "$W/assemblies" "$W/reports/fx"
W=$(cd "$W" && pwd)

echo "== extract"
[ -d "$W/game" ] || python3 -I "$T/stfs_extract.py" "$PKG" "$W/game"

echo "== assemblies"
cd /
python3 -I "$T/xex_stub_decrypt.py" "$W/game/game.exe.xex" "$W/assemblies/game.exe.pe"
python3 -I - "$W/assemblies/game.exe.pe" "$W/assemblies/DishwasherGame.dll" <<'EOF'
import struct, sys
b = open(sys.argv[1], 'rb').read()
base = b.find(b'MZ', 0x200)                       # the managed assembly is the stub's "ASSEMBLY" resource
pe = base + struct.unpack_from('<I', b, base + 0x3c)[0]
nsec, opt = struct.unpack_from('<H', b, pe + 6)[0], struct.unpack_from('<H', b, pe + 20)[0]
end = max(sum(struct.unpack_from('<II', b, pe + 24 + opt + i * 40 + 16)) for i in range(nsec))
open(sys.argv[2], 'wb').write(b[base:base + end])
print(sys.argv[2], end, 'bytes')
EOF

echo "== content"
cc -O2 -o "$W/bin/xnb_unpack" "$T/xnb_unpack.c"
rm -rf "$W/content"; mkdir -p "$W/content"
(cd "$W/game" && find Content -type d) | while read -r d; do mkdir -p "$W/content/$d"; done
(cd "$W/game" && find Content -type f) | while read -r f; do
  case "$f" in
    *.xnb) "$W/bin/xnb_unpack" "$W/game/$f" "$W/content/$f" ;;
    *.xwb) ;;
    *) cp "$W/game/$f" "$W/content/$f" ;;
  esac
done
S="$W/game/Content/sfx"
python3 -I "$T/xwb_to_adpcm.py" "$W/content/Content/sfx" "$S"/*.xwb --report "$W/reports/audio.json" 2>&1 | grep -v monoton
GAIN=$(python3 -I -c "import json,sys;print(json.load(open(sys.argv[1]))['gain_db'])" "$W/reports/audio.json")
for b in "$S"/*.xwb; do
  python3 -I "$T/xwb_verify.py" "$b" "$W/content/Content/sfx/$(basename "$b")" "$GAIN" 2>&1 | grep -v monoton
done
for v in "$W"/game/Content/vids/*.wmv; do
  python3 -I "$T/wmv_to_ogv.py" "$v" "$W/content/Content/vids/$(basename "$v" .wmv).ogv"
done

echo "== reports"
FNA="${FNA_SRC:-}"
python3 -I "$T/cil_refs.py" "$W/assemblies/DishwasherGame.dll" --json "$W/reports/refs.json" --md "$W/reports/refs.md" \
  ${FNA:+--fna-src "$FNA"}
if [ -n "$BASE" ]; then
  "$T/xenos_disasm/build.sh" "$BASE" "$W/bin/xenos_disasm"
  python3 -I "$T/fx_dump.py" "$W/bin/xenos_disasm" "$W/reports/fx" "$W"/content/Content/fx/*.xnb
fi
echo "done: $W"
