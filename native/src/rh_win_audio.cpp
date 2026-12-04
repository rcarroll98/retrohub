// Windows playback for the PSP host. PPSSPP's WindowsAudio.cpp is not linked:
// it would define System_CreateAudioBackend again. The core still mixes
// 44100 Hz stereo and calls System_AudioPushSamples. This file is the device.

#include "rh_host_audio.h"

#include <atomic>
#include <condition_variable>
#include <cstdarg>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <thread>
#include <vector>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif

#include <objbase.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <mmreg.h>
#include <propsys.h>

namespace {

constexpr REFERENCE_TIME kBufferDuration = 400000; // 40 ms, in 100 ns units

const GUID kSubtypePcm = { 0x00000001, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71 } };
const GUID kSubtypeFloat = { 0x00000003, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71 } };
// PKEY_Device_FriendlyName
const PROPERTYKEY kFriendlyName = {
    { 0xa45c254e, 0xdf1c, 0x4efd, { 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0 } },
    14
};

struct Gate {
    std::mutex mu;
    std::condition_variable cv;
    int ok = 0;
    bool done = false;
};

struct Stream {
    std::atomic<int> run{0};
    HANDLE event = nullptr;
    IAudioClient* client = nullptr;
    IAudioRenderClient* render = nullptr;
    UINT32 buffer_frames = 0;
    int out_channels = 2;
    int out_rate = 44100;
    bool out_float = false;
    bool direct = true;
    double src_rate = 44100.0;
    RhAudioFill fill = nullptr;
    void* ctx = nullptr;
    std::vector<int16_t> src;
    size_t src_read = 0;
    double src_pos = 0.0;
    std::atomic<int> heard{0};
    std::atomic<int> callbacks{0};
    char tag[32]{};
};

std::mutex g_mu;
std::thread g_thread;
Stream* g_stream = nullptr;

void Log(const char* tag, const char* fmt, ...)
{
    char body[512];
    va_list ap;
    va_start(ap, fmt);
    std::vsnprintf(body, sizeof body, fmt, ap);
    va_end(ap);
    std::fprintf(stderr, "%s: %s\n", tag && tag[0] ? tag : "retrohub", body);
    std::fflush(stderr);
}

int Clamp16(double sample)
{
    if (sample > 32767.0)
        return 32767;
    if (sample < -32768.0)
        return -32768;
    return static_cast<int>(sample);
}

bool IsExtensible(const WAVEFORMATEX* format)
{
    return format
        && format->wFormatTag == WAVE_FORMAT_EXTENSIBLE
        && format->cbSize >= static_cast<WORD>(sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX));
}

bool IsPcm16(const WAVEFORMATEX* format)
{
    if (!format || format->wBitsPerSample != 16)
        return false;
    if (format->wFormatTag == WAVE_FORMAT_PCM)
        return true;
    if (!IsExtensible(format))
        return false;
    const auto* ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(format);
    return IsEqualGUID(ext->SubFormat, kSubtypePcm) != 0;
}

bool IsFloat32(const WAVEFORMATEX* format)
{
    if (!format || format->wBitsPerSample != 32)
        return false;
    if (format->wFormatTag == WAVE_FORMAT_IEEE_FLOAT)
        return true;
    if (!IsExtensible(format))
        return false;
    const auto* ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(format);
    return IsEqualGUID(ext->SubFormat, kSubtypeFloat) != 0;
}

void DeviceName(IMMDevice* device, char* name, size_t name_size)
{
    if (!name || name_size == 0)
        return;
    name[0] = 0;
    if (!device)
        return;
    IPropertyStore* store = nullptr;
    if (FAILED(device->OpenPropertyStore(STGM_READ, &store)) || !store)
        return;
    PROPVARIANT value;
    PropVariantInit(&value);
    if (SUCCEEDED(store->GetValue(kFriendlyName, &value)) && value.vt == VT_LPWSTR && value.pwszVal) {
        WideCharToMultiByte(CP_UTF8, 0, value.pwszVal, -1, name, static_cast<int>(name_size), nullptr, nullptr);
        name[name_size - 1] = 0;
    }
    PropVariantClear(&value);
    store->Release();
}

