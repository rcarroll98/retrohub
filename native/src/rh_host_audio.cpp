#include "rh_host_audio.h"

#if defined(_WIN32)

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <objbase.h>
#include <mmreg.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <endpointvolume.h>
#include <avrt.h>

#include <atomic>
#include <chrono>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <condition_variable>
#include <mutex>
#include <thread>

namespace {

constexpr unsigned kFrames = 512;

// MinGW's libuuid does not define the WASAPI IIDs. Local copies keep this
// file from colliding with a translation unit that does define them.
const GUID kClsidMmDeviceEnumerator = {0xBCDE0395, 0xE52F, 0x467C, {0x8E, 0x3D, 0xC4, 0x57, 0x92, 0x91, 0x69, 0x2E}};
const GUID kIidMmDeviceEnumerator = {0xA95664D2, 0x9614, 0x4F35, {0xA7, 0x46, 0xDE, 0x8D, 0xB6, 0x36, 0x17, 0xE6}};
const GUID kIidAudioClient = {0x1CB9AD4C, 0xDBFA, 0x4C32, {0xB1, 0x78, 0xC2, 0xF5, 0x68, 0xA7, 0x03, 0xB2}};
const GUID kIidAudioRenderClient = {0xF294ACFC, 0x3146, 0x4483, {0xA7, 0xBF, 0xAD, 0xDC, 0xA7, 0xC2, 0x60, 0xE2}};
const GUID kIidSimpleAudioVolume = {0x87CE5498, 0x68D6, 0x44E5, {0x92, 0x15, 0x6D, 0xA4, 0x7E, 0xF8, 0x83, 0xD8}};
const GUID kIidAudioEndpointVolume = {0x5CDF2C82, 0x841E, 0x4546, {0x97, 0x22, 0x0C, 0xF7, 0x40, 0x78, 0x22, 0x9A}};
const PROPERTYKEY kDeviceFriendlyName = {
    {0xA45C254E, 0xDF1C, 0x4EFD, {0x80, 0x20, 0x67, 0xD1, 0x46, 0xA8, 0x50, 0xE0}},
    14};

std::mutex g_mu;
std::mutex g_open_mu;
std::condition_variable g_open_cv;
std::atomic<int> g_open_state{-1};
std::atomic<int> g_live{0};
std::atomic<int> g_stop{0};
std::atomic<int> g_float{0};
RhAudioFill g_fill = nullptr;
void* g_ctx = nullptr;
HANDLE g_event = nullptr;
std::thread g_thread;

void HostLog(const char* fmt, ...)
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

struct ComApartment {
    HRESULT hr;
    ComApartment()
        : hr(CoInitializeEx(nullptr, COINIT_MULTITHREADED))
    {
    }
    ~ComApartment()
    {
        if (hr == S_OK || hr == S_FALSE)
            CoUninitialize();
    }
};

template <typename T>
void Release(T*& object)
{
    if (!object)
        return;
    object->Release();
    object = nullptr;
}

void PublishOpen(int ok)
{
    {
        std::lock_guard<std::mutex> lock(g_open_mu);
        g_open_state.store(ok, std::memory_order_release);
    }
    g_open_cv.notify_all();
}

int WaitOpen()
{
    std::unique_lock<std::mutex> lock(g_open_mu);
    g_open_cv.wait_for(lock, std::chrono::seconds(3), [] {
        return g_open_state.load(std::memory_order_acquire) >= 0;
    });
    return g_open_state.load(std::memory_order_acquire) == 1 ? 1 : 0;
}

IMMDevice* DefaultDevice()
{
    IMMDeviceEnumerator* enumerator = nullptr;
    HRESULT hr = CoCreateInstance(kClsidMmDeviceEnumerator, nullptr, CLSCTX_ALL,
        kIidMmDeviceEnumerator, reinterpret_cast<void**>(&enumerator));
    if (FAILED(hr) || !enumerator)
        return nullptr;
    IMMDevice* device = nullptr;
    hr = enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &device);
    Release(enumerator);
    if (FAILED(hr))
        return nullptr;
    return device;
}

