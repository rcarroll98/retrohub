#include "retrohub_emu.h"
#include "rh_settings_profile.h"

#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <thread>

#include "Common/FileUtil.h"
#include "Common/WindowSystemInfo.h"
#include "Core/Boot/Boot.h"
#include "Core/BootManager.h"
#include "Core/Config/MainSettings.h"
#include "Core/Config/GraphicsSettings.h"
#include "Core/Core.h"
#include "Core/DolphinAnalytics.h"
#include "Core/System.h"
#include "Core/State.h"
#include "UICommon/UICommon.h"
#include "VideoCommon/Present.h"
#include "VideoCommon/VideoBackendBase.h"
#include "dolphin_settings_generated.inc"

#if defined(__APPLE__) || defined(_WIN32)
#include "AudioCommon/Mixer.h"
#include "AudioCommon/SoundStream.h"
#include "rh_host_audio.h"
#endif

#if defined(__APPLE__)
#include <CoreFoundation/CoreFoundation.h>
#include <dispatch/dispatch.h>
#include <pthread.h>
#endif

#if defined(_WIN32)
#define RH_DOLPHIN_EXPORT __declspec(dllexport)
#elif defined(__GNUC__)
#define RH_DOLPHIN_EXPORT __attribute__((visibility("default")))
#else
#define RH_DOLPHIN_EXPORT
#endif

static std::atomic<bool> g_pump_run{false};
static std::thread g_pump;
static bool g_ready = false;
static bool g_controllers = false;
template<class T> static rhsettings::Row DolphinSetting(const Config::Info<T>& info)
{
    const auto& location=info.GetLocation();rhsettings::Row row;
    row.section=Config::GetSystemName(location.system)+"/"+location.section;
    row.key=row.section+"/"+location.key;row.label=location.key;row.readOnly=rhsettings::hosted(row.section,location.key);
    if constexpr(std::is_arithmetic_v<T>||std::is_enum_v<T>||std::is_same_v<T,std::string>) {
        row.value=row.defaultValue=rhsettings::text(info.GetDefaultValue());
        row.type=std::is_same_v<T,bool>?"bool":std::is_floating_point_v<T>?"float":std::is_unsigned_v<T>?"uint":std::is_integral_v<T>||std::is_enum_v<T>?"int":"string";
    } else {row.type="string";row.defaultValue=row.value="<native object>";row.readOnly="This structured setting requires the standalone frontend.";}
    if(location.key=="GFXBackend") {
        row.readOnly="";for(const auto& backend:VideoBackendBase::GetAvailableBackends())row.choices.push_back(backend->GetConfigName());
    }
    if(location.key=="Backend"||location.key=="DSPHLE"||location.key=="SIDevice0"||location.key=="SIDevice1"||location.key=="SIDevice2"||location.key=="SIDevice3")
        row.readOnly="Fixed by RetroHub's embedded audio/controller integration.";
    return row;
}
extern "C" RH_DOLPHIN_EXPORT int rh_dolphin_settings_json(char* output,int capacity)
{
    std::vector<rhsettings::Row> rows;RhDolphinVisitSettings([&](const auto& info){rows.push_back(DolphinSetting(info));});return rhsettings::copy(rhsettings::json(rows),output,capacity);
}
static void DolphinApplyProfile(const char* directory)
{
    auto profile=rhsettings::profile(directory);Config::ClearCurrentRunLayer();
    RhDolphinVisitSettings([&]<class T>(const Config::Info<T>& info) {
        auto row=DolphinSetting(info);if(!row.readOnly.empty())return;
        auto entry=profile.find(row.key);if(entry==profile.end())return;
        if constexpr(std::is_arithmetic_v<T>||std::is_enum_v<T>||std::is_same_v<T,std::string>) {
            auto parsed=Config::detail::TryParse<T>(entry->second);if(parsed)Config::SetCurrent(info,*parsed);
        }
    });
    VideoBackendBase::ActivateBackend(Config::Get(Config::MAIN_GFX_BACKEND));
}
extern "C" RH_DOLPHIN_EXPORT int rh_dolphin_resolution(int value)
{
    if (!g_ready || (value != -1 && (value < 1 || value > 4))) return 0;
    if (value != -1) Config::SetBaseOrCurrent(Config::GFX_EFB_SCALE, value);
    return Config::Get(Config::GFX_EFB_SCALE);
}
#if defined(__ANDROID__)
static bool g_resources_ready = false;
#endif

