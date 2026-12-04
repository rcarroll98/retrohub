if(TARGET dolphin_runtime)
  return()
endif()

add_library(dolphin_runtime SHARED
  /Users/r/retro/native/src/dolphin_host.cpp
  /Users/r/retro/native/src/dolphin_core.cpp
  /Users/r/retro/native/src/rh_host_audio.mm)
target_link_libraries(dolphin_runtime PRIVATE
  core
  uicommon
  "-framework AudioToolbox"
  "-framework CoreAudio"
  "-framework AudioUnit"
  "-framework AVFoundation"
  "-framework Foundation"
  "-framework CoreFoundation")
target_include_directories(dolphin_runtime PRIVATE
  "${CMAKE_SOURCE_DIR}/Source/Core"
  "${CMAKE_BINARY_DIR}/Source/Core"
  "/Users/r/retro/native/include"
  "/Users/r/retro/native/src")
target_compile_features(dolphin_runtime PRIVATE cxx_std_23)
target_link_options(dolphin_runtime PRIVATE "LINKER:-ObjC")
set_target_properties(dolphin_runtime PROPERTIES
  OUTPUT_NAME dolphin_runtime
  LIBRARY_OUTPUT_DIRECTORY "/Users/r/retro/native/build/macos"
  INSTALL_NAME_DIR "@rpath"
  BUILD_WITH_INSTALL_NAME_DIR ON
  MACOSX_RPATH ON)
