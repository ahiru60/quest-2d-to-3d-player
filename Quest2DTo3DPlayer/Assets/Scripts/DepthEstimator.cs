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
        MiDaSSmall = 0,
        DepthAnythingV2Small = 1
    }

    /// <summary>
    /// Runs monocular depth estimation (MiDaS v2.1 Small or Depth Anything V2 Small) on Quest GPU
    /// using Unity Inference Engine (Sentis) with:
    ///   1. Native Float16 weight quantization (2x lower GPU memory bandwidth on Snapdragon Adreno)
    ///   2. Per-frame Stopwatch millisecond budget (default 3.5 ms/frame) so 72/90 Hz VR head-tracking stays silky smooth
    ///   3. Zero CPU readback via TextureConverter.ToTensor / RenderToTexture
    /// </summary>
    public class DepthEstimator : MonoBehaviour
    {
        [Header("ONNX Depth Models")]
        [SerializeField] private ModelAsset midasSmallModel;
        [SerializeField] private int midasResolution = 256;

        [SerializeField] private ModelAsset depthAnythingV2SmallModel;
        [SerializeField] private int depthAnythingResolution = 280;

        [Header("Quest Runtime Performance")]
        [SerializeField] private DepthModelPreset activePreset = DepthModelPreset.MiDaSSmall;
        [SerializeField] private BackendType backendType = BackendType.GPUCompute;
        [SerializeField] private bool quantizeToFloat16 = true;
        [Tooltip("Max milliseconds spent scheduling neural network layers per VR frame (keeps Quest locked at 72/90 Hz).")]
        [SerializeField, Range(1.0f, 8.0f)] private float maxInferenceMsPerFrame = 3.5f;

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
        private int _currentWidth = 256;
        private int _currentHeight = 256;
        private readonly Stopwatch _frameBudgetWatch = new Stopwatch();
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
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "RawDepthRT"
            };
            _rawDepthRT.Create();

            if (selectedAsset == null)
            {
                Debug.LogWarning($"[DepthEstimator] No ONNX ModelAsset assigned for {preset}. Falling back to preview depth.");
                return;
            }

            try
            {
                Model runtimeModel = ModelLoader.Load(selectedAsset);
                if (quantizeToFloat16)
                {
                    ModelQuantizer.QuantizeWeights(QuantizationType.Float16, ref runtimeModel);
                }

                _worker = new Worker(runtimeModel, backendType);
                _inputTensor = new Tensor<float>(new TensorShape(1, 3, _currentHeight, _currentWidth));
                Debug.Log($"[DepthEstimator] Loaded {preset} ({_currentWidth}x{_currentHeight}, FP16={quantizeToFloat16}) on {backendType}.");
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

            if (_isInferring)
                return;

            var transform = new TextureTransform()
                .SetDimensions(_currentWidth, _currentHeight, 3)
                .SetTensorLayout(TensorLayout.NCHW);

            TextureConverter.ToTensor(sourceRgbTexture, _inputTensor, transform);
            _scheduleEnumerator = _worker.ScheduleIterable(_inputTensor);
            _isInferring = true;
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

            if (!_isInferring || _scheduleEnumerator == null || _worker == null)
                return;

            _frameBudgetWatch.Restart();
            bool hasMore = true;

            // Execute as many layers as fit inside our per-frame VR millisecond budget
            while (hasMore && _frameBudgetWatch.Elapsed.TotalMilliseconds < maxInferenceMsPerFrame)
            {
                hasMore = _scheduleEnumerator.MoveNext();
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