void NotePeak(Stream* stream, const int16_t* samples, unsigned frames)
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
    if (peak > 0 && stream->heard.exchange(1, std::memory_order_relaxed) == 0)
        Log(stream->tag, "WASAPI received samples, peak %d", peak);
}

size_t AvailableFrames(const Stream* stream)
{
    const size_t frames = stream->src.size() / 2;
    if (stream->src_read >= frames)
        return 0;
    return frames - stream->src_read;
}

void PullSource(Stream* stream, size_t frames_needed)
{
    while (AvailableFrames(stream) < frames_needed) {
        int16_t chunk[512 * 2];
        if (stream->fill)
            stream->fill(stream->ctx, chunk, 512);
        else
            std::memset(chunk, 0, sizeof chunk);
        stream->src.insert(stream->src.end(), chunk, chunk + 512 * 2);
    }
}

void Resample(Stream* stream, int16_t* dst, unsigned frames)
{
    const double step = stream->src_rate / static_cast<double>(stream->out_rate);
    const double end = stream->src_pos + static_cast<double>(frames) * step;
    PullSource(stream, static_cast<size_t>(end) + 2);
    for (unsigned i = 0; i < frames; i++) {
        const double position = stream->src_pos + static_cast<double>(i) * step;
        const size_t index = static_cast<size_t>(position);
        const double frac = position - static_cast<double>(index);
        const size_t base = (stream->src_read + index) * 2;
        const int left0 = stream->src[base];
        const int right0 = stream->src[base + 1];
        const int left1 = stream->src[base + 2];
        const int right1 = stream->src[base + 3];
        dst[i * 2] = static_cast<int16_t>(Clamp16(left0 + (left1 - left0) * frac));
        dst[i * 2 + 1] = static_cast<int16_t>(Clamp16(right0 + (right1 - right0) * frac));
    }
    const double next = stream->src_pos + static_cast<double>(frames) * step;
    const size_t drop = static_cast<size_t>(next);
    stream->src_pos = next - static_cast<double>(drop);
    stream->src_read += drop;
    if (stream->src_read > 4096) {
        stream->src.erase(stream->src.begin(), stream->src.begin() + static_cast<std::ptrdiff_t>(stream->src_read * 2));
        stream->src_read = 0;
    }
}

void WriteFrames(Stream* stream, BYTE* dest, UINT32 frames)
{
    if (!dest || frames == 0)
        return;
    if (stream->direct) {
        if (stream->fill)
            stream->fill(stream->ctx, reinterpret_cast<int16_t*>(dest), frames);
        else
            std::memset(dest, 0, static_cast<size_t>(frames) * 4);
        NotePeak(stream, reinterpret_cast<int16_t*>(dest), frames);
        return;
    }

    std::vector<int16_t> stereo(static_cast<size_t>(frames) * 2);
    Resample(stream, stereo.data(), frames);
    NotePeak(stream, stereo.data(), frames);
    const int channels = stream->out_channels;
    if (stream->out_float) {
        auto* out = reinterpret_cast<float*>(dest);
        for (UINT32 i = 0; i < frames; i++) {
            const float left = static_cast<float>(stereo[i * 2]) / 32768.0f;
            const float right = static_cast<float>(stereo[i * 2 + 1]) / 32768.0f;
            for (int channel = 0; channel < channels; channel++)
                out[i * static_cast<UINT32>(channels) + channel] = 0.f;
            if (channels == 1)
                out[i] = (left + right) * 0.5f;
            else {
                out[i * static_cast<UINT32>(channels)] = left;
                out[i * static_cast<UINT32>(channels) + 1] = right;
            }
        }
        return;
    }

    auto* out = reinterpret_cast<int16_t*>(dest);
    for (UINT32 i = 0; i < frames; i++) {
        for (int channel = 0; channel < channels; channel++)
            out[i * static_cast<UINT32>(channels) + channel] = 0;
        if (channels == 1) {
            const int mixed = (static_cast<int>(stereo[i * 2]) + static_cast<int>(stereo[i * 2 + 1])) / 2;
            out[i] = static_cast<int16_t>(mixed);
        } else {
            out[i * static_cast<UINT32>(channels)] = stereo[i * 2];
            out[i * static_cast<UINT32>(channels) + 1] = stereo[i * 2 + 1];
        }
    }
}

