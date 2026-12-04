cmake_minimum_required(VERSION 3.20)
project(ERMapMounter LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# Static CRT (/MT) so the DLL runs inside Elden Ring with zero external redistributable dependencies
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_library(ERMapMounter SHARED
    dllmain.cpp
    map_mounter.cpp
)

target_compile_definitions(ERMapMounter PRIVATE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
    UNICODE
    _UNICODE
    _CRT_SECURE_NO_WARNINGS
)

target_link_libraries(ERMapMounter PRIVATE
    kernel32
)

set_target_properties(ERMapMounter PROPERTIES
    OUTPUT_NAME "ERMapMounter"
    PREFIX ""
)

add_custom_command(TARGET ERMapMounter POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E make_directory "${CMAKE_CURRENT_SOURCE_DIR}/../win-x64"
    COMMAND ${CMAKE_COMMAND} -E copy_if_different
        "$<TARGET_FILE:ERMapMounter>"
        "${CMAKE_CURRENT_SOURCE_DIR}/../win-x64/ERMapMounter.dll"
    COMMENT "Copying ERMapMounter.dll to src/native/win-x64/"
)
