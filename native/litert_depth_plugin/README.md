# Native LiteRT (OpenCL GPU FP16) Depth Plugin for Meta Quest 3

This native C++17 plugin (`libdepth_litert.so`) runs monocular depth estimation asynchronously on a dedicated background thread using **LiteRT's Adreno OpenCL GPU Delegate (FP16 + Sustained Speed + OpenCL Binary Serialization Cache)**, leaving Unity's 72–90 Hz VR render loop completely unblocked.

## Setup & Build (3 Steps)

### 1. Place LiteRT Android SDK files
Download the official `litert` + `litert-gpu` Android `.aar` packages (from Maven Central `com.google.ai.edge.litert`) and extract the `headers/` and `jni/arm64-v8a/*.so` into:
```text
native/litert_depth_plugin/third_party/litert/
  include/tensorflow/lite/c/c_api.h
  include/tensorflow/lite/delegates/gpu/delegate.h
  jni/arm64-v8a/libtensorflowlite_c.so
  jni/arm64-v8a/libtensorflowlite_gpu_delegate.so
```

### 2. Compile `libdepth_litert.so` for Meta Quest (`arm64-v8a`)
```powershell
cd "native\litert_depth_plugin"
.\build_android.ps1
```
This auto-detects Unity's bundled Android NDK (or `$env:ANDROID_NDK_HOME`), compiles `libdepth_litert.so`, and copies it + the LiteRT `.so` libraries directly into:
`Quest2DTo3DPlayer/Assets/Plugins/Android/libs/arm64-v8a/`

### 3. Export `.tflite` models & enable in Unity
```powershell
cd "tools\depth_models"
uv run export_litert.py
```
Then in Unity (`CurvedCinemaScreen` → `DepthEstimator`), switch **Backend Mode** from `UnityInferenceEngine` to `NativeLiteRT_WithFallback`.
*(If `libdepth_litert.so` or a `.tflite` file is missing—or when testing in the Unity Editor—it automatically falls back to Unity Inference Engine.)*
