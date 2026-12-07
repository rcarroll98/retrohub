#include "retrohub_emu.h"
#include "rh_host_audio.h"
#include "file_access.h"
#include <libretro.h>
#ifdef RH_LIBRETRO_VULKAN
#include "vulkan_presenter.h"
#endif

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <mutex>
#include <memory>
#include <string>
#include <thread>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#else
#include <android/native_window.h>
#include <android/log.h>
#include <dlfcn.h>
#endif

namespace {
thread_local std::string error;
std::atomic<unsigned> buttons;
std::array<std::atomic<int16_t>, 4> sticks;
std::mutex core_mutex;
constexpr uint32_t released_gamepad_touch = 0x80008000u;
#ifdef __ANDROID__
// Cemu resolves these paths at retro_init and keeps them with its system
// services. A new session must never silently write to the previous folder.
std::string android_cemu_system, android_cemu_saves;
#endif

const char* CoreName(int engine)
{
    switch (engine) {
    case RH_ENGINE_SWANSTATION: return "SwanStation";
    case RH_ENGINE_FLYCAST: return "Flycast";
    case RH_ENGINE_CEMU: return "Cemu";
    default: return "Emulator";
    }
}

class Core {
public:
    explicit Core(int engine)
    {
#ifdef _WIN32
        const wchar_t* filename = engine == RH_ENGINE_SWANSTATION ? L"swanstation_libretro.dll" :
            engine == RH_ENGINE_FLYCAST ? L"flycast_libretro.dll" : L"cemu_libretro.dll";
        HMODULE owner{};
        wchar_t path[32768];
        if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                               GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                               reinterpret_cast<LPCWSTR>(&rh_emu_create), &owner)) {
            auto size = GetModuleFileNameW(owner, path, static_cast<DWORD>(std::size(path)));
            if (size > 0 && size < std::size(path)) {
                auto dll = std::filesystem::path(path).parent_path() / filename;
                module = LoadLibraryExW(dll.c_str(), nullptr,
                                       LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
            }
        }
#else
        const char* filename = engine == RH_ENGINE_SWANSTATION ? "libswanstation_libretro.so" :
            engine == RH_ENGINE_FLYCAST ? "libflycast_libretro.so" : "libcemu_libretro.so";
        module = dlopen(filename, RTLD_NOW | RTLD_LOCAL);
#endif
    }
    ~Core()
    {
        if (!module) return;
#ifdef _WIN32
        FreeLibrary(module);
#else
        dlclose(module);
#endif
    }
    template<class T> T get(const char* name) const
    {
        if (!module) return nullptr;
#ifdef _WIN32
        return reinterpret_cast<T>(GetProcAddress(module, name));
#else
        return reinterpret_cast<T>(dlsym(module, name));
#endif
    }
private:
#ifdef _WIN32
    HMODULE module{};
#else
    void* module{};
#endif
};

struct Area { int x, y, width, height; };

Area Fit(int width, int height, double aspect)
{
    int fitWidth = std::min(width, static_cast<int>(height * aspect));
    int fitHeight = std::min(height, static_cast<int>(width / aspect));
    return {(width - fitWidth) / 2, (height - fitHeight) / 2, fitWidth, fitHeight};
}
}

struct RetroHubEmu {
    int engine{};
#ifdef RH_LIBRETRO_VULKAN
    VulkanPresenter* vulkan{};
#endif
    std::thread worker;
    std::atomic<bool> stop{}, paused{};
    std::atomic<bool> gamepad_screen_requested{};
    bool gamepad_screen_key{};
    std::atomic<uint32_t> gamepad_touch{released_gamepad_touch};
    uint32_t gamepad_touch_frame{released_gamepad_touch};
    std::mutex startup, surface_lock, audio_lock;
    std::condition_variable connected;
    bool ready{}, started{};
    std::string startup_error, game, system, saves;
    void* surface{};
    retro_pixel_format format = RETRO_PIXEL_FORMAT_0RGB1555;
    double aspect = 4.0 / 3.0;
    std::vector<uint32_t> frame;
    std::array<int16_t, 16384> audio{};
    size_t read{}, queued{};

    void SetSurface(void* value)
    {
        std::lock_guard guard(surface_lock);
        if (value == surface) return;
#ifdef __ANDROID__
        if (value) {
            auto* window = static_cast<ANativeWindow*>(value);
            ANativeWindow_acquire(window);
            ANativeWindow_setBuffersGeometry(window, 0, 0, WINDOW_FORMAT_RGBX_8888);
        }
        if (surface) ANativeWindow_release(static_cast<ANativeWindow*>(surface));
#endif
        surface = value;
    }

