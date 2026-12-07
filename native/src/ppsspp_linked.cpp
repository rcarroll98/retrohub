// PPSSPP is GPL-2.0-or-later. Linking it into a distributed RetroHub binary applies that license.

#include "retrohub_emu_internal.h"
extern "C" int rh_ppsspp_config_json(char*,int);
extern "C" void rh_ppsspp_config_defaults();
extern "C" void rh_ppsspp_config_profile(const char*);
extern "C" RH_EMU_API int rh_ppsspp_settings_json(char* output,int capacity) { return rh_ppsspp_config_json(output,capacity); }

#include "ppsspp_config.h"
#if defined(__ANDROID__)
#include <android/native_window.h>
#include <android/log.h>
#include <android/api-level.h>
#include <jni.h>
#include "Common/Thread/ThreadUtil.h"
#include "Common/GPU/Vulkan/VulkanGraphicsContext.h"
#include "Common/File/AndroidStorage.h"
#endif
#ifdef RH_PPSSPP_ANDROID_RUNTIME
static std::string rh_android_error;
#define rh_emu_set_error(text) (rh_android_error = (text))
#define rh_ppsspp_start rh_ppsspp_core_start
#define rh_ppsspp_pause rh_ppsspp_core_pause
#define rh_ppsspp_resume rh_ppsspp_core_resume
#define rh_ppsspp_stop rh_ppsspp_core_stop
#define rh_ppsspp_resize rh_ppsspp_core_resize
extern "C" RH_EMU_API const char* rh_ppsspp_core_error() { return rh_android_error.c_str(); }
extern JavaVM* gJvm;
static thread_local bool rh_jni_attached;
static void RhAttachJNI()
{
    JNIEnv* env = nullptr;
    if (gJvm && gJvm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) == JNI_EDETACHED)
        rh_jni_attached = gJvm->AttachCurrentThread(&env, nullptr) == JNI_OK;
}
static void RhDetachJNI()
{
    if (rh_jni_attached && gJvm) { gJvm->DetachCurrentThread(); rh_jni_attached = false; }
}
extern "C" RH_EMU_API int rh_ppsspp_set_jni_env(void* environment)
{
    if (!environment) return 0;
    if (static_cast<JNIEnv*>(environment)->GetJavaVM(&gJvm) != JNI_OK || !gJvm) return 0;
    RegisterAttachDetach(RhAttachJNI, RhDetachJNI);
    return 1;
}
#endif

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <future>
#include <memory>
#include <string>
#include <thread>
#include <vector>

#include "Common/Audio/AudioBackend.h"
#if defined(__APPLE__) || defined(_WIN32) || defined(__ANDROID__)
#include "rh_host_audio.h"
#endif
#include "Common/CPUDetect.h"
#include "Common/File/FileUtil.h"
#include "Common/File/Path.h"
#include "Common/File/VFS/DirectoryReader.h"
#include "Common/File/VFS/VFS.h"
#include "Common/GPU/GraphicsContext.h"
#include "Common/GPU/thin3d.h"
#if defined(__APPLE__)
#include "Common/GPU/Metal/MetalGraphicsContext.h"
#endif
#if defined(_WIN32)
#include "Windows/GPU/D3D11Context.h"
#endif
#include "Common/Log/LogManager.h"
#include "Common/Net/Resolve.h"
#include "Common/System/Display.h"
#include "Common/System/NativeApp.h"
#include "Common/System/System.h"
#include "Common/Thread/ThreadManager.h"
#include "Common/TimeUtil.h"
#include "Core/Config.h"
#include "Core/ConfigValues.h"
#include "Core/Core.h"
#include "Core/CoreParameter.h"
#include "Core/CoreTiming.h"
#include "Core/FrameTiming.h"
#include "Core/HLE/sceDisplay.h"
#include "Core/MemMap.h"
#include "Core/MIPS/MIPS.h"
#include "Common/Log.h"
#include "Core/HLE/HLE.h"
#include "Core/HLE/sceKernelThread.h"
#include "Core/Debugger/DebugInterface.h"
#include "Core/Instance.h"
#include "Core/SaveState.h"
#include "Core/System.h"
#include "Core/HLE/sceCtrl.h"
#include "Core/Util/PathUtil.h"
#include "GPU/GPU.h"
#include "GPU/GPUCommon.h"
#include "GPU/Common/FramebufferManagerCommon.h"

#if defined(__APPLE__)
#include <CoreFoundation/CoreFoundation.h>
#include <cmath>
#include <dlfcn.h>
#import <AppKit/AppKit.h>
#import <Metal/Metal.h>
#import <QuartzCore/QuartzCore.h>
#include <objc/runtime.h>
#endif

extern "C" void* rh_ps2_macos_view(void* surface);
extern "C" void rh_macos_run_sync(void (*fn)(void*), void* arg);
extern "C" void rh_ps2_log(const char* message);

static void PpssppLog(const char* message)
{
#if defined(__ANDROID__)
    __android_log_write(ANDROID_LOG_INFO, "RetroHub.PPSSPP", message);
#endif
    std::fprintf(stderr, "retrohub-ppsspp: %s\n", message);
    std::fflush(stderr);
#if defined(__APPLE__)
    rh_ps2_log(message);
#endif
}

#if defined(__APPLE__)
static void* g_ppsspp_log_view = nullptr;
static std::atomic<int> g_drawable_logs{0};
static std::atomic<int> g_drawable_misses{0};

// Subclass so the log is only PPSSPP's layer. Dolphin and ARMSX2 install their own CAMetalLayer.
@interface RHPresentLayer : CAMetalLayer
@end

@implementation RHPresentLayer
- (id<CAMetalDrawable>)nextDrawable
{
    id<CAMetalDrawable> drawable = [super nextDrawable];
    NSView* view = (__bridge NSView*)g_ppsspp_log_view;
    NSRect frame = view ? view.frame : NSZeroRect;
    char line[360];
    if (!drawable) {
        if (g_drawable_misses.fetch_add(1) < 6) {
            std::snprintf(line, sizeof line,
                "nextDrawable nil layer %.0fx%.0f view %.0f,%.0f %.0fx%.0f drawableSize %.0fx%.0f",
                self.bounds.size.width, self.bounds.size.height,
                frame.origin.x, frame.origin.y, frame.size.width, frame.size.height,
                self.drawableSize.width, self.drawableSize.height);
            PpssppLog(line);
        }
        return nil;
    }
    int n = g_drawable_logs.fetch_add(1);
    if (n < 3 || n == 30 || n == 90) {
        id<MTLTexture> tex = drawable.texture;
        std::snprintf(line, sizeof line,
            "present drawable %dx%d layer %.0fx%.0f view %.0f,%.0f %.0fx%.0f drawableSize %.0fx%.0f frame %d",
            (int)tex.width, (int)tex.height,
            self.bounds.size.width, self.bounds.size.height,
            frame.origin.x, frame.origin.y, frame.size.width, frame.size.height,
            self.drawableSize.width, self.drawableSize.height, n);
        PpssppLog(line);
    }
    return drawable;
}
@end
#endif

#if defined(__APPLE__) || defined(_WIN32) || defined(__ANDROID__)
// PPSSPP mixes 44100 Hz stereo on the emu thread. This ring is what the
// default-output queue reads. One producer, one consumer.
struct PspRing {
    static constexpr uint32_t kFrames = 8192;
    int16_t samples[kFrames * 2]{};
    std::atomic<uint32_t> read{0};
    std::atomic<uint32_t> write{0};

    void Clear()
    {
        read.store(0, std::memory_order_relaxed);
        write.store(0, std::memory_order_relaxed);
    }

