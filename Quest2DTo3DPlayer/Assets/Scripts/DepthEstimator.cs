using System;
using System.Collections;
using Unity.InferenceEngine;
using UnityEngine;

namespace Quest2DTo3D
{
    public enum DepthModelPreset
    {
        MiDaS160_30Hz = 0,
        MiDaS128_60Hz = 1,
        MiDaS256_HQ = 2,
        DepthAnythingV2_280 = 3
    }

    /// <summary>
    /// High-throughput Quest Standalone monocular depth estimator (targeting 30-60 Hz depth
    /// while keeping VR head-tracking locked at 72 Hz without GPU stalls).
    ///
    /// Uses a Closed-Loop Adaptive Anti-Stall Governor:
    ///   - Watches actual VR frame delta time (Time.unscaledDeltaTime).
    ///   - When VR frame time is healthy (< 14.5 ms), ramps layersPerFrame up to 256 (1-2 VR frames/depth = 36-72 Hz).
    ///   - If VR frame time ever exceeds 16.5 ms (< 60 FPS), immediately throttles layersPerFrame down
    ///     and adds a breather frame so the Adreno Vulkan compute queue never backs up or freezes.
    /// </summary>
    public class DepthEstimator : MonoBehaviour
    {
        [Header("ONNX Depth Models (4-Tier Speed / Quality)")]
        [SerializeField] private ModelAsset midas160Model;
        [SerializeField] private ModelAsset midas128Model;
        [SerializeField] private ModelAsset midas256Model;
        [SerializeField] private ModelAsset depthAnythingV2Model;

        [Header("Adaptive Anti-Stall Governor")]
        [SerializeField] private DepthModelPreset activePreset = DepthModelPreset.MiDaS160_30Hz;
        [SerializeField] private BackendType backendType = BackendType.GPUCompute;
        [SerializeField] private int minLayersPerFrame = 12;
        [SerializeField] private int maxLayersPerFrame = 256;
        [SerializeField] private float targetFrameMs = 14.5f;   // Ramp UP below 14.5 ms (~69+ FPS)
        [SerializeField] private float throttleFrameMs = 16.5f; // Throttle DOWN above 16.5 ms (<60 FPS)

        public RenderTexture RawDepthTexture => _rawDepthRT;
        public DepthModelPreset ActivePreset => activePreset;
        public bool HasLoadedModel => _worker != null;
        public float DepthFps { get; private set; }
        public int CurrentLayersPerFrame => _adaptiveLayersPerFrame;
        public event Action<RenderTexture> OnDepthFrameReady;

        private Worker _worker;
        private Tensor<float> _inputTensor;
        private RenderTexture _rawDepthRT;
        private IEnumerator _scheduleEnumerator;
        private bool _isInferring;
        private int _cooldownFramesRemaining;
        private int _currentWidth = 160;
        private int _currentHeight = 160;
        private int _adaptiveLayersPerFrame = 32;
        private float _smoothedFrameMs = 13.8f;
        private float _depthFpsTimer;
        private int _depthFramesCompleted;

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
            if (activePreset == preset && _worker != null)
                return;

            activePreset = preset;
            InitializeModel(preset);
        }

        public void ResetPendingInference()
        {
            _isInferring = false;
            _scheduleEnumerator = null;
            _cooldownFramesRemaining = 2;
        }

        public void InitializeModel(DepthModelPreset preset)
        {
            DisposeResources();

            ModelAsset selectedAsset;
            switch (preset)
            {
                case DepthModelPreset.MiDaS128_60Hz:
                    selectedAsset = midas128Model ?? midas160Model ?? midas256Model;
                    _currentWidth = 128;
                    _adaptiveLayersPerFrame = 64;
                    break;
                case DepthModelPreset.MiDaS160_30Hz:
                    selectedAsset = midas160Model ?? midas128Model ?? midas256Model;
                    _currentWidth = 160;
                    _adaptiveLayersPerFrame = 48;
                    break;
                case DepthModelPreset.MiDaS256_HQ:
                    selectedAsset = midas256Model ?? midas160Model;
                    _currentWidth = 256;
                    _adaptiveLayersPerFrame = 24;
                    break;
                case DepthModelPreset.DepthAnythingV2_280:
                    selectedAsset = depthAnythingV2Model ?? midas256Model;
                    _currentWidth = 280;
                    _adaptiveLayersPerFrame = 16;
                    break;
                default:
                    selectedAsset = midas160Model ?? midas256Model;
                    _currentWidth = 160;
                    _adaptiveLayersPerFrame = 48;
                    break;
            }
            _currentHeight = _currentWidth;

            _rawDepthRT = new RenderTexture(_currentWidth, _currentHeight, 0, RenderTextureFormat.RHalf)
            {
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"RawDepthRT_{_currentWidth}"
            };
            _rawDepthRT.Create();

            if (selectedAsset == null)
            {
                Debug.LogWarning($"[DepthEstimator] No ONNX ModelAsset assigned for {preset}.");
                return;
            }

            try
            {
                Model runtimeModel = ModelLoader.Load(selectedAsset);
                _worker = new Worker(runtimeModel, backendType);
                _inputTensor = new Tensor<float>(new TensorShape(1, 3, _currentHeight, _currentWidth));
                _cooldownFramesRemaining = 2;
                Debug.Log($"[DepthEstimator] Loaded {preset} ({_currentWidth}x{_currentHeight}) on {backendType}.");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[DepthEstimator] Failed to load {preset}: {ex.Message}");
                DisposeWorkerOnly();
            }
        }

