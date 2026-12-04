get_filename_component(_RH_NATIVE "${CMAKE_CURRENT_LIST_DIR}/.." ABSOLUTE)
target_compile_definitions(Common PUBLIC RH_EMBEDDED_ANDROID)
target_compile_definitions(Core PRIVATE RH_EMBEDDED_ANDROID)
target_compile_definitions(GPU PRIVATE RH_EMBEDDED_ANDROID)
add_library(ppsspp_runtime SHARED "${_RH_NATIVE}/src/ppsspp_linked.cpp" "${_RH_NATIVE}/src/android_host_audio.cpp")
target_compile_definitions(ppsspp_runtime PRIVATE RH_EMU_BUILD RH_PPSSPP_ANDROID_RUNTIME "RH_PPSSPP_ROOT=\"${CMAKE_SOURCE_DIR}\"")
target_include_directories(ppsspp_runtime PRIVATE "${_RH_NATIVE}/include" "${_RH_NATIVE}/src" "${CMAKE_SOURCE_DIR}" "${CMAKE_BINARY_DIR}")
target_link_libraries(ppsspp_runtime PRIVATE Core Common android log aaudio)
target_link_options(ppsspp_runtime PRIVATE "LINKER:--version-script=${_RH_NATIVE}/src/runtime_android.map")
set_target_properties(ppsspp_runtime PROPERTIES LIBRARY_OUTPUT_DIRECTORY "${_RH_NATIVE}/build/android-arm64" CXX_VISIBILITY_PRESET default)
# The MAUI host imports provider-backed files before boot. Standalone PPSSPP's
# Java activity storage callbacks are therefore not part of this embedding.
