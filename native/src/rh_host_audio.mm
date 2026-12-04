#include "rh_host_audio.h"

#include <atomic>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>

#include <AudioToolbox/AudioHardwareService.h>
#include <AudioToolbox/AudioQueue.h>
#include <CoreAudio/AudioHardware.h>
#include <Foundation/Foundation.h>
#include <objc/message.h>

namespace {

constexpr unsigned kBuffers = 3;
constexpr unsigned kFrames = 512;

AudioQueueRef g_queue = nullptr;
std::atomic<int> g_live{0};
std::atomic<int> g_float{0};
RhAudioFill g_fill = nullptr;
void* g_ctx = nullptr;
std::atomic<int> g_session_once{0};
std::mutex g_mu;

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
        return;
    char path[768];
    std::snprintf(path, sizeof path, "%s/retrohub-dolphin-audio.log", home);
    if (FILE* file = std::fopen(path, "a")) {
        std::fputs(line, file);
        std::fclose(file);
    }
}

void LogStatus(const char* tag, const char* what, OSStatus status)
{
    char code[5] = {};
    const uint32_t bits = static_cast<uint32_t>(status);
    code[0] = static_cast<char>((bits >> 24) & 0xff);
    code[1] = static_cast<char>((bits >> 16) & 0xff);
    code[2] = static_cast<char>((bits >> 8) & 0xff);
    code[3] = static_cast<char>(bits & 0xff);
    bool text = true;
    for (int i = 0; i < 4; i++) {
        if (code[i] < 32 || code[i] > 126)
            text = false;
    }
    if (text)
        HostLog("%s: %s failed (%d / '%s')\n", tag ? tag : "retrohub", what, static_cast<int>(status), code);
    else
        HostLog("%s: %s failed (%d)\n", tag ? tag : "retrohub", what, static_cast<int>(status));
}

AudioObjectPropertyElement HostElement()
{
    // Same value as the old Master element. The menu-bar volume uses this element.
    return kAudioObjectPropertyElementMain;
}

AudioObjectID DefaultOutputDevice()
{
    AudioObjectID device = kAudioObjectUnknown;
    UInt32 size = sizeof(device);
    const AudioObjectPropertyAddress address = {
        kAudioHardwarePropertyDefaultOutputDevice,
        kAudioObjectPropertyScopeGlobal,
        HostElement(),
    };
    if (AudioObjectGetPropertyData(kAudioObjectSystemObject, &address, 0, nullptr, &size, &device) != noErr)
        return kAudioObjectUnknown;
    return device;
}

void DeviceLabel(AudioObjectID device, char* name, size_t name_size, float* volume, int* have_volume)
{
    if (name && name_size)
        name[0] = 0;
    if (have_volume)
        *have_volume = 0;
    if (device == kAudioObjectUnknown)
        return;

    CFStringRef label = nullptr;
    UInt32 size = sizeof(label);
    const AudioObjectPropertyAddress name_address = {
        kAudioDevicePropertyDeviceNameCFString,
        kAudioObjectPropertyScopeGlobal,
        HostElement(),
    };
    if (AudioObjectGetPropertyData(device, &name_address, 0, nullptr, &size, &label) == noErr && label) {
        if (name && name_size)
            CFStringGetCString(label, name, static_cast<CFIndex>(name_size), kCFStringEncodingUTF8);
        CFRelease(label);
    }

    // This is the control the menu-bar slider and the volume keys write.
    Float32 scalar = 0;
    size = sizeof(scalar);
    const AudioObjectPropertyAddress volume_address = {
        kAudioHardwareServiceDeviceProperty_VirtualMainVolume,
        kAudioDevicePropertyScopeOutput,
        HostElement(),
    };
    if (AudioObjectGetPropertyData(device, &volume_address, 0, nullptr, &size, &scalar) == noErr && have_volume && volume) {
        *have_volume = 1;
        *volume = scalar;
    }
}