    void ReportStartup(bool success, std::string message = {})
    {
        std::lock_guard guard(startup);
        started = success;
        startup_error = std::move(message);
        ready = true;
        connected.notify_one();
    }

    void Video(const void* pixels, unsigned width, unsigned height, size_t stride)
    {
        if (!pixels || width == 0 || height == 0 || width > 4096 || height > 4096) return;
        std::lock_guard guard(surface_lock);
        if (!surface) return;
#ifdef RH_LIBRETRO_VULKAN
        if (pixels == RETRO_HW_FRAME_BUFFER_VALID && vulkan) {
            vulkan->Present(surface, width, height, aspect);
            return;
        }
#endif
        if (pixels == RETRO_HW_FRAME_BUFFER_VALID) return;
#ifdef _WIN32
        auto window = static_cast<HWND>(surface);
        RECT rect{};
        if (!GetClientRect(window, &rect)) return;
        const auto area = Fit(rect.right, rect.bottom, aspect);
#else
        auto* window = static_cast<ANativeWindow*>(surface);
        ANativeWindow_Buffer buffer{};
        if (ANativeWindow_lock(window, &buffer, nullptr) != 0) return;
        const auto area = Fit(buffer.width, buffer.height, aspect);
#endif
        frame.resize(static_cast<size_t>(width) * height);
        for (unsigned y = 0; y < height; ++y) {
            auto* row = static_cast<const uint8_t*>(pixels) + stride * y;
            for (unsigned x = 0; x < width; ++x) {
                uint32_t color;
                if (format == RETRO_PIXEL_FORMAT_XRGB8888) {
                    std::memcpy(&color, row + 4 * x, 4);
                } else {
                    uint16_t raw;
                    std::memcpy(&raw, row + 2 * x, 2);
                    bool rgb565 = format == RETRO_PIXEL_FORMAT_RGB565;
                    auto red = (raw >> (rgb565 ? 11 : 10)) & 31;
                    auto green = (raw >> 5) & (rgb565 ? 63 : 31);
                    auto blue = raw & 31;
                    color = (red * 255 / 31) << 16 | (green * 255 / (rgb565 ? 63 : 31)) << 8 | (blue * 255 / 31);
                }
#ifdef __ANDROID__
                color = (color & 0xff00) | ((color & 0xff0000) >> 16) | ((color & 0xff) << 16) | 0xff000000;
#endif
                frame[static_cast<size_t>(y) * width + x] = color;
            }
        }
#ifdef _WIN32
        auto dc = GetDC(window);
        if (!dc) return;
        RECT bars[] = {{0, 0, rect.right, area.y}, {0, area.y + area.height, rect.right, rect.bottom},
                       {0, area.y, area.x, area.y + area.height},
                       {area.x + area.width, area.y, rect.right, area.y + area.height}};
        for (const auto& bar : bars) FillRect(dc, &bar, static_cast<HBRUSH>(GetStockObject(BLACK_BRUSH)));
        BITMAPINFO bitmap{};
        bitmap.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        bitmap.bmiHeader.biWidth = static_cast<LONG>(width);
        bitmap.bmiHeader.biHeight = -static_cast<LONG>(height);
        bitmap.bmiHeader.biPlanes = 1;
        bitmap.bmiHeader.biBitCount = 32;
        StretchDIBits(dc, area.x, area.y, area.width, area.height, 0, 0, width, height,
                      frame.data(), &bitmap, DIB_RGB_COLORS, SRCCOPY);
        ReleaseDC(window, dc);
#else
        for (int y = 0; y < buffer.height; ++y) {
            auto* row = static_cast<uint32_t*>(buffer.bits) + static_cast<size_t>(y) * buffer.stride;
            std::fill_n(row, buffer.width, 0xff000000);
            if (y < area.y || y >= area.y + area.height) continue;
            auto* source = frame.data() + static_cast<size_t>((y - area.y) * height / area.height) * width;
            for (int x = 0; x < area.width; ++x) row[area.x + x] = source[x * width / area.width];
        }
        ANativeWindow_unlockAndPost(window);
#endif
    }

    void PushAudio(const int16_t* data, size_t count)
    {
        std::lock_guard guard(audio_lock);
        for (size_t i = 0; i < count && queued < audio.size(); ++i) {
            audio[(read + queued) % audio.size()] = data[i];
            ++queued;
        }
    }

