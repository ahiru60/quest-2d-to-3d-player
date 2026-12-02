#include "depth_litert_plugin.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstring>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "tensorflow/lite/c/c_api.h"
#include "tensorflow/lite/delegates/gpu/delegate.h"

#ifdef __ANDROID__
#include <android/log.h>
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, "DepthLiteRT", __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, "DepthLiteRT", __VA_ARGS__)
#else
#include <cstdio>
#define LOGI(...) do { std::printf("[DepthLiteRT] " __VA_ARGS__); std::printf("\n"); } while (0)
#define LOGE(...) do { std::fprintf(stderr, "[DepthLiteRT ERROR] " __VA_ARGS__); std::fprintf(stderr, "\n"); } while (0)
#endif

namespace {

struct LiteRTState {
    int width = 0;
    int height = 0;
    bool inputIsNchw = false;

    TfLiteModel* model = nullptr;
    TfLiteInterpreterOptions* options = nullptr;
    TfLiteDelegate* gpuDelegate = nullptr;
    TfLiteInterpreter* interpreter = nullptr;

    std::thread workerThread;
    std::atomic<bool> running{false};
    std::atomic<float> lastInferenceMs{0.0f};

    // Pending input frame (latest-wins so we never build up a stale backlog)
    std::mutex inputMutex;
    std::condition_variable inputCv;
    bool hasPendingInput = false;
    int pendingSlotIndex = -1;
    std::vector<uint8_t> pendingRgb;

    // Completed output depth map (latest-wins)
    std::mutex outputMutex;
    bool hasCompletedOutput = false;
    int completedSlotIndex = -1;
    std::vector<float> completedDepth;

    // Scratch buffers owned solely by the worker thread
    std::vector<uint8_t> workRgb;
    std::vector<float> inputFloats;
    std::vector<float> outputFloats;
};

std::mutex g_lifecycleMutex;
std::unique_ptr<LiteRTState> g_state;

void ConvertRgb24ToFloatTensor(const uint8_t* rgb, int width, int height, bool nchw, std::vector<float>& dst) {
    const int pixelCount = width * height;
    const float inv255 = 1.0f / 255.0f;

    if (nchw) {
        // [1, 3, H, W]
        float* rPlane = dst.data();
        float* gPlane = dst.data() + pixelCount;
        float* bPlane = dst.data() + pixelCount * 2;
        for (int i = 0; i < pixelCount; ++i) {
            const int base = i * 3;
            rPlane[i] = static_cast<float>(rgb[base + 0]) * inv255;
            gPlane[i] = static_cast<float>(rgb[base + 1]) * inv255;
            bPlane[i] = static_cast<float>(rgb[base + 2]) * inv255;
        }
    } else {
        // [1, H, W, 3] (standard TFLite/LiteRT NHWC layout)
        const int count = pixelCount * 3;
        for (int i = 0; i < count; ++i) {
            dst[i] = static_cast<float>(rgb[i]) * inv255;
        }
    }
}

void WorkerLoop(LiteRTState* state) {
    const int pixelCount = state->width * state->height;
    state->workRgb.resize(static_cast<size_t>(pixelCount) * 3);
    state->inputFloats.resize(static_cast<size_t>(pixelCount) * 3);
    state->outputFloats.resize(static_cast<size_t>(pixelCount));

    while (state->running.load(std::memory_order_acquire)) {
        int slotIndex = -1;
        {
            std::unique_lock<std::mutex> lock(state->inputMutex);
            state->inputCv.wait(lock, [state]() {
                return !state->running.load(std::memory_order_acquire) || state->hasPendingInput;
            });

            if (!state->running.load(std::memory_order_acquire))
                break;

            slotIndex = state->pendingSlotIndex;
            std::swap(state->workRgb, state->pendingRgb);
            state->hasPendingInput = false;
        }

        const auto t0 = std::chrono::steady_clock::now();

        ConvertRgb24ToFloatTensor(
            state->workRgb.data(),
            state->width,
            state->height,
            state->inputIsNchw,
            state->inputFloats);

        TfLiteTensor* inputTensor = TfLiteInterpreterGetInputTensor(state->interpreter, 0);
        if (!inputTensor)
            continue;

        if (TfLiteTensorCopyFromBuffer(
                inputTensor,
                state->inputFloats.data(),
                state->inputFloats.size() * sizeof(float)) != kTfLiteOk) {
            LOGE("Failed to copy input buffer.");
            continue;
        }

        if (TfLiteInterpreterInvoke(state->interpreter) != kTfLiteOk) {
            LOGE("LiteRT invoke failed.");
            continue;
        }

        const TfLiteTensor* outputTensor = TfLiteInterpreterGetOutputTensor(state->interpreter, 0);
        if (!outputTensor)
            continue;

        if (TfLiteTensorCopyToBuffer(
                outputTensor,
                state->outputFloats.data(),
                state->outputFloats.size() * sizeof(float)) != kTfLiteOk) {
            LOGE("Failed to copy output buffer.");
            continue;
        }

        const auto t1 = std::chrono::steady_clock::now();
        const float elapsedMs = std::chrono::duration<float, std::milli>(t1 - t0).count();
        state->lastInferenceMs.store(elapsedMs, std::memory_order_relaxed);

        {
            std::lock_guard<std::mutex> lock(state->outputMutex);
            std::memcpy(
                state->completedDepth.data(),
                state->outputFloats.data(),
                static_cast<size_t>(pixelCount) * sizeof(float));
            state->completedSlotIndex = slotIndex;
            state->hasCompletedOutput = true;
        }
    }
}

void ShutdownLocked() {
    if (!g_state)
        return;

    g_state->running.store(false, std::memory_order_release);
    g_state->inputCv.notify_all();
    if (g_state->workerThread.joinable())
        g_state->workerThread.join();

    if (g_state->interpreter)
        TfLiteInterpreterDelete(g_state->interpreter);
    if (g_state->options)
        TfLiteInterpreterOptionsDelete(g_state->options);
    if (g_state->gpuDelegate)
        TfLiteGpuDelegateV2Delete(g_state->gpuDelegate);
    if (g_state->model)
        TfLiteModelDelete(g_state->model);

    g_state.reset();
}

}  // namespace

