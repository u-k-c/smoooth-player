cmake_minimum_required(VERSION 3.25)
project(lotus VERSION 0.1.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")  # sem dependencia do VC++ redist

add_library(lotus_core SHARED lotus_core/src/lotus_core.cpp)
target_include_directories(lotus_core PUBLIC lotus_core/include)
target_compile_definitions(lotus_core PRIVATE LOTUS_BUILD LOTUS_VERSION="${PROJECT_VERSION}" UNICODE _UNICODE)
target_compile_options(lotus_core PRIVATE /W4 /permissive- /utf-8)

add_executable(lotus_core_test lotus_core/test/lotus_core_test.cpp)
target_link_libraries(lotus_core_test PRIVATE lotus_core)
enable_testing()
add_test(NAME lotus_core_test COMMAND lotus_core_test)
