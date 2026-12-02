#pragma once

#include <cstdint>

#if defined(__GNUC__) || defined(__clang__)
#define DEPTH_LITERT_API __attribute__((visibility("default")))
#else
#define DEPTH_LITERT_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

// Initializes the LiteRT interpreter + Adreno OpenCL GPU delegate (FP16, sustained speed, binary cache)
// and starts the dedicated background inference worker thread.
// Returns 1 on success, 0 on failure.
DEPTH_LITERT_API int DepthLiteRT_Init(const char* modelPath, const char* cacheDir, int width, int height);

// Submits a downscaled RGB24 frame (width * height * 3 bytes) for the given ring-buffer slot.
// Non-blocking: overwrites the pending slot if the worker is busy so latency never accumulates.
// Returns 1 if accepted, 0 otherwise.
DEPTH_LITERT_API int DepthLiteRT_SubmitRgbFrame(int slotIndex, const uint8_t* rgbBytes, int byteLength);

// Non-blocking poll from Unity's main thread.
// If a new depth map is ready, copies width * height floats in [0, 1] into outDepthFloats,
// writes the matching ring-buffer slotIndex to *outSlotIndex, and returns 1. Otherwise returns 0.
DEPTH_LITERT_API int DepthLiteRT_TryAcquireDepth(float* outDepthFloats, int floatCount, int* outSlotIndex);

// Returns the most recent inference duration in milliseconds.
DEPTH_LITERT_API float DepthLiteRT_GetLastInferenceMs();

// Stops the worker thread and releases LiteRT GPU delegate resources.
DEPTH_LITERT_API void DepthLiteRT_Shutdown();

#ifdef __cplusplus
}
#endif
