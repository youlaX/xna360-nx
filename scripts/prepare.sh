#!/bin/sh
# Prepares, on a PC, everything a game's port needs from the player's own XBLA package, in a work folder outside the
# repo: the reference the on-device preparation (XnaNx) is checked against, the reports used to port a new game, and
# the game folder for the desktop launcher and the personal full build. Nothing it writes may be committed: it is all
# the game's data, or made from it.
#
#   scripts/prepare.sh <games/<game>> <package file from <titleId>/<contentType>> <work_dir> [<renut_nx_ultimate_base>]
#
# (ffmpeg reads stdin: every call inside a while-read loop gets </dev/null.)
# Needs: python3 with numpy and cryptography, ffmpeg with the xma2 decoder, libtheora and libvorbis encoders, a C
# compiler. The fourth argument (a checkout of ChanseyIsTheBest/renut_nx_ultimate_base) is only for the effects
# (the Xenos disassembler); without it they are skipped.
#
# work_dir afterwards:
#   game/        the extracted package, as it is
#   assemblies/  <assembly>.dll (game.json), taken out of its XEX stub
#   title/       the folder the game runs from: every file of the package but the XEX files and the Xbox .NET
#                runtime, with every XNB decompressed, the wave banks rebuilt (MS-ADPCM/PCM) and the videos as .ogv
#                next to the .wmv (scripts/build_full.sh adds the relinked game, FNA and Xna31Compat)
#   reports/     audio.json (the gain used), refs.md/refs.json (every API the game calls, checked against FNA),
#                effects.txt (the effect files found), fx/*.md (effect dumps)
#   fx-pc/       the effects ported to ps_3_0 for FNA, at their paths in the game (also copied over title/)
set -eu
G=$(cd "$1" && pwd); PKG="$2"; W="$3"; BASE="${4:-}"
T=$(cd "$(dirname "$0")/../engine/xna360" && pwd)
mkdir -p "$W/bin" "$W/assemblies" "$W/reports/fx"
W=$(cd "$W" && pwd)
# game.json: the XEX stub, the assembly name, the audio gain, the effect folders
eval "$(python3 -I - "$G/game.json" <<'EOF'
import json, shlex, sys
g = json.load(open(sys.argv[1]))
print('XEX=' + shlex.quote(g.get('xex', 'game.exe.xex')))
print('ASM=' + shlex.quote(g['assembly']))
gain = g.get('audioGainDb', 'auto')
print('GAIN=' + shlex.quote(str(gain if isinstance(gain, (int, float)) else 'auto')))
print('FXDIRS=' + shlex.quote('\n'.join(g.get('effectDirs', []))))
EOF
)"

echo "== extract"
[ -d "$W/game" ] || python3 -I "$T/stfs_extract.py" "$PKG" "$W/game"

echo "== assembly"
cd /
python3 -I "$T/xex_stub_decrypt.py" "$W/game/$XEX" "$W/assemblies/$XEX.pe"
python3 -I - "$W/assemblies/$XEX.pe" "$W/assemblies/$ASM.dll" <<'EOF'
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
rm -rf "$W/title"; mkdir -p "$W/title"
(cd "$W/game" && find . -type d ! -path './Runtime*') | while read -r d; do mkdir -p "$W/title/$d"; done
(cd "$W/game" && find . -type f ! -path './Runtime/*' ! -iname '*.xex') | while read -r f; do
  case "$f" in
    *.xnb|*.XNB) "$W/bin/xnb_unpack" "$W/game/$f" "$W/title/$f" ;;
    *.xwb|*.XWB) ;;
    *) cp "$W/game/$f" "$W/title/$f" ;;
  esac
done
rmdir "$W/title/Runtime" 2>/dev/null || true

