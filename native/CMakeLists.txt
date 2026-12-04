cmake_minimum_required(VERSION 3.25)
project(lotus VERSION 0.1.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")  # sem dependencia do VC++ redist

add_library(lotus_core SHARED lotus_core/src/lotus_core.cpp)
target_include_directories(lotus_core PUBLIC lotus_core/include)
target_compile_definitions(lotus_core PRIVATE LOTUS_BUILD LOTUS_VERSION="${PROJECT_VERSION}" UNICODE _UNICODE)
target_compile_options(lotus_core PRIVATE /W4 /permissive- /utf-8)

# Plugin de interpolacao: so compila com o SDK baixado (tools\fetch_sdk.ps1)
set(LOTUS_SDK ${CMAKE_CURRENT_SOURCE_DIR}/../third_party)
if(EXISTS ${LOTUS_SDK}/cuda/include/cuda_runtime.h AND EXISTS ${LOTUS_SDK}/tensorrt/include/NvInfer.h)
  add_library(lotus_interp SHARED lotus_interp/lotus_interp.cpp)
  target_include_directories(lotus_interp PRIVATE ${LOTUS_SDK}/tensorrt/include ${LOTUS_SDK}/cuda/include ${LOTUS_SDK}/vapoursynth/include)
  target_link_directories(lotus_interp PRIVATE ${LOTUS_SDK}/cuda/lib/x64)
  target_link_libraries(lotus_interp PRIVATE cudart_static cuda)  # cuda = nvcuda.dll, vem com o driver
  target_compile_definitions(lotus_interp PRIVATE UNICODE _UNICODE NOMINMAX WIN32_LEAN_AND_MEAN)
  target_compile_options(lotus_interp PRIVATE /W4 /permissive- /utf-8)
else()
  message(STATUS "lotus_interp: SDK ausente, rode tools/fetch_sdk.ps1")
endif()

add_executable(lotus_core_test lotus_core/test/lotus_core_test.cpp)
target_link_libraries(lotus_core_test PRIVATE lotus_core)
enable_testing()
add_test(NAME lotus_core_test COMMAND lotus_core_test)
