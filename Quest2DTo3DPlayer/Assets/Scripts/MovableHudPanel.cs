using UnityEngine;
using UnityEngine.UI;

namespace Quest2DTo3D
{
    /// <summary>
    /// Clickable/grabbable visionOS drag bar handle attached to a MovableHudPanel.
    /// </summary>
    public class HudDragHandle : MonoBehaviour
    {
        public MovableHudPanel TargetPanel { get; internal set; }

        private Image _barImage;
        private Vector3 _baseScale = Vector3.one;
        private bool _isHovered;
        private bool _isDragging;

        public void Initialize(MovableHudPanel panel, Image barImage)
        {
            TargetPanel = panel;
            _barImage = barImage;
            _baseScale = transform.localScale;
            ApplyVisualState();
        }

        public void SetHovered(bool hovered)
        {
            if (_isHovered == hovered)
                return;
            _isHovered = hovered;
            if (hovered)
                SpatialUiAudio.PlayHover(transform.position);
            ApplyVisualState();
        }

        public void SetDragging(bool dragging)
        {
            if (_isDragging == dragging)
                return;
            _isDragging = dragging;
            SpatialUiAudio.PlayClick(transform.position);
            ApplyVisualState();
        }

        private void ApplyVisualState()
        {
            if (_barImage != null)
            {
                _barImage.color = _isDragging
                    ? VisionOsGlassStyle.GrabBarActiveBg
                    : (_isHovered ? VisionOsGlassStyle.GrabBarHoverBg : VisionOsGlassStyle.GrabBarIdleBg);
            }
            transform.localScale = _baseScale * (_isDragging ? 1.12f : (_isHovered ? 1.06f : 1.0f));
        }
    }

    /// <summary>
    /// Makes any World-Space VR HUD Canvas smoothly movable in 6DoF space via either:
    ///   - Dragging its sleek visionOS bottom Grab Bar pill (VR Trigger, VR Grip, or Mouse Left Drag)
    ///   - Gripping anywhere on the panel (VR Grip or Mouse Right Drag)
    /// Supports orbit around viewer, hand push/pull & thumbstick/scroll distance adjustment, and ergonomic tilt.
    /// </summary>
    public class MovableHudPanel : MonoBehaviour
    {
        [Header("Movable HUD Settings")]
        [SerializeField] private float minDistance = 0.85f;
        [SerializeField] private float maxDistance = 3.20f;
        [SerializeField] private float pitchTiltDegrees = 0f;
        [SerializeField] private float smoothTime = 0.068f;
        [SerializeField] private float distanceAdjustSpeed = 2.0f;
        [SerializeField] private float handDepthSensitivity = 2.2f;
        [SerializeField] private bool enableDistanceAdaptiveScale = true;
        [SerializeField] private float referenceDistance = 1.42f;
        [SerializeField] private bool createBottomGrabBar = true;
        [SerializeField] private float grabBarYOffset = -24f;
        [SerializeField] private Vector2 grabBarSize = new Vector2(196f, 11f);

        public bool IsBeingMoved => _isGrabbed;
        public HudDragHandle GrabHandle => _grabHandle;

        private HudDragHandle _grabHandle;
        private HudCollisionResolver _collisionResolver;
        private bool _isGrabbed;
        private Quaternion _grabAimOffset = Quaternion.identity;
        private Vector3 _currentAim = Vector3.forward;
        private Vector3 _targetAim = Vector3.forward;
        private float _currentDistance = 1.42f;
        private float _targetDistance = 1.42f;
        private float _grabLastHandDepth;

        private bool _isGliding;
        private Vector3 _glideTargetPos;
        private Quaternion _glideTargetRot = Quaternion.identity;
        private float _baseScaleMagnitude;
        private bool _hasCapturedBaseScale;

        private void Awake()
        {
            EnsurePanelBackgroundCollider();
            if (createBottomGrabBar)
                EnsureGrabBarCreated();
            _collisionResolver = GetComponent<HudCollisionResolver>();
            if (_collisionResolver == null)
                _collisionResolver = gameObject.AddComponent<HudCollisionResolver>();
        }

        public void SetBaseScale(float uniformScale)
        {
            _baseScaleMagnitude = Mathf.Max(0.0001f, uniformScale);
            _hasCapturedBaseScale = true;
        }

        public void SmoothGlideTo(Vector3 targetPosition, Quaternion targetRotation)
        {
            _glideTargetPos = targetPosition;
            _glideTargetRot = targetRotation;
            _isGliding = true;
        }