void ReleaseClient(Stream* stream)
{
    if (stream->render) {
        stream->render->Release();
        stream->render = nullptr;
    }
    if (stream->client) {
        stream->client->Release();
        stream->client = nullptr;
    }
}

bool UseMixFormat(Stream* stream, IAudioClient* client, WAVEFORMATEX* mix, const char* tag, HRESULT convert_hr)
{
    if (!mix || mix->nChannels < 1 || mix->nChannels > 8 || mix->nSamplesPerSec < 8000 || mix->nSamplesPerSec > 384000
        || (!IsFloat32(mix) && !IsPcm16(mix))) {
        Log(tag, "WASAPI could not convert 44100 Hz int16 (0x%08lx) and the device mix format is unsupported", static_cast<unsigned long>(convert_hr));
        return false;
    }
    const HRESULT hr = client->Initialize(
        AUDCLNT_SHAREMODE_SHARED,
        AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
        kBufferDuration,
        0,
        mix,
        nullptr);
    if (FAILED(hr)) {
        Log(tag, "WASAPI mix-format init failed (0x%08lx)", static_cast<unsigned long>(hr));
        return false;
    }
    stream->direct = false;
    stream->out_float = IsFloat32(mix);
    stream->out_channels = mix->nChannels;
    stream->out_rate = static_cast<int>(mix->nSamplesPerSec);
    return true;
}

