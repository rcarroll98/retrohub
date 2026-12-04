cmake_minimum_required(VERSION 3.21)
project(retrohub_emu LANGUAGES C CXX)

# Dolphin is GPL-2.0-or-later. ARMSX2 and PCSX2 are GPL-3.0-or-later.
# Linking one of them into a distributed RetroHub binary applies that license
# to the combined work. Dolphin's checkout is third_party/dolphin.
# ARMSX2's checkout is third_party/armsx2.
# xemu is GPL-2.0. hakuX is GPL-3.0-or-later. They stay in different binaries:
# xemu is the Windows and macOS arm64 core, hakuX is the Android arm64 core.

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

add_library(retrohub_emu SHARED src/retrohub_emu.c)
target_include_directories(retrohub_emu PUBLIC ${CMAKE_CURRENT_SOURCE_DIR}/include PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/src)
target_compile_definitions(retrohub_emu PRIVATE RH_EMU_BUILD)
if(NOT MSVC)
  target_compile_options(retrohub_emu PRIVATE -fno-stack-protector -Wall -Wextra -Werror)
endif()
set_target_properties(retrohub_emu PROPERTIES
  OUTPUT_NAME retrohub_emu
  BUILD_RPATH "@loader_path"
  INSTALL_NAME_DIR "@rpath")
if(WIN32)
  set_target_properties(retrohub_emu PROPERTIES PREFIX "")
endif()

set(RH_ARM OFF)
if(ANDROID OR CMAKE_SYSTEM_PROCESSOR MATCHES "^(aarch64|arm64|ARM64)$")
  set(RH_ARM ON)
endif()

# Use the in-tree checkout when -DDOLPHIN_SOURCE_DIR= is not passed.
# Source/Core headers include Externals (fmt) that this clone does not have,
# so the default library stays the unlinked adapter.
set(_RH_COMPILE_DOLPHIN_ADAPTER ON)
if(NOT DOLPHIN_SOURCE_DIR)
  set(_RH_DOLPHIN_TREE "${CMAKE_CURRENT_SOURCE_DIR}/../third_party/dolphin")
  if(EXISTS "${_RH_DOLPHIN_TREE}/Source/Core")
    set(DOLPHIN_SOURCE_DIR "${_RH_DOLPHIN_TREE}")
    set(_RH_COMPILE_DOLPHIN_ADAPTER OFF)
    message(STATUS "Dolphin source: ${DOLPHIN_SOURCE_DIR} (adapter not compiled)")
  endif()
endif()

# Dolphin's C++ API stays inside libdolphin_runtime.dylib. This file resolves
# the Mac play view, then calls that runtime.
if(DOLPHIN_SOURCE_DIR AND _RH_COMPILE_DOLPHIN_ADAPTER)
  target_sources(retrohub_emu PRIVATE src/dolphin_linked.cpp)
  target_compile_definitions(retrohub_emu PRIVATE RH_HAVE_DOLPHIN)
  if(DOLPHIN_FORCE_LOAD)
    foreach(lib IN LISTS DOLPHIN_FORCE_LOAD)
      target_link_options(retrohub_emu PRIVATE "LINKER:-force_load,${lib}")
    endforeach()
  endif()
  if(DOLPHIN_LIBRARIES)
    target_link_libraries(retrohub_emu PRIVATE ${DOLPHIN_LIBRARIES})
  endif()
endif()

# Use the in-tree checkout when -DARMSX2_SOURCE_DIR= is not passed.
# A plain configure leaves the adapter out. Pass -DARMSX2_SOURCE_DIR and
# -DPS2_LIBRARIES (and -DPS2_FORCE_LOAD for the core archives) to link it.
# ARMSX2 is GPL-3.0-or-later; linking it applies that license to this binary.
set(_RH_COMPILE_PS2_ADAPTER ON)
if(NOT ARMSX2_SOURCE_DIR)
  set(_RH_ARMSX2_TREE "${CMAKE_CURRENT_SOURCE_DIR}/../third_party/armsx2")
  if(EXISTS "${_RH_ARMSX2_TREE}/pcsx2/VMManager.h" AND NOT (RH_ARM AND PCSX2_SOURCE_DIR))
    set(ARMSX2_SOURCE_DIR "${_RH_ARMSX2_TREE}")
    set(_RH_COMPILE_PS2_ADAPTER OFF)
    message(STATUS "ARMSX2 source: ${ARMSX2_SOURCE_DIR} (adapter not compiled)")
  endif()
