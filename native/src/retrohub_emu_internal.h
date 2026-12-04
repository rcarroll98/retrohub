#pragma once

#include "retrohub_emu.h"

#ifdef __cplusplus
extern "C" {
#endif

RH_EMU_API void rh_emu_current_surface(void** surface, int* host, int* width, int* height);
RH_EMU_API void rh_emu_set_surface_size(int width, int height);
RH_EMU_API void rh_emu_set_error(const char* message);

#if defined(__APPLE__)
void rh_ps2_note_view_pixels(int width, int height);
void rh_ps2_acquire_push(void);
void rh_ps2_acquire_pop(void);
#endif

int rh_dolphin_start(const char* game, void* surface, const char* save_dir, int host);
void rh_dolphin_pause(void);
void rh_dolphin_resume(void);
void rh_dolphin_stop(void);

int rh_ps2_start(const char* game, const char* bios_dir, const char* save_dir, int host);
void rh_ps2_pause(void);
void rh_ps2_resume(void);
void rh_ps2_stop(void);
void rh_ps2_resize(void);

int rh_xbox_start(const char* game, void* surface, const char* bios_dir, const char* save_dir, int host);
void rh_xbox_pause(void);
void rh_xbox_resume(void);
void rh_xbox_stop(void);

int rh_ppsspp_start(const char* game, void* surface, const char* save_dir, int host);
void rh_ppsspp_pause(void);
void rh_ppsspp_resume(void);
void rh_ppsspp_stop(void);
void rh_ppsspp_resize(void);
RH_EMU_API void rh_ppsspp_pad_set(uint32_t buttons, float lx, float ly, float rx, float ry);

#ifdef __cplusplus
}
#endif