void DeviceLabel(IMMDevice* device, char* name, size_t name_size, float* volume, int* have_volume)
{
    if (name && name_size)
        name[0] = 0;
    if (have_volume)
        *have_volume = 0;
    if (!device)
        return;

    IPropertyStore* store = nullptr;
    if (SUCCEEDED(device->OpenPropertyStore(STGM_READ, &store)) && store) {
        PROPVARIANT value;
        PropVariantInit(&value);
        if (SUCCEEDED(store->GetValue(kDeviceFriendlyName, &value))
            && value.vt == VT_LPWSTR && value.pwszVal && name && name_size) {
            WideCharToMultiByte(CP_UTF8, 0, value.pwszVal, -1, name, static_cast<int>(name_size), nullptr, nullptr);
        }
        PropVariantClear(&value);
        Release(store);
    }

    // This is the control the volume keys and the system slider write.
    IAudioEndpointVolume* endpoint = nullptr;
    if (SUCCEEDED(device->Activate(kIidAudioEndpointVolume, CLSCTX_ALL, nullptr, reinterpret_cast<void**>(&endpoint)))
        && endpoint) {
        float scalar = 0;
        if (SUCCEEDED(endpoint->GetMasterVolumeLevelScalar(&scalar)) && have_volume && volume) {
            *have_volume = 1;
            *volume = scalar;
        }
        Release(endpoint);
    }
}

void WriteFrames(BYTE* dest, unsigned frames, bool is_float)
{
    const unsigned frame_bytes = is_float ? static_cast<unsigned>(sizeof(float) * 2) : static_cast<unsigned>(sizeof(int16_t) * 2);
    if (!dest || !frames)
        return;
    if (!g_live.load(std::memory_order_acquire) || !g_fill) {
        std::memset(dest, 0, static_cast<size_t>(frames) * frame_bytes);
        return;
    }
    if (!is_float) {
        g_fill(g_ctx, reinterpret_cast<int16_t*>(dest), frames);
        return;
    }

    auto* out = reinterpret_cast<float*>(dest);
    unsigned done = 0;
    while (done < frames) {
        unsigned count = frames - done;
        if (count > kFrames)
            count = kFrames;
        int16_t scratch[kFrames * 2];
        g_fill(g_ctx, scratch, count);
        for (unsigned i = 0; i < count * 2; i++)
            out[done * 2 + i] = static_cast<float>(scratch[i]) * (1.0f / 32768.0f);
        done += count;
    }
}

WAVEFORMATEX StereoFormat(double sample_rate, bool is_float)
{
    WAVEFORMATEX format{};
    format.wFormatTag = is_float ? WAVE_FORMAT_IEEE_FLOAT : WAVE_FORMAT_PCM;
    format.nChannels = 2;
    format.nSamplesPerSec = static_cast<DWORD>(sample_rate);
    format.wBitsPerSample = is_float ? 32 : 16;
    format.nBlockAlign = format.nChannels * format.wBitsPerSample / 8;
    format.nAvgBytesPerSec = format.nSamplesPerSec * format.nBlockAlign;
    format.cbSize = 0;
    return format;
}

struct Stream {
    IMMDevice* device = nullptr;
    IAudioClient* client = nullptr;
    IAudioRenderClient* render = nullptr;
    UINT32 buffer_frames = 0;
    bool is_float = false;
};

void CloseStream(Stream& stream)
{
    if (stream.client)
        stream.client->Stop();
    Release(stream.render);
    Release(stream.client);
    Release(stream.device);
    stream.buffer_frames = 0;
}

