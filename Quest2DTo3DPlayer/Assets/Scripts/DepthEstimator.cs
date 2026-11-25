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
    /// using Unity Inference Engine (Sentis) with zero CPU readback and frame-sliced scheduling
    /// so 72/90 Hz VR head-tracking never stalls.
    /// </summary>
    public class DepthEstimator : MonoBehaviour
    {
        [Header("ONNX Depth Models (Exported via tools/depth_models/export_models.py)")]
        [SerializeField] private ModelAsset midasSmallModel;
        [SerializeField] private int midasResolution = 256;

        [SerializeField] private ModelAsset depthAnythingV2SmallModel;
        [SerializeField] private int depthAnythingResolution = 280;

        [Header("Quest Runtime Settings")]
        [SerializeField] private DepthModelPreset activePreset = DepthModelPreset.MiDaSSmall;
        [SerializeField] private BackendType backendType = BackendType.GPUCompute;
        [Tooltip("Number of neural network layers executed per VR frame to keep head-tracking at 72/90 Hz.")]
        [SerializeField, Range(4, 64)] private int layersPerFrame = 16;

        public RenderTexture RawDepthTexture => _rawDepthRT;
        public DepthModelPreset ActivePreset => activePreset;
        public bool HasLoadedModel => _worker != null;
        public event Action<RenderTexture> OnDepthFrameReady;

        private Worker _worker;
        private Tensor<float> _inputTensor;
        private RenderTexture _rawDepthRT;
        private IEnumerator _scheduleEnumerator;
        private bool _isInferring;
        private int _currentWidth = 256;
        private int _currentHeight = 256;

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
                Debug.LogWarning($"[DepthEstimator] No ONNX ModelAsset assigned for {preset}. " +
                                 "Run tools/depth_models/export_models.py and assign the .onnx file in Inspector. " +
                                 "Falling back to synthetic gradient depth for shader preview.");
                return;
            }

            try
            {
                Model runtimeModel = ModelLoader.Load(selectedAsset);
                _worker = new Worker(runtimeModel, backendType);
                _inputTensor = new Tensor<float>(new TensorShape(1, 3, _currentHeight, _currentWidth));
                Debug.Log($"[DepthEstimator] Loaded {preset} ({_currentWidth}x{_currentHeight}) on {backendType}.");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[DepthEstimator] Failed to load {preset}: {ex.Message}");
                DisposeWorkerOnly();
            }
        }

        /// <summary>
        /// Submits a new 2D video frame (GPU RenderTexture) for asynchronous sliced inference.
        /// Ignored if a previous inference pass is still in flight (naturally decouples 24-30 Hz depth from 90 Hz VR).
        /// </summary>
        public void SubmitVideoFrame(Texture sourceRgbTexture)
        {
            if (sourceRgbTexture == null || _rawDepthRT == null)
                return;

            if (_worker == null)
            {
                // Fallback: copy RGB luma into raw depth so stereo shader can be previewed before models are exported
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
            if (!_isInferring || _scheduleEnumerator == null || _worker == null)
                return;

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

                var outputTensor = _worker.PeekOutput() as Tensor<float>;
                if (outputTensor != null)
                {
                    TextureConverter.RenderToTexture(outputTensor, _rawDepthRT);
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
