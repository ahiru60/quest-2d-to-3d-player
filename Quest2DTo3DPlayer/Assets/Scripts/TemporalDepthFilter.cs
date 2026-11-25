using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// High-resolution (512x288 16:9) RGB-Guided Joint-Bilateral Upsampler + Motion-Adaptive Temporal EMA.
    /// Upsamples fast 160x96 / 224x128 depth maps to razor-sharp 512x288 edges snapped to the 1080p RGB frame.
    /// </summary>
    public class TemporalDepthFilter : MonoBehaviour
    {
        [SerializeField] private Shader temporalSmoothingShader;
        [SerializeField] private int outputWidth = 512;
        [SerializeField] private int outputHeight = 288;
        [SerializeField, Range(0.05f, 1.0f)] private float smoothingAlpha = 0.45f;
        [SerializeField, Range(0.5f, 20.0f)] private float motionSensitivity = 10.0f;
        [SerializeField, Range(0.0f, 1.0f)] private float bilateralStrength = 0.90f;
        [SerializeField, Range(0.8f, 2.0f)] private float depthContrast = 1.28f;

        public RenderTexture SmoothedDepthTexture => _currSmoothedRT;

        public float SmoothingAlpha
        {
            get => smoothingAlpha;
            set => smoothingAlpha = Mathf.Clamp(value, 0.05f, 1.0f);
        }

        private Material _filterMaterial;
        private RenderTexture _currSmoothedRT;
        private RenderTexture _prevSmoothedRT;
        private RenderTexture _prevRgbRT;
        private bool _hasInitializedHistory;

        private static readonly int CurrDepthId = Shader.PropertyToID("_CurrDepthTex");
        private static readonly int PrevDepthId = Shader.PropertyToID("_PrevDepthTex");
        private static readonly int CurrRgbId = Shader.PropertyToID("_CurrRgbTex");
        private static readonly int PrevRgbId = Shader.PropertyToID("_PrevRgbTex");
        private static readonly int AlphaId = Shader.PropertyToID("_SmoothingAlpha");
        private static readonly int MotionSensId = Shader.PropertyToID("_MotionSensitivity");
        private static readonly int BilateralId = Shader.PropertyToID("_BilateralStrength");
        private static readonly int ContrastId = Shader.PropertyToID("_DepthContrast");

        private void Awake()
        {
            if (temporalSmoothingShader == null)
                temporalSmoothingShader = Shader.Find("Quest2DTo3D/TemporalDepthSmoothing");

            if (temporalSmoothingShader != null)
                _filterMaterial = new Material(temporalSmoothingShader);
            else
                Debug.LogError("[TemporalDepthFilter] Could not find shader 'Quest2DTo3D/TemporalDepthSmoothing'.");
        }

        private void OnDestroy()
        {
            ReleaseTextures();
            if (_filterMaterial != null)
                Destroy(_filterMaterial);
        }

        public RenderTexture Process(RenderTexture rawDepthRT, Texture currentRgbTex)
        {
            if (rawDepthRT == null || currentRgbTex == null || _filterMaterial == null)
                return rawDepthRT;

            EnsureTextures(outputWidth, outputHeight);

            if (!_hasInitializedHistory)
            {
                Graphics.Blit(rawDepthRT, _prevSmoothedRT);
                Graphics.Blit(currentRgbTex, _prevRgbRT);
                Graphics.Blit(rawDepthRT, _currSmoothedRT);
                _hasInitializedHistory = true;
                return _currSmoothedRT;
            }

            _filterMaterial.SetTexture(CurrDepthId, rawDepthRT);
            _filterMaterial.SetTexture(PrevDepthId, _prevSmoothedRT);
            _filterMaterial.SetTexture(CurrRgbId, currentRgbTex);
            _filterMaterial.SetTexture(PrevRgbId, _prevRgbRT);
            _filterMaterial.SetFloat(AlphaId, smoothingAlpha);
            _filterMaterial.SetFloat(MotionSensId, motionSensitivity);
            _filterMaterial.SetFloat(BilateralId, bilateralStrength);
            _filterMaterial.SetFloat(ContrastId, depthContrast);

            Graphics.Blit(rawDepthRT, _currSmoothedRT, _filterMaterial);
            Graphics.Blit(currentRgbTex, _prevRgbRT);

            RenderTexture result = _currSmoothedRT;
            (_currSmoothedRT, _prevSmoothedRT) = (_prevSmoothedRT, _currSmoothedRT);
            return result;
        }

        public void ResetHistory()
        {
            _hasInitializedHistory = false;
        }

        private void EnsureTextures(int width, int height)
        {
            if (_currSmoothedRT != null && _currSmoothedRT.width == width && _currSmoothedRT.height == height)
                return;

            ReleaseTextures();

            _currSmoothedRT = CreateRT(width, height, RenderTextureFormat.RHalf, "SmoothedDepthRT_A");
            _prevSmoothedRT = CreateRT(width, height, RenderTextureFormat.RHalf, "SmoothedDepthRT_B");
            // Keep RGB history at 256x144 for <0.03ms motion delta lookup
            _prevRgbRT = CreateRT(256, 144, RenderTextureFormat.ARGB32, "PrevRgbHistoryRT");
            _hasInitializedHistory = false;
        }

        private static RenderTexture CreateRT(int w, int h, RenderTextureFormat fmt, string rtName)
        {
            var rt = new RenderTexture(w, h, 0, fmt)
            {
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = rtName
            };
            rt.Create();
            return rt;
        }

        private void ReleaseTextures()
        {
            ReleaseRT(ref _currSmoothedRT);
            ReleaseRT(ref _prevSmoothedRT);
            ReleaseRT(ref _prevRgbRT);
            _hasInitializedHistory = false;
        }

        private static void ReleaseRT(ref RenderTexture rt)
        {
            if (rt != null)
            {
                rt.Release();
                Destroy(rt);
                rt = null;
            }
        }
    }
}
