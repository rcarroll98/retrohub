#include <cstddef>
#include <malloc.h>

// The core's non-MSVC declaration is used with MinGW too, whose UCRT already
// provides the aligned realloc implementation.
void* pcsx2_aligned_realloc(void* handle, size_t size, size_t alignment, size_t)
{
    return _aligned_realloc(handle, size, alignment);
}
