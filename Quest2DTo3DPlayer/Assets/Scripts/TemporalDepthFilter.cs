using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Applies motion-adaptive EMA temporal smoothing + RGB-guided joint-bilateral edge filtering
    /// using ping-pong RenderTextures so depth maps don't flicker between frames on Quest.
    /// </summary>
    public class TemporalDepthFilter : MonoBehaviour
    {
        [SerializeField] private Shader temporalSmoothingShader;
        [SerializeField, Range(0.05f, 1.0f)] private float smoothingAlpha = 0.25f;
        [SerializeField, Range(0.5f, 20.0f)] private float motionSensitivity = 8.0f;
        [SerializeField, Range(0.0f, 1.0f)] private float bilateralStrength = 0.65f;

        public RenderTexture SmoothedDepthTexture => _smoothedDepthRT;

        public float SmoothingAlpha
        {
            get => smoothingAlpha;
            set => smoothingAlpha = Mathf.Clamp(value, 0.05f, 1.0f);
        }

        private Material _filterMaterial;
        private RenderTexture _smoothedDepthRT;
        private RenderTexture _prevDepthRT;
        private RenderTexture _prevRgbRT;
        private bool _hasInitializedHistory;

        private static readonly int CurrDepthId = Shader.PropertyToID("_CurrDepthTex");
        private static readonly int PrevDepthId = Shader.PropertyToID("_PrevDepthTex");
        private static readonly int CurrRgbId = Shader.PropertyToID("_CurrRgbTex");
        private static readonly int PrevRgbId = Shader.PropertyToID("_PrevRgbTex");
        private static readonly int AlphaId = Shader.PropertyToID("_SmoothingAlpha");
        private static readonly int MotionSensId = Shader.PropertyToID("_MotionSensitivity");
        private static readonly int BilateralId = Shader.PropertyToID("_BilateralStrength");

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

            EnsureTextures(rawDepthRT.width, rawDepthRT.height);

            if (!_hasInitializedHistory)
            {
                Graphics.Blit(rawDepthRT, _prevDepthRT);
                Graphics.Blit(currentRgbTex, _prevRgbRT);
                Graphics.Blit(rawDepthRT, _smoothedDepthRT);
                _hasInitializedHistory = true;
                return _smoothedDepthRT;
            }

            _filterMaterial.SetTexture(CurrDepthId, rawDepthRT);
            _filterMaterial.SetTexture(PrevDepthId, _prevDepthRT);
            _filterMaterial.SetTexture(CurrRgbId, currentRgbTex);
            _filterMaterial.SetTexture(PrevRgbId, _prevRgbRT);
            _filterMaterial.SetFloat(AlphaId, smoothingAlpha);
            _filterMaterial.SetFloat(MotionSensId, motionSensitivity);
            _filterMaterial.SetFloat(BilateralId, bilateralStrength);

            Graphics.Blit(rawDepthRT, _smoothedDepthRT, _filterMaterial);

            // Swap / store history for next depth frame
            Graphics.Blit(_smoothedDepthRT, _prevDepthRT);
            Graphics.Blit(currentRgbTex, _prevRgbRT);

            return _smoothedDepthRT;
        }

        public void ResetHistory()
        {
            _hasInitializedHistory = false;
        }

        private void EnsureTextures(int width, int height)
        {
            if (_smoothedDepthRT != null && _smoothedDepthRT.width == width && _smoothedDepthRT.height == height)
                return;

            ReleaseTextures();

            _smoothedDepthRT = CreateRT(width, height, RenderTextureFormat.RHalf, "SmoothedDepthRT");
            _prevDepthRT = CreateRT(width, height, RenderTextureFormat.RHalf, "PrevDepthRT");
            _prevRgbRT = CreateRT(width, height, RenderTextureFormat.ARGB32, "PrevRgbHistoryRT");
            _hasInitializedHistory = false;
        }

        private static RenderTexture CreateRT(int w, int h, RenderTextureFormat fmt, string rtName)
        {
            var rt = new RenderTexture(w, h, 0, fmt)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = rtName
            };
            rt.Create();
            return rt;
        }

        private void ReleaseTextures()
        {
            ReleaseRT(ref _smoothedDepthRT);
            ReleaseRT(ref _prevDepthRT);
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