bool OpenStream(Stream* stream, const char* tag)
{
    IMMDeviceEnumerator* enumerator = nullptr;
    HRESULT hr = CoCreateInstance(
        __uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
        __uuidof(IMMDeviceEnumerator), reinterpret_cast<void**>(&enumerator));
    if (FAILED(hr) || !enumerator) {
        Log(tag, "WASAPI device enumerator failed (0x%08lx)", hr);
        return false;
    }

    IMMDevice* device = nullptr;
    hr = enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &device);
    if (FAILED(hr) || !device) {
        Log(tag, "WASAPI default render device failed (0x%08lx)", hr);
        enumerator->Release();
        return false;
    }

    char name[128] = {};
    DeviceName(device, name, sizeof name);

    IAudioClient* client = nullptr;
    hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(&client));
    if (FAILED(hr) || !client) {
        Log(tag, "WASAPI activate failed (0x%08lx)", hr);
        device->Release();
        enumerator->Release();
        return false;
    }

    WAVEFORMATEX* mix = nullptr;
    const HRESULT mix_hr = client->GetMixFormat(&mix);
    const double mix_rate = SUCCEEDED(mix_hr) && mix ? static_cast<double>(mix->nSamplesPerSec) : 0.0;
    const int mix_channels = SUCCEEDED(mix_hr) && mix ? mix->nChannels : 0;

    stream->event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (!stream->event) {
        Log(tag, "WASAPI event failed");
        if (mix)
            CoTaskMemFree(mix);
        client->Release();
        device->Release();
        enumerator->Release();
        return false;
    }

    WAVEFORMATEX format{};
    format.wFormatTag = WAVE_FORMAT_PCM;
    format.nChannels = 2;
    format.nSamplesPerSec = static_cast<DWORD>(stream->src_rate);
    format.wBitsPerSample = 16;
    format.nBlockAlign = 4;
    format.nAvgBytesPerSec = format.nSamplesPerSec * format.nBlockAlign;

    const DWORD convert_flags = static_cast<DWORD>(AUDCLNT_STREAMFLAGS_EVENTCALLBACK)
        | static_cast<DWORD>(AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM)
        | static_cast<DWORD>(AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY);
    const HRESULT rejected = client->Initialize(AUDCLNT_SHAREMODE_SHARED, convert_flags, kBufferDuration, 0, &format, nullptr);
    if (SUCCEEDED(rejected)) {
        stream->direct = true;
        stream->out_float = false;
        stream->out_channels = 2;
        stream->out_rate = static_cast<int>(stream->src_rate);
    } else {
        Log(tag, "WASAPI 44100 Hz int16 stream was rejected (0x%08lx), trying the device mix format", static_cast<unsigned long>(rejected));
        client->Release();
        client = nullptr;
        hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(&client));
        if (FAILED(hr) || !client)
            Log(tag, "WASAPI reactivate failed (0x%08lx)", static_cast<unsigned long>(hr));
        else if (!UseMixFormat(stream, client, mix, tag, rejected)) {
            client->Release();
            client = nullptr;
        }
        if (!client) {
            CloseHandle(stream->event);
            stream->event = nullptr;
            if (mix)
                CoTaskMemFree(mix);
            device->Release();
            enumerator->Release();
            return false;
        }
    }

    hr = client->GetBufferSize(&stream->buffer_frames);
    if (FAILED(hr) || stream->buffer_frames == 0) {
        Log(tag, "WASAPI buffer size failed (0x%08lx)", hr);
        client->Release();
        CloseHandle(stream->event);
        stream->event = nullptr;
        if (mix)
            CoTaskMemFree(mix);
        device->Release();
        enumerator->Release();
        return false;
    }
    hr = client->SetEventHandle(stream->event);
    if (FAILED(hr)) {
        Log(tag, "WASAPI event handle failed (0x%08lx)", hr);
        client->Release();
        CloseHandle(stream->event);
        stream->event = nullptr;
        if (mix)
            CoTaskMemFree(mix);
        device->Release();
        enumerator->Release();
        return false;
    }
    hr = client->GetService(__uuidof(IAudioRenderClient), reinterpret_cast<void**>(&stream->render));
    if (FAILED(hr) || !stream->render) {
        Log(tag, "WASAPI render client failed (0x%08lx)", hr);
        client->Release();
        CloseHandle(stream->event);
        stream->event = nullptr;
        if (mix)
            CoTaskMemFree(mix);
        device->Release();
        enumerator->Release();
        return false;
    }

    stream->client = client;
    BYTE* primed = nullptr;
    if (SUCCEEDED(stream->render->GetBuffer(stream->buffer_frames, &primed)) && primed) {
        WriteFrames(stream, primed, stream->buffer_frames);
        stream->render->ReleaseBuffer(stream->buffer_frames, 0);
    }
    hr = stream->client->Start();
    if (FAILED(hr)) {
        Log(tag, "WASAPI start failed (0x%08lx)", hr);
        ReleaseClient(stream);
        CloseHandle(stream->event);
        stream->event = nullptr;
        if (mix)
            CoTaskMemFree(mix);
        device->Release();
        enumerator->Release();
        return false;
    }

    Log(tag, "WASAPI default output %.0f Hz %s on '%s', device mix %.0f Hz %d ch",
        stream->src_rate,
        stream->direct ? "int16" : (stream->out_float ? "float" : "pcm16"),
        name[0] ? name : "default",
        mix_rate,
        mix_channels);
    if (mix)
        CoTaskMemFree(mix);
    device->Release();
    enumerator->Release();
    return true;
}

void Loop(Stream* stream)
{
    bool logged = false;
    while (stream->run.load(std::memory_order_acquire)) {
        const DWORD wait = WaitForSingleObject(stream->event, 200);
        if (!stream->run.load(std::memory_order_acquire))
            break;
        if (wait != WAIT_OBJECT_0)
            continue;

        UINT32 padding = 0;
        HRESULT hr = stream->client->GetCurrentPadding(&padding);
        if (FAILED(hr)) {
            Log(stream->tag, "WASAPI padding failed (0x%08lx)", hr);
            break;
        }
        if (padding >= stream->buffer_frames)
            continue;
        const UINT32 frames = stream->buffer_frames - padding;
        BYTE* dest = nullptr;
        hr = stream->render->GetBuffer(frames, &dest);
        if (FAILED(hr) || !dest) {
            Log(stream->tag, "WASAPI GetBuffer failed (0x%08lx)", hr);
            break;
        }
        WriteFrames(stream, dest, frames);
        hr = stream->render->ReleaseBuffer(frames, 0);
        if (FAILED(hr)) {
            Log(stream->tag, "WASAPI ReleaseBuffer failed (0x%08lx)", hr);
            break;
        }
        const int n = stream->callbacks.fetch_add(1, std::memory_order_relaxed);
        if (!logged && n == 0) {
            logged = true;
            Log(stream->tag, "WASAPI callback running");
        }
    }
}

