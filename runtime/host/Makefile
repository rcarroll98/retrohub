CC ?= cc
CFLAGS ?= -std=c11 -Wall -Wextra -O2
SDL_CFLAGS := $(shell sdl2-config --cflags)
SDL_LIBS := $(shell sdl2-config --libs)

ifeq ($(OS),Windows_NT)
TARGET := retrohub-host.exe
else
TARGET := retrohub-host
endif

.PHONY: all clean

all: $(TARGET)

$(TARGET): host.c
	$(CC) $(CFLAGS) $(SDL_CFLAGS) -o $@ host.c $(SDL_LIBS)

clean:
	rm -f retrohub-host retrohub-host.exe
