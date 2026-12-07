using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Prevents CurvedCinemaScreen from clipping into scene geometry (walls, ceiling, floor,
    /// glass railing, beach deck, sand terrain, ocean) during live moving/resizing AND
    /// automatically pulls distance inward and/or reduces screen size when switching scenes.
    /// Never rotates the screen (preserves user's exact aim direction).
    /// </summary>
    [RequireComponent(typeof(CurvedCinemaScreen))]
    public class ScreenCollisionResolver : MonoBehaviour
    {
        [Header("Collision Clearance")]
        [SerializeField] private bool enableCollision = true;
        [SerializeField, Range(0.05f, 0.6f)] private float clearanceMargin = 0.16f;
        [SerializeField, Range(8, 32)] private int maxShrinkSteps = 22;

        private CurvedCinemaScreen _screen;
        private readonly Collider[] _overlapBuffer = new Collider[24];
        private readonly RaycastHit[] _rayBuffer = new RaycastHit[16];

        // 3x3 surface grid (u, v) covering corners, edge midpoints, and center
        private static readonly Vector2[] SurfaceSamples =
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

        // 6 screen-spanning line segments (vertical left/center/right + horizontal bottom/mid/top)
        // to detect thin slabs (floors/ceilings/walls) slicing cleanly through an oversized screen
        private static readonly (Vector2 a, Vector2 b)[] SurfaceSpanSegments =
        {
            (new Vector2(0.50f, 0.01f), new Vector2(0.50f, 0.99f)),
            (new Vector2(0.02f, 0.01f), new Vector2(0.02f, 0.99f)),
            (new Vector2(0.98f, 0.01f), new Vector2(0.98f, 0.99f)),
            (new Vector2(0.01f, 0.50f), new Vector2(0.99f, 0.50f)),
            (new Vector2(0.01f, 0.02f), new Vector2(0.99f, 0.02f)),
            (new Vector2(0.01f, 0.98f), new Vector2(0.99f, 0.98f))
        };

        // 5 key line-of-sight points (center + 4 corners)
        private static readonly Vector2[] LosSamples =
        {
            new Vector2(0.50f, 0.50f),
            new Vector2(0.04f, 0.04f),
            new Vector2(0.96f, 0.04f),
            new Vector2(0.04f, 0.96f),
            new Vector2(0.96f, 0.96f)
        };

        public bool EnableCollision
        {
            get => enableCollision;
            set => enableCollision = value;
        }

        private void Awake()
        {
            _screen = GetComponent<CurvedCinemaScreen>();
        }

        /// <summary>
        /// Resolves any clipping between the screen and active scene colliders by pulling distance
        /// inward along the existing aim and/or reducing screen scale — NEVER rotating the screen.
        /// Returns true if distance or scale was adjusted.
        /// </summary>
        public bool ResolvePose(
            Transform headTransform,
            ref Vector3 aim,
            ref float distance,
            ref float scale,
            bool allowScaleShrink,
            bool isSceneTransition)
        {
            if (!enableCollision || _screen == null || headTransform == null)
                return false;

            Vector3 headPos = headTransform.position;
            float initialDist = distance;
            float initialScale = scale;

            if (isSceneTransition)
                Physics.SyncTransforms();

            // 1. Pull distance inward if any wall/ceiling/floor/railing lies between head and the screen center/corners
            ResolveLineOfSightBlocking(headTransform, headPos, aim, ref distance, scale);

            // 2. Check if the screen still clips any floor/ceiling/wall/railing at its current size
            if (IsScreenClipping(headTransform, aim, distance, scale))
            {
                // First, if pulling distance slightly closer clears a wall/ceiling overhang, try a few inward steps
                // while keeping aim strictly unchanged (no rotation!)
                if (allowScaleShrink)
                {
                    // Binary-search / step down screen scale smoothly so it fits cleanly with zero clipping and zero rotation
                    float safeScale = FindMaxNonClippingScale(headTransform, aim, distance, scale);
                    if (safeScale > 0f)
                    {
                        scale = safeScale;
                    }
                    else
                    {
                        // Even at MinScale at this distance it clips (e.g. pushed deep into a wall/ceiling):
                        // pull distance inward along the same aim until MinScale fits, then find max clean scale there.
                        scale = _screen.MinScale;
                        float testDist = distance;
                        bool foundCleanDist = false;
                        for (int step = 0; step < 14; step++)
                        {
                            testDist = Mathf.Lerp(distance, _screen.MinDistance, (step + 1) / 14f);
                            ResolveLineOfSightBlocking(headTransform, headPos, aim, ref testDist, scale);
                            if (!IsScreenClipping(headTransform, aim, testDist, scale))
                            {
                                distance = testDist;
                                foundCleanDist = true;
                                break;
                            }
                        }

                        if (foundCleanDist)
                        {
                            // Try to keep as much of the user's desired scale as fits cleanly at this distance
                            float bestAtDist = FindMaxNonClippingScale(headTransform, aim, distance, initialScale);
                            if (bestAtDist > 0f)
                                scale = bestAtDist;
                        }
                        else
                        {
                            distance = _screen.MinDistance;
                            scale = _screen.MinScale;
                        }
                    }
                }
            }

            ApplyPoseToTransform(headTransform, aim, distance, scale);

            return Mathf.Abs(initialDist - distance) > 0.005f ||
                   Mathf.Abs(initialScale - scale) > 0.005f;
        }

        private float FindMaxNonClippingScale(Transform headTransform, Vector3 aim, float distance, float maxDesiredScale)
        {
            float minS = _screen.MinScale;
            float maxS = Mathf.Clamp(maxDesiredScale, minS, _screen.MaxScale);

            if (!IsScreenClipping(headTransform, aim, distance, maxS))
                return maxS;

            if (IsScreenClipping(headTransform, aim, distance, minS))
                return -1f;

            // Binary search between minS (clean) and maxS (clipping) for the largest non-clipping size!
            float lo = minS;
            float hi = maxS;
            int iters = Mathf.Clamp(maxShrinkSteps, 8, 24);
            for (int i = 0; i < iters; i++)
            {
                float mid = 0.5f * (lo + hi);
                if (IsScreenClipping(headTransform, aim, distance, mid))
                    hi = mid;
                else
                    lo = mid;
                if (hi - lo < 0.01f)
                    break;
            }
            return lo;
        }

        private void ResolveLineOfSightBlocking(
            Transform headTransform,
            Vector3 headPos,
            Vector3 aim,
            ref float distance,
            float scale)
        {
            ApplyPoseToTransform(headTransform, aim, distance, scale);

            float minAllowedDist = distance;
            bool blocked = false;

            for (int i = 0; i < LosSamples.Length; i++)
            {
                Vector2 uv = LosSamples[i];
                _screen.EvaluateSurfacePointLocal(uv.x, uv.y, out Vector3 localPt, out _, out _);
                Vector3 worldPt = transform.TransformPoint(localPt);

                Vector3 toPt = worldPt - headPos;
                float rayLen = toPt.magnitude;
                if (rayLen < 0.1f)
                    continue;

                Vector3 rayDir = toPt / rayLen;
                if (RaycastFirstObstacle(headPos, rayDir, rayLen + clearanceMargin, out RaycastHit hit))
                {
                    float pullBack = (rayLen + clearanceMargin) - hit.distance;
                    float cosAngle = Mathf.Max(0.35f, Vector3.Dot(rayDir, aim));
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
                distance = Mathf.Clamp(minAllowedDist, _screen.MinDistance, _screen.MaxDistance);
                ApplyPoseToTransform(headTransform, aim, distance, scale);
            }
        }

        private bool IsScreenClipping(Transform headTransform, Vector3 aim, float distance, float scale)
        {
            ApplyPoseToTransform(headTransform, aim, distance, scale);

            // 1. Check 3x3 surface points for proximity/overlap with any scene collider
            for (int i = 0; i < SurfaceSamples.Length; i++)
            {
                Vector2 uv = SurfaceSamples[i];
                _screen.EvaluateSurfacePointLocal(uv.x, uv.y, out Vector3 localPt, out _, out _);
                Vector3 worldPt = transform.TransformPoint(localPt);

                int count = Physics.OverlapSphereNonAlloc(worldPt, clearanceMargin, _overlapBuffer, ~0, QueryTriggerInteraction.Ignore);
                for (int c = 0; c < count; c++)
                {
                    if (IsSceneObstacle(_overlapBuffer[c]))
                        return true;
                }
            }

            // 2. Check 6 screen-spanning line segments to catch thin floors/ceilings/walls slicing through the screen
            for (int i = 0; i < SurfaceSpanSegments.Length; i++)
            {
                var seg = SurfaceSpanSegments[i];
                _screen.EvaluateSurfacePointLocal(seg.a.x, seg.a.y, out Vector3 locA, out _, out _);
                _screen.EvaluateSurfacePointLocal(seg.b.x, seg.b.y, out Vector3 locB, out _, out _);
                Vector3 ptA = transform.TransformPoint(locA);
                Vector3 ptB = transform.TransformPoint(locB);
                Vector3 span = ptB - ptA;
                float len = span.magnitude;
                if (len < 0.05f)
                    continue;
                Vector3 dir = span / len;

                if (RaycastFirstObstacle(ptA, dir, len, out _) ||
                    RaycastFirstObstacle(ptB, -dir, len, out _))
                    return true;
            }

            // 3. Check if any line of sight from head to screen corners is blocked by a scene obstacle
            Vector3 headPos = headTransform.position;
            for (int i = 0; i < LosSamples.Length; i++)
            {
                Vector2 uv = LosSamples[i];
                _screen.EvaluateSurfacePointLocal(uv.x, uv.y, out Vector3 localPt, out _, out _);
                Vector3 worldPt = transform.TransformPoint(localPt);
                Vector3 toPt = worldPt - headPos;
                float rayLen = toPt.magnitude;
                if (rayLen < 0.1f)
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
                if (!IsSceneObstacle(_rayBuffer[i].collider))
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

        private bool IsSceneObstacle(Collider col)
        {
            if (col == null || !col.enabled || col.isTrigger)
                return false;

            Transform t = col.transform;
            if (t == transform || t.IsChildOf(transform))
                return false;

            // Ignore UI & IgnoreRaycast layers
            int layer = col.gameObject.layer;
            if (layer == 2 || layer == 5)
                return false;

            // Ignore shared core non-environment objects (HUD, Browser, XR Rig, Lounge Chair)
            string rootName = t.root.name;
            if (rootName == "CinemaHUD_Canvas" ||
                rootName == "BrowserHUD_Root" ||
                rootName == "XR Origin (Quest)" ||
                rootName == "Lounge Chair" ||
                rootName == "CurvedCinemaScreen")
                return false;

            // Allow screen to pass freely through the auto-hiding FrontGlassRailing & low Decor props
            Transform cur = t;
            while (cur != null)
            {
                if (cur.name == "FrontGlassRailing" || cur.name == "Decor")
                    return false;
                cur = cur.parent;
            }

            return true;
        }

        private void ApplyPoseToTransform(Transform headTransform, Vector3 aim, float distance, float scale)
        {
            Vector3 upRef = Mathf.Abs(Vector3.Dot(aim, Vector3.up)) > 0.92f
                ? headTransform.up
                : Vector3.up;

            transform.localScale = Vector3.one * scale;
            transform.rotation = Quaternion.LookRotation(aim, upRef);
            transform.position = headTransform.position + aim * (distance - _screen.BaseRadius * scale);
        }
    }
}
