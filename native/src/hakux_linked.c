#include "retrohub_emu_internal.h"

#if !defined(__ANDROID__) || !(defined(__aarch64__) || defined(__arm64__))
#error hakuX links only into the Android arm64 build.
#endif

#include "native/app/app.h"
#include "native/core/core.h"
#include "native/hle/hle_native.h"

#include <fcntl.h>
#include <pthread.h>
#include <string.h>
#include <unistd.h>
#include <stdatomic.h>
#include <stdio.h>
#include <sys/syscall.h>
#include <ucontext.h>
#include <stdlib.h>
#include <sys/stat.h>
#include <android/native_window.h>
#include "native/dev/usb.h"

#ifdef RH_HAKUX_RUNTIME
static char g_error[512];
static void runtime_error(const char* text) { snprintf(g_error, sizeof g_error, "%s", text); }
#define rh_emu_set_error runtime_error
#define rh_xbox_start rh_hakux_start
#define rh_xbox_pause rh_hakux_pause
#define rh_xbox_resume rh_hakux_resume
#define rh_xbox_stop rh_hakux_stop
RH_EMU_API const char* rh_hakux_last_error(void) { return g_error; }
#endif

/* Declared in native/dev/apu/out.c. The app pauses it with the guest. */
extern void nc_audio_set_paused(bool on);
extern void rh_hakux_settings_profile(const char* directory);

static NcCore g_core;
static pthread_t g_core_thread;
static pthread_t g_present_thread;
static int g_core_started;
static int g_present_started;
static atomic_int g_stop;
static void* g_window;
static pthread_mutex_t g_window_lock = PTHREAD_MUTEX_INITIALIZER;
RH_EMU_API void rh_hakux_surface(void* surface)
{
    if (surface) ANativeWindow_acquire((ANativeWindow*)surface);
    pthread_mutex_lock(&g_window_lock);
    void* old = g_window;
    g_window = surface;
    pthread_mutex_unlock(&g_window_lock);
    if (old) ANativeWindow_release((ANativeWindow*)old);
}
static int g_used;
static pthread_mutex_t g_start_lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t g_start_ready = PTHREAD_COND_INITIALIZER;
static atomic_int g_boot_status;
static int g_disc_fd;
// Keep ART/.NET's existing fault chain for faults outside the guest.
struct rh_sigaction { void (*handler)(int, siginfo_t*, void*); unsigned long flags; void (*restorer)(void); uint64_t mask; };
static struct rh_sigaction g_old_segv, g_old_bus;
static void on_fault(int sig, siginfo_t* info, void* context)
{
    uint32_t eip = 0;
    if (g_core.cpu && (nc_vm_guest_of(&g_core.vm, info->si_addr) != UINT64_MAX ||
        nc_cpu_sample_pc(g_core.cpu, ((ucontext_t*)context)->uc_mcontext.pc, &eip)) &&
        nc_core_fault(&g_core, sig, info, context)) return;
    struct rh_sigaction* old = sig == SIGBUS ? &g_old_bus : &g_old_segv;
    if (old->handler == (void*)SIG_DFL || old->handler == (void*)SIG_IGN) {
        struct rh_sigaction dfl = {0}; syscall(__NR_rt_sigaction, sig, &dfl, 0, sizeof(uint64_t)); return;
    }
    if (old->flags & SA_SIGINFO) old->handler(sig, info, context);
    else ((void (*)(int))(void*)old->handler)(sig);
}
static void install_fault_handler(void)
{
    struct rh_sigaction sa = {0}; sa.handler = on_fault; sa.flags = SA_SIGINFO | SA_ONSTACK;
    syscall(__NR_rt_sigaction, SIGSEGV, &sa, &g_old_segv, sizeof(uint64_t));
    syscall(__NR_rt_sigaction, SIGBUS, &sa, &g_old_bus, sizeof(uint64_t));
}

static void* present_main(void* unused)
{
    (void)unused;
    while (!g_stop) {
        pthread_mutex_lock(&g_window_lock);
        ANativeWindow* window = g_window;
        if (window) ANativeWindow_acquire(window);
        pthread_mutex_unlock(&g_window_lock);
        int presented = window && nc_present_frame(window);
        if (window) ANativeWindow_release(window);
        if (!presented)
            usleep(8000);
    }
    return 0;
}

static void* core_main(void* unused)
{
    (void)unused;
    int ok = nc_core_boot(&g_core, g_disc_fd);
    pthread_mutex_lock(&g_start_lock);
    g_boot_status = ok ? 1 : -1;
    pthread_cond_signal(&g_start_ready);
    pthread_mutex_unlock(&g_start_lock);
    if (!ok) { g_stop = 1; return 0; }
    nc_core_run(&g_core);
    g_stop = 1;
    return 0;
}

