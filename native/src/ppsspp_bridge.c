#include "retrohub_emu_internal.h"
extern int rh_ppsspp_core_start(const char*, void*, const char*, int);
extern const char* rh_ppsspp_core_error(void);
extern void rh_ppsspp_core_pause(void);
extern void rh_ppsspp_core_resume(void);
extern void rh_ppsspp_core_stop(void);
extern void rh_ppsspp_core_resize(void);
int rh_ppsspp_start(const char* game, void* surface, const char* saves, int host)
{
    int ok = rh_ppsspp_core_start(game, surface, saves, host);
    if (!ok) rh_emu_set_error(rh_ppsspp_core_error());
    return ok;
}
void rh_ppsspp_pause(void) { rh_ppsspp_core_pause(); }
void rh_ppsspp_resume(void) { rh_ppsspp_core_resume(); }
void rh_ppsspp_stop(void) { rh_ppsspp_core_stop(); }
void rh_ppsspp_resize(void) { rh_ppsspp_core_resize(); }