HRESULT InitializeStream(Stream& stream, double sample_rate, bool is_float, HANDLE event)
{
    stream.is_float = is_float;
    stream.device = DefaultDevice();
    if (!stream.device)
        return E_FAIL;
    HRESULT hr = stream.device->Activate(kIidAudioClient, CLSCTX_ALL, nullptr, reinterpret_cast<void**>(&stream.client));
    if (FAILED(hr) || !stream.client)
        return FAILED(hr) ? hr : E_FAIL;

    // Shared mode plus autoconvert accepts stereo at the device rate the same
    // way AudioQueue accepts an int16 or float stream on the default device.
    const DWORD flags = AUDCLNT_STREAMFLAGS_EVENTCALLBACK
        | AUDCLNT_STREAMFLAGS_NOPERSIST
        | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
        | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
    const WAVEFORMATEX format = StereoFormat(sample_rate, is_float);
    const REFERENCE_TIME duration = 30 * 10000;
    hr = stream.client->Initialize(AUDCLNT_SHAREMODE_SHARED, flags, duration, 0, &format, nullptr);
    if (hr == AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED) {
        UINT32 aligned = 0;
        if (SUCCEEDED(stream.client->GetBufferSize(&aligned)) && aligned) {
            const REFERENCE_TIME retry = static_cast<REFERENCE_TIME>(
                (10000000.0 * static_cast<double>(aligned) / sample_rate) + 0.5);
            Release(stream.client);
            hr = stream.device->Activate(kIidAudioClient, CLSCTX_ALL, nullptr, reinterpret_cast<void**>(&stream.client));
            if (FAILED(hr) || !stream.client)
                return FAILED(hr) ? hr : E_FAIL;
            hr = stream.client->Initialize(AUDCLNT_SHAREMODE_SHARED, flags, retry, 0, &format, nullptr);
        }
    }
    if (FAILED(hr))
        return hr;

    hr = stream.client->SetEventHandle(event);
    if (FAILED(hr))
        return hr;
    hr = stream.client->GetService(kIidAudioRenderClient, reinterpret_cast<void**>(&stream.render));
    if (FAILED(hr) || !stream.render)
        return FAILED(hr) ? hr : E_FAIL;
    hr = stream.client->GetBufferSize(&stream.buffer_frames);
    if (FAILED(hr) || stream.buffer_frames == 0)
        return FAILED(hr) ? hr : E_FAIL;

    // Unity session gain. Endpoint volume stays the system slider.
    ISimpleAudioVolume* session = nullptr;
    if (SUCCEEDED(stream.client->GetService(kIidSimpleAudioVolume, reinterpret_cast<void**>(&session))) && session) {
        session->SetMasterVolume(1.0f, nullptr);
        session->SetMute(FALSE, nullptr);
        Release(session);
    }

    BYTE* data = nullptr;
    hr = stream.render->GetBuffer(stream.buffer_frames, &data);
    if (FAILED(hr))
        return hr;
    WriteFrames(data, stream.buffer_frames, is_float);
    return stream.render->ReleaseBuffer(stream.buffer_frames, 0);
}

void RenderLoop(Stream& stream)
{
    DWORD task = 0;
    HANDLE mmcss = AvSetMmThreadCharacteristicsW(L"Pro Audio", &task);
    while (!g_stop.load(std::memory_order_acquire)) {
        const DWORD waited = WaitForSingleObject(g_event, 200);
        if (g_stop.load(std::memory_order_acquire))
            break;
        if (waited != WAIT_OBJECT_0)
            continue;
        UINT32 padding = 0;
        if (FAILED(stream.client->GetCurrentPadding(&padding)))
            break;
        if (padding >= stream.buffer_frames)
            continue;
        const UINT32 frames = stream.buffer_frames - padding;
        BYTE* data = nullptr;
        if (FAILED(stream.render->GetBuffer(frames, &data)) || !data)
            break;
        WriteFrames(data, frames, stream.is_float);
        if (FAILED(stream.render->ReleaseBuffer(frames, 0)))
            break;
    }
    if (mmcss)
        AvRevertMmThreadCharacteristics(mmcss);
}