endif()

set(RH_PS2_SOURCE "")
set(RH_PS2_DEFINE "")
if(RH_ARM AND ARMSX2_SOURCE_DIR)
  set(RH_PS2_SOURCE "${ARMSX2_SOURCE_DIR}")
  set(RH_PS2_DEFINE RH_HAVE_ARMSX2)
elseif(NOT RH_ARM AND PCSX2_SOURCE_DIR)
  set(RH_PS2_SOURCE "${PCSX2_SOURCE_DIR}")
  set(RH_PS2_DEFINE RH_HAVE_PCSX2)
elseif(RH_ARM AND PCSX2_SOURCE_DIR AND NOT ARMSX2_SOURCE_DIR)
  message(FATAL_ERROR "ARM64 PlayStation 2 uses ARMSX2. Pass -DARMSX2_SOURCE_DIR= and do not use PCSX2 for this processor.")
endif()

if(RH_PS2_SOURCE AND _RH_COMPILE_PS2_ADAPTER)
  target_sources(retrohub_emu PRIVATE src/ps2_linked.cpp src/ps2_host.cpp)
  if(APPLE)
    enable_language(OBJCXX)
    target_sources(retrohub_emu PRIVATE src/ps2_surface.mm)
    target_link_libraries(retrohub_emu PRIVATE
      "-framework AppKit"
      "-framework Foundation"
      "-framework CoreFoundation"
      "-framework QuartzCore")
  endif()
  target_compile_definitions(retrohub_emu PRIVATE ${RH_PS2_DEFINE} FMT_USE_EXCEPTIONS=0 FMT_USE_RTTI=0)
  target_include_directories(retrohub_emu SYSTEM PRIVATE
    "${RH_PS2_SOURCE}"
    "${RH_PS2_SOURCE}/pcsx2"
    "${RH_PS2_SOURCE}/common"
    "${RH_PS2_SOURCE}/3rdparty/fmt/include"
    "${RH_PS2_SOURCE}/3rdparty/fast_float/include"
    "${RH_PS2_SOURCE}/3rdparty/simpleini/include"
    "${RH_PS2_SOURCE}/3rdparty/imgui/include"
    "${RH_PS2_SOURCE}/3rdparty/include")
  if(PS2_FORCE_LOAD)
    foreach(lib IN LISTS PS2_FORCE_LOAD)
      target_link_options(retrohub_emu PRIVATE "LINKER:-force_load,${lib}")
    endforeach()
  endif()
  if(PS2_LIBRARIES)
    target_link_libraries(retrohub_emu PRIVATE ${PS2_LIBRARIES})
  endif()
endif()

# Windows keeps PCSX2 in its own DLL. The adapter calls VMManager directly, so
# those objects live in pcsx2_runtime.dll and retrohub_emu only imports them.
# A static link next to PPSSPP collides on fmt, imgui, and the C runtime helpers.
if(WIN32 AND PCSX2_RUNTIME_LIBRARY)
  target_compile_definitions(retrohub_emu PRIVATE RH_HAVE_PCSX2)
  target_link_libraries(retrohub_emu PRIVATE ${PCSX2_RUNTIME_LIBRARY})
endif()

# xemu (original Xbox) is the Windows core and the macOS arm64 core.
# Passing -DXEMU_SOURCE_DIR asks to compile the adapter. A checkout with no
# explicit path is recorded and left unlinked, the same way Dolphin is.
# Windows x64 and Windows ARM64 use build.sh (win64-cross for ARM64). macOS
# arm64 uses the static library in native/build/xemu. Pass -DXEMU_LIBRARIES
# pointing at that library to link the adapter. Android does not load xemu.
set(_RH_COMPILE_XEMU_ADAPTER ON)
if(NOT XEMU_SOURCE_DIR)
  set(_RH_XEMU_TREE "${CMAKE_CURRENT_SOURCE_DIR}/../third_party/xemu")
  if(EXISTS "${_RH_XEMU_TREE}/build.sh")
    set(XEMU_SOURCE_DIR "${_RH_XEMU_TREE}")
    set(_RH_COMPILE_XEMU_ADAPTER OFF)
    message(STATUS "xemu source: ${XEMU_SOURCE_DIR} (adapter not compiled)")
  endif()
endif()

