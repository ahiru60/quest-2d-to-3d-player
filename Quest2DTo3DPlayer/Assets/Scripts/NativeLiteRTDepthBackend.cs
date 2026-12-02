using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Quest2DTo3D
{
    /// <summary>
    /// Unity C# bridge to the native Android LiteRT (Adreno OpenCL GPU FP16 + XNNPACK fallback)
    /// depth engine (com.quest2dto3d.depth.QuestLiteRTDepthEngine, bundled via Gradle LiteRT 1.4.2).
    ///
    /// Two operating paths:
    ///   1. Zero-Drop Pipelined Video/Browser Path (Primary on Quest):
    ///      UniversalMedia3VideoPlayer and QuestInAppBrowser invoke QuestLiteRTDepthEngine directly on
    ///      their native EGL thread overlapped with video glReadPixels, delivering paired depth with
    ///      zero discarded inferences up to 60 FPS!
    ///   2. Pipelined Direct Unity RenderTexture Async Path (Demo mode / generic RenderTextures):
    ///      Downscales RGB on GPU into ping-pong tiny ARGB32 RTs (e.g. 160x96 = 61 KB), performs
    ///      pipelined 2-deep native RGBA32 AsyncGPUReadback (zero Vulkan format conversion!), and
    ///      polls completed RFloat depth via zero-copy DirectByteBuffer JNI.
    /// </summary>
    public sealed class NativeLiteRTDepthBackend : IDisposable
    {
        private const int ReadbackSlots = 2;

        public bool IsInitialized { get; private set; }
        public bool IsReadbackInFlight => _inFlightReadbacks >= ReadbackSlots;
        public int Width => _width;
        public int Height => _height;

        public float LastInferenceMs
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return (IsInitialized && _javaEngine != null) ? _javaEngine.Call<float>("getLastInferenceMs") : 0f;
#else
                return 0f;
#endif
            }
        }

        public float AverageInferenceMs
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return (IsInitialized && _javaEngine != null) ? _javaEngine.Call<float>("getAverageInferenceMs") : 0f;
#else
                return 0f;
#endif
            }
        }

        public float EstimatedThroughputHz
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return (IsInitialized && _javaEngine != null) ? _javaEngine.Call<float>("getEstimatedThroughputHz") : 0f;
#else
                return 0f;
#endif
            }
        }

        public string BackendLabel
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return (IsInitialized && _javaEngine != null)
                    ? (_javaEngine.Call<string>("getBackendLabel") ?? "LiteRT GPU")
                    : "Unavailable";
#else
                return "Editor";
#endif
            }
        }

        private int _width;
        private int _height;
        private readonly RenderTexture[] _downscaleRTs = new RenderTexture[ReadbackSlots];
        private readonly byte[][] _rgbaStagingBufs = new byte[ReadbackSlots][];
        private readonly bool[] _readbackSlotBusy = new bool[ReadbackSlots];
        private int _nextReadbackSlot;
        private int _inFlightReadbacks;
        private Texture2D _depthUploadTex;
