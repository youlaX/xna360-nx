// xnanx_xenos_disasm: ReXGlue's Xenos shader disassembly (the same code as engine/xna360/xenos_disasm), callable
// from C# on the Switch. ReXGlue is BSD-3-Clause (derived from Xenia); see THIRD_PARTY_NOTICES.
#include <cstdint>
#include <cstring>
#include <vector>

#include <rex/graphics/pipeline/shader/shader.h>
#include <rex/string/buffer.h>

// ucode: the microcode as stored in the effect, big-endian dwords. Writes the text (NUL-terminated) to out and
// returns its length, or the length needed (when outlen is too small), or -1.
extern "C" __attribute__((visibility("default"))) int xnanx_xenos_disasm(const uint8_t* ucode, int bytes, char* out,
                                                                          int outlen) {
  if (bytes <= 0 || bytes % 4) return -1;
  std::vector<uint32_t> words(bytes / 4);
  std::memcpy(words.data(), ucode, bytes);
  rex::graphics::Shader shader(rex::graphics::xenos::ShaderType::kPixel, 0, words.data(), words.size(),
                               std::endian::big);
  rex::string::StringBuffer buf;
  shader.AnalyzeUcode(buf);
  const std::string& text = shader.ucode_disassembly();
  int n = (int)text.size();
  if (n + 1 > outlen) return n + 1;
  std::memcpy(out, text.data(), n);
  out[n] = 0;
  return n;
}