void ThreadMain(Stream* stream, Gate* gate)
{
    const HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    const bool com_owned = com == S_OK;
    const bool opened = SUCCEEDED(com) && OpenStream(stream, stream->tag);
    if (FAILED(com))
        Log(stream->tag, "WASAPI COM init failed (0x%08lx)", static_cast<unsigned long>(com));
    {
        std::lock_guard<std::mutex> lock(gate->mu);
        gate->ok = opened ? 1 : 0;
        gate->done = true;
    }
    gate->cv.notify_all();
    if (opened) {
        Loop(stream);
        // Leave the event handle for the thread that joins us. Closing it
        // here races with that thread's SetEvent.
        if (stream->client)
            stream->client->Stop();
        ReleaseClient(stream);
    }
    if (com_owned)
        CoUninitialize();
}

void StopUnlocked()
{
    Stream* stream = g_stream;
    if (stream)
        stream->run.store(0, std::memory_order_release);
    if (stream && stream->event)
        SetEvent(stream->event);
    if (g_thread.joinable())
        g_thread.join();
    if (stream && stream->event) {
        CloseHandle(stream->event);
        stream->event = nullptr;
    }
    delete stream;
    g_stream = nullptr;
}

}  // namespace

double RhHostAudioOutputRate(void)
{
    const HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    const bool com_owned = com == S_OK;
    double rate = 48000.0;
    IMMDeviceEnumerator* enumerator = nullptr;
    if ((SUCCEEDED(com) || com == S_FALSE)
        && SUCCEEDED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, __uuidof(IMMDeviceEnumerator), reinterpret_cast<void**>(&enumerator)))
        && enumerator) {
        IMMDevice* device = nullptr;
        if (SUCCEEDED(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &device)) && device) {
            IAudioClient* client = nullptr;
            if (SUCCEEDED(device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(&client))) && client) {
                WAVEFORMATEX* mix = nullptr;
                if (SUCCEEDED(client->GetMixFormat(&mix)) && mix && mix->nSamplesPerSec >= 8000 && mix->nSamplesPerSec <= 384000)
                    rate = static_cast<double>(mix->nSamplesPerSec);
                if (mix)
                    CoTaskMemFree(mix);
                client->Release();
            }
            device->Release();
        }
        enumerator->Release();
    }
    if (com_owned)
        CoUninitialize();
    return rate;
}

int RhHostAudioStart(double sample_rate, RhAudioFill fill, void* ctx, const char* tag)
{
    std::lock_guard<std::mutex> lock(g_mu);
    StopUnlocked();
    if (!fill)
        return 0;
    if (sample_rate < 8000.0 || sample_rate > 384000.0)
        sample_rate = 44100.0;

    auto* stream = new Stream();
    stream->run.store(1, std::memory_order_release);
    stream->fill = fill;
    stream->ctx = ctx;
    stream->src_rate = sample_rate;
    stream->out_rate = static_cast<int>(sample_rate);
    std::snprintf(stream->tag, sizeof stream->tag, "%s", tag && tag[0] ? tag : "retrohub");

    Gate gate;
    g_thread = std::thread(ThreadMain, stream, &gate);
    {
        std::unique_lock<std::mutex> wait(gate.mu);
        gate.cv.wait(wait, [&gate] { return gate.done; });
    }
    if (!gate.ok) {
        if (g_thread.joinable())
            g_thread.join();
        if (stream->event) {
            CloseHandle(stream->event);
            stream->event = nullptr;
        }
        delete stream;
        return 0;
    }
    g_stream = stream;
    return 1;
}

void RhHostAudioStop(void)
{
    std::lock_guard<std::mutex> lock(g_mu);
    StopUnlocked();
}
