using System;
using System.Collections;
using Unity.InferenceEngine;
using UnityEngine;

namespace Quest2DTo3D
{
    public enum DepthModelPreset
    {
        MiDaSSmall = 0,
        DepthAnythingV2Small = 1
    }

    /// <summary>
    /// Runs monocular depth estimation (MiDaS v2.1 Small or Depth Anything V2 Small) on Quest GPU
    /// with strict per-frame layer pacing + cooldown so the Snapdragon Adreno Vulkan compute queue
    /// never floods or triggers a GPU watchdog freeze/crash during 1080p video playback.
    /// </summary>
    public class DepthEstimator : MonoBehaviour
    {
        [Header("ONNX Depth Models")]
        [SerializeField] private ModelAsset midasSmallModel;
        [SerializeField] private int midasResolution = 256;

        [SerializeField] private ModelAsset depthAnythingV2SmallModel;
        [SerializeField] private int depthAnythingResolution = 280;

        [Header("Quest GPU Stability & Pacing")]
        [SerializeField] private DepthModelPreset activePreset = DepthModelPreset.MiDaSSmall;
        [SerializeField] private BackendType backendType = BackendType.GPUCompute;
        [Tooltip("Strict cap on compute layers enqueued per VR frame so Quest Adreno GPU never stalls.")]
        [SerializeField, Range(4, 32)] private int layersPerFrame = 12;
        [Tooltip("VR frames to wait between completed depth passes so video decode + stereo render breathe cleanly.")]
        [SerializeField, Range(0, 6)] private int cooldownFramesBetweenPasses = 2;

        public RenderTexture RawDepthTexture => _rawDepthRT;
        public DepthModelPreset ActivePreset => activePreset;
        public bool HasLoadedModel => _worker != null;
        public float DepthFps { get; private set; }
        public event Action<RenderTexture> OnDepthFrameReady;

        private Worker _worker;
        private Tensor<float> _inputTensor;
        private RenderTexture _rawDepthRT;
        private IEnumerator _scheduleEnumerator;
        private bool _isInferring;
        private int _cooldownFramesRemaining;
        private int _currentWidth = 256;
        private int _currentHeight = 256;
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
            _cooldownFramesRemaining = 4;
        }

        public void InitializeModel(DepthModelPreset preset)
        {
            DisposeResources();

            ModelAsset selectedAsset = preset == DepthModelPreset.MiDaSSmall
                ? midasSmallModel
                : depthAnythingV2SmallModel;

            _currentWidth = preset == DepthModelPreset.MiDaSSmall ? midasResolution : depthAnythingResolution;
            _currentHeight = _currentWidth;

            _rawDepthRT = new RenderTexture(_currentWidth, _currentHeight, 0, RenderTextureFormat.RHalf)
            {
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "RawDepthRT"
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
                _cooldownFramesRemaining = 4;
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
                while (executed < layersPerFrame && hasMore)
                {
                    hasMore = _scheduleEnumerator.MoveNext();
                    executed++;
                }

                if (!hasMore)
                {
                    _isInferring = false;
                    _scheduleEnumerator = null;
                    _cooldownFramesRemaining = cooldownFramesBetweenPasses;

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
