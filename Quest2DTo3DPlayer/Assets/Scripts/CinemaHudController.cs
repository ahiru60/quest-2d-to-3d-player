using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Quest2DTo3D
{
    /// <summary>
    /// World-Space VR Cinema HUD controller for Meta Quest Standalone.
    /// Drives Play/Pause, 3D Depth Strength, Convergence, Temporal Smoothing, View Mode, and Model Switcher.
    /// </summary>
    public class CinemaHudController : MonoBehaviour
    {
        [SerializeField] private Quest2DTo3DPlayerController playerController;
        [SerializeField] private DepthEstimator depthEstimator;

        [Header("Buttons")]
        [SerializeField] private Button playPauseButton;
        [SerializeField] private Button viewModeButton;
        [SerializeField] private Button modelSwitchButton;

        [Header("Sliders")]
        [SerializeField] private Slider depthStrengthSlider;
        [SerializeField] private Slider convergenceSlider;
        [SerializeField] private Slider smoothingSlider;

        [Header("Labels")]
        [SerializeField] private TMP_Text statusLabel;
        [SerializeField] private TMP_Text depthValueLabel;
        [SerializeField] private TMP_Text convergenceValueLabel;
        [SerializeField] private TMP_Text smoothingValueLabel;
        [SerializeField] private TMP_Text viewModeLabel;
        [SerializeField] private TMP_Text modelSwitchLabel;

        private int _currentViewMode = 0;
        private int _currentModelIndex = 0;
        private float _fpsTimer;
        private int _fpsFrames;

        private static readonly string[] ViewModeNames = { "VR Stereo", "SBS", "Depth", "Anaglyph" };
        private static readonly string[] ModelNames = { "MiDaS Small (Fast)", "Depth Anything V2" };

        private void Start()
        {
            if (playPauseButton != null)
                playPauseButton.onClick.AddListener(OnPlayPauseClicked);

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
                float fps = _fpsFrames / _fpsTimer;
                _fpsFrames = 0;
                _fpsTimer = 0f;

                if (statusLabel != null)
                {
                    string modelState = depthEstimator != null && depthEstimator.HasLoadedModel
                        ? ModelNames[_currentModelIndex]
                        : "Preview Fallback (No ONNX)";
                    statusLabel.text = $"Quest 2D-to-3D  |  {modelState}  |  {fps:F0} FPS";
                }
            }
        }

        private void OnPlayPauseClicked()
        {
            if (playerController != null)
                playerController.TogglePlayPause();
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
        }
    }
}
