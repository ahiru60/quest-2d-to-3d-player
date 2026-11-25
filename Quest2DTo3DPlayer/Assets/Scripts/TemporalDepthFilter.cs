using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Applies motion-adaptive EMA temporal smoothing + RGB-guided joint-bilateral edge filtering
    /// using true zero-copy ping-pong RenderTexture swapping (1 filter pass + 1 low-res RGB history blit).
    /// </summary>
    public class TemporalDepthFilter : MonoBehaviour
    {
        [SerializeField] private Shader temporalSmoothingShader;
        [SerializeField, Range(0.05f, 1.0f)] private float smoothingAlpha = 0.25f;
        [SerializeField, Range(0.5f, 20.0f)] private float motionSensitivity = 8.0f;
        [SerializeField, Range(0.0f, 1.0f)] private float bilateralStrength = 0.65f;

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

            // Render smoothed result into _currSmoothedRT
            Graphics.Blit(rawDepthRT, _currSmoothedRT, _filterMaterial);

            // Update low-res RGB history (matches depth resolution, e.g. 256x256 -> <0.05ms)
            Graphics.Blit(currentRgbTex, _prevRgbRT);

            // True zero-copy ping-pong swap (avoids extra depth blit!)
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