#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaObject _javaEngine;
#endif

        public bool TryInitialize(string streamingAssetsRelativeModelPath, int width, int height)
        {
            DisposeLocalResourcesOnly();

#if !UNITY_ANDROID || UNITY_EDITOR
            IsInitialized = false;
            return false;
#else
            try
            {
                if (string.IsNullOrWhiteSpace(streamingAssetsRelativeModelPath))
                    return false;

                using var engineClass = new AndroidJavaClass("com.quest2dto3d.depth.QuestLiteRTDepthEngine");
                _javaEngine = engineClass.CallStatic<AndroidJavaObject>("getInstance");
                if (_javaEngine == null)
                {
                    Debug.LogWarning("[NativeLiteRT] QuestLiteRTDepthEngine singleton unavailable.");
                    return false;
                }

                using var unityPlayerClass = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unityPlayerClass.GetStatic<AndroidJavaObject>("currentActivity");

                bool ok = _javaEngine.Call<bool>("initialize", activity, streamingAssetsRelativeModelPath, width, height);
                if (!ok)
                {
                    string err = _javaEngine.Call<string>("getLastError");
                    Debug.LogWarning($"[NativeLiteRT] LiteRT init returned false ({err}); falling back to Unity Inference Engine.");
                    _javaEngine.Dispose();
                    _javaEngine = null;
                    IsInitialized = false;
                    return false;
                }

                int actualW = _javaEngine.Call<int>("getWidth");
                int actualH = _javaEngine.Call<int>("getHeight");
                _width = actualW > 0 ? actualW : width;
                _height = actualH > 0 ? actualH : height;

                for (int i = 0; i < ReadbackSlots; i++)
                {
                    _downscaleRTs[i] = new RenderTexture(_width, _height, 0, RenderTextureFormat.ARGB32)
                    {
                        useMipMap = false,
                        autoGenerateMips = false,
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp,
                        name = $"LiteRT_Downscale_{i}_{_width}x{_height}"
                    };
                    _downscaleRTs[i].Create();
                    _rgbaStagingBufs[i] = new byte[_width * _height * 4];
                    _readbackSlotBusy[i] = false;
                }
                _nextReadbackSlot = 0;
                _inFlightReadbacks = 0;

                _depthUploadTex = new Texture2D(_width, _height, TextureFormat.RFloat, false, true)
                {
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    name = $"LiteRT_DepthUpload_{_width}x{_height}"
                };

                IsInitialized = true;
                Debug.Log($"[NativeLiteRT] Ready: {BackendLabel} ({_width}x{_height}, avg={AverageInferenceMs:F1}ms) -> {streamingAssetsRelativeModelPath}");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[NativeLiteRT] Init exception: {ex.Message}");
                DisposeLocalResourcesOnly();
                IsInitialized = false;
                return false;
            }
#endif
        }

        public bool SubmitFrameAsync(int slotIndex, Texture sourceRgbTexture)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsInitialized || _javaEngine == null || sourceRgbTexture == null || _inFlightReadbacks >= ReadbackSlots)
                return false;

            int rbIdx = -1;
            for (int attempt = 0; attempt < ReadbackSlots; attempt++)
            {
                int candidate = (_nextReadbackSlot + attempt) % ReadbackSlots;
                if (!_readbackSlotBusy[candidate] && _downscaleRTs[candidate] != null && _rgbaStagingBufs[candidate] != null)
                {
                    rbIdx = candidate;
                    _nextReadbackSlot = (candidate + 1) % ReadbackSlots;
                    break;
                }
            }
            if (rbIdx < 0)
                return false;

            RenderTexture downscaleRT = _downscaleRTs[rbIdx];
            byte[] staging = _rgbaStagingBufs[rbIdx];
            Graphics.Blit(sourceRgbTexture, downscaleRT);
            _readbackSlotBusy[rbIdx] = true;
            _inFlightReadbacks++;

            // Native TextureFormat.RGBA32 matches RenderTextureFormat.ARGB32 1:1 on Android Vulkan (zero conversion stall!)
            AsyncGPUReadback.Request(downscaleRT, 0, TextureFormat.RGBA32, request =>
            {
                _readbackSlotBusy[rbIdx] = false;
                if (_inFlightReadbacks > 0)
                    _inFlightReadbacks--;

                if (!IsInitialized || _javaEngine == null || request.hasError || staging == null)
                    return;

                NativeArray<byte> pixels = request.GetData<byte>();
                if (pixels.Length != staging.Length)
                    return;

                pixels.CopyTo(staging);
                _javaEngine.Call<bool>("submitUnityRgbaAsync", slotIndex, staging);
            });

            return true;
#else
            return false;
#endif
        }

        public bool TryPollCompletedDepth(RenderTexture targetDepthRT, out int completedSlotIndex)
        {
            completedSlotIndex = -1;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsInitialized || _javaEngine == null || targetDepthRT == null || _depthUploadTex == null)
                return false;

            using (AndroidJavaObject bufObj = _javaEngine.Call<AndroidJavaObject>("tryAcquireUnityDepthBuffer"))
            {
                if (bufObj == null)
                    return false;

                IntPtr rawPtr;
                unsafe
                {
                    rawPtr = (IntPtr)AndroidJNI.GetDirectBufferAddress(bufObj.GetRawObject());
                }
                if (rawPtr == IntPtr.Zero)
                    return false;

                completedSlotIndex = _javaEngine.Call<int>("getLastAcquiredUnitySlot");
                _depthUploadTex.LoadRawTextureData(rawPtr, _width * _height * 4);
                _depthUploadTex.Apply(false, false);
                Graphics.Blit(_depthUploadTex, targetDepthRT);
                return true;
            }
#else
            return false;
#endif
        }

        public void ResetTemporalGuard()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (IsInitialized && _javaEngine != null)
            {
                try { _javaEngine.Call("resetTemporalGuard"); } catch { }
            }
#endif
        }

        private void DisposeLocalResourcesOnly()
        {
            _inFlightReadbacks = 0;
            _nextReadbackSlot = 0;

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_javaEngine != null)
            {
                _javaEngine.Dispose();
                _javaEngine = null;
            }
#endif

            if (_depthUploadTex != null)
            {
                UnityEngine.Object.Destroy(_depthUploadTex);
                _depthUploadTex = null;
            }

            for (int i = 0; i < ReadbackSlots; i++)
            {
                _readbackSlotBusy[i] = false;
                _rgbaStagingBufs[i] = null;
                if (_downscaleRTs[i] != null)
                {
                    _downscaleRTs[i].Release();
                    UnityEngine.Object.Destroy(_downscaleRTs[i]);
                    _downscaleRTs[i] = null;
                }
            }
        }

        public void Dispose()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (IsInitialized && _javaEngine != null)
            {
                try { _javaEngine.Call("shutdown"); } catch { }
            }
#endif
            IsInitialized = false;
            DisposeLocalResourcesOnly();
        }
    }
}
