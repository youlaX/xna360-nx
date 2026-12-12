// Declarations ReXGlue's headers expect from glibc that devkitA64's newlib does not expose by default.
#pragma once
#include <cstdarg>
#include <cstddef>
#include <cstdio>
#include <cstdlib>
extern "C" int posix_memalign(void** memptr, size_t alignment, size_t size);
#ifndef putc_unlocked
#define putc_unlocked putc
#endif
