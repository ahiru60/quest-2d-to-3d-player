using System;
using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Automatically turns the Lounge Chair 180 degrees and adjusts its position to match
    /// the user's current head position when the user turns ~180 degrees and stays briefly,
    /// and also supports explicit 180-degree toggling from the Cinema HUD Theater Wall button.
    /// </summary>
    public class LoungeChairController : MonoBehaviour
    {
        [Header("Auto-Turn Detection")]
        [SerializeField, Range(110f, 165f)] private float turnTriggerAngleDegrees = 132f;
        [SerializeField, Range(0.3f, 3.0f)] private float turnDwellSeconds = 1.15f;
        [SerializeField, Range(0.5f, 4.0f)] private float postTurnCooldownSeconds = 1.4f;

        [Header("Smooth Chair Motion")]
        [SerializeField, Range(0.15f, 1.2f)] private float turnDurationSeconds = 0.48f;
        [SerializeField] private float maxFollowOffsetMeters = 1.8f;

        public event Action<bool, Vector3> OnChairTurned;

        public bool IsFacingTheaterWall => _facingTheaterWall;
        public float TargetYawDegrees => _facingTheaterWall ? NormalizeAngle(_initialChairYaw + 180f) : _initialChairYaw;
        public Vector3 TargetForwardXZ => Quaternion.Euler(0f, TargetYawDegrees, 0f) * Vector3.forward;

        private Transform _headTransform;
        private bool _initialized;
        private float _initialChairYaw;
        private float _baseChairY;
        private Vector3 _initialChairPos;
        private Vector3 _localOffsetFromHeadXZ;

        private bool _facingTheaterWall;
        private bool _autoTurnArmed = true;
        private float _turnDwellTimer;
        private float _cooldownRemaining;

        // Smooth interpolation state
        private bool _isAnimating;
        private float _animElapsed;
        private Vector3 _animStartPos;
        private Vector3 _animTargetPos;
        private Quaternion _animStartRot;
        private Quaternion _animTargetRot;

        public static LoungeChairController EnsureOnLoungeChair()
        {
            var existing = FindAnyObjectByType<LoungeChairController>();
            if (existing != null)
                return existing;

            GameObject chairGo = GameObject.Find("Lounge Chair");
            if (chairGo == null)
                return null;

            return chairGo.AddComponent<LoungeChairController>();
        }

        private void Awake()
        {
            TryInitialize();
        }

        private void Start()
        {
            TryInitialize();
        }

        private void TryInitialize()
        {
            if (_initialized)
                return;

            if (_headTransform == null && Camera.main != null)
                _headTransform = Camera.main.transform;

            _initialChairPos = transform.position;
            _baseChairY = _initialChairPos.y;
            _initialChairYaw = transform.eulerAngles.y;

            if (_headTransform != null)
            {
                Vector3 worldOffsetXZ = new Vector3(
                    _initialChairPos.x - _headTransform.position.x,
                    0f,
                    _initialChairPos.z - _headTransform.position.z);

                // Clamp in case head pose hasn't settled yet at startup
                if (worldOffsetXZ.magnitude > 0.75f)
                    worldOffsetXZ = Vector3.ClampMagnitude(worldOffsetXZ, 0.25f);

                _localOffsetFromHeadXZ = Quaternion.Inverse(Quaternion.Euler(0f, _initialChairYaw, 0f)) * worldOffsetXZ;
                _initialized = true;
            }
        }

        private void Update()
        {
            if (!_initialized)
            {
                TryInitialize();
                if (!_initialized)
                    return;
            }

            if (_headTransform == null && Camera.main != null)
                _headTransform = Camera.main.transform;
            if (_headTransform == null)
                return;

            float dt = Time.unscaledDeltaTime;

            if (_isAnimating)
            {
                _animElapsed += dt;
                float rawT = turnDurationSeconds > 0.01f ? Mathf.Clamp01(_animElapsed / turnDurationSeconds) : 1f;
                float smoothT = rawT * rawT * (3f - 2f * rawT);

                transform.position = Vector3.Lerp(_animStartPos, _animTargetPos, smoothT);
                transform.rotation = Quaternion.Slerp(_animStartRot, _animTargetRot, smoothT);

                if (rawT >= 1f)
                {
                    transform.position = _animTargetPos;
                    transform.rotation = _animTargetRot;
                    _isAnimating = false;
                }
            }

            if (_cooldownRemaining > 0f)
            {
                _cooldownRemaining = Mathf.Max(0f, _cooldownRemaining - dt);
                _turnDwellTimer = 0f;
                return;
            }

            Vector3 headFwdXZ = Vector3.ProjectOnPlane(_headTransform.forward, Vector3.up);
            if (headFwdXZ.sqrMagnitude < 0.001f)
                return;
            headFwdXZ.Normalize();

            Vector3 chairFwdXZ = TargetForwardXZ;
            float angleToChair = Vector3.Angle(headFwdXZ, chairFwdXZ);

            // If chair was turned via UI button while user was still facing the old direction,
            // wait until the user turns toward the chair's new facing direction before re-arming auto-turn.
            if (!_autoTurnArmed)
            {
                if (angleToChair <= 85f)
                    _autoTurnArmed = true;
                _turnDwellTimer = 0f;
                return;
            }

            if (angleToChair >= turnTriggerAngleDegrees)
            {
                _turnDwellTimer += dt;
                if (_turnDwellTimer >= turnDwellSeconds)
                {
                    _turnDwellTimer = 0f;
                    SetFacingTheaterWall(!_facingTheaterWall, immediate: false, triggeredByButton: false);
                }
            }
            else
            {
                _turnDwellTimer = Mathf.Max(0f, _turnDwellTimer - dt * 2.5f);
            }
        }

        /// <summary>
        /// Rotates the lounge chair to face either the theater wall (180 deg) or the front view (0 deg)
        /// and adjusts its horizontal position cleanly around the user's current head position.
        /// </summary>
        public void SetFacingTheaterWall(bool faceTheaterWall, bool immediate = false, bool triggeredByButton = true)
        {
            TryInitialize();

            _facingTheaterWall = faceTheaterWall;
            _turnDwellTimer = 0f;
            _cooldownRemaining = postTurnCooldownSeconds;

            float targetYaw = TargetYawDegrees;
            Quaternion targetRot = Quaternion.Euler(0f, targetYaw, 0f);
            Vector3 targetPos = ComputeAdjustedChairPosition(targetRot);

            if (triggeredByButton && _headTransform != null)
            {
                Vector3 headFwdXZ = Vector3.ProjectOnPlane(_headTransform.forward, Vector3.up);
                if (headFwdXZ.sqrMagnitude > 0.001f)
                {
                    float angleToNewChair = Vector3.Angle(headFwdXZ.normalized, targetRot * Vector3.forward);
                    // Prevent auto-turn from immediately flipping back if the user hasn't physically turned yet
                    _autoTurnArmed = angleToNewChair <= 95f;
                }
            }

            if (immediate || !Application.isPlaying)
            {
                _isAnimating = false;
                transform.position = targetPos;
                transform.rotation = targetRot;
            }
            else
            {
                _animStartPos = transform.position;
                _animStartRot = transform.rotation;
                _animTargetPos = targetPos;
                _animTargetRot = targetRot;
                _animElapsed = 0f;
                _isAnimating = true;
            }

            OnChairTurned?.Invoke(_facingTheaterWall, targetRot * Vector3.forward);
        }

        public void ToggleFacing180(bool triggeredByButton = true)
        {
            SetFacingTheaterWall(!_facingTheaterWall, immediate: false, triggeredByButton: triggeredByButton);
        }

        private Vector3 ComputeAdjustedChairPosition(Quaternion targetChairRot)
        {
            if (_headTransform == null)
                return new Vector3(_initialChairPos.x, _baseChairY, _initialChairPos.z);

            // Anchor horizontally around the user's current head position, clamped safely within lounge bounds
            Vector3 headOffsetFromInitial = new Vector3(
                _headTransform.position.x - _initialChairPos.x,
                0f,
                _headTransform.position.z - _initialChairPos.z);

            if (headOffsetFromInitial.magnitude > maxFollowOffsetMeters)
                headOffsetFromInitial = Vector3.ClampMagnitude(headOffsetFromInitial, maxFollowOffsetMeters);

            Vector3 anchorXZ = new Vector3(_initialChairPos.x, 0f, _initialChairPos.z) + headOffsetFromInitial;
            Vector3 rotatedSeatOffset = targetChairRot * _localOffsetFromHeadXZ;

            return new Vector3(
                anchorXZ.x + rotatedSeatOffset.x,
                _baseChairY,
                anchorXZ.z + rotatedSeatOffset.z);
        }

        private static float NormalizeAngle(float deg)
        {
            deg %= 360f;
            if (deg < 0f) deg += 360f;
            return deg;
        }
    }
}
