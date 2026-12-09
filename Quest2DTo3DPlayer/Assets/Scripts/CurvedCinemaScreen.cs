using System;
using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Generates a visionOS-style rounded-corner VR cinema screen mesh (default 16:9, Flat by default,
    /// smoothly adjustable to Curved) centered around the viewer, with VR grab-to-move, distance,
    /// slider & 3D corner-grip resize, and recenter support.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class CurvedCinemaScreen : MonoBehaviour
    {
        [SerializeField, Range(2f, 15f)] private float radius = 4.5f;
        [SerializeField, Range(20f, 120f)] private float horizontalArcDegrees = 68f;
        [SerializeField, Range(0f, 1f)] private float curvature = 0.0f; // Defaultly load as flat!
        [SerializeField, Range(0f, 0.25f)] private float cornerRadius = 0.052f;
        [SerializeField] private float aspectRatio = 16f / 9f;
        [SerializeField, Range(8, 64)] private int horizontalSegments = 32;
        [SerializeField, Range(2, 16)] private int verticalSegments = 8;

        [Header("Movable & Resizable Screen Settings")]
        [SerializeField] private bool allowRepositioning = true;
        [SerializeField, Range(1.0f, 4.0f)] private float minDistance = 1.5f;
        [SerializeField, Range(5.0f, 80.0f)] private float maxDistance = 40.0f;
        [SerializeField, Range(0.3f, 0.9f)] private float minScale = 0.50f;
        [SerializeField, Range(1.2f, 10.0f)] private float maxScale = 3.50f;
        [SerializeField] private float distanceAdjustSpeed = 5.0f;
        [SerializeField] private float scaleAdjustSpeed = 0.95f;
        [SerializeField] private float moveSmoothTime = 0.055f;

        public event Action<float> OnScaleChanged;
        public event Action<float, float> OnScreenLayoutCommitted;
        public event Action OnMeshRebuilt;
        /// <summary>Fired when snapping to or unsnapping from a scene Theater Wall: (isSnapped, triggeredManually).</summary>
        public event Action<bool, bool> OnWallSnapChanged;

        public bool AllowRepositioning => allowRepositioning;
        public bool IsBeingMoved => _isGrabbed || _isCornerResizing;
        public bool IsWallSnapped => _isWallSnapped;
        public Vector3 SnappedWallNormal => _snappedWallNormal;
        public float Curvature => _isWallSnapped ? 0f : curvature;
        public float CornerRadius => _isWallSnapped ? 0f : cornerRadius;
        public float AspectRatio => aspectRatio;
        public float BaseRadius => radius;
        public float BaseWidth => _isWallSnapped ? _snappedWidth : radius * (horizontalArcDegrees * Mathf.Deg2Rad);
        public float BaseHeight => _isWallSnapped ? _snappedHeight : BaseWidth / Mathf.Max(0.1f, aspectRatio);
        public bool IsFlat => _isWallSnapped || curvature <= 0.01f;
        public float MinDistance => minDistance;
        public float MaxDistance => maxDistance;
        public float MinScale => minScale;
        public float MaxScale => maxScale;
        public float CurrentDistance => _currentDistance;
        public float CurrentScale => _currentScale;
        public float PhysicalArcWidthMeters => BaseWidth * Mathf.Max(0.25f, _currentScale);

        private static readonly int ScreenAspectId = Shader.PropertyToID("_ScreenAspect");
        private static readonly int CornerRadiusId = Shader.PropertyToID("_CornerRadius");

        private Mesh _runtimeMesh;
        private MeshCollider _meshCollider;
        private MeshRenderer _meshRenderer;
        private ScreenCollisionResolver _collisionResolver;

        // Smooth VR grab state
        private bool _isGrabbed;
        private Quaternion _grabAimOffset = Quaternion.identity;
        private float _grabLastHandDepth;
        private Vector3 _currentAim = Vector3.forward;
        private Vector3 _targetAim = Vector3.forward;
        private float _currentDistance = 4.5f;
        private float _targetDistance = 4.5f;
        private float _currentScale = 1.0f;
        private float _targetScale = 1.0f;
        private bool _hasPoseInitialized;

        // 3D Corner-Grip resize state
        private bool _isCornerResizing;
        private float _cornerGrabInitialRadius;
        private float _cornerGrabInitialScale;

        // Theater Wall snap state
        private bool _isWallSnapped;
        private float _snappedWallMaxWidth = 12.1f;
        private float _snappedWallMaxHeight = 4.29f;
        private float _snappedWidth = 7.63f;
        private float _snappedHeight = 4.29f;
        private Vector3 _snappedWallCenter;
        private Vector3 _snappedWallNormal = Vector3.forward;
        private float _preSnapScale = 1.0f;
        private float _preSnapCurvature = 0.0f;
        private float _preSnapCornerRadius = 0.052f;
        private float _unsnapCooldownUntil;
        private bool _grabStartedWhileSnapped;
        private Vector3 _unsnapGrabStartDir;
        private float _unsnapGrabStartHandDepth;

        // Scene-authored defaults captured once at startup for clean app-start resets
        private Vector3 _defaultPosition;
        private Quaternion _defaultRotation = Quaternion.identity;
        private float _defaultScale = 1.0f;
        private float _defaultCurvature = 0.0f;
        private float _defaultAspectRatio = 16f / 9f;
        private float _defaultCornerRadius = 0.052f;
        private bool _hasCapturedDefaults;

        private void Awake()
        {
            CaptureDefaultsIfNeeded();

            _meshRenderer = GetComponent<MeshRenderer>();
            _meshCollider = GetComponent<MeshCollider>();
            if (_meshCollider == null)
                _meshCollider = gameObject.AddComponent<MeshCollider>();
            RebuildMesh();
            _currentDistance = radius;
            _targetDistance = radius;
            _currentScale = Mathf.Clamp(transform.localScale.x, minScale, maxScale);
            _targetScale = _currentScale;

            if (Camera.main != null)
                EnsurePoseInitialized(Camera.main.transform);

            // Ensure interactive corner grips, dynamic screen light emitter & scene collision resolver exist at runtime
            if (GetComponent<ScreenCornerGrips>() == null)
                gameObject.AddComponent<ScreenCornerGrips>();
            if (GetComponent<CinemaScreenLightEmitter>() == null)
                gameObject.AddComponent<CinemaScreenLightEmitter>();
            _collisionResolver = GetComponent<ScreenCollisionResolver>();
            if (_collisionResolver == null)
                _collisionResolver = gameObject.AddComponent<ScreenCollisionResolver>();
        }

        private void CaptureDefaultsIfNeeded()
        {
            if (_hasCapturedDefaults)
                return;

            _defaultPosition = transform.position;
            _defaultRotation = transform.rotation;
            _defaultScale = Mathf.Clamp(transform.localScale.x, minScale, maxScale);
            _defaultCurvature = Mathf.Clamp01(curvature);
            _defaultAspectRatio = Mathf.Clamp(aspectRatio, 0.5f, 2.75f);
            _defaultCornerRadius = Mathf.Clamp(cornerRadius, 0f, 0.25f);
            _hasCapturedDefaults = true;
        }

        /// <summary>
        /// Resets the screen transform, scale, curvature, corner radius, and aspect ratio back to its
        /// clean scene-authored default state (used on every app start).
        /// </summary>
        public void ResetToDefault(Transform headTransform = null)
        {
            CaptureDefaultsIfNeeded();

            _isGrabbed = false;
            _isCornerResizing = false;
            bool wasSnapped = _isWallSnapped;
            _isWallSnapped = false;
            _grabStartedWhileSnapped = false;

            transform.position = _defaultPosition;
            transform.rotation = _defaultRotation;
            transform.localScale = Vector3.one * _defaultScale;

            curvature = _defaultCurvature;
            aspectRatio = _defaultAspectRatio;
            cornerRadius = _defaultCornerRadius;
            RebuildMesh();

            _hasPoseInitialized = false;
            if (headTransform == null && Camera.main != null)
                headTransform = Camera.main.transform;

            if (headTransform != null)
            {
                EnsurePoseInitialized(headTransform);
            }
            else
            {
                _currentAim = transform.forward.sqrMagnitude > 0.001f ? transform.forward.normalized : Vector3.forward;
                _targetAim = _currentAim;
                _currentDistance = radius;
                _targetDistance = radius;
                _currentScale = _defaultScale;
                _targetScale = _defaultScale;
            }

            OnScaleChanged?.Invoke(_currentScale);
            if (wasSnapped)
                OnWallSnapChanged?.Invoke(false, false);
        }

        private void Start()
        {
            ApplyRoundedShaderProperties();
            if (Camera.main != null)
                EnsurePoseInitialized(Camera.main.transform);
        }

        public Vector3 GetScreenCenterWorld()
        {
            return transform.TransformPoint(new Vector3(0f, 0f, radius));
        }

        /// <summary>
        /// Evaluates the exact local-space position and tangent frame of any screen UV (e.g., corners for resize grips).
        /// </summary>
        public void EvaluateSurfacePointLocal(float u, float v, out Vector3 localPos, out Vector3 localTangentRight, out Vector3 localNormalTowardViewer)
        {
            if (_isWallSnapped)
            {
                localPos = new Vector3((u - 0.5f) * _snappedWidth, (v - 0.5f) * _snappedHeight, radius);
                localTangentRight = Vector3.right;
                localNormalTowardViewer = Vector3.back;
                return;
            }

            float baseArcRad = horizontalArcDegrees * Mathf.Deg2Rad;
            float arcLength = radius * baseArcRad;
            float height = arcLength / Mathf.Max(0.1f, aspectRatio);
            float effectiveArcRad = baseArcRad * Mathf.Clamp01(curvature);
            bool isFlat = effectiveArcRad < 0.001f;

            float py = (v - 0.5f) * height;
            if (isFlat)
            {
                localPos = new Vector3((u - 0.5f) * arcLength, py, radius);
                localTangentRight = Vector3.right;
                localNormalTowardViewer = Vector3.back;
            }
            else
            {
                float curveRadius = arcLength / effectiveArcRad;
                float angle = (u - 0.5f) * effectiveArcRad;
                float sinA = Mathf.Sin(angle);
                float cosA = Mathf.Cos(angle);
                localPos = new Vector3(sinA * curveRadius, py, radius - curveRadius * (1f - cosA));
                localTangentRight = new Vector3(cosA, 0f, -sinA).normalized;
                localNormalTowardViewer = new Vector3(-sinA, 0f, -cosA).normalized;
            }
        }

        public void ApplyRoundedShaderProperties()
        {
            if (_meshRenderer == null)
                _meshRenderer = GetComponent<MeshRenderer>();
            if (_meshRenderer == null)
                return;

            Material mat = _meshRenderer.sharedMaterial;
            if (mat != null)
            {
                if (mat.HasProperty(ScreenAspectId))
                    mat.SetFloat(ScreenAspectId, Mathf.Max(0.25f, AspectRatio));
                if (mat.HasProperty(CornerRadiusId))
                    mat.SetFloat(CornerRadiusId, Mathf.Clamp(CornerRadius, 0f, 0.25f));
            }
        }

        private void EnsurePoseInitialized(Transform headTransform)
        {
            if (_hasPoseInitialized || headTransform == null)
                return;

            Vector3 headPos = headTransform.position;
            Vector3 headToScreen = GetScreenCenterWorld() - headPos;
            float dist = headToScreen.magnitude;
            if (dist < 0.1f)
            {
                headToScreen = headTransform.forward * radius;
                dist = radius;
            }

            _currentAim = headToScreen / dist;
            _targetAim = _currentAim;
            _currentDistance = Mathf.Clamp(dist, minDistance, maxDistance);
            _targetDistance = _currentDistance;
            _currentScale = Mathf.Clamp(transform.localScale.x, minScale, maxScale);
            _targetScale = _currentScale;
            _hasPoseInitialized = true;
        }

        public void SetDistance(float newDistance, Transform headTransform)
        {
            if (_isWallSnapped || headTransform == null)
                return;

            EnsurePoseInitialized(headTransform);
            float clamped = Mathf.Clamp(newDistance, minDistance, maxDistance);
            _targetDistance = clamped;
            _currentDistance = clamped;
            ApplyTransformImmediate(headTransform);
        }

        /// <summary>
        /// Sets the cinema screen scale (from HUD Size Slider or Corner Grips) while keeping the screen center anchored.
        /// </summary>
        public void SetScale(float newScale, Transform headTransform)
        {
            if (_isWallSnapped)
                return;

            float clamped = Mathf.Clamp(newScale, minScale, maxScale);
            if (headTransform != null)
            {
                EnsurePoseInitialized(headTransform);
                _targetScale = clamped;
                _currentScale = clamped;
                ApplyTransformImmediate(headTransform, resolveCollisions: true, allowScaleShrink: true);
            }
            else
            {
                Vector3 prevCenter = GetScreenCenterWorld();
                _targetScale = clamped;
                _currentScale = clamped;
                transform.localScale = Vector3.one * clamped;
                Vector3 newCenter = GetScreenCenterWorld();
                transform.position += (prevCenter - newCenter);
            }

            OnScaleChanged?.Invoke(_currentScale);
        }

        public void SetCornerRadius(float newCornerRadius)
        {
            cornerRadius = Mathf.Clamp(newCornerRadius, 0f, 0.25f);
            ApplyRoundedShaderProperties();
            OnMeshRebuilt?.Invoke();
        }

        /// <summary>
        /// Smoothly adjusts distance (thumbstick Y) and scale (thumbstick X) without requiring a grab.
        /// </summary>
        public void AdjustDistanceAndScale(Transform headTransform, Vector2 thumbstick, float dt)
        {
            if (_isWallSnapped || !allowRepositioning || headTransform == null)
                return;

            EnsurePoseInitialized(headTransform);

            bool changed = false;
            bool scaleChanged = false;
            if (Mathf.Abs(thumbstick.y) > 0.14f)
            {
                float distFactor = Mathf.Lerp(1.0f, 3.5f, Mathf.InverseLerp(radius, maxDistance, _currentDistance));
                _targetDistance = Mathf.Clamp(_targetDistance + thumbstick.y * distanceAdjustSpeed * distFactor * dt, minDistance, maxDistance);
                changed = true;
            }

            if (Mathf.Abs(thumbstick.x) > 0.16f)
            {
                float scaleFactor = Mathf.Max(0.75f, _currentScale);
                _targetScale = Mathf.Clamp(_targetScale + thumbstick.x * scaleAdjustSpeed * scaleFactor * dt, minScale, maxScale);
                changed = true;
                scaleChanged = true;
            }

            if (changed)
            {
                ApplySmoothedTransform(headTransform, dt);
                if (scaleChanged)
                    OnScaleChanged?.Invoke(_currentScale);
            }
        }

        // ==================== Interactive 3D Corner-Grip Resizing ====================

        public void BeginCornerResize(Ray pointerRay, Transform headTransform)
        {
            if (_isWallSnapped)
                return;

            if (headTransform != null)
                EnsurePoseInitialized(headTransform);

            Vector3 center = GetScreenCenterWorld();
            var screenPlane = new Plane(-transform.forward, center);
            if (!screenPlane.Raycast(pointerRay, out float enter) || enter <= 0.05f)
                return;

            Vector3 hitPoint = pointerRay.GetPoint(enter);
            _cornerGrabInitialRadius = Mathf.Max(0.15f, Vector3.Distance(hitPoint, center));
            _cornerGrabInitialScale = _currentScale;
            _isCornerResizing = true;
        }

        public void UpdateCornerResize(Ray pointerRay, Transform headTransform, float dt)
        {
            if (!_isCornerResizing)
                return;

            Vector3 center = GetScreenCenterWorld();
            var screenPlane = new Plane(-transform.forward, center);
            if (!screenPlane.Raycast(pointerRay, out float enter) || enter <= 0.05f)
                return;

            Vector3 hitPoint = pointerRay.GetPoint(enter);
            float curRadius = Mathf.Max(0.08f, Vector3.Distance(hitPoint, center));
            float ratio = curRadius / Mathf.Max(0.15f, _cornerGrabInitialRadius);
            float desiredScale = Mathf.Clamp(_cornerGrabInitialScale * ratio, minScale, maxScale);

            _targetScale = desiredScale;
            float factor = 1f - Mathf.Exp(-Mathf.Clamp(dt, 0.001f, 0.1f) / 0.035f);
            _currentScale = Mathf.Lerp(_currentScale, _targetScale, factor);

            if (headTransform != null && _hasPoseInitialized)
                ApplyTransformImmediate(headTransform, resolveCollisions: true, allowScaleShrink: true);
            else
            {
                Vector3 prevCenter = GetScreenCenterWorld();
                transform.localScale = Vector3.one * _currentScale;
                transform.position += (prevCenter - GetScreenCenterWorld());
            }

            OnScaleChanged?.Invoke(_currentScale);
        }

        public void EndCornerResize()
        {
            if (_isCornerResizing)
            {
                _isCornerResizing = false;
                OnScreenLayoutCommitted?.Invoke(_currentDistance, _currentScale);
            }
        }

        // ==================== Whole-Screen Grab & Move ====================

        public void BeginGrab(Ray controllerRay, Transform headTransform)
        {
            if (!allowRepositioning || headTransform == null)
                return;

            if (_isWallSnapped)
            {
                _grabStartedWhileSnapped = true;
                _unsnapGrabStartDir = controllerRay.direction.normalized;
                _unsnapGrabStartHandDepth = Vector3.Dot(controllerRay.origin - headTransform.position, -_snappedWallNormal);
                _isGrabbed = true;
                return;
            }

            _grabStartedWhileSnapped = false;
            Vector3 headPos = headTransform.position;
            Vector3 headToScreen = GetScreenCenterWorld() - headPos;
            float dist = headToScreen.magnitude;
            if (dist < 0.1f)
            {
                headToScreen = headTransform.forward * radius;
                dist = radius;
            }

            _currentAim = headToScreen / dist;
            _targetAim = _currentAim;
            _currentDistance = Mathf.Clamp(dist, minDistance, maxDistance);
            _targetDistance = _currentDistance;
            _currentScale = Mathf.Clamp(transform.localScale.x, minScale, maxScale);
            _targetScale = _currentScale;
            _grabAimOffset = Quaternion.FromToRotation(controllerRay.direction.normalized, _currentAim);
            _grabLastHandDepth = Vector3.Dot(controllerRay.origin - headPos, _currentAim);
            _hasPoseInitialized = true;
            _isGrabbed = true;
        }

        public void UpdateGrab(Ray controllerRay, Transform headTransform, Vector2 thumbstick, float dt)
        {
            if (!_isGrabbed || !allowRepositioning || headTransform == null)
                return;

            if (_isWallSnapped && _grabStartedWhileSnapped)
            {
                Vector3 rayDir = controllerRay.direction.normalized;
                float angleMoved = Vector3.Angle(_unsnapGrabStartDir, rayDir);
                float curHandDepth = Vector3.Dot(controllerRay.origin - headTransform.position, -_snappedWallNormal);
                float pullDelta = curHandDepth - _unsnapGrabStartHandDepth;

                // Unsnap cleanly when user pulls the move bar away from the theater wall or drags off-center
                if (angleMoved >= 7.5f || pullDelta <= -0.045f || thumbstick.y <= -0.20f)
                {
                    UnsnapFromWall(headTransform, keepGrabbing: true, pointerRay: controllerRay);
                }
                return;
            }

            _targetAim = (_grabAimOffset * controllerRay.direction.normalized).normalized;

            float curHandDepthNormal = Vector3.Dot(controllerRay.origin - headTransform.position, _currentAim);
            float handDelta = curHandDepthNormal - _grabLastHandDepth;
            _grabLastHandDepth = curHandDepthNormal;
            if (Mathf.Abs(handDelta) > 0.0005f)
            {
                float pushGain = Mathf.Lerp(4.5f, 18.0f, Mathf.InverseLerp(minDistance, maxDistance, _currentDistance));
                _targetDistance = Mathf.Clamp(_targetDistance + handDelta * pushGain, minDistance, maxDistance);
            }

            if (Mathf.Abs(thumbstick.y) > 0.12f)
            {
                float distFactor = Mathf.Lerp(1.0f, 3.5f, Mathf.InverseLerp(radius, maxDistance, _currentDistance));
                _targetDistance = Mathf.Clamp(_targetDistance + thumbstick.y * distanceAdjustSpeed * distFactor * dt, minDistance, maxDistance);
            }

            bool scaleChanged = false;
            if (Mathf.Abs(thumbstick.x) > 0.12f)
            {
                float scaleFactor = Mathf.Max(0.75f, _currentScale);
                _targetScale = Mathf.Clamp(_targetScale + thumbstick.x * scaleAdjustSpeed * scaleFactor * dt, minScale, maxScale);
                scaleChanged = true;
            }

            ApplySmoothedTransform(headTransform, dt);
            if (scaleChanged)
                OnScaleChanged?.Invoke(_currentScale);

            if (Time.unscaledTime >= _unsnapCooldownUntil)
                TryCheckManualSnapToWall(headTransform, controllerRay);
        }

        public void EndGrab()
        {
            if (_isGrabbed)
            {
                _isGrabbed = false;
                _grabStartedWhileSnapped = false;
                if (!_isWallSnapped)
                    OnScreenLayoutCommitted?.Invoke(_currentDistance, _currentScale);
            }
        }

        // ==================== Theater Wall Snapping ====================

        /// <summary>
        /// Snaps the screen flush to the active scene's Theater Wall (CinemaLounge Cutout_BackWall
        /// or BeachEnvironment Screen wall), filling the full wall, flattening curvature to 0,
        /// removing rounded corner edges, and locking resize controls while keeping the Move Bar active.
        /// </summary>
        public bool SnapToActiveTheaterWall(Transform headTransform = null, bool triggeredManually = false)
        {
            if (!TheaterWallTarget.TryFindActiveTheaterWall(out TheaterWallInfo wall))
                return false;

            if (headTransform == null && Camera.main != null)
                headTransform = Camera.main.transform;

            if (!_isWallSnapped)
            {
                _preSnapScale = Mathf.Clamp(_currentScale, minScale, maxScale);
                _preSnapCurvature = Mathf.Clamp01(curvature);
                _preSnapCornerRadius = Mathf.Clamp(cornerRadius, 0f, 0.25f);
            }

            _isWallSnapped = true;
            _snappedWallMaxWidth = wall.Width;
            _snappedWallMaxHeight = wall.Height;
            ComputeFittedWallDimensions();
            _snappedWallCenter = wall.SurfaceCenter;
            _snappedWallNormal = wall.FacingNormal.sqrMagnitude > 0.001f ? wall.FacingNormal.normalized : Vector3.forward;

            _isGrabbed = false;
            _isCornerResizing = false;
            _grabStartedWhileSnapped = false;

            // Place flat screen flush against the theater wall matching its exact pitch/yaw/roll angle
            Vector3 wallUp = wall.WallUp.sqrMagnitude > 0.001f ? wall.WallUp.normalized : Vector3.up;
            transform.localScale = Vector3.one;
            transform.rotation = Quaternion.LookRotation(-_snappedWallNormal, wallUp);
            transform.position = _snappedWallCenter + _snappedWallNormal * radius;

            _currentScale = 1.0f;
            _targetScale = 1.0f;

            if (headTransform != null)
            {
                Vector3 toCenter = _snappedWallCenter - headTransform.position;
                float dist = toCenter.magnitude;
                if (dist > 0.1f)
                {
                    _currentAim = toCenter / dist;
                    _targetAim = _currentAim;
                    _currentDistance = dist;
                    _targetDistance = dist;
                    _hasPoseInitialized = true;
                }
            }

            RebuildMesh();
            OnScaleChanged?.Invoke(_currentScale);
            OnWallSnapChanged?.Invoke(true, triggeredManually);
            Debug.Log($"[CurvedCinemaScreen] Snapped to Theater Wall '{wall.SceneWallName}' (fitted {_snappedWidth:F2}m x {_snappedHeight:F2}m inside {wall.Width:F2}m x {wall.Height:F2}m, aspect {aspectRatio:F2}).");
            return true;
        }

        /// <summary>
        /// Fits the screen as large as possible inside the snapped Theater Wall area
        /// while strictly preserving the current video aspect ratio (never stretching).
        /// </summary>
        private void ComputeFittedWallDimensions()
        {
            float safeAspect = Mathf.Max(0.25f, aspectRatio);
            float wallW = Mathf.Max(0.5f, _snappedWallMaxWidth);
            float wallH = Mathf.Max(0.5f, _snappedWallMaxHeight);
            float wallAspect = wallW / wallH;

            if (safeAspect >= wallAspect)
            {
                _snappedWidth = wallW;
                _snappedHeight = wallW / safeAspect;
            }
            else
            {
                _snappedHeight = wallH;
                _snappedWidth = wallH * safeAspect;
            }
        }

        /// <summary>
        /// Releases the screen from the Theater Wall, restoring saved curvature, rounded corner radius,
        /// normal aspect ratio, scale, and corner resize grips.
        /// </summary>
        public void UnsnapFromWall(
            Transform headTransform = null,
            bool keepGrabbing = false,
            Ray? pointerRay = null,
            Vector3? targetForwardDirection = null)
        {
            if (!_isWallSnapped)
                return;

            if (headTransform == null && Camera.main != null)
                headTransform = Camera.main.transform;

            float distToWall = headTransform != null
                ? Vector3.Distance(headTransform.position, _snappedWallCenter)
                : radius;

            _isWallSnapped = false;
            _grabStartedWhileSnapped = false;
            _unsnapCooldownUntil = Time.unscaledTime + 1.15f;

            curvature = _preSnapCurvature;
            cornerRadius = _preSnapCornerRadius;
            _currentScale = Mathf.Clamp(_preSnapScale, minScale, maxScale);
            _targetScale = _currentScale;

            RebuildMesh();

            if (keepGrabbing && headTransform != null && pointerRay.HasValue)
            {
                Ray ray = pointerRay.Value;
                Vector3 aimDir = ray.direction.sqrMagnitude > 0.001f ? ray.direction.normalized : -_snappedWallNormal;
                float pullOutDist = Mathf.Clamp(Mathf.Min(distToWall - 1.35f, 5.2f), minDistance, maxDistance);

                _currentAim = aimDir;
                _targetAim = aimDir;
                _currentDistance = pullOutDist;
                _targetDistance = pullOutDist;
                _hasPoseInitialized = true;
                _grabAimOffset = Quaternion.identity;
                _grabLastHandDepth = Vector3.Dot(ray.origin - headTransform.position, _currentAim);
                _isGrabbed = true;

                ApplyTransformImmediate(headTransform, resolveCollisions: true, allowScaleShrink: true);
            }
            else if (headTransform != null)
            {
                _isGrabbed = false;
                Vector3 fwd = targetForwardDirection.HasValue && targetForwardDirection.Value.sqrMagnitude > 0.001f
                    ? targetForwardDirection.Value.normalized
                    : (headTransform.forward.sqrMagnitude > 0.001f ? headTransform.forward.normalized : Vector3.forward);

                _currentAim = fwd;
                _targetAim = fwd;
                _currentDistance = radius;
                _targetDistance = radius;
                _hasPoseInitialized = true;

                ApplyTransformImmediate(headTransform, resolveCollisions: true, allowScaleShrink: true);
            }
            else
            {
                _isGrabbed = false;
            }

            OnScaleChanged?.Invoke(_currentScale);
            OnWallSnapChanged?.Invoke(false, keepGrabbing);
        }

        private bool TryCheckManualSnapToWall(Transform headTransform, Ray controllerRay)
        {
            if (_isWallSnapped || headTransform == null)
                return false;

            if (!TheaterWallTarget.TryFindActiveTheaterWall(out TheaterWallInfo wall))
                return false;

            Vector3 wallRight = wall.WallRight.sqrMagnitude > 0.001f ? wall.WallRight.normalized : Vector3.right;
            Vector3 wallUp = wall.WallUp.sqrMagnitude > 0.001f ? wall.WallUp.normalized : Vector3.up;

            Vector3 screenCenter = GetScreenCenterWorld();
            Vector3 toScreen = screenCenter - wall.SurfaceCenter;
            float normalDist = Vector3.Dot(toScreen, wall.FacingNormal);
            Vector3 planar = toScreen - wall.FacingNormal * normalDist;

            bool withinWallFootprint =
                Mathf.Abs(Vector3.Dot(planar, wallRight)) <= wall.Width * 0.5f + wall.EdgeMargin &&
                Mathf.Abs(Vector3.Dot(planar, wallUp)) <= wall.Height * 0.5f + wall.EdgeMargin;

            // Check if user pushed screen close to the theater wall OR aimed directly at the theater wall while pushing toward it
            bool closeToWall = withinWallFootprint && normalDist >= -1.2f && normalDist <= wall.SnapTriggerDistance;

            bool pushingIntoWall = false;
            if (!closeToWall && Vector3.Dot(_currentAim, -wall.FacingNormal) > 0.35f)
            {
                Plane wallPlane = new Plane(wall.FacingNormal, wall.SurfaceCenter);
                if (wallPlane.Raycast(new Ray(headTransform.position, _currentAim), out float planeEnter) && planeEnter > 0.5f)
                {
                    Vector3 projectedHit = headTransform.position + _currentAim * planeEnter;
                    Vector3 hitOffset = projectedHit - wall.SurfaceCenter;
                    if (Mathf.Abs(Vector3.Dot(hitOffset, wallRight)) <= wall.Width * 0.5f + wall.EdgeMargin * 0.6f &&
                        Mathf.Abs(Vector3.Dot(hitOffset, wallUp)) <= wall.Height * 0.5f + wall.EdgeMargin * 0.6f &&
                        _targetDistance >= planeEnter - wall.SnapTriggerDistance * 0.85f)
                    {
                        pushingIntoWall = true;
                    }
                }
            }

            if (closeToWall || pushingIntoWall)
            {
                return SnapToActiveTheaterWall(headTransform, triggeredManually: true);
            }

            return false;
        }

        public void RecenterInFrontOfHead(Transform headTransform)
        {
            if (headTransform == null)
                return;

            bool wasSnapped = _isWallSnapped;
            if (_isWallSnapped)
            {
                _isWallSnapped = false;
                _grabStartedWhileSnapped = false;
                curvature = _preSnapCurvature;
                cornerRadius = _preSnapCornerRadius;
                RebuildMesh();
            }

            Vector3 fwd = headTransform.forward;
            if (fwd.sqrMagnitude < 0.001f)
                fwd = Vector3.forward;

            _targetAim = fwd.normalized;
            _currentAim = _targetAim;
            _targetDistance = radius;
            _currentDistance = radius;
            _targetScale = 1.0f;
            _currentScale = 1.0f;
            _hasPoseInitialized = true;

            ApplyTransformImmediate(headTransform);
            OnScaleChanged?.Invoke(_currentScale);
            if (wasSnapped)
                OnWallSnapChanged?.Invoke(false, false);
        }

        private void ApplySmoothedTransform(Transform headTransform, float dt)
        {
            if (!_hasPoseInitialized)
                return;

            float factor = 1f - Mathf.Exp(-Mathf.Clamp(dt, 0.001f, 0.1f) / Mathf.Max(0.01f, moveSmoothTime));
            _currentAim = Vector3.Slerp(_currentAim, _targetAim, factor).normalized;
            _currentDistance = Mathf.Lerp(_currentDistance, _targetDistance, factor);
            _currentScale = Mathf.Lerp(_currentScale, _targetScale, factor);

            ApplyTransformImmediate(headTransform);
        }

        /// <summary>
        /// Checks and resolves any screen clipping against the newly loaded scene's colliders
        /// (called during scene transitions while faded to black).
        /// </summary>
        public bool ResolveSceneCollisionAfterTransition(Transform headTransform = null)
        {
            if (headTransform == null && Camera.main != null)
                headTransform = Camera.main.transform;
            if (headTransform == null)
                return false;

            // If snapped to a theater wall when switching environments, re-snap to the new scene's theater wall!
            if (_isWallSnapped)
            {
                Physics.SyncTransforms();
                if (SnapToActiveTheaterWall(headTransform, triggeredManually: false))
                    return true;
                UnsnapFromWall(headTransform, keepGrabbing: false);
            }

            EnsurePoseInitialized(headTransform);
            if (_collisionResolver == null)
                _collisionResolver = GetComponent<ScreenCollisionResolver>();
            if (_collisionResolver == null)
                return false;

            float prevScale = _currentScale;
            bool adjusted = _collisionResolver.ResolvePose(
                headTransform,
                ref _currentAim,
                ref _currentDistance,
                ref _currentScale,
                allowScaleShrink: true,
                isSceneTransition: true);

            if (adjusted)
            {
                _targetAim = _currentAim;
                _targetDistance = _currentDistance;
                _targetScale = _currentScale;
                ApplyTransformImmediate(headTransform, resolveCollisions: false);

                if (Mathf.Abs(_currentScale - prevScale) > 0.002f)
                    OnScaleChanged?.Invoke(_currentScale);
                OnScreenLayoutCommitted?.Invoke(_currentDistance, _currentScale);
                Debug.Log($"[CurvedCinemaScreen] Auto-adjusted screen after scene switch to avoid clipping (dist={_currentDistance:F2}m, scale={_currentScale:F2}x).");
            }

            return adjusted;
        }

        private void ApplyTransformImmediate(
            Transform headTransform,
            bool resolveCollisions = true,
            bool allowScaleShrink = true,
            bool isSceneTransition = false)
        {
            if (resolveCollisions && Application.isPlaying && _collisionResolver != null && headTransform != null)
            {
                float prevScale = _currentScale;
                bool adjusted = _collisionResolver.ResolvePose(
                    headTransform,
                    ref _currentAim,
                    ref _currentDistance,
                    ref _currentScale,
                    allowScaleShrink: allowScaleShrink,
                    isSceneTransition: isSceneTransition);

                if (adjusted)
                {
                    _targetDistance = Mathf.Min(_targetDistance, _currentDistance);
                    if (allowScaleShrink && _currentScale < prevScale - 0.002f)
                    {
                        _targetScale = Mathf.Min(_targetScale, _currentScale);
                        OnScaleChanged?.Invoke(_currentScale);
                    }
                }
            }

            Vector3 upRef = Mathf.Abs(Vector3.Dot(_currentAim, Vector3.up)) > 0.92f
                ? headTransform.up
                : Vector3.up;

            transform.localScale = Vector3.one * _currentScale;
            transform.rotation = Quaternion.LookRotation(_currentAim, upRef);
            transform.position = headTransform.position + _currentAim * (_currentDistance - radius * _currentScale);
        }

        private void OnDestroy()
        {
            if (_runtimeMesh != null)
            {
                Destroy(_runtimeMesh);
                _runtimeMesh = null;
            }
        }

        public void SetAspectRatio(float newAspect)
        {
            float clamped = Mathf.Clamp(newAspect, 0.5f, 2.75f);
            if (Mathf.Abs(clamped - aspectRatio) < 0.01f)
                return;
            aspectRatio = clamped;
            if (_isWallSnapped)
                ComputeFittedWallDimensions();
            RebuildMesh();
        }

        public void SetCurvature(float newCurvature)
        {
            if (_isWallSnapped)
                return;

            float clamped = Mathf.Clamp01(newCurvature);
            if (Mathf.Abs(clamped - curvature) < 0.002f)
                return;
            curvature = clamped;
            RebuildMesh();
        }

        public void ToggleFlatCurved()
        {
            if (_isWallSnapped)
                return;

            SetCurvature(IsFlat ? 1.0f : 0.0f);
        }

        public void RebuildMesh()
        {
            int cols = horizontalSegments + 1;
            int rows = verticalSegments + 1;
            int vertexCount = cols * rows;
            int triIndexCount = horizontalSegments * verticalSegments * 6;

            bool reuseMesh = _runtimeMesh != null && _runtimeMesh.vertexCount == vertexCount;
            Mesh mesh = reuseMesh ? _runtimeMesh : new Mesh { name = "CurvedCinemaScreenMesh" };
            if (!reuseMesh && _runtimeMesh != null)
            {
                if (Application.isPlaying) Destroy(_runtimeMesh);
                else DestroyImmediate(_runtimeMesh);
            }
            _runtimeMesh = mesh;

            float baseArcRad = horizontalArcDegrees * Mathf.Deg2Rad;
            float arcLength = _isWallSnapped ? _snappedWidth : (radius * baseArcRad);
            float height = _isWallSnapped ? _snappedHeight : (arcLength / Mathf.Max(0.1f, aspectRatio));
            float effectiveArcRad = _isWallSnapped ? 0f : (baseArcRad * Mathf.Clamp01(curvature));
            bool isFlat = _isWallSnapped || effectiveArcRad < 0.001f;
            float curveRadius = isFlat ? 0f : (arcLength / effectiveArcRad);

            var vertices = new Vector3[vertexCount];
            var uvs = new Vector2[vertexCount];
            var triangles = reuseMesh ? null : new int[triIndexCount];

            for (int y = 0; y < rows; y++)
            {
                float v = (float)y / verticalSegments;
                float py = (v - 0.5f) * height;

                for (int x = 0; x < cols; x++)
                {
                    float u = (float)x / horizontalSegments;
                    float px;
                    float pz;

                    if (isFlat)
                    {
                        px = (u - 0.5f) * arcLength;
                        pz = radius;
                    }
                    else
                    {
                        float angle = (u - 0.5f) * effectiveArcRad;
                        px = Mathf.Sin(angle) * curveRadius;
                        pz = radius - curveRadius * (1f - Mathf.Cos(angle));
                    }

                    int idx = y * cols + x;
                    vertices[idx] = new Vector3(px, py, pz);
                    uvs[idx] = new Vector2(u, v);
                }
            }

            if (!reuseMesh)
            {
                int tri = 0;
                for (int y = 0; y < verticalSegments; y++)
                {
                    for (int x = 0; x < horizontalSegments; x++)
                    {
                        int bl = y * cols + x;
                        int br = bl + 1;
                        int tl = bl + cols;
                        int tr = tl + 1;

                        triangles[tri++] = bl;
                        triangles[tri++] = tl;
                        triangles[tri++] = br;

                        triangles[tri++] = br;
                        triangles[tri++] = tl;
                        triangles[tri++] = tr;
                    }
                }
            }

            mesh.vertices = vertices;
            mesh.uv = uvs;
            if (!reuseMesh)
                mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            GetComponent<MeshFilter>().sharedMesh = mesh;

            if (_meshCollider == null)
                _meshCollider = GetComponent<MeshCollider>();
            if (_meshCollider != null)
            {
                _meshCollider.sharedMesh = null;
                _meshCollider.sharedMesh = mesh;
            }

            ApplyRoundedShaderProperties();
            OnMeshRebuilt?.Invoke();
        }
    }
}
