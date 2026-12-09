using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Prevents world-space VR HUD panels (CinemaHUD_Canvas, Spatial Shell, Browser HUD)
    /// from clipping into scene geometry (walls, floor, ceiling, railings, props, or the cinema screen)
    /// during live dragging, recentering, 180-degree turns, and scene transitions.
    /// </summary>
    public class HudCollisionResolver : MonoBehaviour
    {
        [Header("HUD Collision Clearance")]
        [SerializeField] private bool enableCollision = true;
        [SerializeField, Range(0.03f, 0.30f)] private float clearanceMargin = 0.085f;
        [SerializeField, Range(6, 16)] private int distanceSearchSteps = 10;

        private RectTransform _rootRt;
        private readonly Collider[] _overlapBuffer = new Collider[24];
        private readonly RaycastHit[] _rayBuffer = new RaycastHit[16];
        private readonly Vector3[] _localSamplePoints = new Vector3[9];

        private static readonly Vector2[] NormalizedSamples =
        {
            new Vector2(0.50f, 0.50f),
            new Vector2(0.02f, 0.02f),
            new Vector2(0.98f, 0.02f),
            new Vector2(0.02f, 0.98f),
            new Vector2(0.98f, 0.98f),
            new Vector2(0.50f, 0.02f),
            new Vector2(0.50f, 0.98f),
            new Vector2(0.02f, 0.50f),
            new Vector2(0.98f, 0.50f)
        };

        private static readonly (int a, int b)[] SpanPairs =
        {
            (1, 2), // bottom edge
            (3, 4), // top edge
            (1, 3), // left edge
            (2, 4), // right edge
            (5, 6), // center vertical
            (7, 8)  // center horizontal
        };

        public bool EnableCollision
        {
            get => enableCollision;
            set => enableCollision = value;
        }

        private void Awake()
        {
            _rootRt = GetComponent<RectTransform>();
        }

        /// <summary>
        /// Resolves collisions for the HUD panel's current world transform relative to headTransform.
        /// </summary>
        public bool ResolveCurrentTransform(
            Transform headTransform,
            float minDistance,
            float maxDistance,
            float pitchTiltDegrees,
            bool isSceneTransition = false)
        {
            if (!enableCollision || headTransform == null)
                return false;

            Vector3 toPanel = transform.position - headTransform.position;
            float dist = toPanel.magnitude;
            if (dist < 0.1f)
                return false;

            Vector3 aim = toPanel / dist;
            dist = Mathf.Clamp(dist, minDistance, maxDistance);
            return ResolvePose(headTransform, ref aim, ref dist, minDistance, maxDistance, pitchTiltDegrees, isSceneTransition);
        }

        /// <summary>
        /// Resolves any clipping between the HUD panel (including active child shell) and scene colliders
        /// or the cinema screen by pulling distance inward along aim and, if needed, lifting pitch slightly.
        /// </summary>
        public bool ResolvePose(
            Transform headTransform,
            ref Vector3 aim,
            ref float distance,
            float minDistance,
            float maxDistance,
            float pitchTiltDegrees,
            bool isSceneTransition = false)
        {
            if (!enableCollision || headTransform == null)
                return false;

            if (_rootRt == null)
                _rootRt = GetComponent<RectTransform>();
            if (_rootRt == null)
                return false;

            if (isSceneTransition)
                Physics.SyncTransforms();

            ComputeLocalSamplePoints();

            Vector3 initialAim = aim;
            float initialDist = distance;

            // 1. Pull distance inward if any obstacle blocks line-of-sight from head to HUD center/corners
            ResolveLineOfSightBlocking(headTransform, aim, ref distance, minDistance, maxDistance, pitchTiltDegrees);

            // 2. If HUD still overlaps/clips a wall, floor, ceiling, or screen, binary-search farthest clean distance
            if (IsHudClipping(headTransform, aim, distance, pitchTiltDegrees))
            {
                if (!IsHudClipping(headTransform, aim, minDistance, pitchTiltDegrees))
                {
                    float lo = minDistance;
                    float hi = distance;
                    int steps = Mathf.Clamp(distanceSearchSteps, 6, 16);
                    for (int i = 0; i < steps; i++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (IsHudClipping(headTransform, aim, mid, pitchTiltDegrees))
                            hi = mid;
                        else
                            lo = mid;
                        if (hi - lo < 0.01f)
                            break;
                    }
                    distance = lo;
                }
                else
                {
                    // Even at minDistance it clips (e.g., dragged low into floor/armrest): gently lift pitch until clear
                    distance = minDistance;
                    Vector3 horiz = new Vector3(aim.x, 0f, aim.z);
                    if (horiz.sqrMagnitude > 0.0001f)
                    {
                        horiz.Normalize();
                        float basePitch = Mathf.Asin(Mathf.Clamp(aim.y, -0.95f, 0.95f)) * Mathf.Rad2Deg;
                        for (int step = 1; step <= 8; step++)
                        {
                            float testPitch = Mathf.Clamp(basePitch + step * 5.5f, -50f, 45f);
                            float rad = testPitch * Mathf.Deg2Rad;
                            Vector3 candidateAim = (horiz * Mathf.Cos(rad) + Vector3.up * Mathf.Sin(rad)).normalized;
                            if (!IsHudClipping(headTransform, candidateAim, distance, pitchTiltDegrees))
                            {
                                aim = candidateAim;
                                break;
                            }
                        }
                    }
                }
            }

            ApplyHudPose(headTransform, aim, distance, pitchTiltDegrees);

            return Mathf.Abs(initialDist - distance) > 0.004f ||
                   Vector3.Angle(initialAim, aim) > 0.25f;
        }

        private void ComputeLocalSamplePoints()
        {
            Rect rect = _rootRt.rect;
            float minX = rect.xMin;
            float maxX = rect.xMax;
            float minY = rect.yMin;
            float maxY = rect.yMax;

            // Expand bounds to cover any active large child panel (such as the STAGE3D Main Spatial Shell)
            for (int i = 0; i < transform.childCount; i++)
            {
                Transform child = transform.GetChild(i);
                if (!child.gameObject.activeInHierarchy)
                    continue;
                if (child.name == "HudGrabBar")
                    continue;

                var childRt = child as RectTransform;
                if (childRt == null)
                    continue;

                Rect cr = childRt.rect;
                if (cr.width < 120f || cr.height < 60f)
                    continue;

                Vector3 cMin = transform.InverseTransformPoint(childRt.TransformPoint(new Vector3(cr.xMin, cr.yMin, 0f)));
                Vector3 cMax = transform.InverseTransformPoint(childRt.TransformPoint(new Vector3(cr.xMax, cr.yMax, 0f)));
                minX = Mathf.Min(minX, Mathf.Min(cMin.x, cMax.x));
                maxX = Mathf.Max(maxX, Mathf.Max(cMin.x, cMax.x));
                minY = Mathf.Min(minY, Mathf.Min(cMin.y, cMax.y));
                maxY = Mathf.Max(maxY, Mathf.Max(cMin.y, cMax.y));
            }

            for (int i = 0; i < NormalizedSamples.Length; i++)
            {
                float u = NormalizedSamples[i].x;
                float v = NormalizedSamples[i].y;
                _localSamplePoints[i] = new Vector3(
                    Mathf.Lerp(minX, maxX, u),
                    Mathf.Lerp(minY, maxY, v),
                    0f);
            }
        }

        private void ResolveLineOfSightBlocking(
            Transform headTransform,
            Vector3 aim,
            ref float distance,
            float minDistance,
            float maxDistance,
            float pitchTiltDegrees)
        {
            ApplyHudPose(headTransform, aim, distance, pitchTiltDegrees);

            Vector3 headPos = headTransform.position;
            float minAllowedDist = distance;
            bool blocked = false;

            // Check center + 4 corners (indices 0..4)
            for (int i = 0; i < 5; i++)
            {
                Vector3 worldPt = transform.TransformPoint(_localSamplePoints[i]);
                Vector3 toPt = worldPt - headPos;
                float rayLen = toPt.magnitude;
                if (rayLen < 0.08f)
                    continue;

                Vector3 rayDir = toPt / rayLen;
                if (RaycastFirstObstacle(headPos, rayDir, rayLen + clearanceMargin, out RaycastHit hit))
                {
                    float pullBack = (rayLen + clearanceMargin) - hit.distance;
                    float cosAngle = Mathf.Max(0.45f, Vector3.Dot(rayDir, aim));
                    float candidateDist = distance - (pullBack / cosAngle);
                    if (candidateDist < minAllowedDist)
                    {
                        minAllowedDist = candidateDist;
                        blocked = true;
                    }
                }
            }

            if (blocked)
            {
                distance = Mathf.Clamp(minAllowedDist, minDistance, maxDistance);
                ApplyHudPose(headTransform, aim, distance, pitchTiltDegrees);
            }
        }

        private bool IsHudClipping(Transform headTransform, Vector3 aim, float distance, float pitchTiltDegrees)
        {
            ApplyHudPose(headTransform, aim, distance, pitchTiltDegrees);

            // 1. Overlap sphere checks at all 9 HUD surface points
            for (int i = 0; i < _localSamplePoints.Length; i++)
            {
                Vector3 worldPt = transform.TransformPoint(_localSamplePoints[i]);
                int count = Physics.OverlapSphereNonAlloc(worldPt, clearanceMargin, _overlapBuffer, ~0, QueryTriggerInteraction.Ignore);
                for (int c = 0; c < count; c++)
                {
                    if (IsHudObstacle(_overlapBuffer[c]))
                        return true;
                }
            }

            // 2. Spanning rays across HUD edges and midlines to catch thin walls/railings/screen slicing through
            for (int i = 0; i < SpanPairs.Length; i++)
            {
                Vector3 ptA = transform.TransformPoint(_localSamplePoints[SpanPairs[i].a]);
                Vector3 ptB = transform.TransformPoint(_localSamplePoints[SpanPairs[i].b]);
                Vector3 span = ptB - ptA;
                float len = span.magnitude;
                if (len < 0.03f)
                    continue;
                Vector3 dir = span / len;

                if (RaycastFirstObstacle(ptA, dir, len, out _) ||
                    RaycastFirstObstacle(ptB, -dir, len, out _))
                    return true;
            }

            // 3. Line-of-sight checks from head to center + 4 corners
            Vector3 headPos = headTransform.position;
            for (int i = 0; i < 5; i++)
            {
                Vector3 worldPt = transform.TransformPoint(_localSamplePoints[i]);
                Vector3 toPt = worldPt - headPos;
                float rayLen = toPt.magnitude;
                if (rayLen < 0.08f)
                    continue;
                if (RaycastFirstObstacle(headPos, toPt / rayLen, rayLen + clearanceMargin * 0.5f, out _))
                    return true;
            }

            return false;
        }

        private bool RaycastFirstObstacle(Vector3 origin, Vector3 dir, float maxDist, out RaycastHit bestHit)
        {
            bestHit = default;
            int hits = Physics.RaycastNonAlloc(origin, dir, _rayBuffer, maxDist, ~0, QueryTriggerInteraction.Ignore);
            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hits; i++)
            {
                if (!IsHudObstacle(_rayBuffer[i].collider))
                    continue;
                if (_rayBuffer[i].distance < bestDist)
                {
                    bestDist = _rayBuffer[i].distance;
                    bestHit = _rayBuffer[i];
                    found = true;
                }
            }
            return found;
        }

        private bool IsHudObstacle(Collider col)
        {
            if (col == null || !col.enabled || col.isTrigger)
                return false;

            Transform t = col.transform;
            if (t == transform || t.IsChildOf(transform))
                return false;

            int layer = col.gameObject.layer;
            if (layer == 2 || layer == 5)
                return false;

            // Ignore XR Rig, Lounge Chair, and other HUD canvases; collide against walls, floor, ceiling, props, and Cinema Screen!
            string rootName = t.root.name;
            if (rootName == "CinemaHUD_Canvas" ||
                rootName == "BrowserHUD_Root" ||
                rootName == "XR Origin (Quest)" ||
                rootName == "Lounge Chair")
                return false;

            // Ignore screen grip/move handles so they don't push the HUD unexpectedly
            if (col.GetComponentInParent<ScreenCornerGripHandle>() != null ||
                col.GetComponentInParent<ScreenMoveBarHandle>() != null)
                return false;

            return true;
        }

        [Header("Floor-Proximity Tilt")]
        [SerializeField, Range(0.05f, 0.50f)] private float floorTiltTriggerHeight = 0.24f;
        [SerializeField, Range(0f, 35f)] private float maxFloorProximityTiltDegrees = 24f;

        private float ComputeFloorProximityTilt(Vector3 panelPos, Quaternion uprightYaw)
        {
            if (maxFloorProximityTiltDegrees <= 0.1f || floorTiltTriggerHeight <= 0.01f)
                return 0f;

            Vector3 probePos = panelPos;
            Transform grabBar = transform.Find("HudGrabBar");
            if (grabBar != null)
            {
                Vector3 localOffset = grabBar.localPosition;
                probePos = panelPos + uprightYaw * Vector3.Scale(localOffset, transform.localScale);
            }
            else if (_rootRt != null)
            {
                Vector3 localBottom = new Vector3(0f, _rootRt.rect.yMin, 0f);
                probePos = panelPos + uprightYaw * Vector3.Scale(localBottom, transform.localScale);
            }

            const float startLift = 0.06f;
            float rayLen = floorTiltTriggerHeight + startLift;
            if (RaycastFirstFloor(probePos + Vector3.up * startLift, rayLen, out RaycastHit floorHit))
            {
                float heightAboveFloor = Mathf.Max(0f, floorHit.distance - startLift);
                if (heightAboveFloor < floorTiltTriggerHeight)
                {
                    float t = 1f - Mathf.Clamp01(heightAboveFloor / floorTiltTriggerHeight);
                    float smoothT = t * t * (3f - 2f * t);
                    return smoothT * maxFloorProximityTiltDegrees;
                }
            }

            return 0f;
        }

        private bool RaycastFirstFloor(Vector3 origin, float maxDist, out RaycastHit bestHit)
        {
            bestHit = default;
            int hits = Physics.RaycastNonAlloc(origin, Vector3.down, _rayBuffer, maxDist, ~0, QueryTriggerInteraction.Ignore);
            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hits; i++)
            {
                var h = _rayBuffer[i];
                if (h.normal.y < 0.65f)
                    continue;
                if (!IsHudObstacle(h.collider))
                    continue;
                if (h.distance < bestDist)
                {
                    bestDist = h.distance;
                    bestHit = h;
                    found = true;
                }
            }
            return found;
        }

        private void ApplyHudPose(Transform headTransform, Vector3 aim, float distance, float pitchTiltDegrees)
        {
            Vector3 pos = headTransform.position + aim * distance;
            transform.position = pos;

            // Keep HUD strictly upright (0° pitch) in open air; only tilt upward if the Move Bar is close to a floor surface
            Vector3 flatAim = new Vector3(aim.x, 0f, aim.z);
            if (flatAim.sqrMagnitude < 0.0001f)
                flatAim = Vector3.ProjectOnPlane(headTransform.forward, Vector3.up);
            if (flatAim.sqrMagnitude < 0.0001f)
                flatAim = Vector3.forward;
            Quaternion uprightYaw = Quaternion.LookRotation(flatAim.normalized, Vector3.up);

            float floorTilt = ComputeFloorProximityTilt(pos, uprightYaw);
            transform.rotation = uprightYaw * Quaternion.Euler(floorTilt, 0f, 0f);
        }
    }
}