        private void Update()
        {
            if (!_isGliding || _isGrabbed)
                return;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            float t = 1f - Mathf.Exp(-11f * dt);
            transform.position = Vector3.Lerp(transform.position, _glideTargetPos, t);
            transform.rotation = Quaternion.Slerp(transform.rotation, _glideTargetRot, t);

            if (Camera.main != null)
                ApplyDistanceAdaptiveScale(Vector3.Distance(Camera.main.transform.position, transform.position));

            if ((transform.position - _glideTargetPos).sqrMagnitude < 0.00008f &&
                Quaternion.Angle(transform.rotation, _glideTargetRot) < 0.25f)
            {
                transform.position = _glideTargetPos;
                transform.rotation = _glideTargetRot;
                _isGliding = false;
            }
        }

        private void ApplyDistanceAdaptiveScale(float currentDist)
        {
            if (!enableDistanceAdaptiveScale)
                return;
            if (!_hasCapturedBaseScale)
            {
                _baseScaleMagnitude = Mathf.Max(0.0001f, transform.localScale.x);
                _hasCapturedBaseScale = true;
            }

            float ratio = Mathf.Clamp(currentDist / Mathf.Max(0.4f, referenceDistance), 0.72f, 1.85f);
            float compensated = Mathf.Lerp(1f, ratio, 0.52f);
            transform.localScale = Vector3.one * (_baseScaleMagnitude * compensated);
        }

        public bool ResolveCollisions(Transform headTransform, bool isSceneTransition = false)
        {
            if (headTransform == null && Camera.main != null)
                headTransform = Camera.main.transform;
            if (headTransform == null)
                return false;

            if (_collisionResolver == null)
                _collisionResolver = GetComponent<HudCollisionResolver>() ?? gameObject.AddComponent<HudCollisionResolver>();

            return _collisionResolver.ResolveCurrentTransform(
                headTransform,
                minDistance,
                maxDistance,
                pitchTiltDegrees,
                isSceneTransition);
        }

        private void EnsurePanelBackgroundCollider()
        {
            // Ensure a thin BoxCollider on the panel canvas itself so VR Grip / Mouse Right can grab anywhere on the HUD
            var rt = GetComponent<RectTransform>();
            if (rt == null) return;

            var col = GetComponent<BoxCollider>();
            if (col == null)
                col = gameObject.AddComponent<BoxCollider>();

            Vector2 size = rt.sizeDelta;
            col.size = new Vector3(size.x, size.y, 2f);
            // Sit slightly behind buttons/sliders (+Z in canvas space) so interactive controls always receive raycast priority!
            col.center = new Vector3(0f, 0f, 6f);
        }

        public void EnsureGrabBarCreated()
        {
            if (_grabHandle != null)
                return;

            var rt = GetComponent<RectTransform>();
            if (rt == null)
                return;

            Transform existing = transform.Find("HudGrabBar");
            GameObject go;
            Image img;
            if (existing != null)
            {
                go = existing.gameObject;
                img = go.GetComponent<Image>();
                if (img == null) img = go.AddComponent<Image>();
            }
            else
            {
                go = new GameObject("HudGrabBar");
                go.transform.SetParent(transform, false);
                var barRt = go.AddComponent<RectTransform>();
                barRt.anchorMin = new Vector2(0.5f, 0f);
                barRt.anchorMax = new Vector2(0.5f, 0f);
                barRt.pivot = new Vector2(0.5f, 0.5f);
                barRt.anchoredPosition = new Vector2(0f, grabBarYOffset);
                barRt.sizeDelta = grabBarSize;

                img = go.AddComponent<Image>();
                img.color = VisionOsGlassStyle.GrabBarIdleBg;
                Shader glassShader = Shader.Find(VisionOsGlassStyle.ShaderName);
                if (glassShader != null)
                {
                    img.material = VisionOsGlassStyle.GetOrCreateRuntimeMaterial(
                        glassShader, grabBarSize.x, grabBarSize.y, grabBarSize.y * 0.5f, 1.2f, 0.70f, 0.14f, 0.006f, 0.12f);
                }

                var col = go.AddComponent<BoxCollider>();
                // Generous touch/ray hitbox so grabbing the visionOS pill bar feels effortless in VR
                col.size = new Vector3(grabBarSize.x + 100f, grabBarSize.y + 42f, 12f);
                col.center = Vector3.zero;
            }

            _grabHandle = go.GetComponent<HudDragHandle>();
            if (_grabHandle == null) _grabHandle = go.AddComponent<HudDragHandle>();
            _grabHandle.Initialize(this, img);
        }