    void Push(const int16_t* src, uint32_t frames)
    {
        const uint32_t w = write.load(std::memory_order_relaxed);
        const uint32_t r = read.load(std::memory_order_acquire);
        if (frames == 0 || frames >= kFrames || (w - r) + frames >= kFrames)
            return;
        const uint32_t pos = w & (kFrames - 1);
        uint32_t first = kFrames - pos;
        if (first > frames)
            first = frames;
        std::memcpy(samples + pos * 2, src, static_cast<size_t>(first) * 2 * sizeof(int16_t));
        if (first < frames)
            std::memcpy(samples, src + first * 2, static_cast<size_t>(frames - first) * 2 * sizeof(int16_t));
        write.store(w + frames, std::memory_order_release);
    }

    void Pop(int16_t* dst, uint32_t frames)
    {
        uint32_t w = write.load(std::memory_order_acquire);
        uint32_t r = read.load(std::memory_order_relaxed);
        uint32_t used = w - r;
        if (used > 4096) {
            r = w - 1024;
            used = 1024;
        }
        const uint32_t take = used < frames ? used : frames;
        const uint32_t pos = r & (kFrames - 1);
        uint32_t first = kFrames - pos;
        if (first > take)
            first = take;
        if (first)
            std::memcpy(dst, samples + pos * 2, static_cast<size_t>(first) * 2 * sizeof(int16_t));
        if (first < take)
            std::memcpy(dst + first * 2, samples, static_cast<size_t>(take - first) * 2 * sizeof(int16_t));
        if (take < frames)
            std::memset(dst + take * 2, 0, static_cast<size_t>(frames - take) * 2 * sizeof(int16_t));
        read.store(r + take, std::memory_order_release);
    }
};

static PspRing g_psp_ring;

static void PspFill(void*, int16_t* dst, unsigned frames)
{
    g_psp_ring.Pop(dst, frames);
}

static void PspAudioStart()
{
    g_psp_ring.Clear();
    if (!RhHostAudioStart(44100.0, PspFill, nullptr, "ppsspp")) {
#if defined(__APPLE__)
        PpssppLog("CoreAudio default output failed");
#else
        PpssppLog("WASAPI default output failed");
#endif
    }
}

static void PspPush(const int32_t* audio, int numSamples, float volume)
{
    if (!audio || numSamples <= 0 || !(volume > 0.f))
        return;
    const bool unity = volume >= 0.999f;
    const int32_t* src = audio;
    int left = numSamples;
    while (left > 0) {
        const int count = left > 256 ? 256 : left;
        int16_t chunk[256 * 2];
        for (int i = 0; i < count * 2; i++) {
            float sample = static_cast<float>(src[i]);
            if (!unity)
                sample *= volume;
            if (sample > 32767.f)
                sample = 32767.f;
            else if (sample < -32768.f)
                sample = -32768.f;
            chunk[i] = static_cast<int16_t>(sample);
        }
        g_psp_ring.Push(chunk, static_cast<uint32_t>(count));
        src += count * 2;
        left -= count;
    }
}
#endif

