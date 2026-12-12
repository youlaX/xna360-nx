#!/bin/sh
# Builds the xnanx helper for desktop Linux (libxnanx.so), so XnaNx's whole preparation can run and be checked on a PC
# (scripts/test_desktop.sh). The Switch build is in build_nro.py.
#
#   engine/nx/native/build_desktop.sh <renut_nx_ultimate_base> <out libxnanx.so>
#
# Needs a C/C++ compiler and FFmpeg (libavformat, libavcodec, libavutil, libswresample), libtheora, libvorbis and libogg
# with their headers. Without pkg-config files, set XNANX_CFLAGS and XNANX_LIBS by hand.
set -eu
S=$(cd "$1/sdk" && pwd); OUT=$2
HERE=$(cd "$(dirname "$0")" && pwd)
CFLAGS=${XNANX_CFLAGS:-$(pkg-config --cflags libavformat libavcodec libavutil theoraenc vorbisenc ogg)}
LIBS=${XNANX_LIBS:-$(pkg-config --libs libavformat libavcodec libavutil libswresample theoraenc vorbisenc vorbis ogg)}
T=$(mktemp -d)
for f in "$HERE/xnanx_xenos.cpp" "$HERE/xnanx_xenos_stubs.cpp" "$S/src/graphics/pipeline/shader/translator.cpp" \
         "$S/src/graphics/pipeline/shader/translator_disasm.cpp" "$S/src/graphics/pipeline/shader/shader.cpp" \
         "$S/src/graphics/format/ucode.cpp" "$S/src/core/string_buffer.cpp"; do
  g++ -std=c++23 -O1 -fPIC -DFMT_HEADER_ONLY -I"$S/include" -I"$S/thirdparty/fmt/include" \
    -I"$S/thirdparty/spdlog/include" -I"$S/thirdparty" -c "$f" -o "$T/$(basename "$f" .cpp).o"
done
cc -O2 -fPIC $CFLAGS -c "$HERE/xnanx.c" -o "$T/xnanx.o"
g++ -shared -o "$OUT" "$T"/*.o $LIBS
rm -rf "$T"
echo "$OUT"
