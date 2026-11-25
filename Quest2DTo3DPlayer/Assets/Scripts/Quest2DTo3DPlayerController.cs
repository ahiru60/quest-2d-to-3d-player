using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Video;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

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
    /// - Requests Android 13+ READ_MEDIA_VIDEO + READ_EXTERNAL_STORAGE runtime permissions on Quest
    /// - Scans /sdcard/Movies, /sdcard/Download, /sdcard/DCIM, /sdcard/Oculus/VideoShots & persistentDataPath
    /// - Auto-resizes _videoRT to native 1080p/4K video resolution for razor-sharp playback
    /// - Renders a crisp 1080p GPU shader demo (0.2ms, zero CPU cost) when in Demo mode
    /// </summary>
    [RequireComponent(typeof(VideoPlayer), typeof(DepthEstimator), typeof(TemporalDepthFilter))]
    public class Quest2DTo3DPlayerController : MonoBehaviour
    {
        [Header("Scene References")]
        [SerializeField] private MeshRenderer screenRenderer;
        [SerializeField] private Material stereoMaterial;
        [SerializeField] private Shader demoSceneShader;

        [Header("Video Source")]
        [SerializeField] private string videoUrl = "";
        [SerializeField] private int defaultWidth = 1920;
        [SerializeField] private int defaultHeight = 1080;

        [Header("3D Stereo Parameters")]
        [SerializeField, Range(0.0f, 0.08f)] private float depthStrength = 0.032f;
        [SerializeField, Range(0.0f, 1.0f)] private float convergence = 0.5f;
        [SerializeField] private StereoViewMode viewMode = StereoViewMode.VR_Stereo;
        [SerializeField] private bool invertDepth = false;

        public string CurrentSourceName { get; private set; } = "1080p GPU Demo";
        public int DiscoveredVideoCount => _discoveredVideos.Count;

        private VideoPlayer _videoPlayer;
        private DepthEstimator _depthEstimator;
        private TemporalDepthFilter _temporalFilter;
        private RenderTexture _videoRT;
        private Material _demoMaterial;
        private long _lastProcessedFrame = -1;

        private readonly List<string> _discoveredVideos = new List<string>();
        private int _currentVideoIndex = -1;
        private bool _isDemoMode = true;
        private bool _isDemoPaused = false;
        private float _demoTime = 0f;

        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int DepthTexId = Shader.PropertyToID("_DepthTex");
        private static readonly int DepthStrengthId = Shader.PropertyToID("_DepthStrength");
        private static readonly int ConvergenceId = Shader.PropertyToID("_Convergence");
        private static readonly int ViewModeId = Shader.PropertyToID("_ViewMode");
        private static readonly int InvertDepthId = Shader.PropertyToID("_InvertDepth");
        private static readonly int DemoTimeId = Shader.PropertyToID("_DemoTime");

        private void Awake()
        {
            Application.targetFrameRate = 90;
            QualitySettings.vSyncCount = 0;

            _videoPlayer = GetComponent<VideoPlayer>();
            _depthEstimator = GetComponent<DepthEstimator>();
            _temporalFilter = GetComponent<TemporalDepthFilter>();

            CreateOrResizeVideoRT(defaultWidth, defaultHeight);

            _videoPlayer.renderMode = VideoRenderMode.RenderTexture;
            _videoPlayer.targetTexture = _videoRT;
            _videoPlayer.isLooping = true;
            _videoPlayer.playOnAwake = false;
            _videoPlayer.prepareCompleted += OnVideoPrepared;
            _videoPlayer.errorReceived += OnVideoError;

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

            if (demoSceneShader == null)
                demoSceneShader = Shader.Find("Quest2DTo3D/Demo2DScene");
            if (demoSceneShader != null)
                _demoMaterial = new Material(demoSceneShader);

            _depthEstimator.OnDepthFrameReady += HandleDepthReady;
            ApplyShaderParameters();
        }

        private void Start()
        {
            RequestStoragePermissionAndScan();
        }

        private void OnDestroy()
        {
            if (_depthEstimator != null)
                _depthEstimator.OnDepthFrameReady -= HandleDepthReady;

            if (_videoPlayer != null)
            {
                _videoPlayer.prepareCompleted -= OnVideoPrepared;
                _videoPlayer.errorReceived -= OnVideoError;
            }

            if (_videoRT != null)
            {
                _videoRT.Release();
                Destroy(_videoRT);
            }

            if (_demoMaterial != null)
                Destroy(_demoMaterial);
        }

        private void RequestStoragePermissionAndScan()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            const string readMediaVideo = "android.permission.READ_MEDIA_VIDEO";
            const string readExternal = Permission.ExternalStorageRead;

            if (!Permission.HasUserAuthorizedPermission(readMediaVideo) &&
                !Permission.HasUserAuthorizedPermission(readExternal))
            {
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionGranted += _ => OnStoragePermissionResult();
                callbacks.PermissionDenied += _ => OnStoragePermissionResult();
                Permission.RequestUserPermissions(new[] { readMediaVideo, readExternal }, callbacks);
                StartLiveDemo();
                return;
            }
#endif
            OnStoragePermissionResult();
        }

        private void OnStoragePermissionResult()
        {
            ScanLocalVideos();

            if (!string.IsNullOrWhiteSpace(videoUrl) && File.Exists(videoUrl))
            {
                PlayUrl(videoUrl);
            }
            else if (_videoPlayer.clip != null)
            {
                _isDemoMode = false;
                CurrentSourceName = _videoPlayer.clip.name;
                _videoPlayer.Play();
            }
            else if (_discoveredVideos.Count > 0)
            {
                _currentVideoIndex = 0;
                PlayUrl(_discoveredVideos[0]);
            }
            else
            {
                StartLiveDemo();
            }
        }

        private void OnVideoPrepared(VideoPlayer vp)
        {
            int w = Mathf.Clamp((int)vp.width, 320, 3840);
            int h = Mathf.Clamp((int)vp.height, 180, 2160);
            CreateOrResizeVideoRT(w, h);
            vp.targetTexture = _videoRT;
            if (stereoMaterial != null)
                stereoMaterial.SetTexture(MainTexId, _videoRT);
            vp.Play();
        }

        private void OnVideoError(VideoPlayer vp, string message)
        {
            Debug.LogError($"[Quest2DTo3D] VideoPlayer error: {message}");
            StartLiveDemo();
        }

        private void CreateOrResizeVideoRT(int width, int height)
        {
            if (_videoRT != null && _videoRT.width == width && _videoRT.height == height)
                return;

            if (_videoRT != null)
            {
                _videoRT.Release();
                Destroy(_videoRT);
            }

            _videoRT = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                useMipMap = true,
                autoGenerateMips = true,
                wrapMode = TextureWrapMode.Clamp,
                name = $"VideoSourceRT_{width}x{height}"
            };
            _videoRT.Create();

            if (stereoMaterial != null)
                stereoMaterial.SetTexture(MainTexId, _videoRT);
        }

        private void Update()
        {
            if (_isDemoMode)
            {
                if (!_isDemoPaused && _demoMaterial != null)
                {
                    _demoTime += Time.deltaTime;
                    _demoMaterial.SetFloat(DemoTimeId, _demoTime);
                    Graphics.Blit(null, _videoRT, _demoMaterial);
                    _depthEstimator.SubmitVideoFrame(_videoRT);
                }
            }
            else if (_videoPlayer.isPlaying && _videoPlayer.frame != _lastProcessedFrame)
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

        private void ScanLocalVideos()
        {
            _discoveredVideos.Clear();
            string[] searchDirs =
            {
                "/sdcard/Movies",
                "/sdcard/Download",
                "/sdcard/DCIM",
                "/sdcard/Oculus/VideoShots",
                "/sdcard/Pictures",
                Application.persistentDataPath
            };

            string[] exts = { "*.mp4", "*.mkv", "*.webm", "*.mov" };
            foreach (string dir in searchDirs)
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (string ext in exts)
                    {
                        foreach (string file in Directory.GetFiles(dir, ext, SearchOption.AllDirectories))
                        {
                            if (!_discoveredVideos.Contains(file))
                                _discoveredVideos.Add(file);
                        }
                    }
                }
                catch { /* ignore restricted folders */ }
            }
            Debug.Log($"[Quest2DTo3D] Scanned storage: found {_discoveredVideos.Count} local video(s).");
        }

        public void NextVideoOrDemo()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            const string readMediaVideo = "android.permission.READ_MEDIA_VIDEO";
            if (!Permission.HasUserAuthorizedPermission(readMediaVideo) &&
                !Permission.HasUserAuthorizedPermission(Permission.ExternalStorageRead))
            {
                RequestStoragePermissionAndScan();
                return;
            }
