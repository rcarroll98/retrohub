#include "retrohub_emu_internal.h"

#if defined(__ANDROID__) && !defined(RH_FREESTANDING)
#include <android/native_window_jni.h>
#endif

#define RH_PATH 4096
#define RH_SLOTS 4

struct RetroHubEmu {
    int engine;
    int running;
    int slot;
    char game[RH_PATH];
    char bios[RH_PATH];
    char save_dir[RH_PATH];
};

static RetroHubEmu g_slots[RH_SLOTS];
static int g_slot_used[RH_SLOTS];
static char g_error[512];
static void* g_surface;
static int g_host;
static int g_width;
static int g_height;

static void set_error(const char* message)
{
    int i = 0;
    if (!message) {
        g_error[0] = 0;
        return;
    }
    while (message[i] && i + 1 < (int)sizeof g_error) {
        g_error[i] = message[i];
        i++;
    }
    g_error[i] = 0;
}

RH_EMU_API void rh_emu_set_error(const char* message)
{
    set_error(message);
}

static int copy_path(char* dest, const char* src)
{
    int i = 0;
    if (!src || !src[0])
        return 0;
    while (src[i] && i + 1 < RH_PATH) {
        dest[i] = src[i];
        i++;
    }
    if (src[i])
        return 0;
    dest[i] = 0;
    return 1;
}

RH_EMU_API void rh_emu_current_surface(void** surface, int* host, int* width, int* height)
{
    if (surface)
        *surface = g_surface;
    if (host)
        *host = g_host;
    if (width)
        *width = g_width;
    if (height)
        *height = g_height;
}

const char* rh_emu_last_error(void)
{
    return g_error;
}

void* rh_window_from_surface(void* jni_env, void* surface)
{
#if defined(__ANDROID__) && !defined(RH_FREESTANDING)
    if (!jni_env || !surface)
        return 0;
    return ANativeWindow_fromSurface((JNIEnv*)jni_env, (jobject)surface);
#else
    (void)jni_env;
    return surface;
#endif
}

RetroHubEmu* rh_emu_create(int engine)
{
    int slot;
    set_error("");
    if (engine != RH_ENGINE_DOLPHIN && engine != RH_ENGINE_ARMSX2 && engine != RH_ENGINE_PCSX2 && engine != RH_ENGINE_XBOX && engine != RH_ENGINE_PPSSPP) {
        set_error("Unknown emulator.");
        return 0;
    }
    for (slot = 0; slot < RH_SLOTS; slot++) {
        if (!g_slot_used[slot]) {
            g_slot_used[slot] = 1;
            g_slots[slot].engine = engine;
            g_slots[slot].running = 0;
            g_slots[slot].slot = slot;
            g_slots[slot].game[0] = 0;
            g_slots[slot].bios[0] = 0;
            g_slots[slot].save_dir[0] = 0;
            return &g_slots[slot];
        }
    }
    set_error("Too many emulator sessions.");
    return 0;
}

/* 0: this host has no Xbox core. 1: xemu. 2: Android arm64 hakuX.
   xemu is the Windows x64 core, the Windows ARM64 core (xemu builds that
   host), and the macOS arm64 core. hakuX stays Android arm64. */
static int xbox_core(void)
{
#if defined(_WIN32) && (defined(_M_X64) || defined(__x86_64__) || defined(__aarch64__) || defined(_M_ARM64))
    return 1;
#elif defined(__APPLE__) && (defined(__aarch64__) || defined(__arm64__))
    return 1;
#elif defined(__ANDROID__) && (defined(__aarch64__) || defined(__arm64__))
    return 2;
#else
    return 0;
#endif
}

static const char* xbox_unlinked_error(void)
{
    switch (xbox_core()) {
    case 1:
#if defined(RH_HAVE_XEMU)
        return "xemu could not start the game.";
#else
        return "xemu is not linked into this build.";
#endif
    case 2:
        return "hakuX is not linked into this build.";
    default:
        return "No Xbox core is linked for this host.";
    }
}

