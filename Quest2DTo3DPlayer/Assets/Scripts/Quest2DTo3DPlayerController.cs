using System.Collections.Generic;
using System.IO;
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
    /// Automatically scans /sdcard/Movies and /sdcard/Download for local .mp4/.mkv/.webm files,
    /// and includes a live animated 2D demo scene fallback so real-time 2D-to-3D ONNX depth conversion
    /// is immediately visible on launch even before copying videos to the Quest.
    /// </summary>
    [RequireComponent(typeof(VideoPlayer), typeof(DepthEstimator), typeof(TemporalDepthFilter))]
    public class Quest2DTo3DPlayerController : MonoBehaviour
    {
        [Header("Scene References")]
        [SerializeField] private MeshRenderer screenRenderer;
        [SerializeField] private Material stereoMaterial;

        [Header("Video Source")]
        [SerializeField] private string videoUrl = "";
        [SerializeField] private int videoWidth = 1280;
        [SerializeField] private int videoHeight = 720;

        [Header("3D Stereo Parameters")]
        [SerializeField, Range(0.0f, 0.08f)] private float depthStrength = 0.032f;
        [SerializeField, Range(0.0f, 1.0f)] private float convergence = 0.5f;
        [SerializeField] private StereoViewMode viewMode = StereoViewMode.VR_Stereo;
        [SerializeField] private bool invertDepth = false;

        public string CurrentSourceName { get; private set; } = "Live 2D Demo";

        private VideoPlayer _videoPlayer;
        private DepthEstimator _depthEstimator;
        private TemporalDepthFilter _temporalFilter;
        private RenderTexture _videoRT;
        private long _lastProcessedFrame = -1;

        // Local video library & live demo generator
        private readonly List<string> _discoveredVideos = new List<string>();
        private int _currentVideoIndex = -1; // -1 = Live Animated 2D Demo
        private bool _isDemoMode = true;
        private bool _isDemoPaused = false;
        private float _demoTime = 0f;
        private Texture2D _demoTex;
        private Color32[] _demoPixels;
        private const int DemoW = 320;
        private const int DemoH = 180;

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

            _demoTex = new Texture2D(DemoW, DemoH, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _demoPixels = new Color32[DemoW * DemoH];

            _depthEstimator.OnDepthFrameReady += HandleDepthReady;
            ApplyShaderParameters();
        }

        private void Start()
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

        private void OnDestroy()
        {
            if (_depthEstimator != null)
                _depthEstimator.OnDepthFrameReady -= HandleDepthReady;

            if (_videoRT != null)
            {
                _videoRT.Release();
                Destroy(_videoRT);
            }
            if (_demoTex != null)
                Destroy(_demoTex);
        }

        private void Update()
        {
            if (_isDemoMode)
            {
                if (!_isDemoPaused)
                {
                    _demoTime += Time.deltaTime;
                    RenderAnimated2DDemo(_demoTime);
                    Graphics.Blit(_demoTex, _videoRT);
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
                        foreach (string file in Directory.GetFiles(dir, ext))
                        {
                            if (!_discoveredVideos.Contains(file))
                                _discoveredVideos.Add(file);
                        }
                    }
                }
                catch { /* ignore permission errors on non-Android or restricted folders */ }
            }
        }

        public void NextVideoOrDemo()
        {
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
            _temporalFilter.ResetHistory();
            CurrentSourceName = "Live 2D Demo";
        }

        public void PlayUrl(string url)
        {
            _isDemoMode = false;
            videoUrl = url;
            CurrentSourceName = Path.GetFileName(url);
            _temporalFilter.ResetHistory();
            _videoPlayer.source = VideoSource.Url;
            _videoPlayer.url = url;
            _videoPlayer.Play();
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

        /// <summary>
        /// Draws a crisp animated 2D landscape + foreground floating spheres/pillars
        /// so MiDaS / Depth Anything V2 produces strong, unmistakable real-time 3D stereo depth immediately on launch.
        /// </summary>
        private void RenderAnimated2DDemo(float t)
        {
            float cx1 = 0.5f + Mathf.Sin(t * 0.8f) * 0.28f;
            float cy1 = 0.52f + Mathf.Cos(t * 1.1f) * 0.12f;
            float cx2 = 0.5f + Mathf.Cos(t * 0.6f) * 0.32f;
            float cy2 = 0.42f + Mathf.Sin(t * 0.9f) * 0.14f;

            for (int y = 0; y < DemoH; y++)
            {
                float v = (float)y / DemoH;
                for (int x = 0; x < DemoW; x++)
                {
                    float u = (float)x / DemoW;
                    Color c;

                    if (v > 0.42f)
                    {
                        // Sunset sky gradient + sun
                        float skyT = (v - 0.42f) / 0.58f;
                        c = Color.Lerp(new Color(0.95f, 0.48f, 0.25f), new Color(0.10f, 0.18f, 0.45f), skyT);
                        float sunDist = Vector2.Distance(new Vector2(u, v), new Vector2(0.5f, 0.62f));
                        if (sunDist < 0.09f)
                            c = new Color(1.0f, 0.92f, 0.65f);
                    }
                    else
                    {
                        // Perspective road / checkerboard ground plane (gives monocular depth models strong perspective cues!)
                        float z = 0.15f / Mathf.Max(0.02f, 0.43f - v);
                        float gx = (u - 0.5f) * z;
                        int tile = (Mathf.FloorToInt(gx * 2.0f) + Mathf.FloorToInt((z + t * 2.2f) * 1.5f)) & 1;
                        c = tile == 0 ? new Color(0.18f, 0.22f, 0.28f) : new Color(0.30f, 0.36f, 0.44f);
                    }

                    // Foreground sphere 1 (bright cyan-blue with 3D shading)
                    float dx1 = (u - cx1) * (16f / 9f);
                    float dy1 = v - cy1;
                    float r1 = Mathf.Sqrt(dx1 * dx1 + dy1 * dy1);
                    if (r1 < 0.17f)
                    {
                        float shade = Mathf.Clamp01(1f - r1 / 0.17f);
                        float spec = Mathf.Clamp01(1f - Vector2.Distance(new Vector2(dx1, dy1), new Vector2(-0.05f, 0.05f)) * 8f);
                        c = new Color(0.12f + spec * 0.8f, 0.55f * shade + spec * 0.45f, 0.95f * shade + 0.15f);
                    }

                    // Midground sphere 2 (warm coral-orange with 3D shading)
                    float dx2 = (u - cx2) * (16f / 9f);
                    float dy2 = v - cy2;
                    float r2 = Mathf.Sqrt(dx2 * dx2 + dy2 * dy2);
                    if (r2 < 0.12f)
                    {
                        float shade = Mathf.Clamp01(1f - r2 / 0.12f);
                        float spec = Mathf.Clamp01(1f - Vector2.Distance(new Vector2(dx2, dy2), new Vector2(-0.04f, 0.04f)) * 10f);
                        c = new Color(0.95f * shade + 0.15f, 0.35f * shade + spec * 0.5f, 0.20f + spec * 0.5f);
                    }

                    _demoPixels[y * DemoW + x] = c;
                }
            }

            _demoTex.SetPixels32(_demoPixels);
            _demoTex.Apply(false);
        }
    }
}