# hakuX (original Xbox) is the Android arm64 core. It is not a macOS or
# Windows library. Passing -DHAKUX_SOURCE_DIR asks to compile the adapter.
# A checkout with no explicit path is recorded and left unlinked. The core
# itself is built from third_party/hakux/android/README.md with the NDK.
# That build needs the FEX submodule and NC_DEPS, which are not fetched here.
# Pass -DHAKUX_LIBRARIES pointing at that Android core to link the adapter.
set(_RH_COMPILE_HAKUX_ADAPTER ON)
if(NOT HAKUX_SOURCE_DIR)
  set(_RH_HAKUX_TREE "${CMAKE_CURRENT_SOURCE_DIR}/../third_party/hakux")
  if(EXISTS "${_RH_HAKUX_TREE}/native/core/nc.h")
    set(HAKUX_SOURCE_DIR "${_RH_HAKUX_TREE}")
    set(_RH_COMPILE_HAKUX_ADAPTER OFF)
    message(STATUS "hakuX source: ${HAKUX_SOURCE_DIR} (adapter not compiled)")
  endif()
endif()

if(XEMU_SOURCE_DIR AND _RH_COMPILE_XEMU_ADAPTER AND HAKUX_SOURCE_DIR AND _RH_COMPILE_HAKUX_ADAPTER)
  message(FATAL_ERROR "Link xemu or hakuX into one binary, not both. They are different licenses and different hosts.")
endif()

if(XEMU_SOURCE_DIR AND _RH_COMPILE_XEMU_ADAPTER)
  # xemu's own CI builds Windows x64, Windows ARM64, and macOS arm64.
  if(NOT WIN32 AND NOT (APPLE AND RH_ARM))
    message(FATAL_ERROR "xemu links into the Windows build and the macOS arm64 build.")
  elseif(NOT XEMU_LIBRARIES)
    message(STATUS "xemu source: ${XEMU_SOURCE_DIR} (adapter not compiled; pass -DXEMU_LIBRARIES)")
  else()
    target_compile_definitions(retrohub_emu PRIVATE RH_HAVE_XEMU)
    target_sources(retrohub_emu PRIVATE src/xemu_linked.c)
    target_include_directories(retrohub_emu PRIVATE
      "${XEMU_SOURCE_DIR}"
      "${XEMU_SOURCE_DIR}/include"
      "${XEMU_SOURCE_DIR}/ui")
    if(APPLE)
      target_link_libraries(retrohub_emu PRIVATE
        "-framework AppKit"
        "-framework Foundation"
        "-framework CoreFoundation")
    endif()
    target_link_libraries(retrohub_emu PRIVATE ${XEMU_LIBRARIES})
  endif()
endif()

if(HAKUX_SOURCE_DIR AND _RH_COMPILE_HAKUX_ADAPTER)
  if(NOT ANDROID OR NOT RH_ARM)
    message(FATAL_ERROR "hakuX links only into the Android arm64 build.")
  elseif(NOT HAKUX_LIBRARIES)
    message(STATUS "hakuX source: ${HAKUX_SOURCE_DIR} (Android arm64 adapter not compiled; see android/README.md, then pass -DHAKUX_LIBRARIES)")
  else()
    target_compile_definitions(retrohub_emu PRIVATE RH_HAVE_HAKUX)
    target_sources(retrohub_emu PRIVATE src/hakux_linked.c)
    target_include_directories(retrohub_emu PRIVATE "${HAKUX_SOURCE_DIR}")
    target_link_libraries(retrohub_emu PRIVATE ${HAKUX_LIBRARIES})
  endif()
endif()

