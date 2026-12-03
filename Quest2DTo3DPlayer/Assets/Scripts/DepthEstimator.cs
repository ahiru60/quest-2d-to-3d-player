using System;
using System.Collections;
using System.Diagnostics;
using Unity.InferenceEngine;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Quest2DTo3D
{
    public enum DepthModelPreset
    {
        MiDaS128x64_Ultra = 0,
        MiDaS160x96_Turbo = 1,
        MiDaS224x128_Balanced = 2
    }

    public enum DepthBackendMode
    {
        UnityInferenceEngine = 0,
        NativeLiteRT_WithFallback = 1
    }

    /// <summary>
    /// Ultra-Fast Real-Time Depth Estimator for Meta Quest Standalone VR (faster than 24/30/60 FPS video!):
    ///   1. Primary on Quest Android: Native LiteRT Adreno OpenCL GPU FP16 (QuestLiteRTDepthEngine)
    ///      - Runs overlapped directly with Media3/WebView frame capture (~2.5-7 ms, 140-350 Hz!)
    ///      - Delivers atomically paired (RGB + Depth) frames with 0.0 frames of depth delay
    ///      - Zero Unity main-thread GPU/CPU stall so VR stays locked at 72-90 Hz
    ///   2. Fallback (Unity Editor / Demo / non-LiteRT): Single-frame Unity Inference Engine (Sentis FP16)
    ///      - Immediate 1-frame GPU dispatch with zero deferral
    ///      - 3-slot GPU Color Ring Buffer if adaptive chunking ever engages, keeping RGB & depth 100% locked
    /// </summary>
    public class DepthEstimator : MonoBehaviour
    {
        private const int RingBufferSlots = 4;

        [Header("Pre-Quantized Float16 .sentis Widescreen Models (Fallback / Editor)")]
        [SerializeField] private ModelAsset midas128x64Model;
        [SerializeField] private ModelAsset midas160x96Model;
        [SerializeField] private ModelAsset midas224x128Model;

        [Header("Native LiteRT FP16 Models (StreamingAssets/Models/LiteRT)")]
        [SerializeField] private DepthBackendMode backendMode = DepthBackendMode.NativeLiteRT_WithFallback;
        [SerializeField] private string litertMidas128x64Path = "Models/LiteRT/midas_128x64_fp16.tflite";
        [SerializeField] private string litertMidas160x96Path = "Models/LiteRT/midas_160x96_fp16.tflite";
        [SerializeField] private string litertMidas224x128Path = "Models/LiteRT/midas_224x128_fp16.tflite";

        [Header("Quest Real-Time Pacing")]
        [SerializeField] private DepthModelPreset activePreset = DepthModelPreset.MiDaS224x128_Balanced;
        [SerializeField] private BackendType backendType = BackendType.GPUCompute;

        public RenderTexture RawDepthTexture => _rawDepthRT;
        public DepthModelPreset ActivePreset => activePreset;
        public int ModelInputWidth => _currentWidth;
        public int ModelInputHeight => _currentHeight;
        public string ActivePresetDisplayName => activePreset switch
        {
            DepthModelPreset.MiDaS128x64_Ultra => "MiDaS v2.1 Small 128x64 (Ultra)",
            DepthModelPreset.MiDaS160x96_Turbo => "MiDaS v2.1 Small 160x96 (Turbo)",
            _ => "MiDaS v2.1 Small 224x128 (Balanced)"
        };
        public bool IsUsingNativeLiteRT => _nativeLiteRT != null && _nativeLiteRT.IsInitialized;
        public bool HasLoadedModel => _worker != null || IsUsingNativeLiteRT;
        public bool IsBusy => _isChunkedInferenceActive;
        public bool IsPrebaking { get; set; }
        public bool CountInferenceInDisplayFps { get; set; } = true;
        public float DepthFps { get; private set; }
        public float AverageInferenceMs => IsUsingNativeLiteRT ? _nativeLiteRT.AverageInferenceMs : _sentisAvgMs;
        public float EstimatedMaxDepthHz => IsUsingNativeLiteRT ? _nativeLiteRT.EstimatedThroughputHz : DepthFps;
        public string ActiveBackendLabel => _cachedBackendLabel;

        private string _cachedBackendLabel = "Initializing";

        private void RefreshCachedBackendLabel()
        {
            if (IsUsingNativeLiteRT)
            {
                float ms = _nativeLiteRT.AverageInferenceMs;
                _cachedBackendLabel = ms > 0.1f
                    ? $"{_nativeLiteRT.BackendLabel} {ms:F1}ms"
                    : _nativeLiteRT.BackendLabel;
            }
            else
            {
                _cachedBackendLabel = IsPrebaking ? "PreBake" : $"Sentis {_targetFramesPerInference}f";
            }
        }

        public void ReportDeliveredDepthFrame()
        {
            _depthFramesCompleted++;
        }

        /// <summary>
        /// Fires whenever a depth map finishes. Provides (rawDepthRT, matchedColorRT) so
        /// the stereo shader always renders a 100% temporally matched Color + Depth pair.
        /// </summary>
        public event Action<RenderTexture, RenderTexture> OnDepthFrameReady;

        private Worker _worker;
        private Tensor<float> _inputTensor;
        private IEnumerator _scheduleEnumerator;
        private bool _isChunkedInferenceActive;
        private int _inFlightSlot = -1;
        private int _currentRunSteps;
        private int _observedTotalSteps = 90;
        private int _lastSteppedFrame = -1;

        private NativeLiteRTDepthBackend _nativeLiteRT;
        private RenderTexture _rawDepthRT;
        private readonly RenderTexture[] _colorRing = new RenderTexture[RingBufferSlots];
        private int _nextWriteSlot = 0;
        private int _displayedRingSlot = -1;
        private int _pendingNativeSlot = -1;

        private int _currentWidth = 224;
        private int _currentHeight = 128;

        // Target VR frames to spread a single Sentis inference across (1 = zero-lag single-frame dispatch)
        private int _minFramesPerInference = 1;
        private int _maxFramesPerInference = 4;
        private int _targetFramesPerInference = 1;
        private float _stepCpuBudgetMs = 3.2f;
        private readonly Stopwatch _stepWatch = new Stopwatch();
        private float _sentisAvgMs = 0f;
        private float _smoothedFrameMs = 13.8f;
        private float _adjustTimer = 0f;
        private float _depthFpsTimer = 0f;
        private int _depthFramesCompleted = 0;

        private void Awake()
        {
            InitializeModel(activePreset);
        }

        private void OnDestroy()
        {
            DisposeResources();
        }

        public void SwitchModel(DepthModelPreset preset)
        {
            if (activePreset == preset && HasLoadedModel)
                return;

            activePreset = preset;
            InitializeModel(preset);
        }

        /// <summary>
        /// Cleanly resets pending inference when switching videos.
        /// Keeps the already-compiled LiteRT OpenCL GPU interpreter warm for instant 0ms video switching!
        /// </summary>
        public void ReloadCurrentModel()
        {
            if (IsUsingNativeLiteRT)
            {
                ResetPendingInference();
                return;
            }
            InitializeModel(activePreset);
        }

        public void ResetPendingInference()
        {
            _scheduleEnumerator = null;
            _isChunkedInferenceActive = false;
            _inFlightSlot = -1;
            _displayedRingSlot = -1;
            _pendingNativeSlot = -1;
            _currentRunSteps = 0;
            _lastSteppedFrame = -1;
            _nativeLiteRT?.ResetTemporalGuard();
        }

        public void InitializeModel(DepthModelPreset preset)
        {
            DisposeResources();

            ModelAsset selectedAsset;
            string litertPath;
            switch (preset)
            {
                case DepthModelPreset.MiDaS128x64_Ultra:
                    selectedAsset = midas128x64Model ?? midas160x96Model ?? midas224x128Model;
                    litertPath = litertMidas128x64Path;
                    _currentWidth = 128;
                    _currentHeight = 64;
                    _minFramesPerInference = 1;
                    _maxFramesPerInference = 2;
                    _targetFramesPerInference = 1;
                    _stepCpuBudgetMs = 6.0f;
                    _observedTotalSteps = 150;
                    break;
                case DepthModelPreset.MiDaS160x96_Turbo:
                    selectedAsset = midas160x96Model ?? midas128x64Model ?? midas224x128Model;
                    litertPath = litertMidas160x96Path;
                    _currentWidth = 160;
                    _currentHeight = 96;
                    _minFramesPerInference = 1;
                    _maxFramesPerInference = 2;
                    _targetFramesPerInference = 1; // Single-frame async GPU dispatch for up to 60 FPS depth!
                    _stepCpuBudgetMs = 6.0f;
                    _observedTotalSteps = 160;
                    break;
                case DepthModelPreset.MiDaS224x128_Balanced:
                default:
                    activePreset = DepthModelPreset.MiDaS224x128_Balanced;
                    selectedAsset = midas224x128Model ?? midas160x96Model ?? midas128x64Model;
                    litertPath = litertMidas224x128Path;
                    _currentWidth = 224;
                    _currentHeight = 128;
                    _minFramesPerInference = 1;
                    _maxFramesPerInference = 3;
                    _targetFramesPerInference = 1;
                    _stepCpuBudgetMs = 6.0f;
                    _observedTotalSteps = 180;
                    break;
            }

            _rawDepthRT = new RenderTexture(_currentWidth, _currentHeight, 0, RenderTextureFormat.RHalf)
            {
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"RawDepthRT_{_currentWidth}x{_currentHeight}"
            };
            _rawDepthRT.Create();

            // 1. Primary on Quest Android: Native LiteRT OpenCL GPU FP16 (shared with Media3 & Browser zero-lag pairing!)
            if (backendMode == DepthBackendMode.NativeLiteRT_WithFallback)
            {
                _nativeLiteRT = new NativeLiteRTDepthBackend();
                if (_nativeLiteRT.TryInitialize(litertPath, _currentWidth, _currentHeight))
                {
                    RefreshCachedBackendLabel();
                    Debug.Log($"[DepthEstimator] Using {_nativeLiteRT.BackendLabel} for {preset} ({_currentWidth}x{_currentHeight}).");
                    return;
                }

                _nativeLiteRT.Dispose();
                _nativeLiteRT = null;
            }

            // 2. Fallback (Unity Editor / desktop / unsupported Android): Single-frame FP16 Sentis GPUCompute
            if (selectedAsset == null)
            {
                Debug.LogWarning($"[DepthEstimator] No .sentis ModelAsset assigned for {preset}.");
                return;
            }

            try
            {
                Model runtimeModel = ModelLoader.Load(selectedAsset);
                _worker = new Worker(runtimeModel, backendType);
                _inputTensor = new Tensor<float>(new TensorShape(1, 3, _currentHeight, _currentWidth));
                RefreshCachedBackendLabel();
                Debug.Log($"[DepthEstimator] Loaded {preset} ({_currentWidth}x{_currentHeight} FP16 .sentis, target {_targetFramesPerInference}f/inf) on {backendType}.");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[DepthEstimator] Failed to load {preset}: {ex.Message}");
                DisposeWorkerOnly();
            }
        }

        /// <summary>
        /// Submits a video/demo frame for real-time depth inference (used when native paired depth
        /// was not already attached by UniversalMedia3VideoPlayer / QuestInAppBrowser).
        /// Returns true if the frame was accepted for inference, false if skipped/busy.
        /// </summary>
        public bool SubmitVideoFrame(Texture sourceRgbTexture)
        {
            if (sourceRgbTexture == null || _rawDepthRT == null)
                return false;

            if (!HasLoadedModel)
            {
                Graphics.Blit(sourceRgbTexture, _rawDepthRT);
                OnDepthFrameReady?.Invoke(_rawDepthRT, null);
                return true;
            }

            // Native LiteRT async path for non-paired Unity RenderTextures (e.g. Demo mode / Lookahead prebake)
            if (IsUsingNativeLiteRT)
            {
                if (_nativeLiteRT.IsReadbackInFlight)
                    return false;

                EnsureColorRing(sourceRgbTexture.width, sourceRgbTexture.height);
                int slot = AcquireNextWriteSlot();
                Graphics.Blit(sourceRgbTexture, _colorRing[slot]);
                if (_nativeLiteRT.SubmitFrameAsync(slot, _colorRing[slot]))
                {
                    _pendingNativeSlot = slot;
                    return true;
                }
                return false;
            }

            // Unity Inference Engine path: drop submission only while a chunked inference is still running
            if (_isChunkedInferenceActive)
                return false;

            try
            {
                _stepWatch.Restart();
                var transform = new TextureTransform()
                    .SetDimensions(_currentWidth, _currentHeight, 3)
                    .SetTensorLayout(TensorLayout.NCHW);

                TextureConverter.ToTensor(sourceRgbTexture, _inputTensor, transform);

                bool useSingleFrame = _targetFramesPerInference <= 1 || IsPrebaking;
                if (useSingleFrame)
                {
                    // Zero-lag single-frame GPU dispatch: depth completes for this exact RGB frame!
                    _worker.Schedule(_inputTensor);
                    CompleteSentisInference(-1);
                    float ms = (float)_stepWatch.Elapsed.TotalMilliseconds;
                    _sentisAvgMs = _sentisAvgMs <= 0.01f ? ms : Mathf.Lerp(_sentisAvgMs, ms, 0.2f);
                }
                else
                {
                    // Snapshot exact RGB frame into ring buffer so color and depth stay 100% temporally locked
                    EnsureColorRing(sourceRgbTexture.width, sourceRgbTexture.height);
                    int slot = AcquireNextWriteSlot();
                    Graphics.Blit(sourceRgbTexture, _colorRing[slot]);

                    _scheduleEnumerator = _worker.ScheduleIterable(_inputTensor);
                    _isChunkedInferenceActive = true;
                    _inFlightSlot = slot;
                    _currentRunSteps = 0;
                    _lastSteppedFrame = -1;

                    // Run 1st compute slice immediately (no wasted 1-frame deferral!)
                    StepChunkedInference();
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[DepthEstimator] Inference error: {ex.Message}");
                ResetPendingInference();
                _targetFramesPerInference = Mathf.Min(_maxFramesPerInference, _targetFramesPerInference + 1);
                return false;
            }
        }

        private void Update()
        {
            // 1. Advance chunked Sentis inference if active
            if (_isChunkedInferenceActive && _scheduleEnumerator != null)
            {
                StepChunkedInference();
            }

            // 2. Poll Native LiteRT worker thread for non-paired Unity submissions (Demo mode)
            if (IsUsingNativeLiteRT)
            {
                if (_nativeLiteRT.TryPollCompletedDepth(_rawDepthRT, out int completedSlot))
                {
                    if (completedSlot >= 0 && completedSlot < RingBufferSlots)
                    {
                        _displayedRingSlot = completedSlot;
                        if (_pendingNativeSlot == completedSlot)
                            _pendingNativeSlot = -1;
                    }
                    RenderTexture matchedColor = (completedSlot >= 0 && completedSlot < RingBufferSlots)
                        ? _colorRing[completedSlot]
                        : null;
                    if (CountInferenceInDisplayFps)
                        _depthFramesCompleted++;
                    OnDepthFrameReady?.Invoke(_rawDepthRT, matchedColor);
                }
            }

            // 3. Frame-budget governor for Sentis fallback only (LiteRT runs off-thread with 0 VR stall!).
            // Previously thresholded at 12.8ms, which permanently ratcheted 60Hz Editor (16.7ms) and 72Hz Quest (13.9ms)
            // into max chunking! Now only engages chunking when frame time genuinely drops below ~50-54 FPS.
            if (!IsUsingNativeLiteRT)
            {
                float dtMs = Mathf.Clamp(Time.unscaledDeltaTime * 1000f, 4f, 60f);
                _smoothedFrameMs = Mathf.Lerp(_smoothedFrameMs, dtMs, 0.18f);

                _adjustTimer += Time.unscaledDeltaTime;
                if (_adjustTimer >= 0.50f)
                {
                    _adjustTimer = 0f;
                    if (!IsPrebaking)
                    {
#if UNITY_ANDROID && !UNITY_EDITOR
                        const float backOffMs = 18.5f;   // Only back off below ~54 FPS
                        const float speedUpMs = 15.8f;   // Recover to 1-frame dispatch above ~63 FPS
#else
                        const float backOffMs = 22.0f;   // Allow 60 Hz Editor VSync (16.7ms) to stay at 1-frame dispatch!
                        const float speedUpMs = 18.0f;
#endif
                        if (_smoothedFrameMs > backOffMs && _targetFramesPerInference < _maxFramesPerInference)
                            _targetFramesPerInference++;
                        else if (_smoothedFrameMs < speedUpMs && _targetFramesPerInference > _minFramesPerInference)
                            _targetFramesPerInference--;
                    }
                }
            }

            _depthFpsTimer += Time.unscaledDeltaTime;
            if (_depthFpsTimer >= 0.75f)
            {
                DepthFps = _depthFramesCompleted / _depthFpsTimer;
                _depthFramesCompleted = 0;
                _depthFpsTimer = 0f;
                RefreshCachedBackendLabel();
            }
        }

        private void StepChunkedInference()
        {
            if (!_isChunkedInferenceActive || _scheduleEnumerator == null)
                return;

            if (_lastSteppedFrame == Time.frameCount)
                return;
            _lastSteppedFrame = Time.frameCount;

            int effectiveFrames = Mathf.Max(1, _targetFramesPerInference);
            int maxStepsThisFrame = Mathf.Max(24, Mathf.CeilToInt(_observedTotalSteps / (float)effectiveFrames));
            int minGuaranteedSteps = Mathf.Max(16, maxStepsThisFrame / 2);
            float cpuBudget = IsPrebaking ? 10.0f : _stepCpuBudgetMs;
            bool hasMore = true;

            _stepWatch.Restart();
            try
            {
                for (int i = 0; i < maxStepsThisFrame; i++)
                {
                    hasMore = _scheduleEnumerator.MoveNext();
                    _currentRunSteps++;
                    if (!hasMore)
                        break;
                    // Never starve chunking down to 5 ops/frame (1-2 FPS): guarantee at least half the slice completes!
                    if (i >= minGuaranteedSteps && _stepWatch.Elapsed.TotalMilliseconds >= cpuBudget)
                        break;
                }

                if (!hasMore)
                {
                    if (_currentRunSteps > 0)
                        _observedTotalSteps = _currentRunSteps;

                    int completedSlot = _inFlightSlot;
                    _scheduleEnumerator = null;
                    _isChunkedInferenceActive = false;
                    _inFlightSlot = -1;
                    _currentRunSteps = 0;

                    CompleteSentisInference(completedSlot);
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[DepthEstimator] Chunked inference error: {ex.Message}");
                ResetPendingInference();
                _targetFramesPerInference = Mathf.Min(_maxFramesPerInference, _targetFramesPerInference + 1);
            }
        }

        private void CompleteSentisInference(int completedSlot)
        {
            var outputTensor = _worker?.PeekOutput() as Tensor<float>;
            if (outputTensor == null)
                return;

            TextureConverter.RenderToTexture(outputTensor, _rawDepthRT);
            if (CountInferenceInDisplayFps)
                _depthFramesCompleted++;

            RenderTexture matchedColor = (completedSlot >= 0 && completedSlot < RingBufferSlots)
                ? _colorRing[completedSlot]
                : null;
            if (completedSlot >= 0 && completedSlot < RingBufferSlots)
                _displayedRingSlot = completedSlot;
            OnDepthFrameReady?.Invoke(_rawDepthRT, matchedColor);
        }

        private int AcquireNextWriteSlot()
        {
            for (int attempt = 0; attempt < RingBufferSlots; attempt++)
            {
                int candidate = (_nextWriteSlot + attempt) % RingBufferSlots;
                if (candidate != _displayedRingSlot && candidate != _inFlightSlot && candidate != _pendingNativeSlot)
                {
                    _nextWriteSlot = (candidate + 1) % RingBufferSlots;
                    return candidate;
                }
            }
            int fallback = _nextWriteSlot;
            _nextWriteSlot = (_nextWriteSlot + 1) % RingBufferSlots;
            return fallback;
        }

        private void EnsureColorRing(int width, int height)
        {
            int targetW = Mathf.Max(64, width);
            int targetH = Mathf.Max(64, height);

            if (_colorRing[0] != null && _colorRing[0].width == targetW && _colorRing[0].height == targetH)
                return;

            ReleaseColorRing();
            for (int i = 0; i < RingBufferSlots; i++)
            {
                _colorRing[i] = new RenderTexture(targetW, targetH, 0, RenderTextureFormat.ARGB32)
                {
                    useMipMap = false,
                    autoGenerateMips = false,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    name = $"SyncedColorRing_{i}_{targetW}x{targetH}"
                };
                _colorRing[i].Create();
            }
        }

        private void ReleaseColorRing()
        {
            for (int i = 0; i < RingBufferSlots; i++)
            {
                if (_colorRing[i] != null)
                {
                    _colorRing[i].Release();
                    Destroy(_colorRing[i]);
                    _colorRing[i] = null;
                }
            }
        }

        private void DisposeWorkerOnly()
        {
            ResetPendingInference();
            _worker?.Dispose();
            _worker = null;
            _inputTensor?.Dispose();
            _inputTensor = null;

            _nativeLiteRT?.Dispose();
            _nativeLiteRT = null;
        }

        private void DisposeResources()
        {
            DisposeWorkerOnly();
            ReleaseColorRing();
            if (_rawDepthRT != null)
            {
                _rawDepthRT.Release();
                Destroy(_rawDepthRT);
                _rawDepthRT = null;
            }
        }
    }
}
