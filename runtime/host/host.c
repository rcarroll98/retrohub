#include <SDL.h>

#include <stdarg.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#define RETRO_CALLCONV __cdecl
#else
#include <dlfcn.h>
#define RETRO_CALLCONV
#endif

#define RETRO_API_VERSION 1

#define RETRO_ENVIRONMENT_EXPERIMENTAL 0x10000u
#define RETRO_ENVIRONMENT_PRIVATE 0x20000u
#define RETRO_ENVIRONMENT_GET_CAN_DUPE 3
#define RETRO_ENVIRONMENT_SHUTDOWN 7
#define RETRO_ENVIRONMENT_GET_SYSTEM_DIRECTORY 9
#define RETRO_ENVIRONMENT_SET_PIXEL_FORMAT 10
#define RETRO_ENVIRONMENT_GET_VARIABLE 15
#define RETRO_ENVIRONMENT_GET_VARIABLE_UPDATE 17
#define RETRO_ENVIRONMENT_GET_LOG_INTERFACE 27
#define RETRO_ENVIRONMENT_GET_SAVE_DIRECTORY 31
#define RETRO_ENVIRONMENT_SET_SYSTEM_AV_INFO 32
#define RETRO_ENVIRONMENT_SET_GEOMETRY 37

#define RETRO_DEVICE_JOYPAD 1
#define RETRO_DEVICE_ID_JOYPAD_B 0
#define RETRO_DEVICE_ID_JOYPAD_Y 1
#define RETRO_DEVICE_ID_JOYPAD_SELECT 2
#define RETRO_DEVICE_ID_JOYPAD_START 3
#define RETRO_DEVICE_ID_JOYPAD_UP 4
#define RETRO_DEVICE_ID_JOYPAD_DOWN 5
#define RETRO_DEVICE_ID_JOYPAD_LEFT 6
#define RETRO_DEVICE_ID_JOYPAD_RIGHT 7
#define RETRO_DEVICE_ID_JOYPAD_A 8
#define RETRO_DEVICE_ID_JOYPAD_X 9
#define RETRO_DEVICE_ID_JOYPAD_L 10
#define RETRO_DEVICE_ID_JOYPAD_R 11

enum retro_pixel_format {
  RETRO_PIXEL_FORMAT_0RGB1555 = 0,
  RETRO_PIXEL_FORMAT_XRGB8888 = 1,
  RETRO_PIXEL_FORMAT_RGB565 = 2
};

enum retro_log_level {
  RETRO_LOG_DEBUG = 0,
  RETRO_LOG_INFO,
  RETRO_LOG_WARN,
  RETRO_LOG_ERROR
};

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

struct retro_variable {
  const char *key;
  const char *value;
};

typedef void(RETRO_CALLCONV *retro_log_printf_t)(enum retro_log_level level, const char *fmt, ...);
struct retro_log_callback {
  retro_log_printf_t log;
};

typedef bool(RETRO_CALLCONV *retro_environment_t)(unsigned cmd, void *data);
typedef void(RETRO_CALLCONV *retro_video_refresh_t)(const void *data, unsigned width, unsigned height, size_t pitch);
typedef void(RETRO_CALLCONV *retro_audio_sample_t)(int16_t left, int16_t right);
typedef size_t(RETRO_CALLCONV *retro_audio_sample_batch_t)(const int16_t *data, size_t frames);
typedef void(RETRO_CALLCONV *retro_input_poll_t)(void);
typedef int16_t(RETRO_CALLCONV *retro_input_state_t)(unsigned port, unsigned device, unsigned index, unsigned id);

