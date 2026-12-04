if(TARGET dolphin_runtime)
  return()
endif()

add_library(dolphin_runtime SHARED
  "C:/Users/rcarr/dev/retro/native/src/dolphin_host.cpp"
  "C:/Users/rcarr/dev/retro/native/src/dolphin_core.cpp"
  "C:/Users/rcarr/dev/retro/native/src/rh_host_audio.cpp")
# GNU ld scans each archive once. These import libraries have to follow the
# static archives that reference them, which is where CMake emits a static
# target's PUBLIC dependencies — not the shared target's direct link list.
target_link_libraries(core PUBLIC bthprops hid cfgmgr32)
target_link_libraries(common PUBLIC cfgmgr32 qwave uuid ksuser ole32)
target_link_libraries(inputcommon PUBLIC dinput8 dxguid hid cfgmgr32)
target_link_libraries(audiocommon PUBLIC uuid ksuser dxguid ole32)
target_link_libraries(dolphin_runtime PRIVATE core uicommon ole32 uuid avrt)
target_include_directories(dolphin_runtime PRIVATE
  "${CMAKE_SOURCE_DIR}/Source/Core"
  "${CMAKE_BINARY_DIR}/Source/Core"
  "C:/Users/rcarr/dev/retro/native/include"
  "C:/Users/rcarr/dev/retro/native/src")
target_compile_features(dolphin_runtime PRIVATE cxx_std_23)
target_compile_definitions(dolphin_runtime PRIVATE
  RH_EMU_BUILD
  UNICODE
  _UNICODE
  NOMINMAX
  WIN32_LEAN_AND_MEAN
  _WIN32_WINNT=0x0A00
  WINVER=0x0A00
  NTDDI_VERSION=0x0A00000C)
# Export only the RetroHub entry points. --export-all-symbols pulls Dolphin
# C++ symbols such as Config::Init into the import library, and those collide
# with the same names in PPSSPP when both are linked into retrohub_emu.dll.
target_link_options(dolphin_runtime PRIVATE
  "C:/Users/rcarr/dev/retro/native/src/dolphin_runtime.def"
  -static-libgcc
  -static-libstdc++
  "-Wl,-Bstatic"
  "-lwinpthread"
  "-Wl,-Bdynamic")
set_target_properties(dolphin_runtime PROPERTIES
  OUTPUT_NAME dolphin_runtime
  RUNTIME_OUTPUT_DIRECTORY "C:/Users/rcarr/dev/retro/native/build/windows-x64"
  PREFIX "")