namespace {

std::mutex g_life;
std::mutex g_boot_mu;
std::condition_variable g_boot_cv;
std::thread g_thread;
std::atomic<int> g_boot{0};
std::atomic<bool> g_stop{false};
std::atomic<bool> g_paused{false};
std::atomic<bool> g_resize{false};
#if defined(__ANDROID__)
// Focus callbacks must never wait for the GPU. The render thread observes this
// separately from user pause, so returning from Android panels preserves it.
std::atomic<bool> g_host_active{true};
#endif
std::atomic<int> g_resolution_request{0};
std::atomic<int> g_resolution_current{1};
struct StateJob {
    std::string path;
    bool load;
    std::promise<std::pair<bool, std::string>> done;
    std::atomic<bool> finished{false};
    void Complete(bool ok, std::string why)
    {
        if (!finished.exchange(true))
            done.set_value({ok, std::move(why)});
    }
};
std::mutex g_state_mu;
std::shared_ptr<StateJob> g_state_job;
std::shared_ptr<StateJob> g_state_active;

static void ProcessStateJob()
{
    std::shared_ptr<StateJob> job;
    {
        std::lock_guard<std::mutex> lock(g_state_mu);
        job.swap(g_state_job);
        if (job)
            g_state_active = job;
    }
    if (!job)
        return;
    auto completed = [job](SaveState::Status status, std::string_view message, std::string_view) {
        job->Complete(status != SaveState::Status::FAILURE, std::string(message));
    };
    const bool queued = job->load ? SaveState::Load(Path(job->path), -1, completed)
                                  : SaveState::Save(Path(job->path), -1, completed);
    if (!queued)
        job->Complete(false, "PPSSPP could not queue the state operation.");
}
std::string g_error;
std::string g_game;
std::string g_save;
void* g_view = nullptr;
void* g_layer = nullptr;
int g_width = 480;
int g_height = 272;
GraphicsContext* g_gfx = nullptr;
bool g_host_ready = false;
bool g_frame_open = false;

// The play view is not an SDL window, and this embed never runs SDLMain, so
// SDL gamepad events are never delivered. The game reads sceCtrl. GameController
// on the Mac side already has the DualSense; these fields are that sample.
// The Xbox virtual pad is a different device and is not written from here.
std::atomic<uint32_t> g_pad_buttons{0};
std::atomic<float> g_pad_lx{0};
std::atomic<float> g_pad_ly{0};
std::atomic<float> g_pad_rx{0};
std::atomic<float> g_pad_ry{0};
std::atomic<int> g_pad_live{0};
std::atomic<int> g_pad_logged{0};

void ResetHostPad()
{
    g_pad_buttons.store(0, std::memory_order_relaxed);
    g_pad_lx.store(0.f, std::memory_order_relaxed);
    g_pad_ly.store(0.f, std::memory_order_relaxed);
    g_pad_rx.store(0.f, std::memory_order_relaxed);
    g_pad_ry.store(0.f, std::memory_order_relaxed);
    g_pad_live.store(0, std::memory_order_relaxed);
    g_pad_logged.store(0, std::memory_order_relaxed);
}

void SetHostPad(uint32_t buttons, float lx, float ly, float rx, float ry)
{
    g_pad_buttons.store(buttons, std::memory_order_relaxed);
    g_pad_lx.store(lx, std::memory_order_relaxed);
    g_pad_ly.store(ly, std::memory_order_relaxed);
    g_pad_rx.store(rx, std::memory_order_relaxed);
    g_pad_ry.store(ry, std::memory_order_relaxed);
    g_pad_live.store(1, std::memory_order_release);
}

void ApplyHostPad()
{
    if (!g_pad_live.load(std::memory_order_acquire) || !PSP_IsInited())
        return;
    const uint32_t mask = CTRL_CROSS | CTRL_CIRCLE | CTRL_SQUARE | CTRL_TRIANGLE
        | CTRL_UP | CTRL_DOWN | CTRL_LEFT | CTRL_RIGHT
        | CTRL_START | CTRL_SELECT | CTRL_LTRIGGER | CTRL_RTRIGGER;
    const uint32_t buttons = g_pad_buttons.load(std::memory_order_relaxed) & mask;
    __CtrlUpdateButtons(buttons, mask & ~buttons);
    __CtrlSetAnalogXY(CTRL_STICK_LEFT, g_pad_lx.load(std::memory_order_relaxed), g_pad_ly.load(std::memory_order_relaxed));
    __CtrlSetAnalogXY(CTRL_STICK_RIGHT, g_pad_rx.load(std::memory_order_relaxed), g_pad_ry.load(std::memory_order_relaxed));
    if (g_pad_logged.exchange(1, std::memory_order_relaxed) == 0) {
#if defined(__APPLE__)
        PpssppLog("controller state copied into the psp pad");
#else
        std::fprintf(stderr, "retrohub-ppsspp: controller state copied into the psp pad\n");
#endif
    }
}

struct HostPrep {
    void* surface;
    void* view;
    void* layer;
    int width;
    int height;
    const char* error;
};

void Fail(std::string* error, const std::string& message)
{
    if (error && error->empty())
        *error = message;
}

void PublishBoot(int code)
{
    {
        std::lock_guard<std::mutex> lock(g_boot_mu);
        g_boot.store(code);
    }
    g_boot_cv.notify_all();
}

#if defined(__APPLE__)
// The layer lives in the superview. view.bounds is origin (0, 0), so using it
// as the layer frame parks the picture at the window origin and leaves the
// play slot black. The host view uses the same superview frame.
void ApplyLayerGeometry(NSView* view, CAMetalLayer* layer, int* width, int* height)
{
    CGFloat scale = view.window ? view.window.backingScaleFactor : 1;
    if (scale < 1)
        scale = 1;
    layer.contentsScale = scale;
    NSRect frame = view.frame;
    NSRect bounds = view.bounds;
    if (frame.size.width >= 2 && frame.size.height >= 2)
        layer.frame = frame;
    int w = (int)llround(bounds.size.width * scale);
    int h = (int)llround(bounds.size.height * scale);
    if (w < 2)
        w = width && *width >= 2 ? *width : 480;
    if (h < 2)
        h = height && *height >= 2 ? *height : 272;
    layer.drawableSize = CGSizeMake(w, h);
    if (width)
        *width = w;
    if (height)
        *height = h;
}

void PrepareHost(void* raw)
{
    auto* prep = static_cast<HostPrep*>(raw);
    prep->view = nullptr;
    prep->layer = nullptr;
    prep->error = nullptr;
    NSView* view = (__bridge NSView*)rh_ps2_macos_view(prep->surface);
    if (!view || ![view isKindOfClass:[NSView class]]) {
        prep->error = "PPSSPP could not use the play view.";
        return;
    }
    // The hosted surface is the NSView from rh_ps2_macos_view. wantsLayer is
    // that NSView. A Catalyst UIView is never sent setWantsLayer.
    // Size the layer before the view adopts it. Assigning a bare CAMetalLayer
    // leaves a zero frame until the next commit, and nextDrawable on the
    // render thread then waits forever for a drawable the window never scans out.
    RHPresentLayer* layer = [RHPresentLayer layer];
    layer.opaque = YES;
    layer.framebufferOnly = NO;
    layer.pixelFormat = MTLPixelFormatBGRA8Unorm;
    if (@available(macOS 10.15, *))
        layer.allowsNextDrawableTimeout = YES;
    id<MTLDevice> device = MTLCreateSystemDefaultDevice();
    layer.device = device;
    [(id)device release];
    int width = 0;
    int height = 0;
    ApplyLayerGeometry(view, layer, &width, &height);
    view.wantsLayer = YES;
    view.layer = layer;
    if (NSView* parent = view.superview) {
        if (parent.subviews.lastObject != view)
            [parent addSubview:view positioned:NSWindowAbove relativeTo:nil];
    }
    [CATransaction flush];
    prep->view = (__bridge void*)view;
    prep->layer = (__bridge void*)layer;
    prep->width = width;
    prep->height = height;
    g_ppsspp_log_view = prep->view;
    NSRect frame = view.frame;
    int subviews = 0;
    int index = -1;
    const char* top = "nil";
    if (NSView* parent = view.superview) {
        subviews = (int)parent.subviews.count;
        index = (int)[parent.subviews indexOfObject:view];
        if (parent.subviews.lastObject)
            top = object_getClassName(parent.subviews.lastObject);
    }
    char line[420];
    std::snprintf(line, sizeof line,
        "host view %.0f,%.0f %.0fx%.0f layer %.0f,%.0f %.0fx%.0f drawableSize %.0fx%.0f px %dx%d subviews %d index %d top %s",
        frame.origin.x, frame.origin.y, frame.size.width, frame.size.height,
        layer.frame.origin.x, layer.frame.origin.y, layer.frame.size.width, layer.frame.size.height,
        layer.drawableSize.width, layer.drawableSize.height, width, height,
        subviews, index, top);
    PpssppLog(line);
}

void ReadHostSize(void* raw)
{
    auto* prep = static_cast<HostPrep*>(raw);
    NSView* view = (__bridge NSView*)g_view;
    CAMetalLayer* layer = (__bridge CAMetalLayer*)g_layer;
    if (!view || !layer)
        return;
    int width = g_width;
    int height = g_height;
    ApplyLayerGeometry(view, layer, &width, &height);
    prep->width = width;
    prep->height = height;
}
#endif

void WaitForBoot()
{
#if defined(__APPLE__)
    if ([NSThread isMainThread]) {
        while (g_boot.load() == 0)
            CFRunLoopRunInMode(kCFRunLoopDefaultMode, 0.02, true);
        return;
    }
#endif
    std::unique_lock<std::mutex> lock(g_boot_mu);
    g_boot_cv.wait(lock, [] { return g_boot.load() != 0; });
}

void EndDraw(Draw::DrawContext* draw)
{
    if (!draw)
        return;
    draw->EndFrame();
    // __DisplayFlip defers the 1x wait until the command buffer is submitted.
    // Skipping this presents every frame as soon as it is decoded.
    // FIFO turns on displaySync. On this hosted layer that wait never finishes,
    // so the drawable pool fills and the next present blocks with a black view.
    g_frameTiming.PostSubmit();
    draw->Present(Draw::PresentMode::IMMEDIATE);
}

static const char* HleStubName(uint32_t addr)
{
    if (!Memory::IsValidAddress(addr) || !Memory::IsValidAddress(addr + 4))
        return "";
    uint32_t w0 = Memory::ReadUnchecked_U32(addr);
    uint32_t w1 = Memory::ReadUnchecked_U32(addr + 4);
    if (w0 != 0x03e00008 || (w1 & 0x3f) != 0x0c)
        return "";
    return GetHLEFuncName((int)((w1 >> 18) & 0x3fff), (int)((w1 >> 6) & 0xfff));
}

static void LogFnCalls(uint32_t addr, int depth)
{
    char line[480];
    int pos = std::snprintf(line, sizeof line, "fn %08x", addr);
    int calls = 0;
    uint32_t kids[8];
    int nkids = 0;
    for (int i = 0; i < 96 && pos < (int)sizeof line - 48; ++i) {
        uint32_t at = addr + (uint32_t)i * 4;
        if (!Memory::IsValidAddress(at))
            break;
        uint32_t w = Memory::ReadUnchecked_U32(at);
        uint32_t op = w >> 26;
        if (op == 2 || op == 3) {
            uint32_t tgt = (at & 0xF0000000) | ((w & 0x03ffffff) << 2);
            const char* name = HleStubName(tgt);
            if (name && name[0] && std::strcmp(name, "[unknown]") != 0)
                pos += std::snprintf(line + pos, sizeof line - (size_t)pos, " %s", name);
            else if (nkids < 8) {
                kids[nkids++] = tgt;
                pos += std::snprintf(line + pos, sizeof line - (size_t)pos, " j%08x", tgt);
            }
            calls++;
        } else if ((w & 0xfc00003f) == 0x0000000c) {
            const char* name = GetHLEFuncName((int)((w >> 18) & 0x3fff), (int)((w >> 6) & 0xfff));
            pos += std::snprintf(line + pos, sizeof line - (size_t)pos, " sys:%s", name ? name : "?");
            calls++;
        }
        if (w == 0x03e00008 && i > 4)
            break;
    }
    if (calls == 0) {
        pos += std::snprintf(line + pos, sizeof line - (size_t)pos, " words");
        for (int i = 0; i < 8 && pos < (int)sizeof line - 12; ++i) {
            uint32_t at = addr + (uint32_t)i * 4;
            uint32_t w = Memory::IsValidAddress(at) ? Memory::ReadUnchecked_U32(at) : 0;
            pos += std::snprintf(line + pos, sizeof line - (size_t)pos, " %08x", w);
        }
    }
    PpssppLog(line);
    if (depth > 0) {
        for (int i = 0; i < nkids; ++i)
            LogFnCalls(kids[i], depth - 1);
    }
}

// The game renders into an offscreen framebuffer. Presenting without copying
// that framebuffer onto the swapchain leaves the hosted layer black.
void PresentHostFrame()
{
    Draw::DrawContext* draw = g_gfx ? g_gfx->GetDrawContext() : nullptr;
    const DisplayLayoutConfig& layout = g_Config.GetDisplayLayoutConfig(DeviceOrientation::Landscape);
    if (gpu) {
        gpu->EndHostFrame();
        if (draw)
            gpu->PrepareCopyDisplayToOutput(layout);
    }
    if (draw) {
        Draw::RenderPassInfo pass{};
        pass.color = Draw::RPAction::CLEAR;
        pass.depth = Draw::RPAction::CLEAR;
        pass.stencil = Draw::RPAction::CLEAR;
        pass.clearDepth = 1.f;
        draw->BindFramebufferAsRenderTarget(draw->GetPrimarySwapchain(), pass, "BackBuffer");
        if (gpu)
            gpu->CopyDisplayToOutput(layout);
#if defined(__APPLE__)
        static int presented = 0;
        int n = presented++;
        if (n == 15 || n == 45 || n == 120 || n == 300 || n == 600) {
            int bw = 0;
            int bh = 0;
            draw->GetFramebufferDimensions(draw->GetPrimarySwapchain(), &bw, &bh);
            uint32_t fb = 0;
            int vfbs = 0;
            if (gpu && gpu->GetFramebufferManagerCommon()) {
                auto* frames = gpu->GetFramebufferManagerCommon();
                fb = frames->DisplayFramebufAddr();
                vfbs = (int)frames->NumVFBs();
            }
            int nonzero = 0;
            bool read = false;
            if (bw > 2 && bh > 2 && bw < 8192 && bh < 8192) {
                std::vector<uint32_t> pixels((size_t)bw * (size_t)bh);
                // pixelStride is in pixels. CopyFramebufferToMemory adds it to a uint32 cursor.
                read = draw->CopyFramebufferToMemory(
                    draw->GetPrimarySwapchain(), Draw::Aspect::COLOR_BIT,
                    0, 0, bw, bh, Draw::DataFormat::R8G8B8A8_UNORM,
                    pixels.data(), bw, Draw::ReadbackMode::BLOCK, "probe");
                if (read) {
                    for (uint32_t pixel : pixels) {
                        if ((pixel & 0x00ffffff) != 0)
                            nonzero++;
                    }
                }
            }
            char line[480];
            if (n == 15) {
                std::string active = PSP_CoreParameter().compat.GetActiveFlagsString();
                for (char& ch : active) {
                    if (ch == '\n')
                        ch = '|';
                }
                if (active.size() > 300)
                    active.resize(300);
                std::snprintf(line, sizeof line, "compat psmf %d force %d %s",
                    PSP_CoreParameter().compat.flags().ForceHLEPsmf ? 1 : 0,
                    g_Config.iForceEnableHLE, active.c_str());
                PpssppLog(line);
            }
            int ram = 0;
            int ram_first = -1;
            int stride = 0;
            int fmt = -1;
            int enq = gpuStats.perFrame.numEnqueue;
            if (fb && gpu && gpu->GetFramebufferManagerCommon()) {
                auto* frames = gpu->GetFramebufferManagerCommon();
                stride = (int)frames->DisplayFramebufStride();
                fmt = (int)frames->DisplayFramebufFormat();
                int bpp = fmt == 3 ? 4 : 2;
                int ram_n = stride > 0 ? ((272 - 1) * stride + 480) * bpp : 0;
                if (ram_n > 0 && ram_n < 8 * 1024 * 1024 && Memory::IsValidAddress(fb)) {
                    const uint8_t* bytes = Memory::GetPointerUnchecked(fb);
                    for (int i = 0; i < ram_n; ++i) {
                        if (bytes[i]) {
                            if (ram_first < 0)
                                ram_first = i;
                            ram++;
                        }
                    }
                }
            }
            uint32_t main_pc = 0;
            for (const DebugThreadInfo& info : GetThreadsInfo()) {
                if (std::strcmp(info.name, "user_main") == 0)
                    main_pc = info.curPC;
                if (n == 45 || (n == 300 && std::strstr(info.name, "video") != nullptr)) {
                    std::snprintf(line, sizeof line,
                        "thread %d %s status %d wait %d id %d pc %08x entry %08x current %d",
                        info.priority, info.name, (int)info.status, (int)info.waitType,
                        (int)info.waitID, info.curPC, info.entrypoint, info.isCurrent ? 1 : 0);
                    PpssppLog(line);
                }
            }
            if (n == 45) {
                LogFnCalls(0x088045bc, 1);
                LogFnCalls(0x0881ed48, 1);
            }
            if (n == 45 && main_pc) {
                uint32_t base = main_pc - 34 * 4;
                for (int row = 0; row < 2; ++row) {
                    char hex[20 * 9 + 8];
                    int pos = 0;
                    uint32_t row_base = base + (uint32_t)row * 18 * 4;
                    for (int i = 0; i < 18; ++i) {
                        uint32_t addr = row_base + (uint32_t)i * 4;
                        uint32_t word = Memory::IsValidAddress(addr) ? Memory::ReadUnchecked_U32(addr) : 0;
                        pos += std::snprintf(hex + pos, sizeof hex - (size_t)pos, "%08x ", word);
                    }
                    std::snprintf(line, sizeof line, "main loop %08x %s", row_base, hex);
                    PpssppLog(line);
                }
            }
            if (n == 45) {
                std::string events = CoreTiming::GetScheduledEventsSummary();
                if (events.size() > 700)
                    events.resize(700);
                for (char& ch : events) {
                    if (ch == '\n')
                        ch = '|';
                }
                PpssppLog(events.c_str());
            }
            int vram_nz = 0;
            int vram_at = -1;
            if ((n == 45 || n == 300) && Memory::IsValidAddress(0x04000000)) {
                const uint8_t* vram = Memory::GetPointerUnchecked(0x04000000);
                for (int i = 0; i < 0x200000; ++i) {
                    if (vram[i]) {
                        if (vram_at < 0)
                            vram_at = i;
                        vram_nz++;
                        if (vram_nz > 64)
                            break;
                    }
                }
                std::snprintf(line, sizeof line, "vram nonzero %d at %d", vram_nz, vram_at);
                PpssppLog(line);
            }
            uint32_t s1 = 0;
            if (n == 45 || n == 300) {
                for (const DebugThreadInfo& info : GetThreadsInfo()) {
                    if (std::strcmp(info.name, "user_main") != 0)
                        continue;
                    if (DebugInterface* debug = KernelDebugThread(info.id))
                        s1 = debug->GetGPR32Value(17);
                }
            }
            uint32_t ctr_addr = s1 ? s1 + (uint32_t)(int16_t)0x8418 : 0x088d8418;
            uint32_t ctr = Memory::IsValidAddress(ctr_addr) ? Memory::ReadUnchecked_U32(ctr_addr) : 0;
            std::snprintf(line, sizeof line,
                "frame %d back %dx%d read %d nonzero %d flips %d draws %d enq %d fb %08x stride %d fmt %d vfbs %d ram %d first %d main %08x ctr %08x s1 %08x",
                n, bw, bh, read ? 1 : 0, nonzero,
                gpuStats.totals.numFlips, gpuStats.perFrame.numDrawCalls, enq,
                fb, stride, fmt, vfbs, ram, ram_first, main_pc, ctr, s1);
            PpssppLog(line);
        }
#endif
    }
    EndDraw(draw);
    if (draw)
        draw->BeginFrame(Draw::DebugFlags::NONE);
    if (gpu)
        gpu->BeginHostFrame(layout);
    g_frame_open = draw || gpu;
#if defined(__APPLE__)
    {
        static int pace_n = 0;
        static double pace_t = 0;
        const int n = pace_n++;
        // Frames 15, 45, 120, 300, and 600 read the backbuffer back.
        if (n == 48 || n == 360)
            pace_t = time_now_d();
        else if ((n == 108 || n == 420) && pace_t > 0) {
            const double dt = time_now_d() - pace_t;
            char line[180];
            std::snprintf(line, sizeof line,
                "pace frames 60 in %.3fs avg %.2f ms fast %d limit %d",
                dt, dt * 1000.0 / 60.0,
                PSP_CoreParameter().fastForward ? 1 : 0,
                __DisplayGetFrameTimingLimit());
            PpssppLog(line);
            pace_t = 0;
        }
    }
#endif
}

void ApplyResize()
{
#if defined(__APPLE__)
    HostPrep prep{};
    prep.width = g_width;
    prep.height = g_height;
    rh_macos_run_sync(ReadHostSize, &prep);
    g_width = prep.width;
    g_height = prep.height;
#elif defined(_WIN32)
    if (g_view) {
        RECT rc{};
        if (GetClientRect(static_cast<HWND>(g_view), &rc)) {
            if (rc.right - rc.left >= 2)
                g_width = rc.right - rc.left;
            if (rc.bottom - rc.top >= 2)
                g_height = rc.bottom - rc.top;
        }
    }
#elif defined(__ANDROID__)
    if (g_view) {
        g_width = ANativeWindow_getWidth(static_cast<ANativeWindow*>(g_view));
        g_height = ANativeWindow_getHeight(static_cast<ANativeWindow*>(g_view));
    }
#endif
    g_display.Recalculate(g_width, g_height, 1.f, 1.f, 1.f);
    if (PSP_IsInited()) {
        PSP_CoreParameter().pixelWidth = g_width;
        PSP_CoreParameter().pixelHeight = g_height;
    }
    if (g_gfx)
        g_gfx->Resize();
#if defined(__ANDROID__)
    if (gpu) gpu->NotifyDisplayResized();
#endif
}

// Directory records only. A hit inside a file would be a different module.
static bool IsoDirectoryHasMpegPrx(const std::string& path)
{
    FILE* file = std::fopen(path.c_str(), "rb");
    if (!file)
        return false;
    struct Closer {
        FILE* f;
        ~Closer() { if (f) std::fclose(f); }
    } closer{file};
    auto load = [&](uint64_t off, unsigned char* dst, size_t n) -> bool {
        if (fseeko(file, (off_t)off, SEEK_SET) != 0)
            return false;
        return std::fread(dst, 1, n, file) == n;
    };
    auto u32le = [](const unsigned char* p) -> uint32_t {
        return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
    };
    unsigned char sec[2048];
    if (!load(16ull * 2048ull, sec, sizeof sec) || std::memcmp(sec + 1, "CD001", 5) != 0)
        return false;
    struct Dir { uint32_t lba; uint32_t size; };
    std::vector<Dir> dirs;
    dirs.push_back(Dir{u32le(sec + 158), u32le(sec + 166)});
    for (size_t i = 0; i < dirs.size() && i < 200; ++i) {
        uint32_t size = dirs[i].size;
        if (size < 34 || size > 4u * 1024u * 1024u)
            continue;
        std::vector<unsigned char> data(size);
        if (!load((uint64_t)dirs[i].lba * 2048ull, data.data(), data.size()))
            continue;
        size_t pos = 0;
        int records = 0;
        while (pos + 33 < data.size() && records < 4000) {
            unsigned len = data[pos];
            if (len == 0) {
                pos = (pos + 2047u) & ~2047u;
                continue;
            }
            if (pos + len > data.size() || len < 34)
                break;
            unsigned name_len = data[pos + 32];
            if (name_len >= 1 && pos + 33 + name_len <= data.size()) {
                const unsigned char* name = data.data() + pos + 33;
                bool dot = name_len == 1 && (name[0] == 0 || name[0] == 1);
                bool is_dir = (data[pos + 25] & 0x02) != 0;
                if (!dot && name_len >= 8) {
                    char leaf[16];
                    unsigned n = name_len < 15 ? name_len : 15;
                    for (unsigned c = 0; c < n; ++c) {
                        char ch = (char)name[c];
                        if (ch == ';') {
                            n = c;
                            break;
                        }
                        if (ch >= 'A' && ch <= 'Z')
                            ch = (char)(ch - 'A' + 'a');
                        leaf[c] = ch;
                    }
                    leaf[n] = 0;
                    if (std::strcmp(leaf, "mpeg.prx") == 0)
                        return true;
                }
                if (is_dir && !dot && dirs.size() < 200)
                    dirs.push_back(Dir{u32le(data.data() + pos + 2), u32le(data.data() + pos + 10)});
            }
            pos += len;
            records++;
        }
    }
    return false;
}

#ifndef RH_PPSSPP_ROOT
#define RH_PPSSPP_ROOT ""
#endif

#if defined(__APPLE__) || defined(_WIN32)
static void RhAssetsAnchor() {}
#endif

// Beside the loaded dylib: Contents/MonoBundle/assets. Never /usr/local/share/ppsspp/assets.
static std::string BundledAssetsDir()
{
#if defined(_WIN32)
    HMODULE module = nullptr;
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&RhAssetsAnchor), &module)) {
        wchar_t file[32768];
        const DWORD length = GetModuleFileNameW(module, file, 32768);
        if (length && length < 32768) {
            std::wstring directory(file, length);
            const auto slash = directory.find_last_of(L"/\\");
            if (slash != std::wstring::npos) {
                Path assets(directory.substr(0, slash) + L"/psp-assets");
                if (File::Exists(assets / "ppge_atlas.zim")) return assets.ToString();
            }
        }
    }
