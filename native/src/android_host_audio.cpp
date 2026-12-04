#include "rh_host_audio.h"
#include <aaudio/AAudio.h>
#include <cstring>
static AAudioStream* stream;
static RhAudioFill callback;
static void* context;
static aaudio_data_callback_result_t Fill(AAudioStream*, void*, void* data, int32_t frames)
{
    if (callback) callback(context, static_cast<int16_t*>(data), frames);
    else std::memset(data, 0, frames * 4);
    return AAUDIO_CALLBACK_RESULT_CONTINUE;
}
extern "C" double RhHostAudioOutputRate() { return 48000; }
extern "C" void RhHostAudioStop()
{
    if (stream) { AAudioStream_requestStop(stream); AAudioStream_close(stream); stream = nullptr; }
    callback = nullptr; context = nullptr;
}
extern "C" int RhHostAudioStart(double rate, RhAudioFill fill, void* ctx, const char*)
{
    RhHostAudioStop(); callback = fill; context = ctx;
    AAudioStreamBuilder* builder = nullptr;
    if (AAudio_createStreamBuilder(&builder) != AAUDIO_OK) return 0;
    AAudioStreamBuilder_setDirection(builder, AAUDIO_DIRECTION_OUTPUT);
    AAudioStreamBuilder_setFormat(builder, AAUDIO_FORMAT_PCM_I16);
    AAudioStreamBuilder_setChannelCount(builder, 2);
    AAudioStreamBuilder_setSampleRate(builder, static_cast<int32_t>(rate));
    AAudioStreamBuilder_setPerformanceMode(builder, AAUDIO_PERFORMANCE_MODE_LOW_LATENCY);
    AAudioStreamBuilder_setDataCallback(builder, Fill, nullptr);
    auto result = AAudioStreamBuilder_openStream(builder, &stream);
    AAudioStreamBuilder_delete(builder);
    if (result != AAUDIO_OK || AAudioStream_requestStart(stream) != AAUDIO_OK) { RhHostAudioStop(); return 0; }
    return 1;
}
