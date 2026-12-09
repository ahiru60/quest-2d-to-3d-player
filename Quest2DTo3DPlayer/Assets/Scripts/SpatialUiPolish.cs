using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

namespace Quest2DTo3D
{
    /// <summary>
    /// Synthesizes ultra-clean, subtle visionOS spatial glass UI audio cues at runtime
    /// (zero external audio asset dependencies, zero per-frame allocations) plus
    /// crisp Meta Quest XR controller micro-haptics.
    /// </summary>
    public class SpatialUiAudio : MonoBehaviour
    {
        private static SpatialUiAudio _instance;

        private AudioSource _source;
        private AudioClip _hoverClip;
        private AudioClip _clickClip;
        private AudioClip _toggleOnClip;
        private AudioClip _toggleOffClip;
        private AudioClip _openClip;
        private AudioClip _closeClip;
        private AudioClip _tickClip;

        private float _lastHoverSoundTime = -10f;
        private float _lastTickSoundTime = -10f;

        private const int SampleRate = 24000;

        public static SpatialUiAudio EnsureInstance()
        {
            if (_instance != null)
                return _instance;

            var go = new GameObject("SpatialUiAudio");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<SpatialUiAudio>();
            return _instance;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;

            _source = gameObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = false;
            _source.spatialBlend = 0.75f;
            _source.minDistance = 0.6f;
            _source.maxDistance = 8.0f;
            _source.rolloffMode = AudioRolloffMode.Linear;
            _source.dopplerLevel = 0f;

            _hoverClip = SynthesizeGlassTone("SpatialHover", 0.022f, 1520f, 1840f, 0.08f, 0.002f, 95f);
            _clickClip = SynthesizeGlassTone("SpatialClick", 0.042f, 860f, 520f, 0.22f, 0.0015f, 65f);
            _toggleOnClip = SynthesizeDualChime("SpatialToggleOn", 0.068f, 740f, 1120f, 0.18f);
            _toggleOffClip = SynthesizeDualChime("SpatialToggleOff", 0.068f, 920f, 620f, 0.16f);
            _openClip = SynthesizeGlassTone("SpatialOpen", 0.095f, 440f, 780f, 0.14f, 0.012f, 24f);
            _closeClip = SynthesizeGlassTone("SpatialClose", 0.085f, 680f, 380f, 0.12f, 0.008f, 28f);
            _tickClip = SynthesizeGlassTone("SpatialTick", 0.016f, 1240f, 980f, 0.09f, 0.001f, 120f);
        }

        public static void PlayHover(Vector3 worldPos)
        {
            var inst = EnsureInstance();
            if (Time.unscaledTime - inst._lastHoverSoundTime < 0.045f)
                return;
            inst._lastHoverSoundTime = Time.unscaledTime;
            inst.PlayAt(inst._hoverClip, worldPos, 0.45f, Random.Range(0.97f, 1.03f));
        }

        public static void PlayClick(Vector3 worldPos)
        {
            var inst = EnsureInstance();
            inst.PlayAt(inst._clickClip, worldPos, 0.72f, Random.Range(0.98f, 1.02f));
        }

        public static void PlayToggle(Vector3 worldPos, bool isOn)
        {
            var inst = EnsureInstance();
            inst.PlayAt(isOn ? inst._toggleOnClip : inst._toggleOffClip, worldPos, 0.65f, 1.0f);
        }

        public static void PlayPanelReveal(Vector3 worldPos, bool opening)
        {
            var inst = EnsureInstance();
            inst.PlayAt(opening ? inst._openClip : inst._closeClip, worldPos, 0.55f, 1.0f);
        }

        public static void PlaySliderTick(Vector3 worldPos)
        {
            var inst = EnsureInstance();
            if (Time.unscaledTime - inst._lastTickSoundTime < 0.04f)
                return;
            inst._lastTickSoundTime = Time.unscaledTime;
            inst.PlayAt(inst._tickClip, worldPos, 0.38f, Random.Range(0.96f, 1.05f));
        }