echo "== audio (gain: $GAIN)"
(cd "$W/game" && find . -type f -iname '*.xwb' | sort) > "$W/reports/banks.txt"
if [ -s "$W/reports/banks.txt" ]; then
  [ "$(sed 's#.*/##' "$W/reports/banks.txt" | sort | uniq -d)" = "" ] || { echo "two wave banks share a file name"; exit 1; }
  rm -rf "$W/xwb-out"; mkdir -p "$W/xwb-out"
  # one call for every bank: one gain for all of them (auto: measured over all of them)
  (cd "$W/game" && python3 -I "$T/xwb_to_adpcm.py" "$W/xwb-out" $(cat "$W/reports/banks.txt") --gain-db "$GAIN" \
    --report "$W/reports/audio.json") 2>&1 | grep -v monoton
  GDB=$(python3 -I -c "import json,sys;print(json.load(open(sys.argv[1]))['gain_db'])" "$W/reports/audio.json")
  while read -r b; do
    mv "$W/xwb-out/$(basename "$b")" "$W/title/$b"
    python3 -I "$T/xwb_verify.py" "$W/game/$b" "$W/title/$b" "$GDB" </dev/null 2>&1 | grep -v monoton
  done < "$W/reports/banks.txt"
  rmdir "$W/xwb-out"
fi

echo "== videos"
(cd "$W/game" && find . -type f -iname '*.wmv' | sort) | while read -r v; do
  python3 -I "$T/wmv_to_ogv.py" "$W/game/$v" "$W/title/${v%.*}.ogv" </dev/null
done

echo "== reports"
FNA="${FNA_SRC:-}"
python3 -I "$T/cil_refs.py" "$W/assemblies/$ASM.dll" --json "$W/reports/refs.json" --md "$W/reports/refs.md" \
  ${FNA:+--fna-src "$FNA"}
# the effects: the XNBs whose first type reader is XNA's EffectReader (in game.json's effectDirs, if it has them)
python3 -I - "$W/title" "$FXDIRS" > "$W/reports/effects.txt" <<'EOF'
import os, sys
root, dirs = sys.argv[1], [d.lower() for d in sys.argv[2].split('\n') if d]
def read7(b, p):
    v = s = 0
    while True:
        c = b[p]; p += 1; v |= (c & 0x7f) << s; s += 7
        if not c & 0x80: return v, p
for d, _, files in os.walk(root):
    for f in files:
        path = os.path.join(d, f); rel = os.path.relpath(path, root).replace(os.sep, '/')
        if not f.lower().endswith('.xnb') or (dirs and not any(rel.lower().startswith(x) for x in dirs)):
            continue
        b = open(path, 'rb').read(512)
        try:
            n, p = read7(b, 10); l, p = read7(b, p)
            if n and b[p:p + l].decode().startswith('Microsoft.Xna.Framework.Content.EffectReader'):
                print(rel)
        except (IndexError, UnicodeDecodeError):
            pass
EOF
sort -o "$W/reports/effects.txt" "$W/reports/effects.txt"
echo "$(wc -l < "$W/reports/effects.txt") effects"
if [ -n "$BASE" ] && [ -s "$W/reports/effects.txt" ]; then
  "$T/xenos_disasm/build.sh" "$BASE" "$W/bin/xenos_disasm"
  FX=$(sed "s#^#$W/title/#" "$W/reports/effects.txt")
  python3 -I "$T/fx_dump.py" "$W/bin/xenos_disasm" "$W/reports/fx" $FX
  echo "== effects (Xenos -> ps_3_0, checked on the CPU against the original)"
  python3 -I "$T/xenos_ps3_check.py" "$W/bin/xenos_disasm" $FX
  rm -rf "$W/fx-pc"
  while read -r f; do
    mkdir -p "$W/fx-pc/$(dirname "$f")"
    python3 -I "$T/fx_port.py" "$W/bin/xenos_disasm" "$W/fx-pc/$(dirname "$f")" "$W/title/$f" </dev/null
    cp "$W/fx-pc/$f" "$W/title/$f"
  done < "$W/reports/effects.txt"
fi
echo "done: $W"
