#!/bin/sh
# Checks a game's on-device preparation (XnaNx) on a Linux PC, against scripts/prepare.sh's outputs from the same
# package: every step byte for byte (XnaNx test), then a whole preparation as the Switch runs it, into
# <work_dir>/xnanx-test/sdmc:/switch/<id>/, compared file by file with <work_dir>/title.
#
#   scripts/test_desktop.sh <games/<game>> <package> <work_dir> <FNA checkout> <toolchain dir> <renut_nx_ultimate_base>
#
# Needs what prepare.sh and build_full.sh need, and FFmpeg/Theora/Vorbis for the native helper
# (engine/nx/native/build_desktop.sh). Afterwards, to play the prepared game on the desktop (FNA's native libraries
# FNA3D, FAudio, SDL2 and libtheorafile on LD_LIBRARY_PATH):
#   cd <work_dir>/xnanx-test && XNANX_RUNTIME=$PWD/runtime XNANX_ROOT=sdmc:/switch/<id> dotnet runtime/XnaNx.dll play
set -eu
G=$(cd "$1" && pwd); PKG=$2; W=$(cd "$3" && pwd); FNA=$(cd "$4" && pwd); TC=$(cd "$5" && pwd); BASE=$(cd "$6" && pwd)
R=$(cd "$(dirname "$0")/.." && pwd)
ID=$(python3 -I -c "import json,sys;print(json.load(open(sys.argv[1]))['id'])" "$G/game.json")
T=$W/xnanx-test
B=$T/build
rm -rf "$T"; mkdir -p "$B" "$T/runtime" "$T/sdmc:/switch/$ID"

echo "== build"
(cd "$FNA" && git apply --check "$R/engine/nx/fna-switch.patch" 2>/dev/null && git apply "$R/engine/nx/fna-switch.patch" || true)
dotnet build "$FNA/FNA.Core.csproj" -c Release -p:TargetFramework=net9.0 -o "$B/fna" | grep -E ' error |->' || true
dotnet build "$R/engine/xna360/Xna31Compat" -c Release -p:FnaDll="$B/fna/FNA.dll" -o "$B/compat" | grep -E ' error |->' || true
dotnet build "$R/engine/XnaNx" -c Release -p:CecilDir="$TC/cecil" -o "$T/runtime" | grep -E ' error |->' || true
"$R/engine/nx/native/build_desktop.sh" "$BASE" "$T/runtime/libxnanx.so"
cp "$B/fna/FNA.dll" "$B/compat/Xna31Compat.dll" "$G/game.json" "$T/runtime/"
[ -f "$G/relink-expected.txt" ] && cp "$G/relink-expected.txt" "$T/runtime/"
export XNANX_RUNTIME="$T/runtime"

echo "== each step against prepare.sh (XnaNx test)"
dotnet "$T/runtime/XnaNx.dll" test "$W"

echo "== a whole preparation, as on the Switch"
cp "$PKG" "$T/sdmc:/switch/$ID/"
START=$(date +%s)
(cd "$T" && XNANX_ROOT="sdmc:/switch/$ID" dotnet runtime/XnaNx.dll prepare)
echo "prepared in $(( $(date +%s) - START )) s"

echo "== the prepared game against prepare.sh's title/"
# XNBs: prepare.sh decompresses them, the Switch keeps them as they are (FNA decompresses at load): compared unpacked.
# Videos: the Switch's converter (xnanx.c) is not wmv_to_ogv.py, so they are only checked to be there.
python3 -I - "$T/sdmc:/switch/$ID/game" "$W/title" "$W/bin/xnb_unpack" <<'EOF'
import filecmp, os, subprocess, sys, tempfile
got, ref, unpack = sys.argv[1:4]
tmp = os.path.join(tempfile.mkdtemp(), 'u.xnb')
def same_file(a, b):
    if filecmp.cmp(a, b, shallow=False):
        return True
    if a.lower().endswith('.xnb'):
        subprocess.run([unpack, a, tmp], check=True, stdout=subprocess.DEVNULL)
        return filecmp.cmp(tmp, b, shallow=False)
    return False
same = diff = only = videos = 0
for d, _, files in os.walk(got):
    for f in files:
        rel = os.path.relpath(os.path.join(d, f), got)
        r = os.path.join(ref, rel)
        if rel in ('.xnanx-prepared', 'gamecontrollerdb.txt'):
            continue
        if not os.path.exists(r):
            only += 1; print('only prepared:', rel)
        elif rel.lower().endswith('.ogv'):
            videos += 1
        elif same_file(os.path.join(got, rel), r):
            same += 1
        else:
            diff += 1; print('DIFFERENT:', rel)
missing = []
for d, _, files in os.walk(ref):
    for f in files:
        rel = os.path.relpath(os.path.join(d, f), ref)
        low = rel.lower()
        if low.endswith(('.wmv', '.so', '.pdb', '.json', '.txt')) or '.so.' in low or low.startswith(('xnalauncher', 'fna.', 'xna31compat.')):
            continue
        if not os.path.exists(os.path.join(got, rel)):
            missing.append(rel)
for m in missing:
    print('missing from prepared:', m)
print(f'{same} identical, {diff} different, {videos} videos, {only} only in the prepared game (the relinked game '
      f'before build_full.sh), {len(missing)} missing')
sys.exit(1 if diff or missing else 0)
EOF
