#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#define RETRO_API_VERSION 1
#define RETRO_ENVIRONMENT_SHUTDOWN 7u
#define RETRO_ENVIRONMENT_GET_SAVE_DIRECTORY 31u

typedef bool (*retro_environment_t)(unsigned cmd, void *data);
typedef void (*retro_video_refresh_t)(const void *data, unsigned width, unsigned height, size_t pitch);

struct retro_game_geometry {
  unsigned base_width;
  unsigned base_height;
  unsigned max_width;
  unsigned max_height;
  float aspect_ratio;
};

struct retro_system_timing {
  double fps;
  double sample_rate;
};

struct retro_system_av_info {
  struct retro_game_geometry geometry;
  struct retro_system_timing timing;
};

struct retro_system_info {
  const char *library_name;
  const char *library_version;
  const char *valid_extensions;
  bool need_fullpath;
  bool block_extract;
};

struct retro_game_info {
  const char *path;
  const void *data;
  size_t size;
  const char *meta;
};

static retro_environment_t environment_cb;
static retro_video_refresh_t video_cb;

unsigned retro_api_version(void) { return RETRO_API_VERSION; }
void retro_set_environment(retro_environment_t cb) { environment_cb = cb; }
void retro_set_video_refresh(retro_video_refresh_t cb) { video_cb = cb; }
void retro_set_audio_sample(void *cb) { (void)cb; }
void retro_set_audio_sample_batch(void *cb) { (void)cb; }
void retro_set_input_poll(void *cb) { (void)cb; }
void retro_set_input_state(void *cb) { (void)cb; }
void retro_init(void) {}
void retro_deinit(void) {}

void retro_get_system_info(struct retro_system_info *info) {
  memset(info, 0, sizeof *info);
  info->library_name = "stub";
  info->library_version = "1";
  info->valid_extensions = "rom";
  info->need_fullpath = false;
}

void retro_get_system_av_info(struct retro_system_av_info *info) {
  memset(info, 0, sizeof *info);
  info->geometry.base_width = 32;
  info->geometry.base_height = 32;
  info->geometry.max_width = 32;
  info->geometry.max_height = 32;
  info->geometry.aspect_ratio = 1.0f;
  info->timing.fps = 60.0;
  info->timing.sample_rate = 48000.0;
}

void retro_set_controller_port_device(unsigned port, unsigned device) {
  (void)port;
  (void)device;
}

bool retro_load_game(const struct retro_game_info *game) {
  (void)game;
  return true;
}

void retro_unload_game(void) {}

void retro_run(void) {
  uint32_t pixel = 0xFF224466u;
  if (video_cb) video_cb(&pixel, 1, 1, sizeof pixel);
  if (environment_cb) {
    const char *dir = NULL;
    if (environment_cb(RETRO_ENVIRONMENT_GET_SAVE_DIRECTORY, &dir) && dir && dir[0]) {
      char path[4096];
      snprintf(path, sizeof path, "%s/stub.sav", dir);
      FILE *file = fopen(path, "wb");
      if (file) {
        fputs("stub-save", file);
        fclose(file);
      }
    }
    environment_cb(RETRO_ENVIRONMENT_SHUTDOWN, NULL);
  }
}