static int engine_start(RetroHubEmu* emu)
{
    if (emu->engine == RH_ENGINE_DOLPHIN) {
#if defined(RH_HAVE_DOLPHIN)
        if (!rh_dolphin_start(emu->game, g_surface, emu->save_dir, g_host)) {
            if (!g_error[0])
                set_error("Dolphin could not start the game.");
            return 0;
        }
        return 1;
#else
        set_error("Dolphin is not linked into this build.");
        return 0;
#endif
    }
    if (emu->engine == RH_ENGINE_ARMSX2 || emu->engine == RH_ENGINE_PCSX2) {
        if (!emu->bios[0]) {
            set_error("A PS2 BIOS directory is required.");
            return 0;
        }
#if defined(RH_HAVE_ARMSX2)
        if (emu->engine == RH_ENGINE_PCSX2) {
            set_error("This build uses ARMSX2 for PlayStation 2.");
            return 0;
        }
        if (!rh_ps2_start(emu->game, emu->bios, emu->save_dir, g_host)) {
            if (!g_error[0])
                set_error("ARMSX2 could not start the game.");
            return 0;
        }
        return 1;
#elif defined(RH_HAVE_PCSX2)
        if (emu->engine == RH_ENGINE_ARMSX2) {
            set_error("This build uses PCSX2 for PlayStation 2.");
            return 0;
        }
        if (!rh_ps2_start(emu->game, emu->bios, emu->save_dir, g_host)) {
            if (!g_error[0])
                set_error("PCSX2 could not start the game.");
            return 0;
        }
        return 1;
#else
        set_error(emu->engine == RH_ENGINE_ARMSX2
            ? "ARMSX2 is not linked into this build."
            : "PCSX2 is not linked into this build.");
        return 0;
#endif
    }
    if (emu->engine == RH_ENGINE_XBOX) {
        if (!emu->bios[0] && g_host != RH_HOST_ANDROID) {
            set_error("An Xbox BIOS directory is required.");
            return 0;
        }
#if defined(RH_HAVE_XEMU)
        if (xbox_core() != 1) {
            set_error(xbox_unlinked_error());
            return 0;
        }
        if (!rh_xbox_start(emu->game, g_surface, emu->bios, emu->save_dir, g_host)) {
            if (!g_error[0])
                set_error("xemu could not start the game.");
            return 0;
        }
        return 1;
#elif defined(RH_HAVE_HAKUX)
        if (xbox_core() != 2) {
            set_error(xbox_unlinked_error());
            return 0;
        }
        if (!rh_xbox_start(emu->game, g_surface, emu->bios, emu->save_dir, g_host)) {
            if (!g_error[0])
                set_error("hakuX could not start the game.");
            return 0;
        }
        return 1;
#else
        set_error(xbox_unlinked_error());
        return 0;
#endif
    }
    if (emu->engine == RH_ENGINE_PPSSPP) {
#if defined(RH_HAVE_PPSSPP)
        if (!rh_ppsspp_start(emu->game, g_surface, emu->save_dir, g_host)) {
            if (!g_error[0])
                set_error("PPSSPP could not start the game.");
            return 0;
        }
        return 1;
#else
        set_error("PPSSPP is not linked into this build.");
        return 0;
#endif
    }
    set_error("Unknown emulator.");
    return 0;
}

int rh_emu_start(RetroHubEmu* emu, const char* game_path, void* surface, const char* bios_dir, const char* save_dir, int host)
{
    set_error("");
    if (!emu) {
        set_error("The emulator session is missing.");
        return 0;
    }
    if (emu->running) {
        set_error("The emulator is already running.");
        return 0;
    }
    if (!copy_path(emu->game, game_path)) {
        set_error("A game path is required.");
        return 0;
    }
    if (!surface) {
        set_error("A native surface is required.");
        return 0;
    }
    if (!copy_path(emu->save_dir, save_dir)) {
        set_error("A save directory is required.");
        return 0;
    }
    if (bios_dir && bios_dir[0]) {
        if (!copy_path(emu->bios, bios_dir)) {
            set_error(emu->engine == RH_ENGINE_XBOX
                ? "An Xbox BIOS directory is required."
                : "A PS2 BIOS directory is required.");
            return 0;
        }
    } else {
        emu->bios[0] = 0;
    }
    g_surface = surface;
    g_host = host;
    if (!engine_start(emu))
        return 0;
    emu->running = 1;
    return 1;
}