# PPSSPP is GPL-2.0-or-later. Linking it into a distributed RetroHub binary
# applies that license to the combined work. The adapter is compiled only when
# -DPPSSPP_SOURCE_DIR= is passed, so a checkout alone does not enter the app dylib.
if(PPSSPP_SOURCE_DIR)
  target_sources(retrohub_emu PRIVATE src/ppsspp_linked.cpp)
  if(APPLE)
    enable_language(OBJCXX)
    set_source_files_properties(src/ppsspp_linked.cpp PROPERTIES LANGUAGE OBJCXX)
    target_sources(retrohub_emu PRIVATE "${PPSSPP_SOURCE_DIR}/Common/Render/Text/draw_text_cocoa.mm")
    set_source_files_properties("${PPSSPP_SOURCE_DIR}/Common/Render/Text/draw_text_cocoa.mm"
      PROPERTIES COMPILE_FLAGS "-fobjc-arc -Wno-error")
  endif()
  target_compile_definitions(retrohub_emu PRIVATE RH_HAVE_PPSSPP "RH_PPSSPP_ROOT=\"${PPSSPP_SOURCE_DIR}\"")
  target_include_directories(retrohub_emu SYSTEM PRIVATE
    "${PPSSPP_SOURCE_DIR}"
    "${PPSSPP_SOURCE_DIR}/Common")
  if(PPSSPP_BUILD_DIR)
    target_include_directories(retrohub_emu SYSTEM PRIVATE "${PPSSPP_BUILD_DIR}" "${PPSSPP_BUILD_DIR}/include")
  endif()
  if(APPLE)
    target_link_libraries(retrohub_emu PRIVATE
      "-framework Metal"
      "-framework QuartzCore"
      "-framework Foundation"
      "-framework AppKit"
      "-framework CoreGraphics"
      "-framework CoreFoundation"
      "-framework IOKit"
      "-framework AudioToolbox"
      "-framework OpenGL"
      "-framework CoreAudio"
      "-framework CoreText"
      "-framework Security"
      z)
    target_link_options(retrohub_emu PRIVATE
      "LINKER:-U,_rh_ps2_macos_view"
      "LINKER:-U,_rh_macos_run_sync")
  endif()
  if(WIN32)
    target_sources(retrohub_emu PRIVATE
      src/rh_win_audio.cpp
      "${PPSSPP_SOURCE_DIR}/Windows/GPU/D3D11Context.cpp"
      "${PPSSPP_SOURCE_DIR}/Windows/W32Util/Misc.cpp")
    target_include_directories(retrohub_emu SYSTEM PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/compat")
    target_compile_definitions(retrohub_emu PRIVATE
      _FILE_OFFSET_BITS=64
      _LARGEFILE64_SOURCE=1
      _XOPEN_SOURCE=700
      _XOPEN_SOURCE_EXTENDED
      _BSD_SOURCE
      _DEFAULT_SOURCE
      __BSD_VISIBLE=1
      __STDC_CONSTANT_MACROS
      NTDDI_VERSION=0x0A00000C
      _WIN32_WINNT=0x0A00
      WINVER=0x0A00
      UNICODE
      _UNICODE)
    set_source_files_properties(
      "${PPSSPP_SOURCE_DIR}/Windows/GPU/D3D11Context.cpp"
      "${PPSSPP_SOURCE_DIR}/Windows/W32Util/Misc.cpp"
      PROPERTIES COMPILE_OPTIONS "-Wno-error;-Wno-unused-parameter;-Wno-unused-variable;-Wno-missing-field-initializers;-Wno-cast-function-type")
    target_link_libraries(retrohub_emu PRIVATE
      d3d11 dxgi d3dcompiler dxguid ole32 oleaut32 uuid mmdevapi gdi32 user32 shell32
      comctl32 winmm imm32 version setupapi bcrypt psapi ws2_32 opengl32)
    target_link_options(retrohub_emu PRIVATE -static-libgcc -static-libstdc++ -Wl,-Bstatic -lwinpthread -Wl,-Bdynamic)
  endif()
  if(WIN32 AND PPSSPP_FORCE_LOAD)
    target_link_libraries(retrohub_emu PRIVATE -Wl,--whole-archive ${PPSSPP_FORCE_LOAD} -Wl,--no-whole-archive)
  elseif(PPSSPP_FORCE_LOAD)
    foreach(lib IN LISTS PPSSPP_FORCE_LOAD)
      target_link_options(retrohub_emu PRIVATE "LINKER:-force_load,${lib}")
    endforeach()
  endif()
  if(PPSSPP_LIBRARIES)
    target_link_libraries(retrohub_emu PRIVATE ${PPSSPP_LIBRARIES})
  endif()
  if(WIN32)
    # System libraries must follow the static archives. GNU ld only resolves
    # symbols from libraries that appear later on the command line.
    target_link_libraries(retrohub_emu PRIVATE
      d3d11 dxgi d3dcompiler d2d1 dwrite dxguid ole32 oleaut32 uuid mmdevapi
      gdi32 user32 shell32 comctl32 winmm imm32 version setupapi bcrypt psapi
      ws2_32 opengl32 winhttp dbghelp iphlpapi)
  endif()
endif()

if(ANDROID)
  find_library(RH_ANDROID_LIB android)
  target_link_libraries(retrohub_emu PRIVATE ${RH_ANDROID_LIB})
endif()
