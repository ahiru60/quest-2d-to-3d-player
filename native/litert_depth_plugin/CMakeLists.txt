cmake_minimum_required(VERSION 3.22)
project(depth_litert LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# Path to extracted LiteRT / TensorFlow Lite headers & prebuilt Android arm64-v8a .so libs
# Expected layout under LITERT_SDK_DIR:
#   include/tensorflow/lite/c/c_api.h
#   include/tensorflow/lite/delegates/gpu/delegate.h
#   jni/arm64-v8a/libtensorflowlite_c.so (or libtensorflowlite.so)
#   jni/arm64-v8a/libtensorflowlite_gpu_delegate.so
set(LITERT_SDK_DIR "${CMAKE_CURRENT_SOURCE_DIR}/third_party/litert" CACHE PATH "Path to LiteRT Android SDK headers & libs")

add_library(depth_litert SHARED
    src/depth_litert_plugin.cpp
)

target_include_directories(depth_litert PRIVATE
    ${CMAKE_CURRENT_SOURCE_DIR}/src
    ${LITERT_SDK_DIR}/include
)

find_library(LOG_LIB log)

# Link LiteRT C API + GPU Delegate prebuilt libraries
find_library(TFLITE_C_LIB
    NAMES tensorflowlite_c tensorflowlite
    PATHS "${LITERT_SDK_DIR}/jni/${ANDROID_ABI}"
    NO_DEFAULT_PATH
    REQUIRED
)

find_library(TFLITE_GPU_LIB
    NAMES tensorflowlite_gpu_delegate
    PATHS "${LITERT_SDK_DIR}/jni/${ANDROID_ABI}"
    NO_DEFAULT_PATH
    REQUIRED
)

target_link_libraries(depth_litert
    ${TFLITE_C_LIB}
    ${TFLITE_GPU_LIB}
    ${LOG_LIB}
)

target_compile_options(depth_litert PRIVATE -O3 -fvisibility=hidden)