typedef void(RETRO_CALLCONV *retro_init_t)(void);
typedef void(RETRO_CALLCONV *retro_deinit_t)(void);
typedef unsigned(RETRO_CALLCONV *retro_api_version_t)(void);
typedef void(RETRO_CALLCONV *retro_get_system_info_t)(struct retro_system_info *info);
typedef void(RETRO_CALLCONV *retro_get_system_av_info_t)(struct retro_system_av_info *info);
typedef void(RETRO_CALLCONV *retro_set_environment_t)(retro_environment_t);
typedef void(RETRO_CALLCONV *retro_set_video_refresh_t)(retro_video_refresh_t);
typedef void(RETRO_CALLCONV *retro_set_audio_sample_t)(retro_audio_sample_t);
typedef void(RETRO_CALLCONV *retro_set_audio_sample_batch_t)(retro_audio_sample_batch_t);
typedef void(RETRO_CALLCONV *retro_set_input_poll_t)(retro_input_poll_t);
typedef void(RETRO_CALLCONV *retro_set_input_state_t)(retro_input_state_t);
typedef void(RETRO_CALLCONV *retro_set_controller_port_device_t)(unsigned port, unsigned device);
typedef bool(RETRO_CALLCONV *retro_load_game_t)(const struct retro_game_info *game);
typedef void(RETRO_CALLCONV *retro_unload_game_t)(void);
typedef void(RETRO_CALLCONV *retro_run_t)(void);

static char save_dir[4096];
static enum retro_pixel_format pixfmt = RETRO_PIXEL_FORMAT_0RGB1555;
static double fps = 60.0;
static double sample_rate = 48000.0;
static int running = 1;
static int initialized = 0;
static int loaded = 0;

static SDL_Window *window;
static SDL_Renderer *renderer;
static SDL_Texture *texture;
static unsigned tex_w;
static unsigned tex_h;
static SDL_AudioDeviceID audio_dev;
static SDL_GameController *pad;
static uint8_t joy[16];
static uint32_t *frame;
static size_t frame_cap;
static unsigned frame_w;
static unsigned frame_h;
static int have_frame;

#ifdef _WIN32
static HMODULE core_lib;
static void *core_symbol(const char *name) { return (void *)GetProcAddress(core_lib, name); }
static int core_open(const char *path) {
  core_lib = LoadLibraryA(path);
  return core_lib != NULL;
}
static void core_close(void) {
  if (core_lib) FreeLibrary(core_lib);
}
#else
static void *core_lib;
static void *core_symbol(const char *name) { return dlsym(core_lib, name); }
static int core_open(const char *path) {
  core_lib = dlopen(path, RTLD_NOW | RTLD_LOCAL);
  return core_lib != NULL;
}
static void core_close(void) {
  if (core_lib) dlclose(core_lib);
}
#endif

static void RETRO_CALLCONV log_printf(enum retro_log_level level, const char *fmt, ...) {
  const char *tag = "core";
  if (level == RETRO_LOG_WARN) tag = "warn";
  if (level == RETRO_LOG_ERROR) tag = "error";
  fprintf(stderr, "retrohub-host %s: ", tag);
  va_list ap;
  va_start(ap, fmt);
  vfprintf(stderr, fmt, ap);
  va_end(ap);
  size_t n = strlen(fmt);
  if (n == 0 || fmt[n - 1] != '\n') fputc('\n', stderr);
}

static void expand5(uint8_t *out, unsigned value) { *out = (uint8_t)((value << 3) | (value >> 2)); }

static void copy_frame(const void *data, unsigned width, unsigned height, size_t pitch) {
  size_t need = (size_t)width * height;
  if (need == 0) return;
  if (need > frame_cap) {
    uint32_t *grown = realloc(frame, need * sizeof(uint32_t));
    if (!grown) return;
    frame = grown;
    frame_cap = need;
  }
  for (unsigned y = 0; y < height; y++) {
    const uint8_t *row = (const uint8_t *)data + (size_t)y * pitch;
    for (unsigned x = 0; x < width; x++) {
      uint8_t r = 0, g = 0, b = 0;
      if (pixfmt == RETRO_PIXEL_FORMAT_XRGB8888) {
        uint32_t c;
        memcpy(&c, row + (size_t)x * 4, 4);
        r = (uint8_t)((c >> 16) & 0xFF);
        g = (uint8_t)((c >> 8) & 0xFF);
        b = (uint8_t)(c & 0xFF);
      } else if (pixfmt == RETRO_PIXEL_FORMAT_RGB565) {
        uint16_t c;
        memcpy(&c, row + (size_t)x * 2, 2);
        expand5(&r, (c >> 11) & 31);
        g = (uint8_t)(((c >> 5) & 63) << 2 | ((c >> 5) & 63) >> 4);
        expand5(&b, c & 31);
      } else {
        uint16_t c;
        memcpy(&c, row + (size_t)x * 2, 2);
        expand5(&r, (c >> 10) & 31);
        expand5(&g, (c >> 5) & 31);
        expand5(&b, c & 31);
      }
      frame[(size_t)y * width + x] = 0xFF000000u | ((uint32_t)r << 16) | ((uint32_t)g << 8) | b;
    }
  }
  frame_w = width;
  frame_h = height;
  have_frame = 1;
}