extern "C" {

int DepthLiteRT_Init(const char* modelPath, const char* cacheDir, int width, int height) {
    std::lock_guard<std::mutex> lock(g_lifecycleMutex);
    ShutdownLocked();

    if (!modelPath || width <= 0 || height <= 0) {
        LOGE("Invalid init arguments.");
        return 0;
    }

    auto state = std::make_unique<LiteRTState>();
    state->width = width;
    state->height = height;
    state->pendingRgb.resize(static_cast<size_t>(width) * height * 3);
    state->completedDepth.resize(static_cast<size_t>(width) * height);

    state->model = TfLiteModelCreateFromFile(modelPath);
    if (!state->model) {
        LOGE("Failed to load model: %s", modelPath);
        return 0;
    }

    state->options = TfLiteInterpreterOptionsCreate();
    TfLiteInterpreterOptionsSetNumThreads(state->options, 4);

    // Configure Adreno 740 OpenCL GPU Delegate for sustained VR workloads (FP16 + binary cache)
    TfLiteGpuDelegateOptionsV2 gpuOpts = TfLiteGpuDelegateOptionsV2Default();
    gpuOpts.is_precision_loss_allowed = 1;  // FP16 compute on Adreno
    gpuOpts.inference_preference = TFLITE_GPU_INFERENCE_PREFERENCE_SUSTAINED_SPEED;
    gpuOpts.inference_priority1 = TFLITE_GPU_INFERENCE_PRIORITY_MIN_LATENCY;
    gpuOpts.inference_priority2 = TFLITE_GPU_INFERENCE_PRIORITY_MIN_MEMORY_USAGE;
    gpuOpts.inference_priority3 = TFLITE_GPU_INFERENCE_PRIORITY_MAX_PRECISION;

    std::string cacheDirStr;
    if (cacheDir && cacheDir[0] != '\0') {
        cacheDirStr = cacheDir;
        gpuOpts.experimental_flags |= TFLITE_GPU_EXPERIMENTAL_FLAGS_ENABLE_SERIALIZATION;
        gpuOpts.serialization_dir = cacheDirStr.c_str();
        gpuOpts.model_token = "quest_depth_fp16_v1";
    }

    state->gpuDelegate = TfLiteGpuDelegateV2Create(&gpuOpts);
    if (state->gpuDelegate) {
        TfLiteInterpreterOptionsAddDelegate(state->options, state->gpuDelegate);
        LOGI("Attached LiteRT GPU Delegate (FP16, Sustained Speed, Cache=%s)", cacheDirStr.c_str());
    } else {
        LOGE("GPU Delegate creation failed; falling back to XNNPACK CPU.");
    }

    state->interpreter = TfLiteInterpreterCreate(state->model, state->options);
    if (!state->interpreter) {
        LOGE("Failed to create TfLiteInterpreter.");
        g_state = std::move(state);
        ShutdownLocked();
        return 0;
    }

    if (TfLiteInterpreterAllocateTensors(state->interpreter) != kTfLiteOk) {
        LOGE("Failed to allocate tensors.");
        g_state = std::move(state);
        ShutdownLocked();
        return 0;
    }

    // Auto-detect NCHW vs NHWC from input tensor shape
    const TfLiteTensor* inputTensor = TfLiteInterpreterGetInputTensor(state->interpreter, 0);
    if (inputTensor && TfLiteTensorNumDims(inputTensor) == 4) {
        const int d1 = TfLiteTensorDim(inputTensor, 1);
        const int d3 = TfLiteTensorDim(inputTensor, 3);
        state->inputIsNchw = (d1 == 3 && d3 != 3);
    }

    state->running.store(true, std::memory_order_release);
    state->workerThread = std::thread(WorkerLoop, state.get());

    g_state = std::move(state);
    LOGI("Initialized LiteRT Depth Plugin (%dx%d, layout=%s)", width, height, g_state->inputIsNchw ? "NCHW" : "NHWC");
    return 1;
}

int DepthLiteRT_SubmitRgbFrame(int slotIndex, const uint8_t* rgbBytes, int byteLength) {
    if (!g_state || !rgbBytes)
        return 0;

    const int expectedBytes = g_state->width * g_state->height * 3;
    if (byteLength != expectedBytes)
        return 0;

    {
        std::lock_guard<std::mutex> lock(g_state->inputMutex);
        std::memcpy(g_state->pendingRgb.data(), rgbBytes, static_cast<size_t>(expectedBytes));
        g_state->pendingSlotIndex = slotIndex;
        g_state->hasPendingInput = true;
    }
    g_state->inputCv.notify_one();
    return 1;
}

int DepthLiteRT_TryAcquireDepth(float* outDepthFloats, int floatCount, int* outSlotIndex) {
    if (!g_state || !outDepthFloats || !outSlotIndex)
        return 0;

    const int expectedFloats = g_state->width * g_state->height;
    if (floatCount < expectedFloats)
        return 0;

    std::lock_guard<std::mutex> lock(g_state->outputMutex);
    if (!g_state->hasCompletedOutput)
        return 0;

    std::memcpy(outDepthFloats, g_state->completedDepth.data(), static_cast<size_t>(expectedFloats) * sizeof(float));
    *outSlotIndex = g_state->completedSlotIndex;
    g_state->hasCompletedOutput = false;
    return 1;
}

float DepthLiteRT_GetLastInferenceMs() {
    if (!g_state)
        return 0.0f;
    return g_state->lastInferenceMs.load(std::memory_order_relaxed);
}

void DepthLiteRT_Shutdown() {
    std::lock_guard<std::mutex> lock(g_lifecycleMutex);
    ShutdownLocked();
}

}  // extern "C"