extern "C" RH_DOLPHIN_EXPORT int rh_dolphin_state(const char* path, int load, char* error, int capacity)
{
    if (error && capacity > 0)
        error[0] = 0;
    if (!path || !path[0])
        return 0;
    auto& system = Core::System::GetInstance();
    if (load) {
        // Automatic resume can arrive while the asynchronous boot still owns the CPU.
        const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(15);
        while (Core::GetState(system) == Core::State::Starting &&
               std::chrono::steady_clock::now() < deadline) {
            std::this_thread::sleep_for(std::chrono::milliseconds(10));
        }
    }
    const bool ok = load ? State::LoadAsSync(system, path) : State::SaveAsSync(system, path);
    if (!ok && error && capacity > 0)
        std::snprintf(error, static_cast<size_t>(capacity), "Dolphin could not %s the state.", load ? "load" : "save");
    return ok ? 1 : 0;
}

#if defined(__APPLE__) || defined(_WIN32)
// Cubeb is not linked. NullSound::Init sets the mixer rate to 0, and
// Mixer::PushSamples drops every GameCube/Wii frame while that rate is 0.
// The default output has to start only after that mixer exists. Doing it
// once on the caller — the UI thread — gives up while the core is still
// Starting, and the rate stays 0 for the rest of the session.
// macOS pulls the mixer with AudioQueue. Windows pulls it with WASAPI.
static std::atomic<bool> g_audio_run{false};
static std::atomic<bool> g_audio_done{true};
static std::atomic<uint32_t> g_audio_rate{48000};
static std::atomic<int> g_queue_peak{0};
static std::thread g_audio_thread;

static void AudioLog(const char* fmt, ...)
{
    char line[512];
    va_list ap;
    va_start(ap, fmt);
    std::vsnprintf(line, sizeof line, fmt, ap);
    va_end(ap);
    std::fputs(line, stderr);
    const char* home = std::getenv("HOME");
    if (!home || !home[0])
        home = std::getenv("USERPROFILE");
    if (!home || !home[0])
        return;
    char path[768];
    std::snprintf(path, sizeof path, "%s/retrohub-dolphin-audio.log", home);
    if (FILE* file = std::fopen(path, "a")) {
        std::fputs(line, file);
        std::fclose(file);
    }
}

static int PeakOf(const int16_t* samples, unsigned frames)
{
    int peak = 0;
    const unsigned count = frames * 2;
    for (unsigned i = 0; i < count; i++) {
        int sample = samples[i];
        if (sample < 0)
            sample = -sample;
        if (sample > peak)
            peak = sample;
    }
    return peak;
}

static void RememberPeak(int peak)
{
    int previous = g_queue_peak.load(std::memory_order_relaxed);
    while (peak > previous && !g_queue_peak.compare_exchange_weak(previous, peak, std::memory_order_relaxed)) {
    }
}

static Mixer* DolphinMixer()
{
    SoundStream* stream = Core::System::GetInstance().GetSoundStream();
    return stream ? stream->GetMixer() : nullptr;
}

static void DolphinFill(void*, int16_t* dest, unsigned frames)
{
    Mixer* mixer = DolphinMixer();
    const uint32_t want = g_audio_rate.load(std::memory_order_acquire);
    if (mixer && want >= 8000 && mixer->GetSampleRate() != want)
        mixer->SetSampleRate(want);
    if (!mixer || mixer->GetSampleRate() == 0 || !dest || frames == 0) {
        if (dest && frames)
            std::memset(dest, 0, sizeof(int16_t) * 2 * frames);
        return;
    }
    mixer->Mix(dest, frames);
    RememberPeak(PeakOf(dest, frames));
}