#endif
#if defined(__ANDROID__)
    if (const char* assets = getenv("RH_PPSSPP_RESOURCES")) return assets;
#endif
#if defined(__APPLE__)
    Dl_info info{};
    if (dladdr(reinterpret_cast<void*>(&RhAssetsAnchor), &info) && info.dli_fname && info.dli_fname[0]) {
        std::string file(info.dli_fname);
        const auto slash = file.find_last_of('/');
        if (slash != std::string::npos && slash > 0) {
            const std::string assets = file.substr(0, slash) + "/assets";
            if (File::Exists(Path(assets) / "ppge_atlas.zim"))
                return assets;
        }
    }
#endif
    return std::string(RH_PPSSPP_ROOT) + "/assets";
}

bool Boot(std::string* error)
{
#if defined(__ANDROID__)
    g_extFilesDir = g_save;
    g_externalDir = g_save;
#endif
    static bool once = false;
    if (!once) {
        TimeInit();
        net::Init();
        g_Config.Init();
        once = true;
    }
    g_Config.RestoreDefaults(RestoreSettingsBits::SETTINGS | RestoreSettingsBits::CONTROLS | RestoreSettingsBits::RECENT, false);
    g_Config.bEnableLogging = true;
    g_logManager.Init(&g_Config.bEnableLogging, true);
    g_logManager.SetOutputsEnabled(LogOutput::Stdio);
    g_logManager.SetAllLogLevels(LogLevel::LERROR);
    g_logManager.SetLogLevel(Log::Boot, LogLevel::LINFO);
    g_logManager.SetLogLevel(Log::Loader, LogLevel::LINFO);
    g_logManager.SetLogLevel(Log::HLE, LogLevel::LWARNING);
    g_logManager.SetLogLevel(Log::ME, LogLevel::LDEBUG);
    g_logManager.SetLogLevel(Log::Mpeg, LogLevel::LINFO);
    g_logManager.SetLogLevel(Log::sceAudio, LogLevel::LINFO);
    g_logManager.SetLogLevel(Log::sceModule, LogLevel::LINFO);
    g_logManager.SetLogLevel(Log::sceGe, LogLevel::LWARNING);
    g_logManager.SetLogLevel(Log::sceIo, LogLevel::LWARNING);
    g_logManager.SetLogLevel(Log::FileSystem, LogLevel::LWARNING);
    if (!g_host_ready) {
        int cores = cpu_info.num_cores > 0 ? cpu_info.num_cores : 1;
        int logical = cpu_info.logical_cpu_count > 0 ? cpu_info.logical_cpu_count : cores;
        g_threadManager.Init(cores, logical);
        g_host_ready = true;
    }

    rh_ppsspp_config_defaults();
    // Hosted defaults; supported per-device/game options are applied below.
    g_Config.bEnableSound = true;
    g_Config.iGameVolume = 100;
#if !defined(__ANDROID__)
    // The hosted CAMetalLayer needs single-threaded presentation. Android
    // Vulkan can use PPSSPP's default render thread and two frames in flight.
    g_Config.bRenderMultiThreading = false;
    g_Config.iInflightFrames = 1;
#endif
    g_Config.bMemStickInserted = true;
    g_Config.bSoftwareRendering = false;
#if defined(__APPLE__)
    g_Config.iGPUBackend = (int)GPUBackend::METAL;
#elif defined(_WIN32)
    g_Config.iGPUBackend = (int)GPUBackend::DIRECT3D11;
#elif defined(__ANDROID__)
    g_Config.iGPUBackend = (int)GPUBackend::VULKAN;
#else
    g_Config.iGPUBackend = (int)GPUBackend::OPENGL;
#endif
    g_Config.iPSPModel = PSP_MODEL_SLIM;
    g_Config.iFirmwareVersion = PSP_DEFAULT_FIRMWARE;
    g_Config.bFastMemory = true;
    g_Config.bFuncReplacements = true;
    g_Config.bAutoUpgradeFirmware = false;
    g_Config.iInternalResolution = 1;
    rh_ppsspp_config_profile(g_save.c_str());
    g_resolution_current.store(std::max(1,g_Config.iInternalResolution));
    PPSSPP_ID = 1;

    g_Config.memStickDirectory = Path(g_save);
#if defined(__ANDROID__)
    g_Config.internalDataDirectory = Path(g_save);
    const char* cache = getenv("RH_PPSSPP_CACHE");
    g_Config.appCacheDirectory = cache ? Path(cache) : Path(g_save) / "cache";
    File::CreateFullPath(g_Config.appCacheDirectory);
#endif
    File::CreateFullPath(g_Config.memStickDirectory);
    if (!CreateSysDirectories()) {
        Fail(error, "PPSSPP could not use the save directory.");
        return false;
    }
    g_Config.nandRootDirectory = GetSysDirectory(DIRECTORY_NAND);
    // sceMpeg stays HLE when neither flash0 nor the disc has mpeg.prx. The
    // disc's own psmf player then never leaves "not yet playing", so a splash
    // that is only a movie stays black. HLE scePsmf writes the frame itself.
    // Leave a disc that ships mpeg.prx on the real player: HLE psmf cannot
    // talk to that module.
    if (!File::Exists(g_Config.nandRootDirectory / "flash0" / "kd" / "mpeg.prx")
        && !IsoDirectoryHasMpegPrx(g_game)) {
        g_Config.iForceEnableHLE |= (int)(DisableHLEFlags::scePsmf | DisableHLEFlags::scePsmfPlayer);
    }

    // The core is compiled with ASSETS_DIR=/usr/local/share/ppsspp/assets/, and that
    // directory is not where this app runs. The sandbox also cannot read the source
    // tree. Register the copy beside the dylib (Contents/MonoBundle/assets).
    const std::string assets = BundledAssetsDir();
    g_VFS.Clear();
    g_VFS.Register("", new DirectoryReader(Path(assets)));
#if defined(__APPLE__)
    PpssppLog(("assets " + assets).c_str());
#elif defined(_WIN32)
    std::fprintf(stderr, "retrohub-ppsspp: assets %s\n", assets.c_str());
    std::fflush(stderr);
#endif

    g_display.Recalculate(g_width, g_height, 1.f, 1.f, 1.f);

#if defined(__APPLE__)
    if (!g_layer) {
        Fail(error, "PPSSPP could not use the play view.");
        return false;
    }
    {
        auto* gfx = new MetalGraphicsContext();
        std::string device;
        std::string gfx_error;
        if (!gfx->InitAPI(nullptr, &device, &gfx_error)) {
            delete gfx;
            Fail(error, gfx_error.empty() ? "PPSSPP could not start the game." : gfx_error);
            return false;
        }
        if (!gfx->InitSurface(WINDOWSYSTEM_METAL_EXT, g_layer, g_view, &gfx_error)) {
            gfx->ShutdownAPI();
            delete gfx;
            Fail(error, gfx_error.empty() ? "PPSSPP could not use the play view." : gfx_error);
            return false;
        }
        g_gfx = gfx;
    }
#elif defined(_WIN32)
    if (!g_view) {
        Fail(error, "PPSSPP could not use the play view.");
        return false;
    }
    {
        auto* gfx = new D3D11Context();
        std::string device;
        std::string gfx_error;
        if (!gfx->InitAPI(g_view, &device, &gfx_error)) {
            delete gfx;
            Fail(error, gfx_error.empty() ? "PPSSPP could not start Direct3D 11." : gfx_error);
            return false;
        }
        if (!gfx->InitSurface(WINDOWSYSTEM_WIN32, GetModuleHandleW(nullptr), g_view, &gfx_error)) {
            gfx->ShutdownAPI();
            delete gfx;
            Fail(error, gfx_error.empty() ? "PPSSPP could not use the play view." : gfx_error);
            return false;
        }
        g_gfx = gfx;
    }
#elif defined(__ANDROID__)
    {
        auto* gfx = new VulkanGraphicsContext(); std::string device, why;
        if (!gfx->InitAPI(g_view, &device, &why)) {
            delete gfx;
            Fail(error, why.empty() ? "PPSSPP could not initialize Android Vulkan." : why); return false;
        }
        if (!gfx->InitSurface(WINDOWSYSTEM_ANDROID, g_view, nullptr, &why)) {
            gfx->ShutdownAPI(); delete gfx;
            Fail(error, why.empty() ? "PPSSPP could not initialize Android Vulkan." : why); return false;
        }
        g_gfx = gfx;
    }
#else
    Fail(error, "PPSSPP could not use the play view.");
    return false;
#endif
    Core_SetGraphicsContext(g_gfx);

    CoreParameter param{};
    param.cpuCore = CPUCore::JIT;
    param.bUseVertexDecoderJit = true;
#if defined(__APPLE__)
    param.gpuCore = GPUCORE_METAL;
#elif defined(_WIN32)
    param.gpuCore = GPUCORE_DIRECTX11;
#elif defined(__ANDROID__)
    param.gpuCore = GPUCORE_VULKAN;
#else
    param.gpuCore = GPUCORE_GLES;
#endif
    param.graphicsContext = g_gfx;
    param.enableSound = true;
    param.fileToStart = Path(g_game);
    param.headLess = true;
    param.loadGameConfigs = false;
    param.updateRecent = false;
    param.renderScaleFactor = std::max(1,g_Config.iInternalResolution);
    param.renderWidth = 480 * param.renderScaleFactor;
    param.renderHeight = 272 * param.renderScaleFactor;
    param.pixelWidth = g_width;
    param.pixelHeight = g_height;
    param.nandRoot = g_Config.nandRootDirectory;
    param.fastForward = false;
    param.fpsLimit = FPSLimit::NORMAL;

    std::string boot_error;
    if (!PSP_InitStart(param)) {
        Fail(error, param.errorString.empty() ? "PPSSPP could not start the game." : param.errorString);
        return false;
    }
    BootState state = BootState::Booting;
    while (state == BootState::Booting && !g_stop.load()) {
        state = PSP_InitUpdate(&boot_error);
        if (state == BootState::Booting)
            sleep_ms(1, "ppsspp-boot");
    }
    if (g_stop.load() || state != BootState::Complete || !PSP_IsInited()) {
        if (PSP_IsInited())
            PSP_Shutdown(false);
        Fail(error, boot_error.empty() ? "PPSSPP could not start the game." : boot_error);
        return false;
    }

    PSP_CoreParameter().fastForward = false;
    PSP_CoreParameter().fpsLimit = FPSLimit::NORMAL;
    // Sound and gain come from the native settings profile.
#if defined(__APPLE__) || defined(_WIN32) || defined(__ANDROID__)
    PspAudioStart();
#endif
    coreState = g_paused.load() ? CORE_STEPPING_CPU : CORE_RUNNING_CPU;
    Draw::DrawContext* draw = g_gfx->GetDrawContext();
    if (draw)
        draw->BeginFrame(Draw::DebugFlags::NONE);
    if (gpu)
        gpu->BeginHostFrame(g_Config.GetDisplayLayoutConfig(DeviceOrientation::Landscape));
    g_frame_open = true;
    return true;
}