RH_EMU_API void rh_emu_set_surface_size(int width, int height)
{
    if (width > 0)
        g_width = width;
    if (height > 0)
        g_height = height;
}

void rh_emu_resize(RetroHubEmu* emu, int width, int height)
{
    rh_emu_set_surface_size(width, height);
#if defined(RH_HAVE_ARMSX2) || defined(RH_HAVE_PCSX2)
    rh_ps2_resize();
#endif
#if defined(RH_HAVE_PPSSPP)
    if (emu && emu->engine == RH_ENGINE_PPSSPP)
        rh_ppsspp_resize();
#else
    (void)emu;
#endif
}

void rh_emu_pause(RetroHubEmu* emu)
{
    if (!emu || !emu->running)
        return;
#if defined(RH_HAVE_DOLPHIN)
    if (emu->engine == RH_ENGINE_DOLPHIN)
        rh_dolphin_pause();
#endif
#if defined(RH_HAVE_ARMSX2) || defined(RH_HAVE_PCSX2)
    if (emu->engine == RH_ENGINE_ARMSX2 || emu->engine == RH_ENGINE_PCSX2)
        rh_ps2_pause();
#endif
#if defined(RH_HAVE_XEMU) || defined(RH_HAVE_HAKUX)
    if (emu->engine == RH_ENGINE_XBOX)
        rh_xbox_pause();
#endif
#if defined(RH_HAVE_PPSSPP)
    if (emu->engine == RH_ENGINE_PPSSPP)
        rh_ppsspp_pause();
#endif
}

void rh_emu_resume(RetroHubEmu* emu)
{
    if (!emu || !emu->running)
        return;
#if defined(RH_HAVE_DOLPHIN)
    if (emu->engine == RH_ENGINE_DOLPHIN)
        rh_dolphin_resume();
#endif
#if defined(RH_HAVE_ARMSX2) || defined(RH_HAVE_PCSX2)
    if (emu->engine == RH_ENGINE_ARMSX2 || emu->engine == RH_ENGINE_PCSX2)
        rh_ps2_resume();
#endif
#if defined(RH_HAVE_XEMU) || defined(RH_HAVE_HAKUX)
    if (emu->engine == RH_ENGINE_XBOX)
        rh_xbox_resume();
#endif
#if defined(RH_HAVE_PPSSPP)
    if (emu->engine == RH_ENGINE_PPSSPP)
        rh_ppsspp_resume();
#endif
}

void rh_emu_stop(RetroHubEmu* emu)
{
    if (!emu || !emu->running)
        return;
#if defined(RH_HAVE_DOLPHIN)
    if (emu->engine == RH_ENGINE_DOLPHIN)
        rh_dolphin_stop();
#endif
#if defined(RH_HAVE_ARMSX2) || defined(RH_HAVE_PCSX2)
    if (emu->engine == RH_ENGINE_ARMSX2 || emu->engine == RH_ENGINE_PCSX2)
        rh_ps2_stop();
#endif
#if defined(RH_HAVE_XEMU) || defined(RH_HAVE_HAKUX)
    if (emu->engine == RH_ENGINE_XBOX)
        rh_xbox_stop();
#endif
#if defined(RH_HAVE_PPSSPP)
    if (emu->engine == RH_ENGINE_PPSSPP)
        rh_ppsspp_stop();
#endif
    emu->running = 0;
}

void rh_emu_destroy(RetroHubEmu* emu)
{
    if (!emu)
        return;
    rh_emu_stop(emu);
    if (emu->slot >= 0 && emu->slot < RH_SLOTS)
        g_slot_used[emu->slot] = 0;
}

#if !defined(RH_HAVE_PPSSPP)
RH_EMU_API void rh_ppsspp_pad_set(unsigned int buttons, float lx, float ly, float rx, float ry)
{
    (void)buttons;
    (void)lx;
    (void)ly;
    (void)rx;
    (void)ry;
}
#endif

#if !defined(RH_HAVE_XEMU) && !defined(RH_HAVE_HAKUX)
RH_EMU_API void rh_xbox_pad_set(unsigned short buttons, short lx, short ly, short rx, short ry, short lt, short rt)
{
    (void)buttons;
    (void)lx;
    (void)ly;
    (void)rx;
    (void)ry;
    (void)lt;
    (void)rt;
}
#endif
