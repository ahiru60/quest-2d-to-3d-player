using UnityEngine;
using UnityEngine.Video;

namespace Quest2DTo3D
{
    public enum StereoViewMode
    {
        VR_Stereo = 0,
        SBS_Preview = 1,
        Depth_Debug = 2,
        Anaglyph_Preview = 3
    }

    /// <summary>
    /// Top-level controller for the Meta Quest Standalone 2D-to-3D VR Video Player.
    /// Orchestrates zero-copy GPU VideoPlayer -> Async DepthEstimator -> TemporalDepthFilter -> StereoViewSynthesis shader.
    /// </summary>
    [RequireComponent(typeof(VideoPlayer), typeof(DepthEstimator), typeof(TemporalDepthFilter))]
    public class Quest2DTo3DPlayerController : MonoBehaviour
    {
        [Header("Scene References")]
        [SerializeField] private MeshRenderer screenRenderer;
        [SerializeField] private Material stereoMaterial;

        [Header("Video Source")]
        [Tooltip("Optional local path or URL (e.g. /sdcard/Movies/demo.mp4 on Quest, or StreamingAssets).")]
        [SerializeField] private string videoUrl = "";
        [SerializeField] private int videoWidth = 1920;
        [SerializeField] private int videoHeight = 1080;

        [Header("3D Stereo Parameters")]
        [SerializeField, Range(0.0f, 0.08f)] private float depthStrength = 0.025f;
        [SerializeField, Range(0.0f, 1.0f)] private float convergence = 0.5f;
        [SerializeField] private StereoViewMode viewMode = StereoViewMode.VR_Stereo;
        [SerializeField] private bool invertDepth = false;

        private VideoPlayer _videoPlayer;
        private DepthEstimator _depthEstimator;
        private TemporalDepthFilter _temporalFilter;
        private RenderTexture _videoRT;
        private long _lastProcessedFrame = -1;

        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int DepthTexId = Shader.PropertyToID("_DepthTex");
        private static readonly int DepthStrengthId = Shader.PropertyToID("_DepthStrength");
        private static readonly int ConvergenceId = Shader.PropertyToID("_Convergence");
        private static readonly int ViewModeId = Shader.PropertyToID("_ViewMode");
        private static readonly int InvertDepthId = Shader.PropertyToID("_InvertDepth");

        private void Awake()
        {
            _videoPlayer = GetComponent<VideoPlayer>();
            _depthEstimator = GetComponent<DepthEstimator>();
            _temporalFilter = GetComponent<TemporalDepthFilter>();

            _videoRT = new RenderTexture(videoWidth, videoHeight, 0, RenderTextureFormat.ARGB32)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "VideoSourceRT"
            };
            _videoRT.Create();

            _videoPlayer.renderMode = VideoRenderMode.RenderTexture;
            _videoPlayer.targetTexture = _videoRT;
            _videoPlayer.isLooping = true;
            _videoPlayer.playOnAwake = false;

            if (stereoMaterial == null)
            {
                var shader = Shader.Find("Quest2DTo3D/StereoViewSynthesis");
                if (shader != null)
                    stereoMaterial = new Material(shader);
            }

            if (screenRenderer != null && stereoMaterial != null)
            {
                screenRenderer.sharedMaterial = stereoMaterial;
                stereoMaterial.SetTexture(MainTexId, _videoRT);
            }

            _depthEstimator.OnDepthFrameReady += HandleDepthReady;
            ApplyShaderParameters();
        }

        private void Start()
        {
            if (!string.IsNullOrWhiteSpace(videoUrl))
            {
                PlayUrl(videoUrl);
            }
            else if (_videoPlayer.clip != null)
            {
                _videoPlayer.Play();
            }
        }

        private void OnDestroy()
        {
            if (_depthEstimator != null)
                _depthEstimator.OnDepthFrameReady -= HandleDepthReady;

            if (_videoRT != null)
            {
                _videoRT.Release();
                Destroy(_videoRT);
            }
        }

        private void Update()
        {
            if (_videoPlayer.isPlaying && _videoPlayer.frame != _lastProcessedFrame)
            {
                _lastProcessedFrame = _videoPlayer.frame;
                _depthEstimator.SubmitVideoFrame(_videoRT);
            }
        }

        private void HandleDepthReady(RenderTexture rawDepthRT)
        {
            RenderTexture smoothed = _temporalFilter.Process(rawDepthRT, _videoRT);
            if (stereoMaterial != null)
                stereoMaterial.SetTexture(DepthTexId, smoothed);
        }

        public void PlayUrl(string url)
        {
            videoUrl = url;
            _temporalFilter.ResetHistory();
            _videoPlayer.source = VideoSource.Url;
            _videoPlayer.url = url;
            _videoPlayer.Play();
        }

        public void TogglePlayPause()
        {
            if (_videoPlayer.isPlaying)
                _videoPlayer.Pause();
            else
                _videoPlayer.Play();
        }

        public void SetDepthStrength(float value)
        {
            depthStrength = Mathf.Clamp(value, 0.0f, 0.08f);
            ApplyShaderParameters();
        }

        public void SetConvergence(float value)
        {
            convergence = Mathf.Clamp01(value);
            ApplyShaderParameters();
        }

        public void SetTemporalSmoothing(float alpha)
        {
            _temporalFilter.SmoothingAlpha = alpha;
        }

        public void SetViewMode(int modeIndex)
        {
            viewMode = (StereoViewMode)Mathf.Clamp(modeIndex, 0, 3);
            ApplyShaderParameters();
        }

        public void SetModelPreset(int presetIndex)
        {
            _temporalFilter.ResetHistory();
            _depthEstimator.SwitchModel((DepthModelPreset)Mathf.Clamp(presetIndex, 0, 1));
        }

        public void ApplyShaderParameters()
        {
            if (stereoMaterial == null)
                return;

            stereoMaterial.SetFloat(DepthStrengthId, depthStrength);
            stereoMaterial.SetFloat(ConvergenceId, convergence);
            stereoMaterial.SetFloat(ViewModeId, (float)viewMode);
            stereoMaterial.SetFloat(InvertDepthId, invertDepth ? 1.0f : 0.0f);
        }
    }
}