static void join_threads(void)
{
    g_stop = 1;
    if (g_core_started) {
        nc_kernel_set_paused(&g_core.kernel, 0);
        nc_kernel_request_stop(&g_core.kernel, 0, "stop");
        pthread_join(g_core_thread, 0);
        g_core_started = 0;
    }
    if (g_present_started) {
        pthread_join(g_present_thread, 0);
        g_present_started = 0;
    }
}

RH_EMU_API int rh_xbox_start(const char* game, void* surface, const char* bios_dir, const char* save_dir, int host)
{
    int fd;
    (void)bios_dir;
    if (g_used) { rh_emu_set_error("Restart the Xbox player process before launching another game."); return 0; }
    g_used = 1;
    install_fault_handler();
    if (host != RH_HOST_ANDROID) {
        rh_emu_set_error("hakuX is not linked into this build.");
        return 0;
    }
    join_threads();
    memset(&g_core, 0, sizeof g_core);
    fd = open(game, O_RDONLY | O_CLOEXEC);
    if (fd < 0) {
        rh_emu_set_error("hakuX could not open the game.");
        return 0;
    }
    nc_io_set_hdd_root(save_dir);
    char path[4096];
    for (int i = 0; i <= 5; i++) {
        snprintf(path, sizeof path, "%s/Partition%d", save_dir, i); mkdir(path, 0700);
    }
    setenv("HAKUX_HLE_MODE", "replace", 1);
    snprintf(path, sizeof path, "%s/hle", save_dir); mkdir(path, 0700);
    setenv("HAKUX_NATIVE_BASE", path, 1);
    nc_dev_ohci_set_pads(1);
    rh_hakux_surface(surface);
    g_stop = 0;
    nc_present_init();
    rh_hakux_settings_profile(save_dir);
    if (pthread_create(&g_present_thread, 0, present_main, 0) != 0) {
        close(fd);
        rh_emu_set_error("hakuX could not start the game.");
        return 0;
    }
    g_present_started = 1;
    g_disc_fd = fd;
    g_boot_status = 0;
    pthread_attr_t attributes;
    pthread_attr_init(&attributes);
    pthread_attr_setstacksize(&attributes, 16u << 20);
    int created = pthread_create(&g_core_thread, &attributes, core_main, 0);
    pthread_attr_destroy(&attributes);
    if (created != 0) {
        close(fd);
        join_threads();
        rh_emu_set_error("hakuX could not start the game.");
        return 0;
    }
    g_core_started = 1;
    pthread_mutex_lock(&g_start_lock);
    while (!g_boot_status) pthread_cond_wait(&g_start_ready, &g_start_lock);
    pthread_mutex_unlock(&g_start_lock);
    if (g_boot_status < 0) {
        const char* why = nc_hle_fatal(); join_threads();
        rh_emu_set_error(why && why[0] ? why : "hakuX could not start the game."); return 0;
    }
    return 1;
}

RH_EMU_API void rh_xbox_pause(void)
{
    if (g_boot_status != 1) return;
    nc_kernel_set_paused(&g_core.kernel, 1);
    nc_audio_set_paused(1);
}

RH_EMU_API void rh_xbox_resume(void)
{
    if (g_boot_status != 1) return;
    nc_kernel_set_paused(&g_core.kernel, 0);
    nc_audio_set_paused(0);
}

RH_EMU_API void rh_xbox_stop(void)
{
    join_threads();
    rh_hakux_surface(0);
    nc_audio_set_paused(1);
}

RH_EMU_API void rh_xbox_pad_set(unsigned short buttons, short lx, short ly, short rx, short ry, short lt, short rt)
{
    NcPadState s = {0};
    static const unsigned source[] = {11,12,13,14,6,4,7,8};
    for (unsigned i = 0; i < 8; ++i)
        if (buttons & (1u << source[i])) s.buttons |= 1u << i;
    for (unsigned i = 0; i < 4; ++i) s.analog[i] = (buttons & (1u << i)) ? 255 : 0;
    s.analog[4] = (buttons & (1u << 10)) ? 255 : 0;
    s.analog[5] = (buttons & (1u << 9)) ? 255 : 0;
    s.analog[6] = ((int)lt + 32768) * 255 / 65535;
    s.analog[7] = ((int)rt + 32768) * 255 / 65535;
    s.lx = lx; s.ly = ly == -32768 ? 32767 : -ly;
    s.rx = rx; s.ry = ry == -32768 ? 32767 : -ry;
    nc_pad_set(0, &s);
}
