// Stand-ins for the parts of the sdk that the shader analysis links against but a disassembler does not need.
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <string>
#include <string_view>

#include <rex/logging/api.h>
#include <rex/memory/utils.h>

std::string& FLAGS_dump_shaders_storage_() {
  static std::string s;
  return s;
}
namespace rex {
LogCategoryId RegisterLogCategory(const char*) { return LogCategoryId(0); }
spdlog::logger* GetLoggerRaw(LogCategoryId) { return nullptr; }
namespace filesystem {
FILE* OpenFile(const std::filesystem::path& path, const std::string_view mode) {
  return std::fopen(path.string().c_str(), std::string(mode).c_str());
}
}  // namespace filesystem
namespace memory {
void copy_and_swap_32_aligned(void* dest, const void* src, size_t count) {
  auto* d = static_cast<uint32_t*>(dest);
  auto* s = static_cast<const uint32_t*>(src);
  for (size_t i = 0; i < count; i++) d[i] = __builtin_bswap32(s[i]);
}
void copy_and_swap_32_unaligned(void* dest, const void* src, size_t count) {
  for (size_t i = 0; i < count; i++) {
    uint32_t v;
    std::memcpy(&v, static_cast<const uint8_t*>(src) + i * 4, 4);
    v = __builtin_bswap32(v);
    std::memcpy(static_cast<uint8_t*>(dest) + i * 4, &v, 4);
  }
}
}  // namespace memory
}  // namespace rex
