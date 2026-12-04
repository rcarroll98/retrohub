# Pulled in by Dolphin's project() call. The path is a literal because
# cmake_language(DEFER) expands arguments when the deferred call runs.
if(CMAKE_SOURCE_DIR STREQUAL PROJECT_SOURCE_DIR)
  cmake_language(DEFER CALL include "C:/Users/rcarr/dev/retro/native/cmake/dolphin_runtime_target_windows.cmake")
endif()
