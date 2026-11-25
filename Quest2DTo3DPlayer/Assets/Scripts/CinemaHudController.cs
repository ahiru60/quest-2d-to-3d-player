using UnityEngine;
using UnityEngine.UI;

namespace Quest2DTo3D
{
    /// <summary>
    /// World-Space VR Cinema HUD controller using built-in UnityEngine.UI.Text (LegacyRuntime.ttf).
    /// Displays both VR Display FPS and Depth Estimation Hz separately.
    /// </summary>
    public class CinemaHudController : MonoBehaviour
    {
        [SerializeField] private Quest2DTo3DPlayerController playerController;
        [SerializeField] private DepthEstimator depthEstimator;

        [Header("Buttons")]
        [SerializeField] private Button playPauseButton;
        [SerializeField] private Button nextVideoButton;
        [SerializeField] private Button viewModeButton;
        [SerializeField] private Button modelSwitchButton;

        [Header("Sliders")]
        [SerializeField] private Slider depthStrengthSlider;
        [SerializeField] private Slider convergenceSlider;
        [SerializeField] private Slider smoothingSlider;

        [Header("Labels (UnityEngine.UI.Text)")]
        [SerializeField] private Text statusLabel;
        [SerializeField] private Text depthValueLabel;
        [SerializeField] private Text convergenceValueLabel;
        [SerializeField] private Text smoothingValueLabel;
        [SerializeField] private Text viewModeLabel;
        [SerializeField] private Text modelSwitchLabel;
        [SerializeField] private Text sourceLabel;

        private int _currentViewMode = 0;
        private int _currentModelIndex = 0;
        private float _fpsTimer;
        private int _fpsFrames;

        private static readonly string[] ViewModeNames = { "VR 3D", "SBS", "Depth", "Anaglyph" };
        private static readonly string[] ModelNames = { "MiDaS 160 (30Hz)", "MiDaS 128 (60Hz)", "MiDaS 256 (HQ)", "DAv2 280 (Ultra)" };

        private void Start()
        {
            if (playPauseButton != null)
                playPauseButton.onClick.AddListener(OnPlayPauseClicked);

            if (nextVideoButton != null)
                nextVideoButton.onClick.AddListener(OnNextVideoClicked);

            if (viewModeButton != null)
                viewModeButton.onClick.AddListener(OnCycleViewMode);

            if (modelSwitchButton != null)
                modelSwitchButton.onClick.AddListener(OnToggleModel);

            if (depthStrengthSlider != null)
            {
                depthStrengthSlider.onValueChanged.AddListener(OnDepthStrengthChanged);
                OnDepthStrengthChanged(depthStrengthSlider.value);
            }

            if (convergenceSlider != null)
            {
                convergenceSlider.onValueChanged.AddListener(OnConvergenceChanged);
                OnConvergenceChanged(convergenceSlider.value);
            }

            if (smoothingSlider != null)
            {
                smoothingSlider.onValueChanged.AddListener(OnSmoothingChanged);
                OnSmoothingChanged(smoothingSlider.value);
            }

            RefreshButtonLabels();
        }

        private void Update()
        {
            _fpsFrames++;
            _fpsTimer += Time.unscaledDeltaTime;
            if (_fpsTimer >= 0.5f)
            {
                float vrFps = _fpsFrames / _fpsTimer;
                _fpsFrames = 0;
                _fpsTimer = 0f;

                if (statusLabel != null)
                {
                    float depthHz = depthEstimator != null ? depthEstimator.DepthFps : 0f;
                    string src = playerController != null ? playerController.CurrentSourceName : "Demo";
                    statusLabel.text = $"{src}  |  VR: {vrFps:F0} FPS  |  Depth: {depthHz:F1} Hz";
                }
                RefreshButtonLabels();
            }
        }

        private void OnPlayPauseClicked()
        {
            if (playerController != null)
                playerController.TogglePlayPause();
        }

        private void OnNextVideoClicked()
        {
            if (playerController != null)
                playerController.NextVideoOrDemo();
            RefreshButtonLabels();
        }

        private void OnDepthStrengthChanged(float value)
        {
            if (playerController != null)
                playerController.SetDepthStrength(value);
            if (depthValueLabel != null)
                depthValueLabel.text = $"{value * 1000f:F1}";
        }

        private void OnConvergenceChanged(float value)
        {
            if (playerController != null)
                playerController.SetConvergence(value);
            if (convergenceValueLabel != null)
                convergenceValueLabel.text = $"{value:F2}";
        }

        private void OnSmoothingChanged(float value)
        {
            if (playerController != null)
                playerController.SetTemporalSmoothing(value);
            if (smoothingValueLabel != null)
                smoothingValueLabel.text = $"{value:F2}";
        }

        private void OnCycleViewMode()
        {
            _currentViewMode = (_currentViewMode + 1) % ViewModeNames.Length;
            if (playerController != null)
                playerController.SetViewMode(_currentViewMode);
            RefreshButtonLabels();
        }

        private void OnToggleModel()
        {
            _currentModelIndex = (_currentModelIndex + 1) % ModelNames.Length;
            if (playerController != null)
                playerController.SetModelPreset(_currentModelIndex);
            RefreshButtonLabels();
        }

        private void RefreshButtonLabels()
        {
            if (viewModeLabel != null)
                viewModeLabel.text = $"Mode: {ViewModeNames[_currentViewMode]}";
            if (modelSwitchLabel != null)
                modelSwitchLabel.text = $"Model: {ModelNames[_currentModelIndex]}";
            if (sourceLabel != null && playerController != null)
                sourceLabel.text = playerController.DiscoveredVideoCount > 0
                    ? $"Next Video ({playerController.DiscoveredVideoCount})"
                    : "Scan Videos";
        }
    }
}