    static void FillAudio(void* context, int16_t* output, unsigned frames)
    {
        auto& session = *static_cast<RetroHubEmu*>(context);
        std::lock_guard guard(session.audio_lock);
        for (size_t i = 0; i < frames * 2u; ++i) {
            output[i] = 0;
            if (session.queued && !session.paused) {
                output[i] = session.audio[session.read];
                session.read = (session.read + 1) % session.audio.size();
                --session.queued;
            }
        }
    }
};

namespace {
std::atomic<RetroHubEmu*> active;

void Log(retro_log_level level, const char* format, ...)
{
    if (level < RETRO_LOG_WARN) return;
    va_list args;
    va_start(args, format);
#ifdef __ANDROID__
    __android_log_vprint(ANDROID_LOG_WARN, "RetroHubLibretro", format, args);
#else
    std::vfprintf(stderr, format, args);
#endif
    va_end(args);
}

bool Environment(unsigned command, void* data)
{
    auto* session = active.load();
    if (!session) return false;
#ifdef RH_LIBRETRO_VULKAN
    if (session->vulkan && session->vulkan->Environment(command, data)) return true;
#endif
    switch (command) {
    case RETRO_ENVIRONMENT_GET_VFS_INTERFACE:
        return RetroHubFileInterface(*static_cast<retro_vfs_interface_info*>(data));
    case RETRO_ENVIRONMENT_GET_LOG_INTERFACE:
        static_cast<retro_log_callback*>(data)->log = Log;
        return true;
    case RETRO_ENVIRONMENT_GET_SYSTEM_DIRECTORY:
        *static_cast<const char**>(data) = session->system.c_str(); return true;
    case RETRO_ENVIRONMENT_GET_SAVE_DIRECTORY:
        *static_cast<const char**>(data) = session->saves.c_str(); return true;
    case RETRO_ENVIRONMENT_GET_CAN_DUPE:
        *static_cast<bool*>(data) = true; return true;
    case RETRO_ENVIRONMENT_GET_VARIABLE_UPDATE:
        *static_cast<bool*>(data) = false; return true;
    case RETRO_ENVIRONMENT_SET_PIXEL_FORMAT:
        session->format = *static_cast<retro_pixel_format*>(data);
        return session->format <= RETRO_PIXEL_FORMAT_RGB565;
    case RETRO_ENVIRONMENT_SET_GEOMETRY: {
        auto* geometry = static_cast<const retro_game_geometry*>(data);
        if (std::isfinite(geometry->aspect_ratio) && geometry->aspect_ratio > 0)
            session->aspect = geometry->aspect_ratio;
        return true;
    }
    case RETRO_ENVIRONMENT_GET_VARIABLE: {
        auto* variable = static_cast<retro_variable*>(data);
        variable->value = nullptr;
        if (session->engine == RH_ENGINE_SWANSTATION && std::strcmp(variable->key, "swanstation_GPU_Renderer") == 0)
            variable->value = "Software";
        if (session->engine == RH_ENGINE_CEMU && std::strcmp(variable->key, "cemu_gpu_api") == 0)
            variable->value = "Vulkan";
        if (session->engine == RH_ENGINE_CEMU && std::strcmp(variable->key, "cemu_next_screen_layout_button") == 0)
            variable->value = "Tab";
        return variable->value != nullptr;
    }
    case RETRO_ENVIRONMENT_SHUTDOWN:
        session->stop = true; return true;
    default:
        return false;
    }
}

int16_t Input(unsigned port, unsigned device, unsigned index, unsigned id)
{
    if (port != 0) return 0;
    if (device == RETRO_DEVICE_JOYPAD && id < 16) return (buttons.load() >> id) & 1;
    if (device == RETRO_DEVICE_ANALOG && index < 2 && id < 2) return sticks[index * 2 + id];
    if (auto* session = active.load(); session && session->engine == RH_ENGINE_CEMU) {
        if (device == RETRO_DEVICE_KEYBOARD && id == RETROK_TAB) return session->gamepad_screen_key;
        if (device == RETRO_DEVICE_POINTER && index == 0) {
            const uint32_t touch = session->gamepad_touch_frame;
            if (id == RETRO_DEVICE_ID_POINTER_PRESSED) return touch != released_gamepad_touch;
            if (touch == released_gamepad_touch) return 0;
            if (id == RETRO_DEVICE_ID_POINTER_X) return static_cast<int16_t>(touch & 0xffff);
            if (id == RETRO_DEVICE_ID_POINTER_Y) return static_cast<int16_t>(touch >> 16);
        }
    }
    return 0;
}

void Run(RetroHubEmu& session)
{
    std::unique_lock lock(core_mutex, std::try_to_lock);
    if (!lock) { session.ReportStartup(false, "Another libretro game is running."); return; }
#ifdef __ANDROID__
    if (session.engine == RH_ENGINE_CEMU && !android_cemu_saves.empty() &&
        (session.saves != android_cemu_saves || session.system != android_cemu_system)) {
        session.ReportStartup(false, "Reopen RetroHub to start Wii U with a different save or system folder.");
        return;
    }
#endif
    Core core(session.engine);
#ifdef RH_LIBRETRO_VULKAN
    std::unique_ptr<VulkanPresenter> presenter;
    if (session.engine != RH_ENGINE_SWANSTATION) {
        presenter = std::make_unique<VulkanPresenter>();
        if (!presenter->Available()) {
            session.ReportStartup(false, "The Vulkan loader is required for this emulator.");
            return;
        }
        session.vulkan = presenter.get();
    }
#endif
#define GET(function) auto function = core.get<decltype(&::function)>(#function); \
    if (!function) { session.ReportStartup(false, std::string(CoreName(session.engine)) + " runtime is unavailable or missing " #function "."); return; }
    GET(retro_api_version)
    GET(retro_init)
    GET(retro_deinit)
    GET(retro_set_environment)
    GET(retro_set_video_refresh)
    GET(retro_set_audio_sample)
    GET(retro_set_audio_sample_batch)
    GET(retro_set_input_poll)
    GET(retro_set_input_state)
    GET(retro_get_system_av_info)
    GET(retro_load_game)
    GET(retro_unload_game)
    GET(retro_run)
#undef GET
    if (retro_api_version() != RETRO_API_VERSION) {
        session.ReportStartup(false, std::string(CoreName(session.engine)) + " uses an incompatible libretro API version.");
        return;
    }
    active = &session;
    retro_set_environment(Environment);
    retro_set_video_refresh([](const void* p, unsigned w, unsigned h, size_t s) {
        if (auto* current = active.load()) current->Video(p, w, h, s);
    });
    retro_set_audio_sample([](int16_t left, int16_t right) {
        int16_t data[] = {left, right};
        if (auto* current = active.load()) current->PushAudio(data, 2);
    });
    retro_set_audio_sample_batch([](const int16_t* data, size_t count) {
        if (auto* current = active.load()) current->PushAudio(data, count * 2);
        return count;
    });
    retro_set_input_poll([] {});
    retro_set_input_state(Input);
    retro_init();
#ifdef __ANDROID__
    if (session.engine == RH_ENGINE_CEMU) {
        android_cemu_system = session.system;
        android_cemu_saves = session.saves;
    }
#endif
    const auto deinitialize = [&] {
#ifdef __ANDROID__
        // The Android host pins Cemu for the lifetime of the app. Keep its
        // system services with the core across games; retro_unload_game
        // releases each title and its renderer separately.
        if (session.engine == RH_ENGINE_CEMU) return;
#endif
        retro_deinit();
    };
    retro_game_info game{session.game.c_str(), nullptr, 0, nullptr};
    if (!retro_load_game(&game)) {
        deinitialize();
        active = nullptr;
        session.ReportStartup(false, std::string(CoreName(session.engine)) + " could not boot this game. Check the game format and firmware.");
        return;
    }
#ifdef RH_LIBRETRO_VULKAN
    if (presenter && !presenter->Start(session.surface)) {
        retro_unload_game();
        presenter->Stop();
        deinitialize();
        active = nullptr;
        session.ReportStartup(false, "Could not create the Vulkan play surface.");
        return;
    }
#endif
    retro_system_av_info av{};
    retro_get_system_av_info(&av);
    if (std::isfinite(av.geometry.aspect_ratio) && av.geometry.aspect_ratio > 0)
        session.aspect = av.geometry.aspect_ratio;
    const double fps = av.timing.fps > 1 && av.timing.fps < 1000 ? av.timing.fps : 60.0;
    if (av.timing.sample_rate > 0) RhHostAudioStart(av.timing.sample_rate, RetroHubEmu::FillAudio, &session, CoreName(session.engine));
    session.ReportStartup(true);
    auto period = std::chrono::duration_cast<std::chrono::steady_clock::duration>(std::chrono::duration<double>(1.0 / fps));
    auto next = std::chrono::steady_clock::now();
    while (!session.stop) {
        if (!session.paused) {
            if (session.engine == RH_ENGINE_CEMU) {
                session.gamepad_screen_key = !session.gamepad_screen_key && session.gamepad_screen_requested.exchange(false);
                session.gamepad_touch_frame = session.gamepad_touch.load();
            }
            retro_run();
        }
        next = std::max(next + period, std::chrono::steady_clock::now());
        std::this_thread::sleep_until(next);
    }
    RhHostAudioStop();
    retro_unload_game();
#ifdef RH_LIBRETRO_VULKAN
    if (presenter) presenter->Stop();
    session.vulkan = nullptr;
#endif
    deinitialize();
    active = nullptr;
}
}

RetroHubEmu* rh_emu_create(int engine)
{
    switch (engine) {
    case RH_ENGINE_SWANSTATION:
#ifdef RH_LIBRETRO_VULKAN
    case RH_ENGINE_FLYCAST:
    case RH_ENGINE_CEMU:
#endif
        break;
    default: error = "Unsupported libretro engine."; return nullptr;
    }
    auto* session = new RetroHubEmu;
    session->engine = engine;
    return session;
}

int rh_emu_start(RetroHubEmu* session, const char* game, void* surface, const char* bios, const char* saves, int)
{
    if (!session || session->worker.joinable() || !game || !surface || !saves) {
        error = "A game, save folder and native play surface are required.";
        return 0;
    }
    session->game = game;
    session->system = bios && *bios ? bios : saves;
    session->saves = saves;
    session->stop = session->paused = false;
    session->ready = session->started = false;
    session->format = RETRO_PIXEL_FORMAT_0RGB1555;
    session->gamepad_screen_key = false;
    session->gamepad_screen_requested = false;
    session->gamepad_touch = released_gamepad_touch;
    session->SetSurface(surface);
    session->worker = std::thread(Run, std::ref(*session));
    std::unique_lock lock(session->startup);
    session->connected.wait(lock, [&] { return session->ready; });
    if (session->started) { error.clear(); return 1; }
    error = session->startup_error;
    lock.unlock();
    rh_emu_stop(session);
    return 0;
}

void rh_emu_resize(RetroHubEmu*, int, int) {}
void rh_emu_pause(RetroHubEmu* session)
{
    if (!session) return;
    session->paused = true;
    std::lock_guard guard(session->audio_lock);
    session->queued = 0;
}
void rh_emu_resume(RetroHubEmu* session) { if (session) session->paused = false; }
void rh_emu_stop(RetroHubEmu* session)
{
    if (!session) return;
    session->stop = true;
    if (session->worker.joinable()) session->worker.join();
    session->SetSurface(nullptr);
}
void rh_emu_destroy(RetroHubEmu* session) { rh_emu_stop(session); delete session; }
const char* rh_emu_last_error() { return error.c_str(); }

extern "C" RH_EMU_API void rh_libretro_surface(RetroHubEmu* session, void* surface)
{
    if (session) session->SetSurface(surface);
}
extern "C" RH_EMU_API void rh_libretro_pad(unsigned mask, int16_t lx, int16_t ly, int16_t rx, int16_t ry)
{
    buttons = mask;
    sticks[0] = lx; sticks[1] = ly; sticks[2] = rx; sticks[3] = ry;
}

extern "C" RH_EMU_API void rh_libretro_switch_gamepad_screen(RetroHubEmu* session)
{
    if (session && session->engine == RH_ENGINE_CEMU) session->gamepad_screen_requested = true;
}

extern "C" RH_EMU_API void rh_libretro_gamepad_touch(RetroHubEmu* session, int16_t x, int16_t y, int pressed)
{
    if (!session || session->engine != RH_ENGINE_CEMU) return;
    // The pointer range excludes INT16_MIN, so reserve that bit pattern
    // for a released pointer while preserving a press at the exact center.
    session->gamepad_touch = pressed
        ? static_cast<uint32_t>(static_cast<uint16_t>(x)) | (static_cast<uint32_t>(static_cast<uint16_t>(y)) << 16)
        : released_gamepad_touch;
}

extern "C" RH_EMU_API int rh_libretro_supports(int engine)
{
    if (engine == RH_ENGINE_SWANSTATION) return 1;
#ifdef RH_LIBRETRO_VULKAN
    if (engine == RH_ENGINE_FLYCAST || engine == RH_ENGINE_CEMU) {
        VulkanPresenter presenter;
        return presenter.Available() ? 1 : 0;
    }
#endif
    return 0;
}
