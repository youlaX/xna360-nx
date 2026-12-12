#!/bin/sh
# Builds xenos_disasm against the ReXGlue sdk of renut_nx_ultimate_base. Usage: build.sh <base_dir> <out_binary>
set -e
S="$1/sdk"
HERE=$(dirname "$0")
g++ -std=c++23 -O1 -DFMT_HEADER_ONLY -I"$S/include" -I"$S/thirdparty/fmt/include" -I"$S/thirdparty/spdlog/include" \
  -I"$S/thirdparty" -o "$2" "$HERE/main.cpp" "$HERE/stubs.cpp" \
  "$S/src/graphics/pipeline/shader/translator.cpp" "$S/src/graphics/pipeline/shader/translator_disasm.cpp" \
  "$S/src/graphics/pipeline/shader/shader.cpp" "$S/src/graphics/format/ucode.cpp" "$S/src/core/string_buffer.cpp"
