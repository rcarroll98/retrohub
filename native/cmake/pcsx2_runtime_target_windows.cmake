if(TARGET pcsx2_runtime)
  return()
endif()
get_filename_component(_RH_NATIVE "${CMAKE_CURRENT_LIST_DIR}/.." ABSOLUTE)
add_library(pcsx2_runtime SHARED
  "${_RH_NATIVE}/src/retrohub_emu.c"
  "${_RH_NATIVE}/src/ps2_linked.cpp"
  "${_RH_NATIVE}/src/ps2_host.cpp"
  "${_RH_NATIVE}/src/pcsx2_dxc_stub.c"
  "${_RH_NATIVE}/src/pcsx2_win_compat.cpp"
  "${CMAKE_SOURCE_DIR}/pcsx2/GS/Renderers/DX12/D3D12DescriptorHeapManager.cpp")
target_compile_features(pcsx2_runtime PRIVATE cxx_std_20)
target_compile_definitions(pcsx2_runtime PRIVATE RH_EMU_BUILD RH_HAVE_PCSX2
  FMT_USE_EXCEPTIONS=0 FMT_USE_RTTI=0 UNICODE _UNICODE WIN32_LEAN_AND_MEAN
  NOMINMAX _WIN32_WINNT=0x0A00 WINVER=0x0A00)
target_include_directories(pcsx2_runtime PRIVATE
  "${_RH_NATIVE}/include" "${_RH_NATIVE}/src" "${CMAKE_SOURCE_DIR}")
target_link_libraries(pcsx2_runtime PRIVATE PCSX2 PCSX2_FLAGS
  ole32 oleaut32 uuid winmm version avrt bcrypt shell32 comdlg32 mincore winhttp)
# MinGW resolves an archive only against libraries following it. These imports
# are also needed by the transitive common and cubeb archives.
target_link_libraries(common PUBLIC version mincore winhttp)
target_link_libraries(cubeb PUBLIC avrt)
target_link_options(pcsx2_runtime PRIVATE "${_RH_NATIVE}/src/pcsx2_runtime.def"
  -static-libgcc -static-libstdc++)
set_target_properties(pcsx2_runtime PROPERTIES PREFIX "" OUTPUT_NAME pcsx2_runtime
  DISABLE_PRECOMPILE_HEADERS ON
  RUNTIME_OUTPUT_DIRECTORY "${_RH_NATIVE}/build/windows-x64/pcsx2")