#endif
            ScanLocalVideos();
            if (_discoveredVideos.Count == 0)
            {
                StartLiveDemo();
                return;
            }

            _currentVideoIndex++;
            if (_currentVideoIndex >= _discoveredVideos.Count)
            {
                _currentVideoIndex = -1;
                StartLiveDemo();
            }
            else
            {
                PlayUrl(_discoveredVideos[_currentVideoIndex]);
            }
        }

        public void StartLiveDemo()
        {
            _isDemoMode = true;
            _isDemoPaused = false;
            _videoPlayer.Stop();
            CreateOrResizeVideoRT(defaultWidth, defaultHeight);
            _temporalFilter.ResetHistory();
            CurrentSourceName = _discoveredVideos.Count > 0
                ? $"1080p Demo ({_discoveredVideos.Count} vids)"
                : "1080p Demo (0 vids)";
        }

        public void PlayUrl(string pathOrUrl)
        {
            _isDemoMode = false;
            videoUrl = pathOrUrl;
            CurrentSourceName = Path.GetFileName(pathOrUrl);
            _temporalFilter.ResetHistory();
            _videoPlayer.source = VideoSource.Url;

            // Android ExoPlayer requires file:// prefix for local paths
            string formattedUrl = pathOrUrl;
            if (!formattedUrl.StartsWith("http://") &&
                !formattedUrl.StartsWith("https://") &&
                !formattedUrl.StartsWith("file://"))
            {
                formattedUrl = "file://" + formattedUrl;
            }

            _videoPlayer.url = formattedUrl;
            _videoPlayer.Prepare();
        }

        public void TogglePlayPause()
        {
            if (_isDemoMode)
            {
                _isDemoPaused = !_isDemoPaused;
                return;
            }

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