void CloseGraphics()
{
#if defined(__APPLE__) || defined(_WIN32) || defined(__ANDROID__)
    RhHostAudioStop();
    g_psp_ring.Clear();
#endif
    Draw::DrawContext* draw = g_gfx ? g_gfx->GetDrawContext() : nullptr;
    if (g_frame_open) {
        if (gpu)
            gpu->EndHostFrame();
        EndDraw(draw);
        g_frame_open = false;
    }
    if (PSP_IsInited())
        PSP_Shutdown(true);
    Core_SetGraphicsContext(nullptr);
    if (g_gfx) {
        g_gfx->ShutdownSurface();
        g_gfx->ShutdownAPI();
        delete g_gfx;
        g_gfx = nullptr;
    }
    g_VFS.Clear();
#if defined(_WIN32)
    // Join the pool before DLL/process teardown. Waiting from a static
    // destructor under Windows' loader lock can deadlock worker termination.
    if (g_host_ready) {
        g_threadManager.Teardown();
        g_host_ready = false;
    }
#endif
}

void EmuThread()
{
    std::string error;
    if (!Boot(&error) || g_stop.load()) {
        if (!error.empty())
            g_error = error;
        CloseGraphics();
        PublishBoot(-1);
        return;
    }
    PublishBoot(1);
#if defined(__ANDROID__)
    PpssppLog("PSP core booted into the native run loop");
#endif

    while (!g_stop.load()) {
#if defined(__ANDROID__)
        if (!g_host_active.load(std::memory_order_acquire)) {
            sleep_ms(10, "ppsspp-background");
            continue;
        }
        if (g_gfx) g_gfx->Poll();
#endif
        if (int resolution = g_resolution_request.exchange(0)) {
            g_Config.iInternalResolution = resolution;
            if (gpu) gpu->NotifyRenderResized(g_Config.GetDisplayLayoutConfig(DeviceOrientation::Landscape));
            g_resolution_current.store(resolution);
        }
        if (g_resize.exchange(false))
            ApplyResize();
        if (g_paused.load()) {
            if (coreState == CORE_RUNNING_CPU || coreState == CORE_NEXTFRAME)
                coreState = CORE_STEPPING_CPU;
            __DisplaySetWasPaused();
        } else if (coreState == CORE_STEPPING_CPU) {
            coreState = CORE_RUNNING_CPU;
        } else {
            PSP_CoreParameter().fastForward = false;
            if (PSP_CoreParameter().fpsLimit != FPSLimit::NORMAL)
                PSP_CoreParameter().fpsLimit = FPSLimit::NORMAL;
        }
        if (coreState == CORE_POWERDOWN)
            break;
        ProcessStateJob();
        SaveState::Process();
        ApplyHostPad();
        PSP_RunLoopFor((int)usToCycles(1000000 / 60));
        if (coreState == CORE_NEXTFRAME) {
            coreState = g_paused.load() ? CORE_STEPPING_CPU : CORE_RUNNING_CPU;
            PresentHostFrame();
        }
        if (g_paused.load())
            sleep_ms(10, "ppsspp-pause");
    }
    CloseGraphics();
    {
        std::lock_guard<std::mutex> lock(g_state_mu);
        if (g_state_job)
            g_state_job->Complete(false, "The PSP game stopped before the state operation completed.");
        if (g_state_active)
            g_state_active->Complete(false, "The PSP game stopped before the state operation completed.");
        g_state_job.reset();
        g_state_active.reset();
    }
}

}  // namespace