struct AudioStart {
    uint32_t rate;
    int ok;
};

static void StartQueueOnMain(void* raw)
{
    auto* request = static_cast<AudioStart*>(raw);
    request->ok = RhHostAudioStart(static_cast<double>(request->rate), DolphinFill, nullptr, "dolphin");
}

static const char* OutputLabel()
{
#if defined(_WIN32)
    return "WASAPI default output";
#else
    return "CoreAudio default output";
#endif
}

static int StartQueue(uint32_t rate)
{
    AudioStart request{rate, 0};
#if defined(__APPLE__)
    // AudioQueue session setup hops to the UI run loop. WASAPI does not.
    if (pthread_main_np())
        StartQueueOnMain(&request);
    else
        dispatch_sync_f(dispatch_get_main_queue(), &request, StartQueueOnMain);
#else
    StartQueueOnMain(&request);
#endif
    return request.ok;
}

static uint32_t OutputRate()
{
    uint32_t rate = static_cast<uint32_t>(std::llround(RhHostAudioOutputRate()));
    if (rate < 8000)
        rate = 48000;
    return rate;
}

static void LogDspPath()
{
    const bool hle = Config::Get(Config::MAIN_DSP_HLE);
    if (hle) {
        AudioLog("dolphin: DSP HLE, mixer kept\n");
        return;
    }
    const std::string user_rom = File::GetUserPath(D_GCUSER_IDX) + "dsp_rom.bin";
    const std::string sys_rom = File::GetSysDirectory() + "/GC/dsp_rom.bin";
    if (!File::Exists(user_rom) && !File::Exists(sys_rom)) {
        AudioLog("dolphin: DSP LLE audio init failed: dsp_rom.bin is not in the GC user folder or the Sys/GC folder\n");
        return;
    }
    AudioLog("dolphin: DSP LLE\n");
}

static void AudioWatcher()
{
    g_audio_done.store(false, std::memory_order_release);
    LogDspPath();

#if defined(_WIN32)
    // This dolphin build already has exclusive WASAPI. A second shared-mode
    // pull would take the samples that backend is mixing.
    if (Config::Get(Config::MAIN_AUDIO_BACKEND) == "WASAPI (Exclusive Mode)") {
        AudioLog("dolphin: Dolphin WASAPI exclusive output\n");
        g_audio_done.store(true, std::memory_order_release);
        return;
    }
#endif

    Mixer* mixer = nullptr;
    for (int i = 0; i < 1200 && g_audio_run.load(std::memory_order_acquire); i++) {
        const Core::State state = Core::GetState(Core::System::GetInstance());
        mixer = DolphinMixer();
        if (mixer && (state == Core::State::Running || state == Core::State::Paused))
            break;
        if (state == Core::State::Uninitialized && i > 80) {
            AudioLog("dolphin: audio init failed, core is not running\n");
            mixer = nullptr;
            break;
        }
        if (state == Core::State::Stopping) {
            mixer = nullptr;
            break;
        }
        mixer = nullptr;
        std::this_thread::sleep_for(std::chrono::milliseconds(25));
    }

    if (mixer && g_audio_run.load(std::memory_order_acquire)) {
        const uint32_t rate = OutputRate();
        g_audio_rate.store(rate, std::memory_order_release);
        mixer->SetSampleRate(rate);

        // One pull before the queue starts, so a silent queue is not confused
        // with a mixer that is still discarding samples.
        int16_t probe[512 * 2];
        int probe_peak = 0;
        for (int i = 0; i < 15 && g_audio_run.load(std::memory_order_acquire); i++) {
            if (mixer->GetSampleRate() != rate)
                mixer->SetSampleRate(rate);
            std::memset(probe, 0, sizeof probe);
            mixer->Mix(probe, 512);
            probe_peak = PeakOf(probe, 512);
            if (probe_peak > 0)
                break;
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
            mixer = DolphinMixer();
            if (!mixer)
                break;
        }
        AudioLog("dolphin: mixer pull peak %d at %u Hz\n", probe_peak, rate);

        int started = 0;
        if (mixer && g_audio_run.load(std::memory_order_acquire)) {
            for (int attempt = 0; attempt < 3 && g_audio_run.load(std::memory_order_acquire); attempt++) {
                if (mixer->GetSampleRate() != rate)
                    mixer->SetSampleRate(rate);
                started = StartQueue(rate);
                if (started)
                    break;
                AudioLog("dolphin: %s failed (attempt %d)\n", OutputLabel(), attempt + 1);
                std::this_thread::sleep_for(std::chrono::milliseconds(200));
                mixer = DolphinMixer();
                if (!mixer)
                    break;
            }
        }
        if (!started)
            AudioLog("dolphin: %s failed\n", OutputLabel());

        for (int i = 0; i < 30 && started && g_audio_run.load(std::memory_order_acquire); i++) {
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
            const int live = g_queue_peak.load(std::memory_order_relaxed);
            if (live > 0) {
                AudioLog("dolphin: queue received mixer audio, peak %d\n", live);
                break;
            }
        }
        if (started && g_queue_peak.load(std::memory_order_relaxed) == 0 && g_audio_run.load(std::memory_order_acquire))
            AudioLog("dolphin: queue is running, mixer peak still 0\n");
    } else if (g_audio_run.load(std::memory_order_acquire)) {
        AudioLog("dolphin: audio init failed, no mixer (rate stayed 0, samples dropped)\n");
    }

    g_audio_done.store(true, std::memory_order_release);
}

