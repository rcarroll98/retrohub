#include "retrohub_emu_internal.h"
extern int rh_hakux_start(const char*, void*, const char*, const char*, int);
extern const char* rh_hakux_last_error(void);
extern void rh_hakux_pause(void);
extern void rh_hakux_resume(void);
extern void rh_hakux_stop(void);
int rh_xbox_start(const char* game, void* surface, const char* bios, const char* saves, int host)
{
    int ok = rh_hakux_start(game, surface, bios, saves, host);
    if (!ok) rh_emu_set_error(rh_hakux_last_error());
    return ok;
}
void rh_xbox_pause(void) { rh_hakux_pause(); }
void rh_xbox_resume(void) { rh_hakux_resume(); }
void rh_xbox_stop(void) { rh_hakux_stop(); }
