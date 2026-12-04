#include "retrohub_emu_internal.h"

#if defined(__APPLE__)
extern "C" void* rh_ps2_macos_view(void* surface);
#endif

extern "C" int rh_dolphin_core_start(const char* game, void* view, const char* save_dir, int host, char* error, int error_len);

extern "C" int rh_dolphin_start(const char* game, void* surface, const char* save_dir, int host)
{
    void* view = surface;
#if defined(__APPLE__)
    if (host == RH_HOST_MACOS) {
        view = rh_ps2_macos_view(surface);
        if (!view) {
            rh_emu_set_error("Dolphin could not use the play view.");
            return 0;
        }
    }
#endif
    char error[512];
    error[0] = 0;
    if (!rh_dolphin_core_start(game, view, save_dir, host, error, (int)sizeof error)) {
        rh_emu_set_error(error[0] ? error : "Dolphin could not start the game.");
        return 0;
    }
    return 1;
}