        public void BeginGrab(Ray pointerRay, Transform headTransform)
        {
            if (headTransform == null)
                return;

            Vector3 headPos = headTransform.position;
            Vector3 toPanel = transform.position - headPos;
            float dist = toPanel.magnitude;
            if (dist < 0.15f)
            {
                toPanel = headTransform.forward * 2.0f;
                dist = 2.0f;
            }

            _currentAim = toPanel / dist;
            _targetAim = _currentAim;
            _currentDistance = Mathf.Clamp(dist, minDistance, maxDistance);
            _targetDistance = _currentDistance;
            _grabAimOffset = Quaternion.FromToRotation(pointerRay.direction.normalized, _currentAim);
            _grabLastHandDepth = Vector3.Dot(pointerRay.origin - headPos, _currentAim);
            _isGliding = false;
            _isGrabbed = true;
            _grabHandle?.SetDragging(true);
        }

        public void UpdateGrab(Ray pointerRay, Transform headTransform, Vector2 thumbstickOrScroll, float dt)
        {
            if (!_isGrabbed || headTransform == null)
                return;

            _targetAim = (_grabAimOffset * pointerRay.direction.normalized).normalized;

            // Clamp extreme vertical pitch so the HUD stays comfortably readable
            float sinPitch = Mathf.Clamp(_targetAim.y, -0.78f, 0.72f);
            Vector3 horiz = new Vector3(_targetAim.x, 0f, _targetAim.z);
            if (horiz.sqrMagnitude > 0.0001f)
            {
                horiz.Normalize();
                float cosPitch = Mathf.Sqrt(Mathf.Max(0.01f, 1f - sinPitch * sinPitch));
                _targetAim = new Vector3(horiz.x * cosPitch, sinPitch, horiz.z * cosPitch).normalized;
            }

            // Natural, comfortably damped hand push/pull depth motion
            float curHandDepth = Vector3.Dot(pointerRay.origin - headTransform.position, _currentAim);
            float handDelta = curHandDepth - _grabLastHandDepth;
            _grabLastHandDepth = curHandDepth;
            if (Mathf.Abs(handDelta) > 0.0006f)
            {
                _targetDistance = Mathf.Clamp(_targetDistance + handDelta * handDepthSensitivity, minDistance, maxDistance);
            }

            if (Mathf.Abs(thumbstickOrScroll.y) > 0.10f)
            {
                _targetDistance = Mathf.Clamp(_targetDistance + thumbstickOrScroll.y * distanceAdjustSpeed * dt, minDistance, maxDistance);
            }

            float factor = 1f - Mathf.Exp(-Mathf.Clamp(dt, 0.001f, 0.1f) / Mathf.Max(0.01f, smoothTime));
            _currentAim = Vector3.Slerp(_currentAim, _targetAim, factor).normalized;
            _currentDistance = Mathf.Lerp(_currentDistance, _targetDistance, factor);

            if (_collisionResolver == null)
                _collisionResolver = GetComponent<HudCollisionResolver>();

            if (_collisionResolver != null && Application.isPlaying)
            {
                bool adjusted = _collisionResolver.ResolvePose(
                    headTransform,
                    ref _currentAim,
                    ref _currentDistance,
                    minDistance,
                    maxDistance,
                    pitchTiltDegrees,
                    isSceneTransition: false);
                if (adjusted)
                {
                    _targetDistance = Mathf.Min(_targetDistance, _currentDistance);
                }
            }
            else
            {
                transform.position = headTransform.position + _currentAim * _currentDistance;

                // Keep HUD strictly upright facing the user horizontally (never angled when lowered)
                Vector3 flatAim = new Vector3(_currentAim.x, 0f, _currentAim.z);
                if (flatAim.sqrMagnitude < 0.0001f)
                    flatAim = Vector3.ProjectOnPlane(headTransform.forward, Vector3.up);
                if (flatAim.sqrMagnitude < 0.0001f)
                    flatAim = Vector3.forward;
                transform.rotation = Quaternion.LookRotation(flatAim.normalized, Vector3.up);
            }

            ApplyDistanceAdaptiveScale(_currentDistance);
        }

        public void EndGrab()
        {
            _isGrabbed = false;
            _grabHandle?.SetDragging(false);
        }
    }
}
