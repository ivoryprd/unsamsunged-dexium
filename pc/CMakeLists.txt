cmake_minimum_required(VERSION 3.16)
project(dexium VERSION 1.0.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
if(NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
  set(CMAKE_BUILD_TYPE Release)
endif()

find_package(PkgConfig REQUIRED)
pkg_check_modules(FFMPEG REQUIRED IMPORTED_TARGET libavcodec libavutil)
find_package(SDL2 CONFIG QUIET)
if(NOT TARGET SDL2::SDL2)
  pkg_check_modules(SDL2 REQUIRED IMPORTED_TARGET sdl2)
  add_library(SDL2::SDL2 ALIAS PkgConfig::SDL2)
endif()
find_package(Threads REQUIRED)

add_library(dexium_core STATIC
  src/crypto.cpp src/net.cpp src/record.cpp src/handshake.cpp src/config.cpp src/server.cpp
  src/child_process.cpp src/log.cpp)
target_include_directories(dexium_core PUBLIC src)
target_link_libraries(dexium_core PUBLIC Threads::Threads)
if(WIN32)
  target_link_libraries(dexium_core PUBLIC ws2_32 iphlpapi bcrypt)
  target_compile_definitions(dexium_core PUBLIC _WIN32_WINNT=0x0A00 NOMINMAX)
endif()

add_executable(dexium WIN32
  src/main.cpp src/app.cpp src/video_decoder.cpp src/audio_player.cpp src/wired.cpp)
target_compile_definitions(dexium PRIVATE DEXIUM_VERSION="${PROJECT_VERSION}")
target_link_libraries(dexium PRIVATE dexium_core PkgConfig::FFMPEG)
if(TARGET SDL2::SDL2main)
  target_link_libraries(dexium PRIVATE SDL2::SDL2main)
endif()
target_link_libraries(dexium PRIVATE SDL2::SDL2)

if(MSVC)
  target_compile_options(dexium_core PRIVATE /W4)
  target_compile_options(dexium PRIVATE /W4)
else()
  target_compile_options(dexium_core PRIVATE -Wall -Wextra -Wno-missing-field-initializers)
  target_compile_options(dexium PRIVATE -Wall -Wextra -Wno-missing-field-initializers)
endif()

enable_testing()
add_executable(test_crypto tests/test_crypto.cpp)
target_link_libraries(test_crypto PRIVATE dexium_core)
add_test(NAME crypto COMMAND test_crypto)

install(TARGETS dexium RUNTIME DESTINATION .)
