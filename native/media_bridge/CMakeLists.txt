cmake_minimum_required(VERSION 3.25)
project(TallyCasterMediaBridge VERSION 0.1.0 LANGUAGES C CXX)

set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

if(NOT DEFINED MEDIA_RUNTIME_DIR)
    get_filename_component(MEDIA_RUNTIME_DIR "${CMAKE_CURRENT_LIST_DIR}/../../artifacts/media-runtime/win-x64" ABSOLUTE)
endif()
if(NOT EXISTS "${MEDIA_RUNTIME_DIR}/include/libavcodec/avcodec.h")
    message(FATAL_ERROR "FFmpeg runtime not found in ${MEDIA_RUNTIME_DIR}. Run eng/media/build.ps1 first.")
endif()

add_library(TallyCaster.MediaBridge SHARED
    media_bridge.h
    bridge.c
    mf_reader.cpp
)
target_compile_definitions(TallyCaster.MediaBridge PRIVATE
    TCM_BUILDING UNICODE _UNICODE NOMINMAX WIN32_LEAN_AND_MEAN _CRT_SECURE_NO_WARNINGS)
# FFmpeg headers are external: /W4 /WX apply to our code only.
target_include_directories(TallyCaster.MediaBridge SYSTEM PRIVATE "${MEDIA_RUNTIME_DIR}/include")
target_link_directories(TallyCaster.MediaBridge PRIVATE "${MEDIA_RUNTIME_DIR}/lib")
target_link_libraries(TallyCaster.MediaBridge PRIVATE
    avcodec avformat avutil swscale swresample
    mfplat mfreadwrite mfuuid ole32 propsys ws2_32)
target_compile_options(TallyCaster.MediaBridge PRIVATE /W4 /WX /utf-8 /permissive- /guard:cf /external:W0)
target_link_options(TallyCaster.MediaBridge PRIVATE /guard:cf /DYNAMICBASE /NXCOMPAT)
