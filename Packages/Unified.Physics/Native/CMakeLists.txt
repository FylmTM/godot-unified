cmake_minimum_required(VERSION 3.24)

# The LLVM driver finds the installed MSVC SDK without a Developer Command Prompt.
if(CMAKE_HOST_WIN32 AND NOT DEFINED CMAKE_C_COMPILER AND NOT DEFINED ENV{CC})
    set(CMAKE_C_COMPILER clang)
endif()
project(unified_physics LANGUAGES C)
include(FetchContent)
find_package(Threads REQUIRED)

if(NOT UP_RID MATCHES "^[A-Za-z0-9_-]+$")
    message(FATAL_ERROR "Pass the target runtime identifier, e.g. -DUP_RID=win-x64")
endif()

set(revision 336263320469e5e9febfe18697ab562488f7e97a)
FetchContent_Declare(box3d
    URL "https://codeload.github.com/erincatto/box3d/tar.gz/${revision}"
    URL_HASH SHA256=67f947dc56a5fd5d018d32ec413ea1442a4d26bdc0b12103d22b86d5f4a015a2
    SOURCE_SUBDIR skip_upstream_project
)
FetchContent_MakeAvailable(box3d)

# Check the actual inputs, including a reused download or an offline checkout.
# file(READ) normalizes Git's line endings.
file(GLOB_RECURSE inputs RELATIVE "${box3d_SOURCE_DIR}" CONFIGURE_DEPENDS
    "${box3d_SOURCE_DIR}/src/*" "${box3d_SOURCE_DIR}/include/*" "${box3d_SOURCE_DIR}/LICENSE")
set(manifest "")
foreach(path IN LISTS inputs)
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${box3d_SOURCE_DIR}/${path}")
    file(READ "${box3d_SOURCE_DIR}/${path}" content)
    string(SHA256 digest "${content}")
    string(APPEND manifest "${path} ${digest}\n")
endforeach()
string(SHA256 tree "${manifest}")
if(NOT tree STREQUAL "76461a40cd2950b2816f6867b6373f6ed944b5a57e714d1906c1b5e6cae25b46")
    message(FATAL_ERROR "Expected Box3D ${revision}. Local source fingerprint was ${tree}")
endif()

# Only the pinned C17 solver. The upstream project also configures a C++ toolchain.
file(GLOB solver "${box3d_SOURCE_DIR}/src/*.c")
add_library(unified_physics SHARED unified_physics.c terrain.c digest.c ${solver})
string(SUBSTRING "${tree}" 0 16 tag)
set_source_files_properties(digest.c PROPERTIES COMPILE_DEFINITIONS "UP_SOLVER_TAG=0x${tag}ULL")
target_include_directories(unified_physics PRIVATE "${box3d_SOURCE_DIR}/include" "${box3d_SOURCE_DIR}/src")
target_link_libraries(unified_physics PRIVATE Threads::Threads)
if(UNIX AND NOT APPLE)
    target_link_libraries(unified_physics PRIVATE m)
endif()

# Keep one SIMD width. Inherited fast-math flags can change contact outcomes
# even with contraction disabled, so override both for the bridge and solver.
target_compile_definitions(unified_physics PRIVATE BOX3D_DISABLE_AVX2)
if(CMAKE_C_COMPILER_ID STREQUAL "MSVC")
    target_compile_options(unified_physics PRIVATE /fp:strict)
elseif(CMAKE_C_COMPILER_FRONTEND_VARIANT STREQUAL "MSVC")
    target_compile_options(unified_physics PRIVATE /clang:-fno-fast-math /clang:-ffp-contract=off)
else()
    target_compile_options(unified_physics PRIVATE -fno-fast-math -ffp-contract=off)
endif()

set(output "${CMAKE_CURRENT_SOURCE_DIR}/../../../.out/Native/bin/${UP_RID}")
set_target_properties(unified_physics PROPERTIES
    C_STANDARD 17
    C_STANDARD_REQUIRED YES
    C_VISIBILITY_PRESET hidden
    MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>"
    RUNTIME_OUTPUT_DIRECTORY "${output}"
    LIBRARY_OUTPUT_DIRECTORY "${output}"
)