static void RETRO_CALLCONV video_refresh(const void *data, unsigned width, unsigned height, size_t pitch) {
  if (!data || width == 0 || height == 0) return;
  copy_frame(data, width, height, pitch);
}

static void RETRO_CALLCONV audio_sample(int16_t left, int16_t right) {
  int16_t stereo[2] = {left, right};
  if (audio_dev) SDL_QueueAudio(audio_dev, stereo, sizeof stereo);
}

static size_t RETRO_CALLCONV audio_sample_batch(const int16_t *data, size_t frames) {
  if (audio_dev && data && frames) SDL_QueueAudio(audio_dev, data, (Uint32)(frames * 4));
  return frames;
}

static void set_joy(unsigned id, int down) {
  if (id < 16 && down) joy[id] = 1;
}

static void poll_devices(void) {
  SDL_Event ev;
  while (SDL_PollEvent(&ev)) {
    if (ev.type == SDL_QUIT) running = 0;
    if (ev.type == SDL_KEYDOWN && ev.key.keysym.sym == SDLK_ESCAPE) running = 0;
    if (ev.type == SDL_CONTROLLERDEVICEADDED && !pad && SDL_IsGameController(ev.cdevice.which)) {
      pad = SDL_GameControllerOpen(ev.cdevice.which);
    }
  }
  memset(joy, 0, sizeof joy);
  const Uint8 *keys = SDL_GetKeyboardState(NULL);
  set_joy(RETRO_DEVICE_ID_JOYPAD_UP, keys[SDL_SCANCODE_UP]);
  set_joy(RETRO_DEVICE_ID_JOYPAD_DOWN, keys[SDL_SCANCODE_DOWN]);
  set_joy(RETRO_DEVICE_ID_JOYPAD_LEFT, keys[SDL_SCANCODE_LEFT]);
  set_joy(RETRO_DEVICE_ID_JOYPAD_RIGHT, keys[SDL_SCANCODE_RIGHT]);
  set_joy(RETRO_DEVICE_ID_JOYPAD_B, keys[SDL_SCANCODE_Z]);
  set_joy(RETRO_DEVICE_ID_JOYPAD_A, keys[SDL_SCANCODE_X]);
  set_joy(RETRO_DEVICE_ID_JOYPAD_START, keys[SDL_SCANCODE_RETURN] || keys[SDL_SCANCODE_KP_ENTER]);
  set_joy(RETRO_DEVICE_ID_JOYPAD_SELECT, keys[SDL_SCANCODE_BACKSPACE]);
  set_joy(RETRO_DEVICE_ID_JOYPAD_L, keys[SDL_SCANCODE_Q]);
  set_joy(RETRO_DEVICE_ID_JOYPAD_R, keys[SDL_SCANCODE_W]);
  if (!pad) return;
  set_joy(RETRO_DEVICE_ID_JOYPAD_UP, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_DPAD_UP));
  set_joy(RETRO_DEVICE_ID_JOYPAD_DOWN, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_DPAD_DOWN));
  set_joy(RETRO_DEVICE_ID_JOYPAD_LEFT, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_DPAD_LEFT));
  set_joy(RETRO_DEVICE_ID_JOYPAD_RIGHT, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_DPAD_RIGHT));
  set_joy(RETRO_DEVICE_ID_JOYPAD_B, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_A));
  set_joy(RETRO_DEVICE_ID_JOYPAD_A, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_B));
  set_joy(RETRO_DEVICE_ID_JOYPAD_Y, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_X));
  set_joy(RETRO_DEVICE_ID_JOYPAD_X, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_Y));
  set_joy(RETRO_DEVICE_ID_JOYPAD_START, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_START));
  set_joy(RETRO_DEVICE_ID_JOYPAD_SELECT, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_BACK));
  set_joy(RETRO_DEVICE_ID_JOYPAD_L, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_LEFTSHOULDER));
  set_joy(RETRO_DEVICE_ID_JOYPAD_R, SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_RIGHTSHOULDER));
}