static void StartDolphinAudio()
{
    if (g_audio_thread.joinable())
        g_audio_thread.join();
    g_queue_peak.store(0, std::memory_order_relaxed);
    g_audio_run.store(true, std::memory_order_release);
    g_audio_done.store(false, std::memory_order_release);
    g_audio_thread = std::thread(AudioWatcher);
}

static void StopDolphinAudio()
{
    g_audio_run.store(false, std::memory_order_release);
#if defined(__APPLE__)
    // The watcher can be blocked in dispatch_sync to this thread. Pump the
    // run loop so that hop can finish, then join. WASAPI starts on the watcher.
    if (pthread_main_np()) {
        const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(3);
        while (!g_audio_done.load(std::memory_order_acquire) && std::chrono::steady_clock::now() < deadline)
            CFRunLoopRunInMode(kCFRunLoopDefaultMode, 0.02, false);
    }
#endif
    if (g_audio_thread.joinable())
        g_audio_thread.join();
    // The watcher has left Mix and will not start the output again.
    RhHostAudioStop();
}
#endif

static WindowSystemType HostType(int host)
{
    if (host == RH_HOST_ANDROID)
        return WindowSystemType::Android;
    if (host == RH_HOST_WINDOWS)
        return WindowSystemType::Windows;
    if (host == RH_HOST_MACOS)
        return WindowSystemType::MacOS;
    return WindowSystemType::Headless;
}

static void SetError(char* error, int error_len, const char* message)
{
    if (!error || error_len <= 0)
        return;
    if (!message) {
        error[0] = 0;
        return;
    }
    std::strncpy(error, message, static_cast<size_t>(error_len) - 1);
    error[error_len - 1] = 0;
}

struct DolphinBoot {
    const char* game;
    void* surface;
    const char* save_dir;
    int host;
    char* error;
    int error_len;
    int ok;
};

