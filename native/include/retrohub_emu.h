#pragma once

#include <stdint.h>

#if defined(_WIN32)
#  if defined(RH_EMU_BUILD)
#    define RH_EMU_API __declspec(dllexport)
#  else
#    define RH_EMU_API __declspec(dllimport)
#  endif
#elif defined(__GNUC__)
#  define RH_EMU_API __attribute__((visibility("default")))
#else
#  define RH_EMU_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define RH_ENGINE_DOLPHIN 1
#define RH_ENGINE_ARMSX2 2
#define RH_ENGINE_PCSX2 3
#define RH_ENGINE_XBOX 4
#define RH_ENGINE_PPSSPP 5
#define RH_ENGINE_SWANSTATION 7
#define RH_ENGINE_FLYCAST 8
#define RH_ENGINE_CEMU 9

#define RH_HOST_ANDROID 1
#define RH_HOST_WINDOWS 2
#define RH_HOST_MACOS 3

typedef struct RetroHubEmu RetroHubEmu;

RH_EMU_API RetroHubEmu* rh_emu_create(int engine);
RH_EMU_API int rh_emu_start(RetroHubEmu* emu, const char* game_path, void* surface, const char* bios_dir, const char* save_dir, int host);
RH_EMU_API void rh_emu_resize(RetroHubEmu* emu, int width, int height);
RH_EMU_API void rh_emu_pause(RetroHubEmu* emu);
RH_EMU_API void rh_emu_resume(RetroHubEmu* emu);
RH_EMU_API void rh_emu_stop(RetroHubEmu* emu);
RH_EMU_API void rh_emu_destroy(RetroHubEmu* emu);
RH_EMU_API const char* rh_emu_last_error(void);
RH_EMU_API void* rh_window_from_surface(void* jni_env, void* surface);

/* Optional engine exports. Probe before calling: older runtime builds do not
 * provide them. Run on a frontend worker while the engine is alive. load=0
 * writes a new unique file, load=1 restores it. Success means the operation
 * completed, not just that it was queued; errors are UTF-8 in the caller buffer.
 * Dolphin exports this from dolphin_runtime, PSP/PS2 from retrohub_emu. */
int rh_dolphin_state(const char* path, int load, char* error, int capacity);
int rh_ppsspp_state(const char* path, int load, char* error, int capacity);
int rh_ps2_state(const char* path, int load, char* error, int capacity);

/* Optional graphics bridge: -1 reads internal resolution; 1..4 requests a new
 * multiplier. Zero means unavailable/invalid. PSP queues changes on its render
 * thread; PS2 applies on its CPU thread. Probe exports on older runtimes. */
int rh_dolphin_resolution(int value);
int rh_ppsspp_resolution(int value);
int rh_ps2_resolution(int value);

#ifdef __cplusplus
}
#endif