static void RETRO_CALLCONV input_poll(void) { poll_devices(); }

static int16_t RETRO_CALLCONV input_state(unsigned port, unsigned device, unsigned index, unsigned id) {
  (void)index;
  if (port != 0 || device != RETRO_DEVICE_JOYPAD || id >= 16) return 0;
  return joy[id] ? 1 : 0;
}

static void apply_timing(const struct retro_system_timing *timing) {
  if (timing->fps > 1.0) fps = timing->fps;
  if (timing->sample_rate > 1.0) sample_rate = timing->sample_rate;
}

static bool RETRO_CALLCONV environment(unsigned cmd, void *data) {
  cmd &= ~(RETRO_ENVIRONMENT_EXPERIMENTAL | RETRO_ENVIRONMENT_PRIVATE);
  switch (cmd) {
  case RETRO_ENVIRONMENT_GET_CAN_DUPE:
    if (!data) return false;
    *(bool *)data = true;
    return true;
  case RETRO_ENVIRONMENT_SHUTDOWN:
    running = 0;
    return true;
  case RETRO_ENVIRONMENT_SET_PIXEL_FORMAT: {
    if (!data) return false;
    enum retro_pixel_format fmt = *(const enum retro_pixel_format *)data;
    if (fmt > RETRO_PIXEL_FORMAT_RGB565) return false;
    pixfmt = fmt;
    return true;
  }
  case RETRO_ENVIRONMENT_GET_LOG_INTERFACE:
    if (!data) return false;
    ((struct retro_log_callback *)data)->log = log_printf;
    return true;
  case RETRO_ENVIRONMENT_GET_SAVE_DIRECTORY:
    if (!data) return false;
    *(const char **)data = save_dir;
    return true;
  case RETRO_ENVIRONMENT_GET_VARIABLE:
  case RETRO_ENVIRONMENT_GET_VARIABLE_UPDATE:
  case RETRO_ENVIRONMENT_GET_SYSTEM_DIRECTORY:
    return false;
  case RETRO_ENVIRONMENT_SET_SYSTEM_AV_INFO:
    if (data) apply_timing(&((const struct retro_system_av_info *)data)->timing);
    return true;
  case RETRO_ENVIRONMENT_SET_GEOMETRY:
    return true;
  default:
    return false;
  }
}

static void open_window(unsigned width, unsigned height) {
  if (window) return;
  if (width == 0) width = 240;
  if (height == 0) height = 160;
  int scale = width > 400 ? 2 : 4;
  window = SDL_CreateWindow("RetroHub", SDL_WINDOWPOS_CENTERED, SDL_WINDOWPOS_CENTERED, (int)width * scale,
                            (int)height * scale, SDL_WINDOW_RESIZABLE);
  if (!window) return;
  renderer = SDL_CreateRenderer(window, -1, SDL_RENDERER_ACCELERATED);
  if (!renderer) renderer = SDL_CreateRenderer(window, -1, 0);
}

