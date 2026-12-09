using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// GPU Motion-Compensated Video Frame Smoother (Optical-Flow Interpolation + Frame-Drop Extrapolation).
    ///
    /// Eliminates visible judder and stutter caused by:
    ///   - Dropped / late video frames (network stalls, decoder drops, WebView capture jitter)
    ///   - Non-integer video-to-display refresh cadence (e.g. 24/25/30/60 fps on 72/90 Hz Meta Quest)
    ///   - Transient VR frame drops (phase tracks true wall-clock time + self-throttles under heavy GPU load)
    ///
    /// Architecture (Quest Adreno Mobile Optimized):
    ///   - Motion estimation runs at 128x72 (9,216 px, ~0.25 ms) ONLY when a new video frame arrives.
    ///   - Per-VR-frame interpolation is a single 3-tap warp pass (no stereo raymarch, no depth AA, no CAS)
    ///     applied directly to the already-synthesized L/R OpenXR eye textures (or 2D video in fallback mode).
    ///   - Hard scene cuts, seeks, pauses, and 2D web browsing bypass warping cleanly with zero ghosting.
    /// </summary>
    [DisallowMultipleComponent]
    public class VideoFrameSmoother : MonoBehaviour
    {
        [Header("Smooth Playback Settings")]
        [SerializeField] private bool enableMotionSmoothing = true;
        [SerializeField, Range(0.0f, 1.0f)] private float motionStrength = 0.70f;
        [SerializeField, Range(0.0f, 0.25f)] private float maxDropExtrapolation = 0.0f;
        [SerializeField] private int motionGridWidth = 128;
        [SerializeField] private int motionGridHeight = 72;

        private const int PassLumaDownsample = 0;
        private const int PassMotionEstimate = 1;
        private const int PassMotionSmooth = 2;
        private const int PassInterpolate = 3;

        private static readonly int PrevLumaTexId = Shader.PropertyToID("_PrevLumaTex");
        private static readonly int CurrLumaTexId = Shader.PropertyToID("_CurrLumaTex");
        private static readonly int PrevMotionTexId = Shader.PropertyToID("_PrevMotionTex");
        private static readonly int MotionTexId = Shader.PropertyToID("_MotionTex");
        private static readonly int PrevFrameTexId = Shader.PropertyToID("_PrevFrameTex");
        private static readonly int CurrFrameTexId = Shader.PropertyToID("_CurrFrameTex");
        private static readonly int InterpPhaseId = Shader.PropertyToID("_InterpPhase");
        private static readonly int SceneCutFactorId = Shader.PropertyToID("_SceneCutFactor");
        private static readonly int MotionStrengthId = Shader.PropertyToID("_MotionStrength");
        private static readonly int MaxExtrapolationId = Shader.PropertyToID("_MaxExtrapolation");

        public bool EnableMotionSmoothing
        {
            get => enableMotionSmoothing;
            set
            {
                if (enableMotionSmoothing == value) return;
                enableMotionSmoothing = value;
                if (!value)
                    ResetHistory();
            }
        }

        public float MotionStrength
        {
            get => motionStrength;
            set => motionStrength = Mathf.Clamp01(value);
        }

        public bool IsReady => _material != null && _validFrameCount >= 2;
        public bool IsActiveForPlayback { get; set; }
        public float CurrentPhase => _currentPhase;
        public float SmoothedVideoInterval => _smoothedVideoInterval;
        public float SmoothedVrFrameMs => _smoothedVrFrameMs;
        public bool IsGpuThrottled => _gpuThrottled;
        public bool IsInDropExtrapolation => _currentPhase > 1.005f;
        public int DroppedVideoFrameCount { get; private set; }
        public RenderTexture SmoothedMotionTexture => _smoothedMotionRT;

        private Material _material;
        private RenderTexture _currLumaRT;
        private RenderTexture _prevLumaRT;
        private RenderTexture _rawMotionRT;
        private RenderTexture _smoothedMotionRT;
        private RenderTexture _prevMotionRT;

        // Fallback (non-OpenXR-CompositionLayer / Editor) ping-pong video RTs
        private RenderTexture _fallbackPrevRT;
        private RenderTexture _fallbackCurrRT;
        private RenderTexture _fallbackOutRT;

        private int _validFrameCount;
        private float _lastVideoFrameTime = -1f;
        private float _smoothedVideoInterval = 1f / 30f;
        private float _phaseTimer;
        private float _currentPhase = 1f;
        private float _lastRenderedPhase = -1f;
        private bool _sceneCutActive;
        private float _stallDecayTimer;

        // Adaptive VR GPU budget monitor
        private float _smoothedVrFrameMs = 13.8f;
        private bool _gpuThrottled;
        private float _gpuRecoveryTimer;

        private void Awake()
        {
            EnsureMaterial();
        }

        private void EnsureMaterial()
        {
            if (_material != null)
                return;

            Shader shader = Resources.Load<Shader>("Shaders/VideoFrameSmoothing");
            if (shader == null)
                shader = Shader.Find("Quest2DTo3D/VideoFrameSmoothing");

            if (shader != null)
            {
                _material = new Material(shader)
                {
                    name = "VideoFrameSmoothing_Runtime"
                };
            }
            else
            {
                Debug.LogWarning("[VideoFrameSmoother] Could not locate shader 'Quest2DTo3D/VideoFrameSmoothing'.");
            }
        }

        private void EnsureMotionResources()
        {
            if (_currLumaRT != null && _smoothedMotionRT != null)
                return;

            int w = Mathf.Clamp(motionGridWidth, 64, 192);
            int h = Mathf.Clamp(motionGridHeight, 36, 108);

            RenderTextureFormat lumaFmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                ? RenderTextureFormat.R8
                : (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RHalf)
                    ? RenderTextureFormat.RHalf
                    : RenderTextureFormat.ARGB32);

            RenderTextureFormat mvFmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                ? RenderTextureFormat.ARGBHalf
                : RenderTextureFormat.ARGBFloat;

            _currLumaRT = CreateRT(w, h, lumaFmt, RenderTextureReadWrite.Linear, "SmoothVideoLuma_A");
            _prevLumaRT = CreateRT(w, h, lumaFmt, RenderTextureReadWrite.Linear, "SmoothVideoLuma_B");
            _rawMotionRT = CreateRT(w, h, mvFmt, RenderTextureReadWrite.Linear, "SmoothVideoMV_Raw");
            _smoothedMotionRT = CreateRT(w, h, mvFmt, RenderTextureReadWrite.Linear, "SmoothVideoMV_Smooth");
            _prevMotionRT = CreateRT(w, h, mvFmt, RenderTextureReadWrite.Linear, "SmoothVideoMV_Prev");

            ClearRT(_prevLumaRT, Color.black);
            ClearRT(_prevMotionRT, Color.black);
            ClearRT(_smoothedMotionRT, Color.black);
        }

        private void EnsureFallbackResources(int width, int height)
        {
            int w = Mathf.Clamp(width, 64, 1920);
            int h = Mathf.Clamp(height, 64, 1080);
            if (_fallbackCurrRT != null && _fallbackCurrRT.width == w && _fallbackCurrRT.height == h)
                return;

            ReleaseFallbackResources();
            _fallbackPrevRT = CreateRT(w, h, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, "SmoothFallback_Prev");
            _fallbackCurrRT = CreateRT(w, h, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, "SmoothFallback_Curr");
            _fallbackOutRT = CreateRT(w, h, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, "SmoothFallback_Out");
        }

        private static RenderTexture CreateRT(int w, int h, RenderTextureFormat fmt, RenderTextureReadWrite rw, string rtName)
        {
            var rt = new RenderTexture(w, h, 0, fmt, rw)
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

        private static void ClearRT(RenderTexture rt, Color color)
        {
            if (rt == null) return;
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, color);
            RenderTexture.active = prev;
        }

        /// <summary>
        /// Resets motion history on video switch, seek, pause, or mode change so no stale frame ever ghosts.
        /// </summary>
        public void ResetHistory()
        {
            _validFrameCount = 0;
            _lastVideoFrameTime = -1f;
            _phaseTimer = 0f;
            _currentPhase = 1f;
            _lastRenderedPhase = -1f;
            _sceneCutActive = true;
            _stallDecayTimer = 0f;
            ClearRT(_prevMotionRT, Color.black);
            ClearRT(_smoothedMotionRT, Color.black);
        }

        /// <summary>
        /// Updates per-VR-frame phase and monitors VR GPU frame time for adaptive self-throttling.
        /// Call once per VR frame (e.g. in Update or LateUpdate before rendering the screen).
        /// </summary>
        public void AdvanceVrFrame(float unscaledDeltaTime, float targetDisplayHz)
        {
            float dt = Mathf.Clamp(unscaledDeltaTime, 0.001f, 0.1f);
            float frameMs = dt * 1000f;
            _smoothedVrFrameMs = Mathf.Lerp(_smoothedVrFrameMs, frameMs, 0.12f);

            float budgetMs = 1000f / Mathf.Clamp(targetDisplayHz, 60f, 120f);
            // Proactively throttle BEFORE Quest GPU drops frames and triggers ASW reprojection artifacts
            if (_smoothedVrFrameMs > budgetMs * 1.12f)
            {
                _gpuThrottled = true;
                _gpuRecoveryTimer = 0f;
            }
            else if (_gpuThrottled)
            {
                if (_smoothedVrFrameMs < budgetMs * 1.03f)
                {
                    _gpuRecoveryTimer += dt;
                    if (_gpuRecoveryTimer >= 1.5f)
                        _gpuThrottled = false;
                }
                else
                {
                    _gpuRecoveryTimer = 0f;
                }
            }

            if (!enableMotionSmoothing || !IsActiveForPlayback || _validFrameCount < 2 || _sceneCutActive)
            {
                _currentPhase = 1f;
                return;
            }

            // Strictly clamp phase to [0, 1] (no blind extrapolation past Curr that bends lines/faces on jitter)
            float interval = Mathf.Max(0.014f, _smoothedVideoInterval);
            _phaseTimer += dt;
            _currentPhase = Mathf.Clamp01(_phaseTimer / interval);
            _stallDecayTimer = 0f;
        }

        /// <summary>
        /// Call whenever a NEW decoded video RGB frame arrives (at video FPS: 24-60 Hz).
        /// Computes 128x72 motion vectors (~0.25 ms) and resets interpolation phase to start smoothly from Prev -> Curr.
        /// Returns true if a valid Prev->Curr motion pair is now ready for interpolation.
        /// </summary>
        public bool OnNewVideoFrame(Texture videoSourceTex, float nominalVideoFps, bool forceSceneCut = false)
        {
            if (!enableMotionSmoothing || videoSourceTex == null)
            {
                _sceneCutActive = true;
                return false;
            }

            EnsureMaterial();
            if (_material == null)
                return false;

            EnsureMotionResources();

            float now = Time.unscaledTime;
            float nominalInterval = (nominalVideoFps > 5f && nominalVideoFps < 125f)
                ? (1f / nominalVideoFps)
                : (1f / 30f);

            bool isCut = forceSceneCut;
            if (_lastVideoFrameTime < 0f)
            {
                _smoothedVideoInterval = nominalInterval;
                isCut = true;
            }
            else
            {
                float dt = now - _lastVideoFrameTime;
                if (dt > 0.35f)
                {
                    // Long pause, seek, or buffering recovery: treat as clean cut
                    isCut = true;
                    _smoothedVideoInterval = nominalInterval;
                }
                else if (dt >= 0.008f)
                {
                    // Detect dropped video frame(s): dt significantly exceeds expected interval
                    if (dt > _smoothedVideoInterval * 1.68f)
                    {
                        DroppedVideoFrameCount++;
                        // Do not pollute EMA with dropped-frame gap; nudge gently toward nominal
                        _smoothedVideoInterval = Mathf.Lerp(_smoothedVideoInterval, nominalInterval, 0.15f);
                    }
                    else
                    {
                        float clampedDt = Mathf.Clamp(dt, 1f / 65f, 1f / 12f);
                        _smoothedVideoInterval = Mathf.Lerp(_smoothedVideoInterval, clampedDt, 0.18f);
                    }
                }
            }
            _lastVideoFrameTime = now;

            // Swap luma history & compute current 128x72 box-filtered luma
            (_prevLumaRT, _currLumaRT) = (_currLumaRT, _prevLumaRT);
            RenderTexture prevActive = RenderTexture.active;
            try
            {
                Graphics.Blit(videoSourceTex, _currLumaRT, _material, PassLumaDownsample);

                if (_validFrameCount >= 1 && !isCut)
                {
                    // Pass 1: 128x72 Coarse-to-Fine Motion Estimation
                    _material.SetTexture(PrevLumaTexId, _prevLumaRT);
                    _material.SetTexture(CurrLumaTexId, _currLumaRT);
                    _material.SetTexture(PrevMotionTexId, _prevMotionRT);
                    Graphics.Blit(null, _rawMotionRT, _material, PassMotionEstimate);

                    // Pass 2: 128x72 Confidence-Weighted Spatial Denoise
                    _material.SetTexture(MotionTexId, _rawMotionRT);
                    Graphics.Blit(null, _smoothedMotionRT, _material, PassMotionSmooth);

                    // Keep smoothed MV as temporal predictor for next frame
                    Graphics.CopyTexture(_smoothedMotionRT, _prevMotionRT);

                    _validFrameCount = Mathf.Min(_validFrameCount + 1, 1000);
                    _sceneCutActive = false;
                }
                else
                {
                    ClearRT(_prevMotionRT, Color.black);
                    ClearRT(_smoothedMotionRT, Color.black);
                    _validFrameCount = 1;
                    _sceneCutActive = true;
                }
            }
            finally
            {
                RenderTexture.active = prevActive;
            }

            // Start new presentation window at phase 0 (seamlessly continues from previous frame's phase 1.0)
            _phaseTimer = 0f;
            _stallDecayTimer = 0f;
            _currentPhase = _sceneCutActive ? 1f : 0f;
            _lastRenderedPhase = -1f;

            return _validFrameCount >= 2 && !_sceneCutActive;
        }

        /// <summary>
        /// Returns true if an intermediate VR frame should re-run the lightweight 3-tap interpolation pass.
        /// Respects adaptive GPU budget throttling and skips redundant blits when phase hasn't changed.
        /// </summary>
        public bool ShouldRenderIntermediateFrame()
        {
            if (!enableMotionSmoothing || !IsActiveForPlayback || _material == null)
                return false;
            if (_validFrameCount < 2 || _sceneCutActive)
                return false;

            // Avoid redundant blits once settled at 1.0 or when phase barely moved
            if (_lastRenderedPhase >= 0.985f && _currentPhase >= 0.985f)
                return false;
            if (_lastRenderedPhase >= 0f && Mathf.Abs(_currentPhase - _lastRenderedPhase) < 0.04f)
                return false;

            // Under VR GPU pressure, skip intermediate interpolation blits entirely so Cinema Lounge stays locked at 72 FPS!
            if (_gpuThrottled)
                return false;

            return true;
        }

        /// <summary>
        /// Runs the ultra-fast 3-tap motion-compensated interpolation/extrapolation pass
        /// from (prevFrame, currFrame) into destination using the precomputed 128x72 motion field.
        /// </summary>
        public void RenderInterpolated(Texture prevFrame, Texture currFrame, RenderTexture destination)
        {
            if (destination == null || currFrame == null)
                return;

            if (!enableMotionSmoothing || _material == null || prevFrame == null || _validFrameCount < 2 || _sceneCutActive)
            {
                Graphics.Blit(currFrame, destination);
                _lastRenderedPhase = 1f;
                return;
            }

            _material.SetTexture(PrevFrameTexId, prevFrame);
            _material.SetTexture(CurrFrameTexId, currFrame);
            _material.SetTexture(MotionTexId, _smoothedMotionRT);
            _material.SetFloat(InterpPhaseId, _currentPhase);
            _material.SetFloat(SceneCutFactorId, _sceneCutActive ? 1f : 0f);
            _material.SetFloat(MotionStrengthId, motionStrength);
            _material.SetFloat(MaxExtrapolationId, maxDropExtrapolation);

            RenderTexture prevActive = RenderTexture.active;
            try
            {
                Graphics.Blit(currFrame, destination, _material, PassInterpolate);
            }
            finally
            {
                RenderTexture.active = prevActive;
            }
            _lastRenderedPhase = _currentPhase;
        }

        /// <summary>
        /// Fallback helper for non-OpenXR-CompositionLayer paths (e.g. Unity Editor / Desktop MeshRenderer):
        /// captures each new video frame into a ping-pong pair and returns a smoothly interpolated output RT.
        /// </summary>
        public RenderTexture CaptureAndInterpolateFallback(Texture videoSourceTex, bool isNewVideoFrame, float nominalVideoFps, bool forceSceneCut = false)
        {
            if (!enableMotionSmoothing || !IsActiveForPlayback || videoSourceTex == null)
                return null;

            EnsureFallbackResources(videoSourceTex.width, videoSourceTex.height);
            if (_fallbackCurrRT == null || _fallbackOutRT == null)
                return null;

            if (isNewVideoFrame)
            {
                (_fallbackPrevRT, _fallbackCurrRT) = (_fallbackCurrRT, _fallbackPrevRT);
                Graphics.Blit(videoSourceTex, _fallbackCurrRT);
                OnNewVideoFrame(_fallbackCurrRT, nominalVideoFps, forceSceneCut);
                RenderInterpolated(_fallbackPrevRT, _fallbackCurrRT, _fallbackOutRT);
            }
            else if (ShouldRenderIntermediateFrame())
            {
                RenderInterpolated(_fallbackPrevRT, _fallbackCurrRT, _fallbackOutRT);
            }

            return _fallbackOutRT;
        }

        /// <summary>
        /// Releases fallback full-res RTs when OpenXR Hardware Composition Layers are handling interpolation directly.
        /// </summary>
        public void ReleaseFallbackResources()
        {
            ReleaseRT(ref _fallbackPrevRT);
            ReleaseRT(ref _fallbackCurrRT);
            ReleaseRT(ref _fallbackOutRT);
        }

        private void OnDestroy()
        {
            ReleaseFallbackResources();
            ReleaseRT(ref _currLumaRT);
            ReleaseRT(ref _prevLumaRT);
            ReleaseRT(ref _rawMotionRT);
            ReleaseRT(ref _smoothedMotionRT);
            ReleaseRT(ref _prevMotionRT);

            if (_material != null)
            {
                Destroy(_material);
                _material = null;
            }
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