extern "C" RH_EMU_API int rh_ppsspp_state(const char* path, int load, char* error, int capacity)
{
    std::lock_guard<std::mutex> life(g_life);
    if (error && capacity > 0)
        error[0] = 0;
    if (!path || !path[0] || g_boot.load() != 1 || g_stop.load() || coreState == CORE_POWERDOWN)
        return 0;
    auto job = std::make_shared<StateJob>();
    job->path = path;
    job->load = load != 0;
    auto completed = job->done.get_future();
    {
        std::lock_guard<std::mutex> lock(g_state_mu);
        if (g_state_job)
            return 0;
        g_state_job = job;
    }
    const auto result = completed.get();
    if (!result.first && error && capacity > 0)
        std::snprintf(error, static_cast<size_t>(capacity), "%s", result.second.c_str());
    return result.first ? 1 : 0;
}

extern "C" RH_EMU_API int rh_ppsspp_resolution(int value)
{
    std::lock_guard<std::mutex> life(g_life);
    if (g_boot.load() != 1 || g_stop.load() || (value != -1 && (value < 1 || value > 4))) return 0;
    if (value == -1) return g_resolution_current.load();
    g_resolution_request.store(value); // Consumed by the graphics thread, including while paused.
    return value;
}

void System_Toast(std::string_view) {}
void System_ShowKeyboard() {}
void System_Vibrate(int) {}
void System_LaunchUrl(LaunchUrlType, std::string_view) {}
void System_RunOnMainThread(std::function<void()> func)
{
#if defined(__APPLE__)
    auto* held = new std::function<void()>(std::move(func));
    rh_macos_run_sync([](void* raw) {
        auto* call = static_cast<std::function<void()>*>(raw);
        (*call)();
        delete call;
    }, held);
#else
    func();
#endif
}
bool System_MakeRequest(SystemRequestType, int, const std::string&, const std::string&, int64_t, int64_t)
{
    return false;
}
PermissionStatus System_GetPermissionStatus(SystemPermission)
{
    return PERMISSION_STATUS_GRANTED;
}
void System_AskForPermission(SystemPermission) {}
std::string System_GetProperty(SystemProperty prop)
{
    switch (prop) {
    case SYSPROP_NAME:
        return "RetroHub:PPSSPP";
    case SYSPROP_LANGREGION:
        return "en_US";
    case SYSPROP_DEVICE_MODEL:
#if defined(__APPLE__)
        return "Mac";
#else
        return "";
#endif
    default:
        return "";
    }
}
std::vector<std::string> System_GetPropertyStringVec(SystemProperty)
{
    return {};
}
int64_t System_GetPropertyInt(SystemProperty prop)
{
    switch (prop) {
#if defined(__ANDROID__)
    case SYSPROP_SYSTEMVERSION:
        return android_get_device_api_level();
#endif
    case SYSPROP_DEVICE_TYPE:
#if defined(__ANDROID__)
        return DEVICE_TYPE_MOBILE;
#else
        return DEVICE_TYPE_DESKTOP;
#endif
    case SYSPROP_DISPLAY_XRES:
        return g_width;
    case SYSPROP_DISPLAY_YRES:
        return g_height;
    case SYSPROP_AUDIO_SAMPLE_RATE:
        return 44100;
    default:
        return -1;
    }
}
float System_GetPropertyFloat(SystemProperty prop)
{
    switch (prop) {
    case SYSPROP_DISPLAY_REFRESH_RATE:
        return 60.f;
    case SYSPROP_DISPLAY_DPI:
    case SYSPROP_DISPLAY_LOGICAL_DPI:
        return 96.f;
    default:
        return -1.f;
    }
}
bool System_GetPropertyBool(SystemProperty prop)
{
    switch (prop) {
    case SYSPROP_CAN_JIT:
    case SYSPROP_HAS_KEYBOARD:
    case SYSPROP_ENOUGH_RAM_FOR_FULL_ISO:
        return true;
    case SYSPROP_IS_HEADLESS:
        return false;
    default:
        return false;
    }
}
void System_Notify(SystemNotification) {}
std::vector<std::string> System_GetCameraDeviceList()
{
    return {};
}
bool System_AudioRecordingIsAvailable()
{
    return false;
}
void System_PostUIMessage(UIMessage, std::string_view) {}
void System_AudioGetDebugStats(char* buf, size_t)
{
    if (buf)
        buf[0] = 0;
}
void System_AudioClear()
{
#if defined(__APPLE__) || defined(_WIN32) || defined(__ANDROID__)
    g_psp_ring.Clear();
#endif
}
void System_AudioPushSamples(const int32_t* audio, int numSamples, float volume)
{
#if defined(__APPLE__) || defined(_WIN32) || defined(__ANDROID__)
    PspPush(audio, numSamples, volume);
#else
    (void)audio;
    (void)numSamples;
    (void)volume;
#endif
}
AudioBackend* System_CreateAudioBackend()
{
    // Samples are pushed straight to the default output. A second backend
    // would open another device.
    return nullptr;
}
bool NativeSaveSecret(std::string_view, std::string_view)
{
    return false;
}
std::string NativeLoadSecret(std::string_view)
{
    return "";
}

