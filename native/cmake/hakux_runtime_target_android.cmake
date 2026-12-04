get_filename_component(_RH_NATIVE "${CMAKE_CURRENT_LIST_DIR}/.." ABSOLUTE)
if(NOT TARGET hakux_native)
  return()
endif()
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
target_compile_definitions(hakux_native PRIVATE slirp_ssize_t=ssize_t)
add_library(hakux_runtime SHARED "${_RH_NATIVE}/src/hakux_linked.c"
  "${_RH_NATIVE}/src/hakux_settings.cpp"
  "${NC_REPO}/native/app/present.c" "${NC_REPO}/native/app/vkdriver.c"
  "${NC_REPO}/native/app/vklayer.c")
target_include_directories(hakux_runtime PRIVATE "${_RH_NATIVE}/include" "${_RH_NATIVE}/src")
target_compile_definitions(hakux_runtime PRIVATE RH_EMU_BUILD RH_HAKUX_RUNTIME)
target_link_libraries(hakux_runtime PRIVATE hakux_native hakux_hle android log)
target_link_options(hakux_runtime PRIVATE "LINKER:--version-script=${_RH_NATIVE}/src/runtime_android.map")
set_target_properties(hakux_runtime PROPERTIES LIBRARY_OUTPUT_DIRECTORY "${_RH_NATIVE}/build/android-arm64")