static void BootCoreOnMain(void* raw)
{
    auto* request = static_cast<DolphinBoot*>(raw);
#if defined(__ANDROID__)
    if (!g_resources_ready) {
        const char* resources = std::getenv("RH_DOLPHIN_RESOURCES");
        if (!resources || !resources[0] || !File::IsDirectory(resources)) {
            SetError(request->error, request->error_len, "Dolphin's bundled resource directory is unavailable.");
            return;
        }
        File::SetSysDirectory(resources);
        g_resources_ready = true;
    }
#endif
    UICommon::SetUserDirectory(std::string(request->save_dir));
    UICommon::CreateDirectories();
    if (!g_ready) {
#if defined(__ANDROID__)
        // The standalone Android frontend normally registers this callback.
        // The analytics object is constructed during CPU startup even when
        // reporting is disabled, so an empty std::function would abort.
        DolphinAnalytics::AndroidSetGetValFunc([](std::string) { return std::string{}; });
#endif
        UICommon::Init();
        g_ready = true;
    }
    DolphinApplyProfile(request->save_dir);
#if defined(__ANDROID__)
    Config::SetBaseOrCurrent(Config::MAIN_AUDIO_BACKEND, std::string("OpenSLES"));
    Config::SetBaseOrCurrent(Config::MAIN_ANALYTICS_ENABLED, false);
#endif

    WindowSystemInfo wsi(HostType(request->host), nullptr, request->surface, request->surface);
    if (!g_controllers) {
        UICommon::InitControllers(wsi);
        g_controllers = true;
    }
    auto boot = BootParameters::GenerateFromFile(std::string(request->game));
    if (!boot) {
        SetError(request->error, request->error_len, "Dolphin could not read the game.");
        return;
    }
    auto& system = Core::System::GetInstance();
    if (!BootManager::BootCore(system, std::move(boot), wsi)) {
        SetError(request->error, request->error_len, "Dolphin could not start the game.");
        return;
    }
    request->ok = 1;
}

extern "C" RH_DOLPHIN_EXPORT int rh_dolphin_core_start(const char* game, void* view, const char* save_dir, int host, char* error, int error_len)
{
    if (g_pump.joinable()) {
        SetError(error, error_len, "Dolphin is already running.");
        return 0;
    }
    DolphinBoot request{game, view, save_dir, host, error, error_len, 0};
#if defined(__APPLE__)
    if (pthread_main_np())
        BootCoreOnMain(&request);
    else
        dispatch_sync_f(dispatch_get_main_queue(), &request, BootCoreOnMain);
#else
    BootCoreOnMain(&request);
#endif
    if (!request.ok)
        return 0;
#if defined(__APPLE__) || defined(_WIN32)
    // Wait on a side thread. Sleeping here blocks the UI thread, and the
    // core cannot finish creating the mixer while that thread is blocked.
    StartDolphinAudio();
#endif

    g_pump_run.store(true);
    g_pump = std::thread([] {
        auto& running = Core::System::GetInstance();
        while (g_pump_run.load() && Core::IsRunningOrStarting(running)) {
            Core::HostDispatchJobs(running);
            std::this_thread::sleep_for(std::chrono::milliseconds(16));
        }
    });
    return 1;
}

extern "C" RH_DOLPHIN_EXPORT void rh_dolphin_pause(void)
{
    Core::SetState(Core::System::GetInstance(), Core::State::Paused);
}

extern "C" RH_DOLPHIN_EXPORT void rh_dolphin_resume(void)
{
    Core::SetState(Core::System::GetInstance(), Core::State::Running);
}

extern "C" RH_DOLPHIN_EXPORT void rh_dolphin_resize(void* surface)
{
    // Android EGL caches dimensions when the window surface is created.
    // Match the standalone Android frontend: queue a surface replacement,
    // which refreshes the EGL surface and its native-window dimensions.
    // A null surface is significant: Android destroys it on backgrounding or
    // some fullscreen/orientation transitions. Do not keep presenting to the
    // abandoned BufferQueue while waiting for the replacement window.
    if (g_presenter) g_presenter->ChangeSurface(surface);
}

extern "C" RH_DOLPHIN_EXPORT void rh_dolphin_stop(void)
{
#if defined(__APPLE__) || defined(_WIN32)
    // Stop the output before Shutdown destroys the mixer the callback reads.
    StopDolphinAudio();
#endif
    auto& system = Core::System::GetInstance();
    g_pump_run.store(false);
    Core::Stop(system);
    if (g_pump.joinable())
        g_pump.join();
    for (int i = 0; i < 400 && Core::IsRunningOrStarting(system); i++)
        std::this_thread::sleep_for(std::chrono::milliseconds(25));
    Core::Shutdown(system);
}