extern "C" RH_EMU_API int rh_ppsspp_start(const char* game, void* surface, const char* save_dir, int host)
{
    std::unique_lock<std::mutex> lock(g_life);
    if (g_thread.joinable()) {
        rh_emu_set_error("The emulator is already running.");
        return 0;
    }
    if (!game || !game[0] || !save_dir || !save_dir[0] || !surface) {
        rh_emu_set_error("PPSSPP could not start the game.");
        return 0;
    }
    g_game = game;
    g_save = save_dir;
    g_stop.store(false);
    g_paused.store(false);
    g_resize.store(false);
    g_resolution_request.store(0);
    g_resolution_current.store(1);
    g_error.clear();
    g_view = nullptr;
    g_layer = nullptr;
    g_width = 480;
    g_height = 272;
    g_boot.store(0);
    ResetHostPad();
#if defined(__APPLE__)
    g_ppsspp_log_view = nullptr;
    g_drawable_logs.store(0);
    g_drawable_misses.store(0);
#endif

#if defined(__APPLE__)
    if (host == RH_HOST_MACOS) {
        HostPrep prep{};
        prep.surface = surface;
        rh_macos_run_sync(PrepareHost, &prep);
        if (!prep.layer) {
            rh_emu_set_error(prep.error ? prep.error : "PPSSPP could not use the play view.");
            return 0;
        }
        g_view = prep.view;
        g_layer = prep.layer;
        g_width = prep.width;
        g_height = prep.height;
    } else {
        (void)host;
    }
#elif defined(_WIN32)
    if (host != RH_HOST_WINDOWS) {
        rh_emu_set_error("PPSSPP could not use the play view.");
        return 0;
    }
    g_view = surface;
    RECT rc{};
    if (GetClientRect(static_cast<HWND>(surface), &rc)) {
        if (rc.right - rc.left >= 2)
            g_width = rc.right - rc.left;
        if (rc.bottom - rc.top >= 2)
            g_height = rc.bottom - rc.top;
    }
#elif defined(__ANDROID__)
    if (host != RH_HOST_ANDROID) return 0;
    g_view = surface;
    g_width = ANativeWindow_getWidth(static_cast<ANativeWindow*>(surface));
    g_height = ANativeWindow_getHeight(static_cast<ANativeWindow*>(surface));
#else
    (void)host;
    rh_emu_set_error("PPSSPP could not use the play view.");
    return 0;
#endif

    g_thread = std::thread(EmuThread);
    lock.unlock();
    WaitForBoot();
    lock.lock();
    if (g_boot.load() != 1) {
        g_stop.store(true);
        if (g_thread.joinable())
            g_thread.join();
        rh_emu_set_error(g_error.empty() ? "PPSSPP could not start the game." : g_error.c_str());
        return 0;
    }
    return 1;
}

extern "C" RH_EMU_API void rh_ppsspp_pause(void)
{
    g_paused.store(true);
}

extern "C" RH_EMU_API void rh_ppsspp_resume(void)
{
    g_paused.store(false);
}

extern "C" RH_EMU_API void rh_ppsspp_stop(void)
{
    std::lock_guard<std::mutex> lock(g_life);
    g_stop.store(true);
    if (g_thread.joinable())
        g_thread.join();
#if defined(__APPLE__)
    g_ppsspp_log_view = nullptr;
#endif
}

extern "C" RH_EMU_API void rh_ppsspp_resize(void)
{
    g_resize.store(true);
}

#if defined(__ANDROID__)
extern "C" RH_EMU_API void rh_ppsspp_host_active(int active)
{
    g_host_active.store(active != 0, std::memory_order_release);
}
#endif

extern "C" RH_EMU_API void rh_ppsspp_pad_set(uint32_t buttons, float lx, float ly, float rx, float ry)
{
    SetHostPad(buttons, lx, ly, rx, ry);
}