void ActivatePlaybackSession()
{
    if (g_session_once.exchange(1) != 0)
        return;

    // Compiled against the macOS SDK, where AVAudioSession is unavailable.
    // A Catalyst process still has the class. Playback lets the stream out,
    // and MixWithOthers leaves the other cores' devices alone.
    Class session_class = NSClassFromString(@"AVAudioSession");
    if (!session_class) {
        std::fprintf(stderr, "retrohub: CoreAudio default output, no audio session class\n");
        return;
    }
    using Msg = id (*)(id, SEL);
    id session = reinterpret_cast<Msg>(objc_msgSend)(session_class, sel_getUid("sharedInstance"));
    if (!session)
        return;

    @autoreleasepool {
        NSError* error = nil;
        using SetCategory = BOOL (*)(id, SEL, id, NSUInteger, NSError**);
        const BOOL category = reinterpret_cast<SetCategory>(objc_msgSend)(
            session,
            sel_getUid("setCategory:withOptions:error:"),
            @"AVAudioSessionCategoryPlayback",
            static_cast<NSUInteger>(0x1),
            &error);
        if (!category) {
            const char* message = error && error.localizedDescription ? error.localizedDescription.UTF8String : "failed";
            std::fprintf(stderr, "retrohub: audio session category: %s\n", message ? message : "failed");
        }
        error = nil;
        using SetActive = BOOL (*)(id, SEL, BOOL, NSError**);
        const BOOL active = reinterpret_cast<SetActive>(objc_msgSend)(
            session,
            sel_getUid("setActive:error:"),
            static_cast<BOOL>(YES),
            &error);
        if (!active) {
            const char* message = error && error.localizedDescription ? error.localizedDescription.UTF8String : "failed";
            std::fprintf(stderr, "retrohub: audio session activate: %s\n", message ? message : "failed");
        }
    }
}

void QueueCallback(void* /*user*/, AudioQueueRef queue, AudioQueueBufferRef buffer)
{
    const bool is_float = g_float.load(std::memory_order_acquire) != 0;
    const unsigned frame_bytes = is_float ? static_cast<unsigned>(sizeof(float) * 2) : static_cast<unsigned>(sizeof(int16_t) * 2);
    const unsigned frames = frame_bytes ? buffer->mAudioDataBytesCapacity / frame_bytes : 0;
    auto* dest = static_cast<uint8_t*>(buffer->mAudioData);
    if (dest && frames && g_live.load(std::memory_order_acquire) && g_fill) {
        if (!is_float) {
            g_fill(g_ctx, reinterpret_cast<int16_t*>(dest), frames);
        } else {
            int16_t scratch[kFrames * 2];
            unsigned done = 0;
            auto* out = reinterpret_cast<float*>(dest);
            while (done < frames) {
                unsigned count = frames - done;
                if (count > kFrames)
                    count = kFrames;
                g_fill(g_ctx, scratch, count);
                for (unsigned i = 0; i < count * 2; i++)
                    out[done * 2 + i] = static_cast<float>(scratch[i]) / 32768.0f;
                done += count;
            }
        }
    } else if (dest && frames) {
        std::memset(dest, 0, static_cast<size_t>(frames) * frame_bytes);
    }
    buffer->mAudioDataByteSize = frames * frame_bytes;
    AudioQueueEnqueueBuffer(queue, buffer, 0, nullptr);
}

void DisposeQueue()
{
    AudioQueueRef queue = g_queue;
    g_queue = nullptr;
    if (!queue)
        return;
    AudioQueueStop(queue, true);
    AudioQueueDispose(queue, true);
}

}  // namespace

double RhHostAudioOutputRate(void)
{
    const AudioObjectID device = DefaultOutputDevice();
    if (device == kAudioObjectUnknown)
        return 48000.0;
    Float64 rate = 0;
    UInt32 size = sizeof(rate);
    const AudioObjectPropertyAddress address = {
        kAudioDevicePropertyNominalSampleRate,
        kAudioObjectPropertyScopeGlobal,
        HostElement(),
    };
    if (AudioObjectGetPropertyData(device, &address, 0, nullptr, &size, &rate) != noErr)
        return 48000.0;
    if (rate < 8000.0 || rate > 384000.0)
        return 48000.0;
    return rate;
}

static void StopUnlocked()
{
    g_live.store(0, std::memory_order_release);
    g_float.store(0, std::memory_order_release);
    DisposeQueue();
    g_fill = nullptr;
    g_ctx = nullptr;
}