static void present(void) {
  if (!renderer || !have_frame || frame_w == 0 || frame_h == 0) return;
  if (!texture || tex_w != frame_w || tex_h != frame_h) {
    if (texture) SDL_DestroyTexture(texture);
    texture = SDL_CreateTexture(renderer, SDL_PIXELFORMAT_ARGB8888, SDL_TEXTUREACCESS_STREAMING, (int)frame_w, (int)frame_h);
    tex_w = frame_w;
    tex_h = frame_h;
  }
  if (!texture) return;
  SDL_UpdateTexture(texture, NULL, frame, (int)(frame_w * sizeof(uint32_t)));
  SDL_RenderClear(renderer);
  SDL_RenderCopy(renderer, texture, NULL, NULL);
  SDL_RenderPresent(renderer);
}

static void open_audio(void) {
  SDL_AudioSpec want;
  SDL_zero(want);
  want.freq = sample_rate > 1.0 ? (int)sample_rate : 48000;
  want.format = AUDIO_S16SYS;
  want.channels = 2;
  want.samples = 1024;
  audio_dev = SDL_OpenAudioDevice(NULL, 0, &want, NULL, 0);
  if (audio_dev) SDL_PauseAudioDevice(audio_dev, 0);
}

static int read_file(const char *path, unsigned char **out, size_t *out_len) {
  FILE *file = fopen(path, "rb");
  if (!file) return -1;
  if (fseek(file, 0, SEEK_END) != 0) {
    fclose(file);
    return -1;
  }
  long size = ftell(file);
  if (size < 0) {
    fclose(file);
    return -1;
  }
  rewind(file);
  unsigned char *buf = malloc((size_t)size + 1);
  if (!buf) {
    fclose(file);
    return -1;
  }
  if (fread(buf, 1, (size_t)size, file) != (size_t)size) {
    free(buf);
    fclose(file);
    return -1;
  }
  fclose(file);
  *out = buf;
  *out_len = (size_t)size;
  return 0;
}

static void usage(void) {
  fprintf(stderr, "usage: retrohub-host --core <core> --rom <rom> --save-dir <directory>\n");
}

