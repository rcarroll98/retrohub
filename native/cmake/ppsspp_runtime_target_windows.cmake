get_filename_component(_RH_NATIVE "${CMAKE_CURRENT_LIST_DIR}/.." ABSOLUTE)
add_library(retrohub_emu SHARED "${_RH_NATIVE}/src/retrohub_emu.c"
  "${_RH_NATIVE}/src/ppsspp_linked.cpp" "${_RH_NATIVE}/src/rh_win_audio.cpp"
  "${CMAKE_SOURCE_DIR}/Windows/GPU/D3D11Context.cpp" "${CMAKE_SOURCE_DIR}/Windows/W32Util/Misc.cpp")
target_sources(retrohub_emu PRIVATE "${CMAKE_SOURCE_DIR}/Windows/CaptureDevice.cpp")
target_compile_features(retrohub_emu PRIVATE cxx_std_20)
target_compile_definitions(retrohub_emu PRIVATE RH_EMU_BUILD RH_HAVE_PPSSPP
  "RH_PPSSPP_ROOT=\"${CMAKE_SOURCE_DIR}\"" UNICODE _UNICODE _WIN32_WINNT=0x0A00 WINVER=0x0A00
  NTDDI_VERSION=0x0A00000C _FILE_OFFSET_BITS=64 _LARGEFILE64_SOURCE=1 _XOPEN_SOURCE=700 __BSD_VISIBLE=1 __STDC_CONSTANT_MACROS)
target_include_directories(retrohub_emu PRIVATE "${_RH_NATIVE}/include" "${_RH_NATIVE}/src"
  "${_RH_NATIVE}/compat" "${CMAKE_SOURCE_DIR}" "${CMAKE_BINARY_DIR}")
target_link_libraries(retrohub_emu PRIVATE Core Common d3d11 dxgi d3dcompiler d2d1 dwrite dxguid
  ole32 oleaut32 uuid mmdevapi gdi32 user32 shell32 comctl32 winmm imm32 version setupapi bcrypt psapi
  ws2_32 opengl32 winhttp dbghelp iphlpapi)
target_link_options(retrohub_emu PRIVATE -static-libgcc -static-libstdc++)
target_link_libraries(aemu_postoffice_client PUBLIC ws2_32 winmm)
target_link_libraries(aemu_postoffice_server PUBLIC ws2_32 winmm)
target_link_libraries(retrohub_emu PRIVATE mfplat mfreadwrite mfuuid mf)
set_target_properties(retrohub_emu PROPERTIES PREFIX "" OUTPUT_NAME ppsspp_runtime
  RUNTIME_OUTPUT_DIRECTORY "${_RH_NATIVE}/build/ppsspp-windows-runtime")