static int StartFormat(double sample_rate, RhAudioFill fill, void* ctx, const char* tag, bool is_float)
{
    AudioStreamBasicDescription format{};
    format.mSampleRate = sample_rate;
    format.mFormatID = kAudioFormatLinearPCM;
    format.mFramesPerPacket = 1;
    format.mChannelsPerFrame = 2;
    if (is_float) {
        format.mFormatFlags = kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked;
        format.mBitsPerChannel = 32;
        format.mBytesPerFrame = 8;
        format.mBytesPerPacket = 8;
    } else {
        format.mFormatFlags = kAudioFormatFlagIsSignedInteger | kAudioFormatFlagIsPacked;
        format.mBitsPerChannel = 16;
        format.mBytesPerFrame = 4;
        format.mBytesPerPacket = 4;
    }

    const unsigned bytes = kFrames * format.mBytesPerFrame;
    // No device id: the queue follows the default output, not a private HAL unit.
    // A null run loop gives the queue its own thread, so the callback is not
    // stuck behind the UI run loop.
    AudioQueueRef queue = nullptr;
    OSStatus status = AudioQueueNewOutput(&format, QueueCallback, nullptr, nullptr, nullptr, 0, &queue);
    if (status != noErr || !queue) {
        LogStatus(tag, is_float ? "CoreAudio float output" : "CoreAudio default output", status);
        return 0;
    }

    g_fill = fill;
    g_ctx = ctx;
    g_queue = queue;
    g_float.store(is_float ? 1 : 0, std::memory_order_release);
    g_live.store(1, std::memory_order_release);

    // Unity queue gain. Loudness is the system volume on the default device.
    AudioQueueSetParameter(queue, kAudioQueueParam_Volume, 1.0f);

    for (unsigned i = 0; i < kBuffers; i++) {
        AudioQueueBufferRef buffer = nullptr;
        status = AudioQueueAllocateBuffer(queue, bytes, &buffer);
        if (status != noErr || !buffer) {
            LogStatus(tag, "CoreAudio buffer", status);
            StopUnlocked();
            return 0;
        }
        std::memset(buffer->mAudioData, 0, bytes);
        buffer->mAudioDataByteSize = bytes;
        AudioQueueEnqueueBuffer(queue, buffer, 0, nullptr);
    }

    status = AudioQueueStart(queue, nullptr);
    if (status != noErr) {
        LogStatus(tag, is_float ? "CoreAudio float start" : "CoreAudio default output", status);
        StopUnlocked();
        return 0;
    }

    char name[128];
    float volume = 0;
    int have_volume = 0;
    DeviceLabel(DefaultOutputDevice(), name, sizeof name, &volume, &have_volume);
    const char* kind = is_float ? "float" : "int16";
    if (have_volume) {
        HostLog("%s: CoreAudio default output %.0f Hz %s on '%s', system volume %.2f\n",
            tag ? tag : "retrohub", sample_rate, kind, name[0] ? name : "default", static_cast<double>(volume));
    } else {
        HostLog("%s: CoreAudio default output %.0f Hz %s on '%s', system volume on the default device\n",
            tag ? tag : "retrohub", sample_rate, kind, name[0] ? name : "default");
    }
    return 1;
}

int RhHostAudioStart(double sample_rate, RhAudioFill fill, void* ctx, const char* tag)
{
    std::lock_guard<std::mutex> lock(g_mu);
    StopUnlocked();
    if (!fill)
        return 0;
    if (sample_rate < 8000.0 || sample_rate > 384000.0)
        sample_rate = RhHostAudioOutputRate();

    ActivatePlaybackSession();

    // Bluetooth speakers accept signed 16-bit at the nominal rate. If this
    // device rejects that stream, float at the same rate is the fallback.
    // The queue gain stays at unity either way.
    if (StartFormat(sample_rate, fill, ctx, tag, false))
        return 1;
    HostLog("%s: CoreAudio int16 stream was rejected, trying float\n", tag ? tag : "retrohub");
    return StartFormat(sample_rate, fill, ctx, tag, true);
}

void RhHostAudioStop(void)
{
    std::lock_guard<std::mutex> lock(g_mu);
    StopUnlocked();
}
