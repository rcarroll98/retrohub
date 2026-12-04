#pragma once

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Fill is called on the audio thread with interleaved signed 16-bit stereo. */
typedef void (*RhAudioFill)(void* ctx, int16_t* interleaved_stereo, unsigned frames);

/* Nominal rate of the default output device, or 48000 if it cannot be read. */
double RhHostAudioOutputRate(void);

/*
 * Play through the default output device.
 * macOS uses an AudioQueue. Windows uses a shared-mode WASAPI stream.
 * Stream gain stays at unity. The system volume control on that device
 * applies to the stream. Returns 1 on success.
 */
int RhHostAudioStart(double sample_rate, RhAudioFill fill, void* ctx, const char* tag);
void RhHostAudioStop(void);

#ifdef __cplusplus
}
#endif