        public static void SendHaptic(XRNode node, float amplitude, float durationSeconds)
        {
            var device = InputDevices.GetDeviceAtXRNode(node);
            if (!device.isValid)
                return;
            if (device.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
                device.SendHapticImpulse(0u, Mathf.Clamp01(amplitude), Mathf.Clamp(durationSeconds, 0.005f, 0.15f));
        }

        private void PlayAt(AudioClip clip, Vector3 worldPos, float volume, float pitch)
        {
            if (_source == null || clip == null)
                return;
            transform.position = worldPos;
            _source.pitch = pitch;
            _source.PlayOneShot(clip, volume);
        }

        private static AudioClip SynthesizeGlassTone(
            string name,
            float duration,
            float startFreq,
            float endFreq,
            float gain,
            float attackSec,
            float decayRate)
        {
            int count = Mathf.Max(64, Mathf.RoundToInt(SampleRate * duration));
            float[] data = new float[count];
            float phase = 0f;
            float phase2 = 0f;

            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                float u = i / (float)count;
                float freq = Mathf.Lerp(startFreq, endFreq, u * u);
                phase += (2f * Mathf.PI * freq) / SampleRate;
                phase2 += (2f * Mathf.PI * (freq * 2.02f)) / SampleRate;

                float attack = attackSec > 0.0001f ? Mathf.Clamp01(t / attackSec) : 1f;
                float env = attack * Mathf.Exp(-t * decayRate) * (1f - u);
                float sample = (Mathf.Sin(phase) * 0.78f + Mathf.Sin(phase2) * 0.22f) * env * gain;
                data[i] = Mathf.Clamp(sample, -0.95f, 0.95f);
            }

            var clip = AudioClip.Create(name, count, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip SynthesizeDualChime(
            string name,
            float duration,
            float freqA,
            float freqB,
            float gain)
        {
            int count = Mathf.Max(64, Mathf.RoundToInt(SampleRate * duration));
            float[] data = new float[count];
            float pA = 0f;
            float pB = 0f;
            float split = duration * 0.42f;

            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                float u = i / (float)count;
                pA += (2f * Mathf.PI * freqA) / SampleRate;
                pB += (2f * Mathf.PI * freqB) / SampleRate;

                float eA = Mathf.Clamp01(t / 0.002f) * Mathf.Exp(-t * 58f);
                float tB = Mathf.Max(0f, t - split);
                float eB = t >= split ? Mathf.Clamp01(tB / 0.002f) * Mathf.Exp(-tB * 48f) : 0f;

                float sample = (Mathf.Sin(pA) * eA * 0.75f + Mathf.Sin(pB) * eB * 0.85f) * (1f - u * 0.4f) * gain;
                data[i] = Mathf.Clamp(sample, -0.95f, 0.95f);
            }

            var clip = AudioClip.Create(name, count, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }

    /// <summary>
    /// Adds true stereo 3D Z-depth lift, spring-damped hover scale, tactile click depression,
    /// and dynamic drop-shadow elevation to any uGUI Button, card, or spatial ornament.
    /// Automatically disables its own Update() when settled so idle UI has zero CPU overhead.
    /// </summary>
    public class SpatialUiInteractable : MonoBehaviour
    {
        [SerializeField] private float hoverZLift = -14f;
        [SerializeField] private float pressZPush = 4f;
        [SerializeField] private float hoverScale = 1.045f;
        [SerializeField] private float pressScale = 0.968f;
        [SerializeField] private float springSpeed = 18f;

        private RectTransform _rt;
        private Image _shadowImage;
        private float _baseZ;
        private Vector3 _baseScale = Vector3.one;
        private bool _capturedBase;

        private bool _isHovered;
        private float _pressImpulse;
        private float _currentZ;
        private float _currentScale = 1f;
        private float _baseShadowAlpha = 0.30f;

        public void Configure(
            float zLift = -14f,
            float scaleOnHover = 1.045f,
            Image optionalShadow = null,
            float shadowBaseAlpha = 0.30f)
        {
            hoverZLift = zLift;
            hoverScale = scaleOnHover;
            _shadowImage = optionalShadow;
            _baseShadowAlpha = shadowBaseAlpha;
            CaptureBaseIfNeeded();
        }

        private void Awake()
        {
            _rt = GetComponent<RectTransform>();
            CaptureBaseIfNeeded();
            enabled = false;
        }

        private void CaptureBaseIfNeeded()
        {
            if (_capturedBase)
                return;
            if (_rt == null)
                _rt = GetComponent<RectTransform>();
            if (_rt != null)
            {
                _baseZ = _rt.anchoredPosition3D.z;
                _currentZ = _baseZ;
            }
            _baseScale = transform.localScale;
            if (_baseScale.sqrMagnitude < 0.0001f)
                _baseScale = Vector3.one;
            _currentScale = 1f;
            _capturedBase = true;
        }

        public void SetHovered(bool hovered)
        {
            CaptureBaseIfNeeded();
            if (_isHovered == hovered)
                return;
            _isHovered = hovered;
            enabled = true;
        }

        public void TriggerPress()
        {
            CaptureBaseIfNeeded();
            _pressImpulse = 1f;
            enabled = true;
        }

        private void OnDisable()
        {
            if (!gameObject.activeInHierarchy && _capturedBase)
            {
                _isHovered = false;
                _pressImpulse = 0f;
                _currentZ = _baseZ;
                _currentScale = 1f;
                ApplyTransform();
            }
        }

        private void Update()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            if (_pressImpulse > 0f)
                _pressImpulse = Mathf.MoveTowards(_pressImpulse, 0f, dt * 8.5f);

            float targetZ = _baseZ + (_isHovered ? hoverZLift : 0f) + _pressImpulse * pressZPush;
            float targetScale = (_isHovered ? hoverScale : 1f) * Mathf.Lerp(1f, pressScale, _pressImpulse);

            float t = 1f - Mathf.Exp(-springSpeed * dt);
            _currentZ = Mathf.Lerp(_currentZ, targetZ, t);
            _currentScale = Mathf.Lerp(_currentScale, targetScale, t);

            ApplyTransform();

            if (Mathf.Abs(_currentZ - targetZ) < 0.08f &&
                Mathf.Abs(_currentScale - targetScale) < 0.001f &&
                _pressImpulse <= 0.001f)
            {
                _currentZ = targetZ;
                _currentScale = targetScale;
                ApplyTransform();
                enabled = false;
            }
        }

        private void ApplyTransform()
        {
            if (_rt != null)
            {
                Vector3 p = _rt.anchoredPosition3D;
                p.z = _currentZ;
                _rt.anchoredPosition3D = p;
            }
            transform.localScale = _baseScale * _currentScale;

            if (_shadowImage != null)
            {
                float liftNorm = Mathf.Clamp01((_baseZ - _currentZ) / Mathf.Max(1f, Mathf.Abs(hoverZLift)));
                Color c = _shadowImage.color;
                c.a = Mathf.Lerp(_baseShadowAlpha, Mathf.Min(0.62f, _baseShadowAlpha + 0.20f), liftNorm);
                _shadowImage.color = c;
            }
        }

        public static Image AttachSoftShadow(
            Transform parent,
            Vector2 panelSize,
            float spreadPx = 22f,
            float zBehind = 8f,
            float alpha = 0.30f)
        {
            var go = new GameObject("SpatialDropShadow");
            go.transform.SetParent(parent, false);
            go.transform.SetAsFirstSibling();

            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(panelSize.x + spreadPx * 2f, panelSize.y + spreadPx * 2f);
            rt.anchoredPosition3D = new Vector3(0f, -spreadPx * 0.20f, zBehind);

            var img = go.AddComponent<Image>();
            img.sprite = VisionOsGlassStyle.GetOrCreateSoftShadowSprite();
            img.type = Image.Type.Sliced;
            img.color = new Color(
                VisionOsGlassStyle.SoftShadowTint.r,
                VisionOsGlassStyle.SoftShadowTint.g,
                VisionOsGlassStyle.SoftShadowTint.b,
                alpha);
            img.raycastTarget = false;
            return img;
        }
    }

    /// <summary>
    /// Smooth visionOS spring-bloom reveal animation (preserves baseScale on root World-Space Canvases
    /// and child panels alike) whenever a spatial panel, launcher, or tab becomes active.
    /// </summary>
    public class SpatialSpringReveal : MonoBehaviour
    {
        [SerializeField] private float startScale = 0.94f;
        [SerializeField] private float startZOffset = 20f;
        [SerializeField] private float springSpeed = 16f;

        private RectTransform _rt;
        private CanvasGroup _cg;
        private Vector3 _targetPos3D;
        private Vector3 _baseScale = Vector3.one;
        private bool _capturedTarget;
        private float _progress = 1f;

        private void Awake()
        {
            _rt = GetComponent<RectTransform>();
            _cg = GetComponent<CanvasGroup>();
            if (_cg == null)
                _cg = gameObject.AddComponent<CanvasGroup>();
            CaptureTarget();
        }

        private void CaptureTarget()
        {
            if (_capturedTarget)
                return;
            if (_rt == null)
                _rt = GetComponent<RectTransform>();
            if (_rt != null)
                _targetPos3D = _rt.anchoredPosition3D;
            _baseScale = transform.localScale;
            if (_baseScale.sqrMagnitude < 1e-10f)
                _baseScale = Vector3.one;
            _capturedTarget = true;
        }

        public void PlayReveal()
        {
            CaptureTarget();
            _progress = 0f;
            ApplyState(0f);
            enabled = true;
        }

        private void OnEnable()
        {
            PlayReveal();
        }

        private void Update()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _progress = Mathf.Lerp(_progress, 1f, 1f - Mathf.Exp(-springSpeed * dt));
            if (_progress > 0.996f)
            {
                _progress = 1f;
                ApplyState(1f);
                enabled = false;
                return;
            }
            ApplyState(_progress);
        }

        private void ApplyState(float t)
        {
            float ease = 1f - Mathf.Pow(1f - t, 3f);
            float s = Mathf.Lerp(startScale, 1f, ease);
            transform.localScale = new Vector3(_baseScale.x * s, _baseScale.y * s, _baseScale.z);

            if (_rt != null && transform.parent != null && transform.parent.GetComponentInParent<Canvas>() != null)
            {
                Vector3 p = _targetPos3D;
                p.z = _targetPos3D.z + Mathf.Lerp(startZOffset, 0f, ease);
                _rt.anchoredPosition3D = p;
            }
            if (_cg != null)
                _cg.alpha = Mathf.Clamp01(ease * 1.15f);
        }
    }
}
