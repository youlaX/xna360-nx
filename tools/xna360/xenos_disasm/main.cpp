// xenos_disasm: prints the Xenia/ReXGlue disassembly of Xbox 360 shader microcode found in a file (an XNA effect,
// a compiled shader blob). Each blob starting with the 0x102A11xx magic is disassembled. Header dword 1: offset of the
// data area (literal constants, then microcode); dword 6: offset of the program header, whose first two dwords are the
// literal bytes and the microcode bytes. Built against renut_nx_ultimate_base's sdk (see build.sh).
#include <cstdio>
#include <cstring>
#include <fstream>
#include <iterator>
#include <vector>

#include <rex/graphics/pipeline/shader/shader.h>
#include <rex/string/buffer.h>

static uint32_t be32(const uint8_t* p) { return uint32_t(p[0]) << 24 | p[1] << 16 | p[2] << 8 | p[3]; }

int main(int argc, char** argv) {
  if (argc < 2) {
    std::fprintf(stderr, "usage: xenos_disasm <file> [pixel|vertex]\n");
    return 2;
  }
  std::ifstream f(argv[1], std::ios::binary);
  std::vector<uint8_t> d((std::istreambuf_iterator<char>(f)), std::istreambuf_iterator<char>());
  bool vertex = argc > 2 && !std::strcmp(argv[2], "vertex");
  int found = 0;
  for (size_t i = 0; i + 12 <= d.size(); i++) {
    if (d[i] != 0x10 || d[i + 1] != 0x2A || d[i + 2] != 0x11) continue;
    uint32_t data_off = be32(&d[i + 4]), ph = be32(&d[i + 24]);
    if (i + ph + 8 > d.size()) continue;
    uint32_t literals = be32(&d[i + ph]), size = be32(&d[i + ph + 4]), off = data_off + literals;
    if (!size || size % 4 || i + off + size > d.size()) continue;
    std::vector<uint32_t> ucode(size / 4);
    std::memcpy(ucode.data(), &d[i + off], size);
    rex::graphics::Shader shader(vertex ? rex::graphics::xenos::ShaderType::kVertex
                                        : rex::graphics::xenos::ShaderType::kPixel,
                                 0, ucode.data(), ucode.size(), std::endian::big);
    rex::string::StringBuffer buf;
    shader.AnalyzeUcode(buf);
    std::printf("// blob at 0x%zx, microcode 0x%x bytes at +0x%x\n%s\n", i, size, off,
                shader.ucode_disassembly().c_str());
    found++;
    i += off + size - 1;
  }
  return found ? 0 : 1;
}