int main(int argc, char **argv) {
  const char *core_path = NULL;
  const char *rom_path = NULL;
  const char *save_path = NULL;
  for (int i = 1; i < argc; i++) {
    const char *value = (i + 1 < argc) ? argv[i + 1] : NULL;
    if (strcmp(argv[i], "--core") == 0 && value) {
      core_path = value;
      i++;
    } else if (strcmp(argv[i], "--rom") == 0 && value) {
      rom_path = value;
      i++;
    } else if (strcmp(argv[i], "--save-dir") == 0 && value) {
      save_path = value;
      i++;
    } else {
      usage();
      return 1;
    }
  }
  if (!core_path || !rom_path || !save_path) {
    usage();
    return 1;
  }
  snprintf(save_dir, sizeof save_dir, "%s", save_path);

  if (SDL_Init(SDL_INIT_VIDEO | SDL_INIT_AUDIO | SDL_INIT_GAMECONTROLLER) != 0) {
    fprintf(stderr, "retrohub-host: sdl: %s\n", SDL_GetError());
    return 1;
  }
  for (int i = 0; i < SDL_NumJoysticks(); i++) {
    if (SDL_IsGameController(i)) {
      pad = SDL_GameControllerOpen(i);
      break;
    }
  }

  if (!core_open(core_path)) {
    fprintf(stderr, "retrohub-host: could not load core %s\n", core_path);
    SDL_Quit();
    return 1;
  }

#define LOAD(var, name)                                                                                                \
  var = core_symbol(name);                                                                                             \
  if (!var) {                                                                                                          \
    fprintf(stderr, "retrohub-host: core is missing %s\n", name);                                                      \
    goto fail;                                                                                                         \
  }
  retro_api_version_t retro_api_version;
  retro_set_environment_t retro_set_environment;
  retro_set_video_refresh_t retro_set_video_refresh;
  retro_set_audio_sample_t retro_set_audio_sample;
  retro_set_audio_sample_batch_t retro_set_audio_sample_batch;
  retro_set_input_poll_t retro_set_input_poll;
  retro_set_input_state_t retro_set_input_state;
  retro_init_t retro_init;
  retro_deinit_t retro_deinit;
  retro_get_system_info_t retro_get_system_info;
  retro_get_system_av_info_t retro_get_system_av_info;
  retro_set_controller_port_device_t retro_set_controller_port_device;
  retro_load_game_t retro_load_game;
  retro_unload_game_t retro_unload_game;
  retro_run_t retro_run;
  LOAD(retro_api_version, "retro_api_version");
  LOAD(retro_set_environment, "retro_set_environment");
  LOAD(retro_set_video_refresh, "retro_set_video_refresh");
  LOAD(retro_set_audio_sample, "retro_set_audio_sample");
  LOAD(retro_set_audio_sample_batch, "retro_set_audio_sample_batch");
  LOAD(retro_set_input_poll, "retro_set_input_poll");
  LOAD(retro_set_input_state, "retro_set_input_state");
  LOAD(retro_init, "retro_init");
  LOAD(retro_deinit, "retro_deinit");
  LOAD(retro_get_system_info, "retro_get_system_info");
  LOAD(retro_get_system_av_info, "retro_get_system_av_info");
  LOAD(retro_set_controller_port_device, "retro_set_controller_port_device");
  LOAD(retro_load_game, "retro_load_game");
  LOAD(retro_unload_game, "retro_unload_game");
  LOAD(retro_run, "retro_run");
#undef LOAD

  if (retro_api_version() != RETRO_API_VERSION) {
    fprintf(stderr, "retrohub-host: unsupported libretro API version\n");
    goto fail;
  }

  retro_set_environment(environment);
  retro_set_video_refresh(video_refresh);
  retro_set_audio_sample(audio_sample);
  retro_set_audio_sample_batch(audio_sample_batch);
  retro_set_input_poll(input_poll);
  retro_set_input_state(input_state);
  retro_init();
  initialized = 1;

  struct retro_system_info info;
  memset(&info, 0, sizeof info);
  retro_get_system_info(&info);

  unsigned char *rom = NULL;
  size_t rom_size = 0;
  struct retro_game_info game;
  memset(&game, 0, sizeof game);
  game.path = rom_path;
  if (!info.need_fullpath) {
    if (read_file(rom_path, &rom, &rom_size) != 0) {
      fprintf(stderr, "retrohub-host: could not read %s\n", rom_path);
      goto fail;
    }
    game.data = rom;
    game.size = rom_size;
  }
  if (!retro_load_game(&game)) {
    fprintf(stderr, "retrohub-host: core rejected the game\n");
    free(rom);
    goto fail;
  }
  free(rom);
  loaded = 1;
  retro_set_controller_port_device(0, RETRO_DEVICE_JOYPAD);

  struct retro_system_av_info av;
  memset(&av, 0, sizeof av);
  retro_get_system_av_info(&av);
  apply_timing(&av.timing);
  open_window(av.geometry.base_width, av.geometry.base_height);
  if (!window || !renderer) {
    fprintf(stderr, "retrohub-host: could not open a window\n");
    goto fail;
  }
  open_audio();

  while (running) {
    Uint32 start = SDL_GetTicks();
    retro_run();
    present();
    Uint32 frame_ms = fps > 1.0 ? (Uint32)(1000.0 / fps) : 16;
    Uint32 elapsed = SDL_GetTicks() - start;
    if (elapsed < frame_ms) SDL_Delay(frame_ms - elapsed);
  }

  retro_unload_game();
  loaded = 0;
  retro_deinit();
  initialized = 0;
  if (texture) SDL_DestroyTexture(texture);
  if (renderer) SDL_DestroyRenderer(renderer);
  if (window) SDL_DestroyWindow(window);
  if (audio_dev) SDL_CloseAudioDevice(audio_dev);
  if (pad) SDL_GameControllerClose(pad);
  core_close();
  free(frame);
  SDL_Quit();
  return 0;

fail:
  if (loaded) retro_unload_game();
  if (initialized) retro_deinit();
  core_close();
  free(frame);
  SDL_Quit();
  return 1;
}
