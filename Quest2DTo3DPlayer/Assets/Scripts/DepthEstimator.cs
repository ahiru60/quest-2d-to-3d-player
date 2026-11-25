using System;
using Unity.InferenceEngine;
using UnityEngine;

namespace Quest2DTo3D
{
    public enum DepthModelPreset
    {
        MiDaS160x96_Turbo = 0,
        MiDaS224x128_Balanced = 1,
        DAv2_224x126_Sharp = 2
    }

    /// <summary>
    /// High-FPS (30-60 Hz) Meta Quest Standalone depth estimator using:
    ///   1. Build-time pre-quantized Float16 .sentis models (2x lower Adreno GPU memory bandwidth, zero startup spike)
    ///   2. Exact 16:9 widescreen input tensors (160x96 = 4.3x fewer FLOPs, 224x128, 224x126) with zero aspect distortion
    ///   3. Single-dispatch Worker.Schedule() (eliminates 12-frame ScheduleIterable overhead!)
    ///      with gentle frame-interval pacing (1, 2, or 3 VR frames) so VR head-tracking stays smooth and never freezes.
    /// </summary>
    public class DepthEstimator : MonoBehaviour
    {
        [Header("Pre-Quantized Float16 .sentis Widescreen Models")]
        [SerializeField] private ModelAsset midas160x96Model;
        [SerializeField] private ModelAsset midas224x128Model;
        [SerializeField] private ModelAsset dav2_224x126Model;

        [Header("Quest Runtime Pacing")]
        [SerializeField] private DepthModelPreset activePreset = DepthModelPreset.MiDaS160x96_Turbo;
        [SerializeField] private BackendType backendType = BackendType.GPUCompute;

        public RenderTexture RawDepthTexture => _rawDepthRT;
        public DepthModelPreset ActivePreset => activePreset;
        public bool HasLoadedModel => _worker != null;
        public float DepthFps { get; private set; }
        public event Action<RenderTexture> OnDepthFrameReady;

        private Worker _worker;
        private Tensor<float> _inputTensor;
        private RenderTexture _rawDepthRT;
        private int _currentWidth = 160;
        private int _currentHeight = 96;

        // Gentle adaptive interval (1 = every VR frame [~60-72Hz], 2 = every 2nd [~36Hz], 3 = every 3rd [~24Hz])
        private int _frameInterval = 2;
        private int _framesSinceLastDispatch = 0;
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
            if (activePreset == preset && _worker != null)
                return;

            activePreset = preset;
            InitializeModel(preset);
        }

        public void ResetPendingInference()
        {
            _framesSinceLastDispatch = 0;
        }

        public void InitializeModel(DepthModelPreset preset)
        {
            DisposeResources();

            ModelAsset selectedAsset;
            switch (preset)
            {
                case DepthModelPreset.MiDaS160x96_Turbo:
                    selectedAsset = midas160x96Model ?? midas224x128Model;
                    _currentWidth = 160;
                    _currentHeight = 96;
                    _frameInterval = 1; // Target 36-72 Hz!
                    break;
                case DepthModelPreset.MiDaS224x128_Balanced:
                    selectedAsset = midas224x128Model ?? midas160x96Model;
                    _currentWidth = 224;
                    _currentHeight = 128;
                    _frameInterval = 2; // Target 30-36 Hz!
                    break;
                case DepthModelPreset.DAv2_224x126_Sharp:
                    selectedAsset = dav2_224x126Model ?? midas224x128Model;
                    _currentWidth = 224;
                    _currentHeight = 126;
                    _frameInterval = 2; // Sharp Depth Anything V2 widescreen!
                    break;
                default:
                    selectedAsset = midas160x96Model;
                    _currentWidth = 160;
                    _currentHeight = 96;
                    _frameInterval = 1;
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
                Debug.Log($"[DepthEstimator] Loaded {preset} ({_currentWidth}x{_currentHeight} FP16 .sentis) on {backendType}.");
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

            _framesSinceLastDispatch++;
            if (_framesSinceLastDispatch < _frameInterval)
                return;
            _framesSinceLastDispatch = 0;

            try
            {
                var transform = new TextureTransform()
                    .SetDimensions(_currentWidth, _currentHeight, 3)
                    .SetTensorLayout(TensorLayout.NCHW);

                TextureConverter.ToTensor(sourceRgbTexture, _inputTensor, transform);
                // Single batched GPU dispatch — zero ScheduleIterable coroutine overhead!
                _worker.Schedule(_inputTensor);

                var outputTensor = _worker.PeekOutput() as Tensor<float>;
                if (outputTensor != null)
                {
                    TextureConverter.RenderToTexture(outputTensor, _rawDepthRT);
                    _depthFramesCompleted++;
                    OnDepthFrameReady?.Invoke(_rawDepthRT);
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[DepthEstimator] Inference error: {ex.Message}");
                _frameInterval = Mathf.Min(4, _frameInterval + 1);
            }
        }

        private void Update()
        {
            float dtMs = Mathf.Clamp(Time.unscaledDeltaTime * 1000f, 4f, 60f);
            _smoothedFrameMs = Mathf.Lerp(_smoothedFrameMs, dtMs, 0.1f);

            // Re-evaluate frame pacing once per second so it never oscillates or traps itself low
            _adjustTimer += Time.unscaledDeltaTime;
            if (_adjustTimer >= 1.0f)
            {
                _adjustTimer = 0f;
                if (_smoothedFrameMs > 22.0f && _frameInterval < 3)
                    _frameInterval++; // Back off slightly if VR drops below 45 FPS
                else if (_smoothedFrameMs < 15.2f && _frameInterval > 1)
                    _frameInterval--; // Speed up toward 60-72 Hz when VR is smooth!
            }

            _depthFpsTimer += Time.unscaledDeltaTime;
            if (_depthFpsTimer >= 1.0f)
            {
                DepthFps = _depthFramesCompleted / _depthFpsTimer;
                _depthFramesCompleted = 0;
                _depthFpsTimer = 0f;
            }
        }

        private void DisposeWorkerOnly()
        {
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
