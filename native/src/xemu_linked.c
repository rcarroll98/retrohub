#include "retrohub_emu_internal.h"

#include <stdio.h>
#include <string.h>
#include "xemu_settings_generated.inc"
RH_EMU_API int rh_xbox_settings_json(char* output,int capacity)
{
    int needed=(int)sizeof(rh_xemu_schema);
    if(output&&capacity>=needed)memcpy(output,rh_xemu_schema,(size_t)needed);
    return needed;
}
static int append_profile(FILE* output,const char* config,const char* suffix)
{
    char path[4096];if(strlen(config)+strlen(suffix)+1>=sizeof path)return 0;
    snprintf(path,sizeof path,"%s%s",config,suffix);FILE* input=fopen(path,"rb");if(!input)return 1;
    char buffer[8192];size_t count,total=0;int ok=1;
    while((count=fread(buffer,1,sizeof buffer,input))>0){total+=count;if(total>1024*1024||fwrite(buffer,1,count,output)!=count){ok=0;break;}}
    fclose(input);return ok;
}

static int copy_text(char* dest, int space, const char* src)
{
    int i = 0;
    if (!src)
        return 0;
    while (src[i] && i + 1 < space) {
        dest[i] = src[i];
        i++;
    }
    if (src[i])
        return 0;
    dest[i] = 0;
    return 1;
}

static int write_escaped(FILE* file, const char* text)
{
    const char* p;
    for (p = text; *p; p++) {
        if (*p == '\\' || *p == '"') {
            if (fputc('\\', file) == EOF)
                return 0;
        }
        if (fputc(*p, file) == EOF)
            return 0;
    }
    return 1;
}

static int ends_with_ci(const char* name, const char* suffix)
{
    int n;
    int s;
    int i;
    if (!name || !suffix)
        return 0;
    n = (int)strlen(name);
    s = (int)strlen(suffix);
    if (n < s)
        return 0;
    for (i = 0; i < s; i++) {
        char a = name[n - s + i];
        char b = suffix[i];
        if (a >= 'A' && a <= 'Z')
            a = (char)(a - 'A' + 'a');
        if (b >= 'A' && b <= 'Z')
            b = (char)(b - 'A' + 'a');
        if (a != b)
            return 0;
    }
    return 1;
}

static int parent_directory(char* dest, int space, const char* dir)
{
    int n = 0;
    int slash = -1;
    if (!dir)
        return 0;
    while (dir[n]) {
        if (dir[n] == '/' || dir[n] == '\\')
            slash = n;
        n++;
    }
    if (slash <= 0 || slash >= space)
        return 0;
    memcpy(dest, dir, (size_t)slash);
    dest[slash] = 0;
    return 1;
}

static int equal_ci(const char* a, const char* b)
{
    int i;
    if (!a || !b)
        return 0;
    for (i = 0; a[i] || b[i]; i++) {
        char x = a[i];
        char y = b[i];
        if (x >= 'A' && x <= 'Z')
            x = (char)(x - 'A' + 'a');
        if (y >= 'A' && y <= 'Z')
            y = (char)(y - 'A' + 'a');
        if (x != y)
            return 0;
    }
    return 1;
}

/* path is root, or a file inside root. A sibling of root is outside. */
static int within_scope(const char* root, const char* path)
{
    int i = 0;
    if (!root || !path || !root[0] || !path[0])
        return 0;
    while (root[i]) {
        char a = path[i];
        char b = root[i];
        if (a == '\\')
            a = '/';
        if (b == '\\')
            b = '/';
        if (!a || a != b)
            return 0;
        i++;
    }
    return path[i] == 0 || path[i] == '/' || path[i] == '\\';
}

static int write_quoted(FILE* file, const char* key, const char* value)
{
    if (!value || !value[0])
        return 1;
    if (fputs(key, file) < 0
        || !write_escaped(file, value)
        || fputs("\"\n", file) < 0)
        return 0;
    return 1;
}

/* show_welcome stays false so qemu_init passes -bios. An empty flash path
   is what prints Failed to load BIOS '(null)'. bootrom_path becomes the
   -machine bootrom argument. hdd_path becomes the hard disk drive argument. */
static int write_xemu_config(const char* path, const char* flash, const char* bootrom, const char* hdd)
{
    FILE* file = fopen(path, "w");
    if (!file)
        return 0;
    /* The play surface is a hidden window, so it never becomes the keyboard
       focus. SDL drops gamepad presses and stick deflection in that state
       unless background joystick events are enabled. */
    if (fputs("[general]\nshow_welcome = false\n", file) < 0
        || !append_profile(file,path,".general.profile")
        || fputs("\n[sys.files]\nflashrom_path = \"", file) < 0
        || !write_escaped(file, flash)
        || fputs("\"\n", file) < 0
        || !write_quoted(file, "bootrom_path = \"", bootrom)
        || !write_quoted(file, "hdd_path = \"", hdd)
        || fputs("\n[input]\nbackground_input_capture = true\n", file) < 0
        || !append_profile(file,path,".input.profile")
        || !append_profile(file,path,".other.profile")) {
        fclose(file);
        return 0;
    }
    return fclose(file) == 0;
}

#if defined(_WIN32)

#include <windows.h>

