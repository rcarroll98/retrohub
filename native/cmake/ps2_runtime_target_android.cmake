get_filename_component(_RH_NATIVE "${CMAKE_CURRENT_LIST_DIR}/.." ABSOLUTE)
add_library(retrohub_emu SHARED "${_RH_NATIVE}/src/retrohub_emu.c"
  "${_RH_NATIVE}/src/ps2_linked.cpp" "${_RH_NATIVE}/src/ps2_host.cpp"
  "${_RH_NATIVE}/src/ps2_android_host.cpp"
  "${_RH_NATIVE}/src/dolphin_linked.cpp" "${_RH_NATIVE}/src/hakux_bridge.c"
  "${_RH_NATIVE}/src/ppsspp_bridge.c")
target_compile_definitions(retrohub_emu PRIVATE RH_EMU_BUILD RH_HAVE_ARMSX2 RH_HAVE_DOLPHIN RH_HAVE_HAKUX RH_HAVE_PPSSPP
  FMT_USE_EXCEPTIONS=0 FMT_USE_RTTI=0)
target_include_directories(retrohub_emu PRIVATE "${_RH_NATIVE}/include" "${_RH_NATIVE}/src" "${ARMSX2_ROOT}")
target_compile_features(retrohub_emu PRIVATE cxx_std_20)
target_link_libraries(retrohub_emu PRIVATE PCSX2 PCSX2_FLAGS android log
  "${_RH_NATIVE}/build/android-arm64/libdolphin_runtime.so"
  "${_RH_NATIVE}/build/android-arm64/libhakux_runtime.so"
  "${_RH_NATIVE}/build/android-arm64/libppsspp_runtime.so")
set_target_properties(retrohub_emu PROPERTIES DISABLE_PRECOMPILE_HEADERS ON
  LIBRARY_OUTPUT_DIRECTORY "${_RH_NATIVE}/build/android-arm64")
target_link_options(retrohub_emu PRIVATE "LINKER:--version-script=${_RH_NATIVE}/src/runtime_android.map")
# The embedding host supplies the frontend callbacks.
get_target_property(_RH_PS2_SOURCES PCSX2 SOURCES)
list(FILTER _RH_PS2_SOURCES EXCLUDE REGEX "AndroidHostStubs.cpp$")
set_property(TARGET PCSX2 PROPERTY SOURCES "${_RH_PS2_SOURCES}")