void AudioThread(double sample_rate, const char* tag)
{
    ComApartment com;
    Stream stream;
    int started = 0;
    if (SUCCEEDED(com.hr) || com.hr == RPC_E_CHANGED_MODE) {
        HRESULT hr = InitializeStream(stream, sample_rate, false, g_event);
        if (FAILED(hr)) {
            HostLog("%s: WASAPI int16 stream was rejected (0x%08lX), trying float\n",
                tag ? tag : "retrohub", static_cast<unsigned long>(hr));
            CloseStream(stream);
            hr = InitializeStream(stream, sample_rate, true, g_event);
        }
        if (SUCCEEDED(hr)) {
            g_float.store(stream.is_float ? 1 : 0, std::memory_order_release);
            g_live.store(1, std::memory_order_release);
            hr = stream.client->Start();
        }
        if (SUCCEEDED(hr)) {
            char name[128];
            float volume = 0;
            int have_volume = 0;
            DeviceLabel(stream.device, name, sizeof name, &volume, &have_volume);
            const char* kind = stream.is_float ? "float" : "int16";
            if (have_volume) {
                HostLog("%s: WASAPI default output %.0f Hz %s on '%s', system volume %.2f\n",
                    tag ? tag : "retrohub", sample_rate, kind, name[0] ? name : "default", static_cast<double>(volume));
            } else {
                HostLog("%s: WASAPI default output %.0f Hz %s on '%s', system volume on the default device\n",
                    tag ? tag : "retrohub", sample_rate, kind, name[0] ? name : "default");
            }
            started = 1;
            PublishOpen(1);
            RenderLoop(stream);
        } else {
            HostLog("%s: WASAPI default output failed (0x%08lX)\n",
                tag ? tag : "retrohub", static_cast<unsigned long>(hr));
        }
    } else {
        HostLog("%s: WASAPI default output failed (0x%08lX)\n",
            tag ? tag : "retrohub", static_cast<unsigned long>(com.hr));
    }
    g_live.store(0, std::memory_order_release);
    CloseStream(stream);
    if (!started)
        PublishOpen(0);
}

void StopUnlocked()
{
    g_live.store(0, std::memory_order_release);
    g_stop.store(1, std::memory_order_release);
    if (g_event)
        SetEvent(g_event);
    if (g_thread.joinable())
        g_thread.join();
    if (g_event) {
        CloseHandle(g_event);
        g_event = nullptr;
    }
    g_float.store(0, std::memory_order_release);
    g_fill = nullptr;
    g_ctx = nullptr;
}

}  // namespace

double RhHostAudioOutputRate(void)
{
    ComApartment com;
    if (FAILED(com.hr) && com.hr != RPC_E_CHANGED_MODE)
        return 48000.0;
    IMMDevice* device = DefaultDevice();
    if (!device)
        return 48000.0;
    IAudioClient* client = nullptr;
    HRESULT hr = device->Activate(kIidAudioClient, CLSCTX_ALL, nullptr, reinterpret_cast<void**>(&client));
    Release(device);
    if (FAILED(hr) || !client)
        return 48000.0;
    WAVEFORMATEX* mix = nullptr;
    hr = client->GetMixFormat(&mix);
    Release(client);
    double rate = 48000.0;
    if (SUCCEEDED(hr) && mix) {
        rate = static_cast<double>(mix->nSamplesPerSec);
        if (rate < 8000.0 || rate > 384000.0)
            rate = 48000.0;
    }
    if (mix)
        CoTaskMemFree(mix);
    return rate;
}

int RhHostAudioStart(double sample_rate, RhAudioFill fill, void* ctx, const char* tag)
{
    std::lock_guard<std::mutex> lock(g_mu);
    StopUnlocked();
    if (!fill)
        return 0;
    if (sample_rate < 8000.0 || sample_rate > 384000.0)
        sample_rate = RhHostAudioOutputRate();

    g_fill = fill;
    g_ctx = ctx;
    g_stop.store(0, std::memory_order_release);
    g_live.store(0, std::memory_order_release);
    g_float.store(0, std::memory_order_release);
    g_open_state.store(-1, std::memory_order_release);
    g_event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (!g_event) {
        g_fill = nullptr;
        g_ctx = nullptr;
        return 0;
    }

    g_thread = std::thread(AudioThread, sample_rate, tag ? tag : "retrohub");
    const int ok = WaitOpen();
    if (!ok)
        StopUnlocked();
    return ok;
}

void RhHostAudioStop(void)
{
    std::lock_guard<std::mutex> lock(g_mu);
    StopUnlocked();
}

#endif