extern int xemu_embed_start(int argc, char** argv, void* view);
extern void xemu_embed_shutdown(void);
extern void xemu_embed_pump(void);
extern const char* xemu_embed_last_error(void);
extern void qemu_system_suspend_request(void);
extern void qemu_system_wakeup_request(int reason, void* errp);
extern void xemu_settings_set_path(const char* path);
extern int xemu_settings_load(void);

static char g_config[4096];
static char g_game[4096];
static char g_argv0[] = "xemu";
static char g_argv1[] = "-dvd_path";
static int g_config_set;
static int g_running;
static int g_in_pump;
static HWND g_pump;

static int join_path(char* dest, int space, const char* dir, const char* name)
{
    int n = snprintf(dest, (size_t)space, "%s\\%s", dir, name);
    return n > 0 && n < space;
}

/* Flash images must be a positive multiple of 65536 bytes. A boot ROM must be 512 bytes. */
static int find_loader_file(const char* dir, int bootrom, char* dest, int space)
{
    char pattern[4096];
    WIN32_FIND_DATAA data;
    HANDLE found;
    int n;
    n = snprintf(pattern, sizeof pattern, "%s\\*", dir);
    if (n <= 0 || n >= (int)sizeof pattern)
        return 0;
    found = FindFirstFileA(pattern, &data);
    if (found == INVALID_HANDLE_VALUE)
        return 0;
    do {
        char path[4096];
        unsigned long long size;
        if (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
            continue;
        if (data.cFileName[0] == '.')
            continue;
        size = ((unsigned long long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
        if (bootrom) {
            if (size != 512)
                continue;
        } else if (size == 0 || (size % 65536) != 0) {
            continue;
        } else if (ends_with_ci(data.cFileName, ".qcow2") || ends_with_ci(data.cFileName, ".qcow")) {
            continue;
        }
        if (!join_path(path, (int)sizeof path, dir, data.cFileName))
            continue;
        if (!copy_text(dest, space, path)) {
            FindClose(found);
            return 0;
        }
        FindClose(found);
        return 1;
    } while (FindNextFileA(found, &data));
    FindClose(found);
    return 0;
}

static int find_qcow(const char* dir, char* dest, int space)
{
    char pattern[4096];
    WIN32_FIND_DATAA data;
    HANDLE found;
    int n;
    n = snprintf(pattern, sizeof pattern, "%s\\*", dir);
    if (n <= 0 || n >= (int)sizeof pattern)
        return 0;
    found = FindFirstFileA(pattern, &data);
    if (found == INVALID_HANDLE_VALUE)
        return 0;
    do {
        char path[4096];
        unsigned long long size;
        if (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
            continue;
        if (data.cFileName[0] == '.')
            continue;
        if (!ends_with_ci(data.cFileName, ".qcow2") && !ends_with_ci(data.cFileName, ".qcow"))
            continue;
        size = ((unsigned long long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
        if (size == 0)
            continue;
        if (!join_path(path, (int)sizeof path, dir, data.cFileName))
            continue;
        if (!copy_text(dest, space, path)) {
            FindClose(found);
            return 0;
        }
        FindClose(found);
        return 1;
    } while (FindNextFileA(found, &data));
    FindClose(found);
    return 0;
}

/* A disk image is a multiple of 65536 bytes, the same rule as a flash ROM.
   Skip it here so the hard disk is not passed as -bios. */
static int find_flash(const char* scoped, char* flash, int flash_space, char* bios_dir, int bios_space)
{
    char pattern[4096];
    char fallback_flash[4096];
    char fallback_dir[4096];
    WIN32_FIND_DATAA data;
    HANDLE found;
    int n;
    int have_fallback = 0;
    if (find_loader_file(scoped, 0, flash, flash_space))
        return copy_text(bios_dir, bios_space, scoped);
    n = snprintf(pattern, sizeof pattern, "%s\\*", scoped);
    if (n <= 0 || n >= (int)sizeof pattern)
        return 0;
    found = FindFirstFileA(pattern, &data);
    if (found == INVALID_HANDLE_VALUE)
        return 0;
    do {
        char child[4096];
        char candidate[4096];
        if (!(data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY))
            continue;
        if (data.cFileName[0] == '.')
            continue;
        if (!join_path(child, (int)sizeof child, scoped, data.cFileName))
            continue;
        if (!find_loader_file(child, 0, candidate, (int)sizeof candidate))
            continue;
        if (equal_ci(data.cFileName, "bios")) {
            FindClose(found);
            return copy_text(flash, flash_space, candidate)
                && copy_text(bios_dir, bios_space, child);
        }
        if (!have_fallback) {
            if (!copy_text(fallback_flash, (int)sizeof fallback_flash, candidate)
                || !copy_text(fallback_dir, (int)sizeof fallback_dir, child)) {
                FindClose(found);
                return 0;
            }
            have_fallback = 1;
        }
    } while (FindNextFileA(found, &data));
    FindClose(found);
    if (!have_fallback)
        return 0;
    return copy_text(flash, flash_space, fallback_flash)
        && copy_text(bios_dir, bios_space, fallback_dir);
}

/* The boot ROM and disk image are often beside the BIOS directory.
   Walk there only when that parent is still inside the folder the user picked. */
static int find_beside(const char* bios_dir, const char* scoped, int bootrom, char* dest, int space)
{
    char parent[4096];
    char pattern[4096];
    WIN32_FIND_DATAA data;
    HANDLE found;
    int n;
    if (bootrom) {
        if (find_loader_file(bios_dir, 1, dest, space))
            return 1;
    } else if (find_qcow(bios_dir, dest, space)) {
        return 1;
    }
    if (!parent_directory(parent, (int)sizeof parent, bios_dir) || !within_scope(scoped, parent))
        return 0;
    if (bootrom) {
        if (find_loader_file(parent, 1, dest, space))
            return 1;
    } else if (find_qcow(parent, dest, space)) {
        return 1;
    }
    n = snprintf(pattern, sizeof pattern, "%s\\*", parent);
    if (n <= 0 || n >= (int)sizeof pattern)
        return 0;
    found = FindFirstFileA(pattern, &data);
    if (found == INVALID_HANDLE_VALUE)
        return 0;
    do {
        char child[4096];
        if (!(data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY))
            continue;
        if (data.cFileName[0] == '.')
            continue;
        if (!join_path(child, (int)sizeof child, parent, data.cFileName))
            continue;
        if (bootrom) {
            if (find_loader_file(child, 1, dest, space)) {
                FindClose(found);
                return 1;
            }
        } else if (find_qcow(child, dest, space)) {
            FindClose(found);
            return 1;
        }
    } while (FindNextFileA(found, &data));
    FindClose(found);
    return 0;
}

static LRESULT CALLBACK pump_wndproc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    if (msg == WM_TIMER && wp == 1) {
        if (g_running && !g_in_pump) {
            g_in_pump = 1;
            xemu_embed_pump();
            g_in_pump = 0;
        }
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

/* WinUI's message loop delivers this timer. xemu only presents from the pump. */
static int start_pump(void)
{
    static int registered;
    if (!registered) {
        WNDCLASSW cls;
        memset(&cls, 0, sizeof cls);
        cls.lpfnWndProc = pump_wndproc;
        cls.hInstance = GetModuleHandleW(0);
        cls.lpszClassName = L"RetroHubXemuPump";
        if (!RegisterClassW(&cls) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS)
            return 0;
        registered = 1;
    }
    g_pump = CreateWindowExW(0, L"RetroHubXemuPump", L"", 0, 0, 0, 0, 0, HWND_MESSAGE, 0, GetModuleHandleW(0), 0);
    if (!g_pump)
        return 0;
    if (!SetTimer(g_pump, 1, 8, 0)) {
        DestroyWindow(g_pump);
        g_pump = 0;
        return 0;
    }
    return 1;
}

static void stop_pump(void)
{
    HWND pump = g_pump;
    g_pump = 0;
    if (!pump)
        return;
    KillTimer(pump, 1);
    DestroyWindow(pump);
}

int rh_xbox_start(const char* game, void* surface, const char* bios_dir, const char* save_dir, int host)
{
    char flash[4096];
    char bootrom[4096];
    char hdd[4096];
    char bios_file_dir[4096];
    char* argv[4];
    const char* err;
    int have_bootrom;
    int have_hdd;
    if (host != RH_HOST_WINDOWS || g_running) {
        rh_emu_set_error(g_running ? "xemu is already running." : "xemu could not start the game.");
        return 0;
    }
    if (!surface || !IsWindow((HWND)surface)) {
        rh_emu_set_error("xemu could not use the play view.");
        return 0;
    }
    if (!bios_dir || !bios_dir[0]) {
        rh_emu_set_error("An Xbox BIOS directory is required.");
        return 0;
    }
    if (!save_dir || !save_dir[0]) {
        rh_emu_set_error("xemu could not start the game.");
        return 0;
    }
    if (!copy_text(g_game, (int)sizeof g_game, game)) {
        rh_emu_set_error("xemu could not start the game.");
        return 0;
    }
    if (!find_flash(bios_dir, flash, (int)sizeof flash, bios_file_dir, (int)sizeof bios_file_dir)) {
        rh_emu_set_error("An Xbox BIOS file is required.");
        return 0;
    }
    have_bootrom = find_beside(bios_file_dir, bios_dir, 1, bootrom, (int)sizeof bootrom);
    have_hdd = find_beside(bios_file_dir, bios_dir, 0, hdd, (int)sizeof hdd);
    if (!join_path(g_config, (int)sizeof g_config, save_dir, "xemu.toml")
        || !write_xemu_config(g_config, flash, have_bootrom ? bootrom : 0, have_hdd ? hdd : 0)) {
        rh_emu_set_error("xemu could not start the game.");
        return 0;
    }
    fprintf(stderr, "xemu: bios path: %s\n", flash);
    if (have_bootrom)
        fprintf(stderr, "xemu: bootrom path: %s\n", bootrom);
    if (have_hdd)
        fprintf(stderr, "xemu: hdd path: %s\n", hdd);
    if (!g_config_set) {
        xemu_settings_set_path(g_config);
        g_config_set = 1;
    }
    if (!xemu_settings_load()) {
        rh_emu_set_error("xemu could not start the game.");
        return 0;
    }
    argv[0] = g_argv0;
    argv[1] = g_argv1;
    argv[2] = g_game;
    argv[3] = 0;
    /* main() keeps these pointers. They are static, not stack storage. */
    if (!xemu_embed_start(3, argv, surface)) {
        err = xemu_embed_last_error();
        rh_emu_set_error(err && err[0] ? err : "xemu could not start the game.");
        return 0;
    }
    if (!start_pump()) {
        xemu_embed_shutdown();
        rh_emu_set_error("xemu could not start the game.");
        return 0;
    }
    g_running = 1;
    g_in_pump = 1;
    xemu_embed_pump();
    g_in_pump = 0;
    if (!g_running)
        return 0;
    return 1;
}

void rh_xbox_pause(void)
{
    if (g_running)
        qemu_system_suspend_request();
}

void rh_xbox_resume(void)
{
    if (g_running)
        qemu_system_wakeup_request(0, 0);
}

void rh_xbox_stop(void)
{
    if (!g_running)
        return;
    g_running = 0;
    stop_pump();
    xemu_embed_shutdown();
}

#elif defined(__APPLE__) && (defined(__aarch64__) || defined(__arm64__))

#include <dirent.h>
#include <dlfcn.h>
#include <pthread.h>
#include <stdatomic.h>
#include <stdint.h>
#include <sys/stat.h>
#include <time.h>
#include <unistd.h>
#include <SDL3/SDL.h>

extern int xemu_embed_start(int argc, char** argv, void* view);
extern void xemu_embed_shutdown(void);
extern const char* xemu_embed_last_error(void);
extern void qemu_system_suspend_request(void);
extern void qemu_system_wakeup_request(int reason, void* errp);
extern void xemu_cocoa_pump_start(void);
extern void xemu_cocoa_pump_stop(void);
extern void xemu_cocoa_set_pad_flush(void (*fn)(void));
extern void* rh_ps2_macos_view(void* surface);
extern void rh_macos_run_sync(void (*fn)(void*), void* arg);

/* xemu opens the DualSense and binds usb-xbox-gamepad to that SDL gamepad.
   The drawable lives in a hidden window that cannot become key, so SDL drops
   every button press and every stick or trigger move before the guest reads
   them. GameController still has the live sample. These reads return that
   sample for the pad xemu already opened. A second virtual pad is attached
   only when SDL has no physical gamepad, and it is not opened again here
   once xemu has opened it. The copy does not touch the GL context. */
static SDL_JoystickID (*p_attach)(const SDL_VirtualJoystickDesc*);
static SDL_Gamepad* (*p_open)(SDL_JoystickID);
static SDL_Joystick* (*p_joystick)(SDL_Gamepad*);
static bool (*p_set_axis)(SDL_Joystick*, int, Sint16);
static bool (*p_set_button)(SDL_Joystick*, int, bool);
static const char* (*p_sdl_error)(void);
static bool (*p_real_button)(SDL_Gamepad*, SDL_GamepadButton);
static Sint16 (*p_real_axis)(SDL_Gamepad*, SDL_GamepadAxis);
static SDL_Gamepad* g_pad;
static SDL_Joystick* g_joy;
static SDL_JoystickID g_pad_id;
static int g_pad_logged;
static int g_pad_announced;
static int g_physical_logged;
static uint64_t g_pad_wait_start;
static _Atomic unsigned short g_pad_buttons;
static _Atomic short g_pad_axis[6];
static _Atomic int g_host_pad;
static _Atomic int g_pad_bridge;
static __thread int g_in_sdl_pad;

#define RH_INTERPOSE(repl, orig) \
    __attribute__((used)) static const struct { const void* repl; const void* orig; } \
    rh_interpose_##orig __attribute__((section("__DATA,__interpose"))) = { \
        (const void*)(uintptr_t)(repl), (const void*)(uintptr_t)(orig) }

static void reset_pad_axes(void)
{
    atomic_store_explicit(&g_pad_axis[0], 0, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[1], 0, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[2], 0, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[3], 0, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[4], (short)-32768, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[5], (short)-32768, memory_order_relaxed);
}

static Sint16 trigger_as_sdl(short raw)
{
    /* Stored triggers rest at -32768. SDL_GetGamepadAxis reports 0..32767,
       which is the value xemu shifts down to the Xbox analog button. */
    long shifted = (long)raw - (long)((short)-32768);
    if (shifted < 0)
        shifted = 0;
    if (shifted > 65535)
        shifted = 65535;
    return (Sint16)((shifted * 32767L) / 65535L);
}

static int host_owns_pad(void)
{
    /* Only the Xbox session may replace SDL reads. Dolphin, PS2, and PSP
       keep the gamepad library's own state. */
    if (!atomic_load_explicit(&g_pad_bridge, memory_order_acquire))
        return 0;
    return atomic_load_explicit(&g_host_pad, memory_order_acquire);
}

static int host_button(int button)
{
    unsigned short bits;
    if (!host_owns_pad())
        return -1;
    if (button < 0 || button >= 15)
        return 0;
    bits = atomic_load_explicit(&g_pad_buttons, memory_order_relaxed);
    return (bits & (unsigned short)(1u << button)) != 0;
}

static int host_axis(int axis, Sint16* out)
{
    short raw;
    if (!host_owns_pad())
        return 0;
    if (axis < 0 || axis >= 6) {
        *out = 0;
        return 1;
    }
    raw = atomic_load_explicit(&g_pad_axis[axis], memory_order_relaxed);
    *out = axis >= 4 ? trigger_as_sdl(raw) : raw;
    return 1;
}

static bool rh_get_button(SDL_Gamepad* gamepad, SDL_GamepadButton button)
{
    int owned;
    int down;
    if (g_in_sdl_pad)
        return false;
    owned = host_button((int)button);
    if (owned >= 0)
        return owned != 0;
    if (!p_real_button)
        return false;
    g_in_sdl_pad = 1;
    down = p_real_button(gamepad, button) ? 1 : 0;
    g_in_sdl_pad = 0;
    return down != 0;
}

static Sint16 rh_get_axis(SDL_Gamepad* gamepad, SDL_GamepadAxis axis)
{
    Sint16 value;
    if (g_in_sdl_pad)
        return 0;
    if (host_axis((int)axis, &value))
        return value;
    if (!p_real_axis)
        return 0;
    g_in_sdl_pad = 1;
    value = p_real_axis(gamepad, axis);
    g_in_sdl_pad = 0;
    return value;
}

RH_INTERPOSE(rh_get_button, SDL_GetGamepadButton);
RH_INTERPOSE(rh_get_axis, SDL_GetGamepadAxis);

__attribute__((constructor))
static void rh_pad_resolve_sdl(void)
{
    /* RTLD_NEXT misses libSDL3 because that dependency is loaded before this
       image. The handle for the image that exports SDL_SetHint is the real
       gamepad library, so the fallback does not call back into the interpose. */
    Dl_info info;
    void* sdl = 0;
    reset_pad_axes();
    if (dladdr((const void*)SDL_SetHint, &info) && info.dli_fname)
        sdl = dlopen(info.dli_fname, RTLD_NOLOAD | RTLD_LAZY);
    if (!sdl)
        sdl = dlopen("/opt/homebrew/opt/sdl3/lib/libSDL3.0.dylib", RTLD_NOLOAD | RTLD_LAZY);
    if (!sdl)
        return;
    p_real_button = (bool (*)(SDL_Gamepad*, SDL_GamepadButton))dlsym(sdl, "SDL_GetGamepadButton");
    p_real_axis = (Sint16 (*)(SDL_Gamepad*, SDL_GamepadAxis))dlsym(sdl, "SDL_GetGamepadAxis");
    dlclose(sdl);
}

static void allow_background_pad_events(void)
{
    SDL_SetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1");
}

static int load_pad_sdl(void)
{
    if (p_attach)
        return 1;
    p_attach = (SDL_JoystickID (*)(const SDL_VirtualJoystickDesc*))dlsym(RTLD_DEFAULT, "SDL_AttachVirtualJoystick");
    p_open = (SDL_Gamepad* (*)(SDL_JoystickID))dlsym(RTLD_DEFAULT, "SDL_OpenGamepad");
    p_joystick = (SDL_Joystick* (*)(SDL_Gamepad*))dlsym(RTLD_DEFAULT, "SDL_GetGamepadJoystick");
    p_set_axis = (bool (*)(SDL_Joystick*, int, Sint16))dlsym(RTLD_DEFAULT, "SDL_SetJoystickVirtualAxis");
    p_set_button = (bool (*)(SDL_Joystick*, int, bool))dlsym(RTLD_DEFAULT, "SDL_SetJoystickVirtualButton");
    p_sdl_error = (const char* (*)(void))dlsym(RTLD_DEFAULT, "SDL_GetError");
    if (p_attach && p_open && p_joystick && p_set_axis && p_set_button)
        return 1;
    p_attach = 0;
    return 0;
}

static int ensure_xbox_pad(void)
{
    SDL_VirtualJoystickDesc desc;
    if (g_joy)
        return 1;
    if (!load_pad_sdl())
        return 0;
    if (!g_pad_id) {
        SDL_INIT_INTERFACE(&desc);
        desc.type = SDL_JOYSTICK_TYPE_GAMEPAD;
        desc.vendor_id = 0x045e;
        desc.product_id = 0x0202;
        desc.nbuttons = 15;
        desc.naxes = 6;
        desc.button_mask = (1u << 15) - 1;
        desc.axis_mask = (1u << 6) - 1;
        desc.name = "Xbox Controller";
        g_pad_id = p_attach(&desc);
        if (!g_pad_id) {
            if (!g_pad_logged)
                fprintf(stderr, "xemu: xbox pad was not opened\n");
            g_pad_logged = 1;
            return 0;
        }
    }
    if (!g_pad) {
        g_pad = p_open(g_pad_id);
        if (!g_pad) {
            if (!g_pad_logged) {
                const char* err = p_sdl_error ? p_sdl_error() : 0;
                fprintf(stderr, "xemu: xbox pad was not opened: %s\n", err ? err : "SDL");
            }
            g_pad_logged = 1;
            return 0;
        }
        g_joy = p_joystick(g_pad);
        if (!g_joy)
            return 0;
        if (!g_pad_announced)
            fprintf(stderr, "xemu: xbox pad connected\n");
        g_pad_announced = 1;
    }
    return 1;
}

static int physical_gamepad_present(void)
{
    SDL_JoystickID* ids;
    int count = 0;
    int i;
    int physical = 0;
    if ((SDL_WasInit(SDL_INIT_GAMEPAD) & SDL_INIT_GAMEPAD) == 0)
        return 0;
    ids = SDL_GetGamepads(&count);
    if (!ids)
        return 0;
    for (i = 0; i < count; i++) {
        if (g_pad_id && ids[i] == g_pad_id)
            continue;
        if (!SDL_IsJoystickVirtual(ids[i]))
            physical = 1;
    }
    SDL_free(ids);
    return physical;
}

static void rh_xbox_pad_flush(void)
{
    int i;
    unsigned short buttons;
    allow_background_pad_events();
    /* The DualSense xemu already opened is the guest's USB pad. Opening a
       virtual controller as well would bind a second port and would steal
       the slot the game reads. */
    if (physical_gamepad_present()) {
        if (!g_physical_logged)
            fprintf(stderr, "xemu: controller state copied into the opened pad\n");
        g_physical_logged = 1;
        return;
    }
    if (!g_joy) {
        uint64_t now = 0;
        struct timespec ts;
        if (clock_gettime(CLOCK_MONOTONIC, &ts) == 0)
            now = (uint64_t)ts.tv_sec * 1000u + (uint64_t)ts.tv_nsec / 1000000u;
        if (!g_pad_wait_start)
            g_pad_wait_start = now ? now : 1;
        if (now && now - g_pad_wait_start < 500)
            return;
    }
    if (!ensure_xbox_pad())
        return;
    buttons = atomic_load_explicit(&g_pad_buttons, memory_order_relaxed);
    for (i = 0; i < 15; i++)
        p_set_button(g_joy, i, (buttons & (unsigned short)(1u << i)) != 0);
    for (i = 0; i < 6; i++)
        p_set_axis(g_joy, i, atomic_load_explicit(&g_pad_axis[i], memory_order_relaxed));
}

static void rh_xbox_pad_forget(void)
{
    /* SDL_Quit inside shutdown frees the virtual device. Dropping the
       pointers here avoids touching SDL while that shutdown holds the
       display path. */
    g_pad = 0;
    g_joy = 0;
    g_pad_id = 0;
    g_pad_logged = 0;
    g_pad_announced = 0;
    g_physical_logged = 0;
    g_pad_wait_start = 0;
    atomic_store_explicit(&g_pad_buttons, 0, memory_order_relaxed);
    reset_pad_axes();
    atomic_store_explicit(&g_host_pad, 0, memory_order_relaxed);
    atomic_store_explicit(&g_pad_bridge, 0, memory_order_release);
}

RH_EMU_API void rh_xbox_pad_set(unsigned short buttons, short lx, short ly, short rx, short ry, short lt, short rt)
{
    atomic_store_explicit(&g_pad_buttons, buttons, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[0], lx, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[1], ly, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[2], rx, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[3], ry, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[4], lt, memory_order_relaxed);
    atomic_store_explicit(&g_pad_axis[5], rt, memory_order_relaxed);
    atomic_store_explicit(&g_host_pad, 1, memory_order_release);
}

static int g_running;
static char g_config[4096];
static char g_game[4096];

struct xemu_boot {
    void* surface;
    int ok;
};

static int join_path(char* dest, int space, const char* dir, const char* name)
{
    int n = snprintf(dest, (size_t)space, "%s/%s", dir, name);
    return n > 0 && n < space;
}

/* xemu accepts a flash image whose size is a positive multiple of 65536,
   and a boot ROM of exactly 512 bytes. The names are the files already on disk.
   The boot ROM and the hard disk image may sit in a sibling of the BIOS directory. */
static int find_loader_file(const char* dir, int bootrom, char* dest, int space)
{
    DIR* folder = opendir(dir);
    struct dirent* ent;
    if (!folder)
        return 0;
    while ((ent = readdir(folder)) != 0) {
        char path[4096];
        struct stat st;
        if (ent->d_name[0] == '.')
            continue;
        if (!join_path(path, (int)sizeof path, dir, ent->d_name))
            continue;
        if (stat(path, &st) != 0 || !S_ISREG(st.st_mode))
            continue;
        if (bootrom) {
            if (st.st_size != 512)
                continue;
        } else if (st.st_size <= 0 || (st.st_size % 65536) != 0) {
            continue;
        } else if (ends_with_ci(ent->d_name, ".qcow2") || ends_with_ci(ent->d_name, ".qcow")) {
            continue;
        }
        if (!copy_text(dest, space, path)) {
            closedir(folder);
            return 0;
        }
        closedir(folder);
        return 1;
    }
    closedir(folder);
    return 0;
}

static int find_qcow(const char* dir, char* dest, int space)
{
    DIR* folder = opendir(dir);
    struct dirent* ent;
    if (!folder)
        return 0;
    while ((ent = readdir(folder)) != 0) {
        char path[4096];
        struct stat st;
        if (ent->d_name[0] == '.')
            continue;
        if (!ends_with_ci(ent->d_name, ".qcow2") && !ends_with_ci(ent->d_name, ".qcow"))
            continue;
        if (!join_path(path, (int)sizeof path, dir, ent->d_name))
            continue;
        if (stat(path, &st) != 0 || !S_ISREG(st.st_mode) || st.st_size <= 0)
            continue;
        if (!copy_text(dest, space, path)) {
            closedir(folder);
            return 0;
        }
        closedir(folder);
        return 1;
    }
    closedir(folder);
    return 0;
}

/* A disk image is a multiple of 65536 bytes, the same rule as a flash ROM.
   Skip it here so the hard disk is not passed as -bios. A directory named
   bios wins over any other child of the folder the user picked. */
static int find_flash(const char* scoped, char* flash, int flash_space, char* bios_dir, int bios_space)
{
    DIR* folder;
    struct dirent* ent;
    char fallback_flash[4096];
    char fallback_dir[4096];
    int have_fallback = 0;
    if (find_loader_file(scoped, 0, flash, flash_space))
        return copy_text(bios_dir, bios_space, scoped);
    folder = opendir(scoped);
    if (!folder)
        return 0;
    while ((ent = readdir(folder)) != 0) {
        char child[4096];
        char candidate[4096];
        struct stat st;
        if (ent->d_name[0] == '.')
            continue;
        if (!join_path(child, (int)sizeof child, scoped, ent->d_name))
            continue;
        if (stat(child, &st) != 0 || !S_ISDIR(st.st_mode))
            continue;
        if (!find_loader_file(child, 0, candidate, (int)sizeof candidate))
            continue;
        if (equal_ci(ent->d_name, "bios")) {
            closedir(folder);
            return copy_text(flash, flash_space, candidate)
                && copy_text(bios_dir, bios_space, child);
        }
        if (!have_fallback) {
            if (!copy_text(fallback_flash, (int)sizeof fallback_flash, candidate)
                || !copy_text(fallback_dir, (int)sizeof fallback_dir, child)) {
                closedir(folder);
                return 0;
            }
            have_fallback = 1;
        }
    }
    closedir(folder);
    if (!have_fallback)
        return 0;
    return copy_text(flash, flash_space, fallback_flash)
        && copy_text(bios_dir, bios_space, fallback_dir);
}

/* The boot ROM and disk image are often beside the BIOS directory.
   Walk there only when that parent is still inside the folder the user picked. */
static int find_beside(const char* bios_dir, const char* scoped, int bootrom, char* dest, int space)
{
    char parent[4096];
    DIR* folder;
    struct dirent* ent;
    if (bootrom) {
        if (find_loader_file(bios_dir, 1, dest, space))
            return 1;
    } else if (find_qcow(bios_dir, dest, space)) {
        return 1;
    }
    if (!parent_directory(parent, (int)sizeof parent, bios_dir) || !within_scope(scoped, parent))
        return 0;
    if (bootrom) {
        if (find_loader_file(parent, 1, dest, space))
            return 1;
    } else if (find_qcow(parent, dest, space)) {
        return 1;
    }
    folder = opendir(parent);
    if (!folder)
        return 0;
    while ((ent = readdir(folder)) != 0) {
        char child[4096];
        struct stat st;
        if (ent->d_name[0] == '.')
            continue;
        if (!join_path(child, (int)sizeof child, parent, ent->d_name))
            continue;
        if (stat(child, &st) != 0 || !S_ISDIR(st.st_mode))
            continue;
        if (bootrom) {
            if (find_loader_file(child, 1, dest, space)) {
                closedir(folder);
                return 1;
            }
        } else if (find_qcow(child, dest, space)) {
            closedir(folder);
            return 1;
        }
    }
    closedir(folder);
    return 0;
}

struct stderr_tee {
    int read_fd;
    int saved;
    pthread_t thread;
    int started;
    char text[16384];
    int length;
};

static void* tee_main(void* raw)
{
    struct stderr_tee* tee = raw;
    char chunk[1024];
    ssize_t n;
    while ((n = read(tee->read_fd, chunk, sizeof chunk)) > 0) {
        int i;
        ssize_t wrote = write(tee->saved, chunk, (size_t)n);
        (void)wrote;
        for (i = 0; i < (int)n && tee->length + 1 < (int)sizeof tee->text; i++)
            tee->text[tee->length++] = chunk[i];
        tee->text[tee->length] = 0;
    }
    return 0;
}

static int tee_begin(struct stderr_tee* tee)
{
    int fds[2];
    memset(tee, 0, sizeof *tee);
    tee->read_fd = -1;
    tee->saved = -1;
    if (pipe(fds) != 0)
        return 0;
    tee->saved = dup(STDERR_FILENO);
    if (tee->saved < 0) {
        close(fds[0]);
        close(fds[1]);
        return 0;
    }
    if (dup2(fds[1], STDERR_FILENO) < 0) {
        close(fds[0]);
        close(fds[1]);
        close(tee->saved);
        tee->saved = -1;
        return 0;
    }
    close(fds[1]);
    tee->read_fd = fds[0];
    if (pthread_create(&tee->thread, 0, tee_main, tee) != 0) {
        dup2(tee->saved, STDERR_FILENO);
        close(tee->read_fd);
        close(tee->saved);
        tee->read_fd = -1;
        tee->saved = -1;
        return 0;
    }
    tee->started = 1;
    return 1;
}

static void tee_end(struct stderr_tee* tee)
{
    if (!tee->started)
        return;
    fflush(stderr);
    dup2(tee->saved, STDERR_FILENO);
    /* The reader still writes captured bytes to saved. Join before closing it. */
    pthread_join(tee->thread, 0);
    close(tee->saved);
    tee->saved = -1;
    close(tee->read_fd);
    tee->read_fd = -1;
    tee->started = 0;
}

static int loader_line(const char* text, char* dest, int space)
{
    static const char* keys[] = {
        "Failed to load BIOS",
        "Failed to open flash file",
        "Failed to open BootROM file",
        "Invalid BootROM file",
        "Failed to open hard disk image file",
        "MCPX bootrom should be"
    };
    const char* best = 0;
    const char* start;
    const char* end;
    int i;
    int n;
    if (!text)
        return 0;
    for (i = 0; i < (int)(sizeof keys / sizeof keys[0]); i++) {
        const char* hit = strstr(text, keys[i]);
        if (hit && (!best || hit < best))
            best = hit;
    }
    if (!best)
        return 0;
    start = best;
    while (start > text && start[-1] != '\n')
        start--;
    end = best;
    while (*end && *end != '\n' && *end != '\r')
        end++;
    n = (int)(end - start);
    if (n <= 0 || space <= 1)
        return 0;
    if (n >= space)
        n = space - 1;
    memcpy(dest, start, (size_t)n);
    dest[n] = 0;
    return 1;
}

static void boot_on_main(void* raw)
{
    struct xemu_boot* boot = raw;
    char arg0[] = "xemu";
    char arg1[] = "-config_path";
    char arg2[] = "-dvd_path";
    char* argv[6];
    void* view;
    const char* err;
    view = rh_ps2_macos_view(boot->surface);
    if (!view) {
        rh_emu_set_error("xemu could not use the play view.");
        boot->ok = 0;
        return;
    }
    argv[0] = arg0;
    argv[1] = arg1;
    argv[2] = g_config;
    argv[3] = arg2;
    argv[4] = g_game;
    argv[5] = 0;
    allow_background_pad_events();
    atomic_store_explicit(&g_pad_bridge, 1, memory_order_release);
    boot->ok = xemu_embed_start(5, argv, view);
    if (!boot->ok)
        atomic_store_explicit(&g_pad_bridge, 0, memory_order_release);
    if (!boot->ok) {
        err = xemu_embed_last_error();
        rh_emu_set_error(err && err[0] ? err : "xemu could not start the game.");
        return;
    }
    xemu_cocoa_set_pad_flush(rh_xbox_pad_flush);
    xemu_cocoa_pump_start();
}

static void stop_on_main(void* unused)
{
    (void)unused;
    xemu_cocoa_set_pad_flush(0);
    rh_xbox_pad_forget();
    xemu_cocoa_pump_stop();
    xemu_embed_shutdown();
}

int rh_xbox_start(const char* game, void* surface, const char* bios_dir, const char* save_dir, int host)
{
    struct xemu_boot boot;
    struct stderr_tee tee;
    char flash[4096];
    char bootrom[4096];
    char hdd[4096];
    char bios_file_dir[4096];
    char loader[512];
    int have_bootrom;
    int have_hdd;
    int captured;
    if (host != RH_HOST_MACOS || g_running) {
        rh_emu_set_error(g_running ? "xemu is already running." : "xemu is not linked into this build.");
        return 0;
    }
    if (!bios_dir || !bios_dir[0]) {
        rh_emu_set_error("An Xbox BIOS directory is required.");
        return 0;
    }
    if (!save_dir || !save_dir[0] || !copy_text(g_game, (int)sizeof g_game, game)) {
        rh_emu_set_error("xemu could not start the game.");
        return 0;
    }
    if (!find_flash(bios_dir, flash, (int)sizeof flash, bios_file_dir, (int)sizeof bios_file_dir)) {
        rh_emu_set_error("An Xbox BIOS file is required.");
        return 0;
    }
    have_bootrom = find_beside(bios_file_dir, bios_dir, 1, bootrom, (int)sizeof bootrom);
    have_hdd = find_beside(bios_file_dir, bios_dir, 0, hdd, (int)sizeof hdd);
    if (!join_path(g_config, (int)sizeof g_config, save_dir, "xemu.toml")
        || !write_xemu_config(g_config, flash, have_bootrom ? bootrom : 0, have_hdd ? hdd : 0)) {
        rh_emu_set_error("xemu could not start the game.");
        return 0;
    }
    fprintf(stderr, "xemu: bios path: %s\n", flash);
    if (have_bootrom)
        fprintf(stderr, "xemu: bootrom path: %s\n", bootrom);
    if (have_hdd)
        fprintf(stderr, "xemu: hdd path: %s\n", hdd);
    boot.surface = surface;
    boot.ok = 0;
    captured = tee_begin(&tee);
    rh_macos_run_sync(boot_on_main, &boot);
    if (captured)
        tee_end(&tee);
    if (!boot.ok)
        return 0;
    if (captured && loader_line(tee.text, loader, (int)sizeof loader)) {
        rh_macos_run_sync(stop_on_main, 0);
        rh_emu_set_error(loader);
        return 0;
    }
    g_running = 1;
    return 1;
}

void rh_xbox_pause(void)
{
    if (g_running)
        qemu_system_suspend_request();
}

void rh_xbox_resume(void)
{
    if (g_running)
        qemu_system_wakeup_request(0, 0);
}

void rh_xbox_stop(void)
{
    if (!g_running)
        return;
    rh_macos_run_sync(stop_on_main, 0);
    g_running = 0;
}

#else
#error xemu links into the Windows build and the macOS arm64 build.
#endif