        public void SubmitVideoFrame(Texture sourceRgbTexture)
        {
            if (sourceRgbTexture == null || _rawDepthRT == null)
                return;

            if (_worker == null)
            {
                Graphics.Blit(sourceRgbTexture, _rawDepthRT);
                OnDepthFrameReady?.Invoke(_rawDepthRT);
                return;
            }

            if (_isInferring || _cooldownFramesRemaining > 0)
                return;

            try
            {
                var transform = new TextureTransform()
                    .SetDimensions(_currentWidth, _currentHeight, 3)
                    .SetTensorLayout(TensorLayout.NCHW);

                TextureConverter.ToTensor(sourceRgbTexture, _inputTensor, transform);
                _scheduleEnumerator = _worker.ScheduleIterable(_inputTensor);
                _isInferring = true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[DepthEstimator] SubmitVideoFrame error: {ex.Message}");
                ResetPendingInference();
            }
        }

        private void Update()
        {
            // 1. Track smoothed VR frame time & adjust adaptive layer budget
            float dtMs = Mathf.Clamp(Time.unscaledDeltaTime * 1000f, 4f, 60f);
            _smoothedFrameMs = Mathf.Lerp(_smoothedFrameMs, dtMs, 0.2f);

            if (dtMs > throttleFrameMs || _smoothedFrameMs > throttleFrameMs)
            {
                // Immediate backoff when VR FPS dips below ~60 FPS to prevent GPU queue stall
                _adaptiveLayersPerFrame = Mathf.Max(minLayersPerFrame, Mathf.RoundToInt(_adaptiveLayersPerFrame * 0.6f));
                if (_cooldownFramesRemaining == 0)
                    _cooldownFramesRemaining = 1;
            }
            else if (_smoothedFrameMs < targetFrameMs)
            {
                // VR is smooth (>= 69 FPS): ramp up layer throughput aggressively toward 30-60 Hz depth
                _adaptiveLayersPerFrame = Mathf.Min(maxLayersPerFrame, _adaptiveLayersPerFrame + 8);
            }

            // 2. Measure actual completed Depth Hz
            _depthFpsTimer += Time.unscaledDeltaTime;
            if (_depthFpsTimer >= 1.0f)
            {
                DepthFps = _depthFramesCompleted / _depthFpsTimer;
                _depthFramesCompleted = 0;
                _depthFpsTimer = 0f;
            }

            if (_cooldownFramesRemaining > 0)
            {
                _cooldownFramesRemaining--;
                return;
            }

            if (!_isInferring || _scheduleEnumerator == null || _worker == null)
                return;

            try
            {
                int executed = 0;
                bool hasMore = true;
                int budget = _adaptiveLayersPerFrame;
                while (executed < budget && hasMore)
                {
                    hasMore = _scheduleEnumerator.MoveNext();
                    executed++;
                }

                if (!hasMore)
                {
                    _isInferring = false;
                    _scheduleEnumerator = null;

                    var outputTensor = _worker.PeekOutput() as Tensor<float>;
                    if (outputTensor != null)
                    {
                        TextureConverter.RenderToTexture(outputTensor, _rawDepthRT);
                        _depthFramesCompleted++;
                        OnDepthFrameReady?.Invoke(_rawDepthRT);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[DepthEstimator] Inference step error: {ex.Message}");
                ResetPendingInference();
            }
        }

        private void DisposeWorkerOnly()
        {
            _isInferring = false;
            _scheduleEnumerator = null;
            _worker?.Dispose();
            _worker = null;
            _inputTensor?.Dispose();
            _inputTensor = null;
        }

        private void DisposeResources()
        {
            DisposeWorkerOnly();
            if (_rawDepthRT != null)
            {
                _rawDepthRT.Release();
                Destroy(_rawDepthRT);
                _rawDepthRT = null;
            }
        }
    }
}
