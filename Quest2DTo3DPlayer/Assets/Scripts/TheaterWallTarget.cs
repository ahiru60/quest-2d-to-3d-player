using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Describes the active scene's dedicated Theater Wall surface (CinemaLounge Cutout_BackWall
    /// or BeachEnvironment Screen wall) so CurvedCinemaScreen can snap flush and fill the full wall.
    /// </summary>
    public struct TheaterWallInfo
    {
        public string SceneWallName;
        public Transform WallTransform;
        public Vector3 SurfaceCenter;
        public Vector3 FacingNormal;
        public Vector3 WallUp;
        public Vector3 WallRight;
        public float Width;
        public float Height;
        public float SnapTriggerDistance;
        public float EdgeMargin;
    }

    public static class TheaterWallTarget
    {
        /// <summary>
        /// Locates the active scene's theater wall (CinemaLounge Cutout_BackWall or BeachEnvironment Screen wall)
        /// and computes its exact world-space front face center, facing normal, and full fillable dimensions.
        /// </summary>
        public static bool TryFindActiveTheaterWall(out TheaterWallInfo info)
        {
            info = default;

            // 1. CinemaLounge: recessed theater bay (Cutout_BackWall inside ScreenCutout_Bay)
            GameObject loungeWall = GameObject.Find("Cutout_BackWall");
            if (loungeWall != null && loungeWall.activeInHierarchy)
            {
                if (TryBuildCinemaLoungeWallInfo(loungeWall, out info))
                    return true;
            }

            // 2. BeachEnvironment: outdoor cinema wall ("Screen wall")
            GameObject beachWall = GameObject.Find("Screen wall");
            if (beachWall != null && beachWall.activeInHierarchy)
            {
                if (TryBuildBeachWallInfo(beachWall, out info))
                    return true;
            }

            return false;
        }

        private static bool TryBuildCinemaLoungeWallInfo(GameObject backWall, out TheaterWallInfo info)
        {
            info = default;
            Bounds backBounds = GetObjectBounds(backWall);
            if (backBounds.size.x < 1f || backBounds.size.y < 1f)
                return false;

            // Inner bay width: clamp cleanly between Cutout_SideWall_Left/Right and cove strips
            float width = backBounds.size.x;
            GameObject leftSide = GameObject.Find("Cutout_SideWall_Left");
            GameObject rightSide = GameObject.Find("Cutout_SideWall_Right");
            if (leftSide != null && rightSide != null && leftSide.activeInHierarchy && rightSide.activeInHierarchy)
            {
                Bounds lb = GetObjectBounds(leftSide);
                Bounds rb = GetObjectBounds(rightSide);
                float innerSpan = rb.min.x - lb.max.x;
                if (innerSpan > 2f)
                    width = Mathf.Min(width, innerSpan - 0.14f);
            }

            GameObject coveTop = GameObject.Find("CutoutCove_Top");
            GameObject coveBottom = GameObject.Find("CutoutCove_Bottom");
            float minY = backBounds.min.y;
            float maxY = backBounds.max.y;

            if (coveTop != null && coveBottom != null && coveTop.activeInHierarchy && coveBottom.activeInHierarchy)
            {
                Bounds tb = GetObjectBounds(coveTop);
                Bounds bb = GetObjectBounds(coveBottom);
                if (tb.min.y > bb.max.y + 1.5f)
                {
                    minY = bb.max.y + 0.02f;
                    maxY = tb.min.y - 0.02f;
                }
                if (tb.size.x > 2f)
                    width = Mathf.Min(width, tb.size.x);
            }
            else
            {
                GameObject topSoffit = GameObject.Find("Cutout_TopSoffit");
                GameObject bottomSill = GameObject.Find("Cutout_BottomSill");
                if (topSoffit != null && bottomSill != null)
                {
                    Bounds tb = GetObjectBounds(topSoffit);
                    Bounds bb = GetObjectBounds(bottomSill);
                    if (tb.min.y > bb.max.y + 1.5f)
                    {
                        minY = bb.max.y + 0.04f;
                        maxY = tb.min.y - 0.04f;
                    }
                }
            }

            float height = Mathf.Max(1.5f, maxY - minY);
            float centerY = 0.5f * (minY + maxY);
            Vector3 loungeNormal = ResolveFacingNormal(backWall.transform, backBounds.center);
            Vector3 loungeUp = ResolveWallUp(backWall.transform, loungeNormal);
            Vector3 loungeRight = Vector3.Cross(loungeUp, loungeNormal).normalized;
            if (loungeRight.sqrMagnitude < 0.001f) loungeRight = Vector3.right;

            // Place screen 6cm in front of Cutout_BackWall's front face along its true facing normal
            float halfThickness = GetOrientedHalfThickness(backWall);
            Vector3 wallWorldCenter = GetOrientedWorldCenter(backWall, backBounds.center);
            Vector3 surfaceCenter = new Vector3(backBounds.center.x, centerY, wallWorldCenter.z) + loungeNormal * (halfThickness + 0.06f);

            info = new TheaterWallInfo
            {
                SceneWallName = backWall.name,
                WallTransform = backWall.transform,
                SurfaceCenter = surfaceCenter,
                FacingNormal = loungeNormal,
                WallUp = loungeUp,
                WallRight = loungeRight,
                Width = width,
                Height = height,
                SnapTriggerDistance = 2.4f,
                EdgeMargin = 1.6f
            };
            return true;
        }

        private static bool TryBuildBeachWallInfo(GameObject screenWall, out TheaterWallInfo info)
        {
            info = default;
            Transform t = screenWall.transform;
            Bounds localBounds = GetLocalBounds(screenWall);
            Vector3 lossy = t.lossyScale;

            float width = Mathf.Abs(localBounds.size.x * lossy.x);
            float height = Mathf.Abs(localBounds.size.y * lossy.y);
            float halfThickness = Mathf.Abs(localBounds.size.z * lossy.z) * 0.5f;
            if (width < 1f || height < 1f)
                return false;

            Vector3 worldCenter = t.TransformPoint(localBounds.center);
            Vector3 facingNormal = ResolveFacingNormal(t, worldCenter);
            Vector3 wallUp = ResolveWallUp(t, facingNormal);
            Vector3 wallRight = Vector3.Cross(wallUp, facingNormal).normalized;
            if (wallRight.sqrMagnitude < 0.001f) wallRight = t.right.normalized;

            // Place screen 7cm in front of the tilted Beach Screen wall's true oriented front face
            Vector3 surfaceCenter = worldCenter + facingNormal * (halfThickness + 0.07f);

            info = new TheaterWallInfo
            {
                SceneWallName = screenWall.name,
                WallTransform = t,
                SurfaceCenter = surfaceCenter,
                FacingNormal = facingNormal,
                WallUp = wallUp,
                WallRight = wallRight,
                Width = width,
                Height = height,
                SnapTriggerDistance = 6.0f,
                EdgeMargin = 3.2f
            };
            return true;
        }

        private static Bounds GetLocalBounds(GameObject go)
        {
            // Static-batched objects have their MeshFilter.sharedMesh replaced at runtime with a
            // world-space combined batch mesh whose bounds must NOT be transformed via TransformPoint.
            bool isStaticBatched = go.TryGetComponent<Renderer>(out var r) && r.isPartOfStaticBatch;
            if (!isStaticBatched && go.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
                return mf.sharedMesh.bounds;
            if (go.TryGetComponent<BoxCollider>(out var bc))
                return new Bounds(bc.center, bc.size);
            return new Bounds(Vector3.zero, Vector3.one);
        }

        private static Vector3 GetOrientedWorldCenter(GameObject go, Vector3 fallbackWorldCenter)
        {
            if (go == null) return fallbackWorldCenter;
            Bounds local = GetLocalBounds(go);
            return go.transform.TransformPoint(local.center);
        }

        private static float GetOrientedHalfThickness(GameObject go)
        {
            if (go == null) return 0.05f;
            Bounds local = GetLocalBounds(go);
            return Mathf.Abs(local.size.z * go.transform.lossyScale.z) * 0.5f;
        }

        private static Vector3 ResolveFacingNormal(Transform wallTransform, Vector3 wallWorldCenter)
        {
            Vector3 n = wallTransform.forward;
            if (n.sqrMagnitude < 0.0001f)
                return Vector3.forward;
            n.Normalize();

            Vector3 viewerPos = Camera.main != null ? Camera.main.transform.position : Vector3.zero;
            Vector3 toViewer = viewerPos - wallWorldCenter;
            if (toViewer.sqrMagnitude > 0.01f && Vector3.Dot(n, toViewer) < 0f)
                n = -n;
            return n;
        }

        private static Vector3 ResolveWallUp(Transform wallTransform, Vector3 facingNormal)
        {
            Vector3 up = Vector3.ProjectOnPlane(wallTransform.up, facingNormal);
            if (up.sqrMagnitude < 0.0001f)
                up = Vector3.ProjectOnPlane(Vector3.up, facingNormal);
            if (up.sqrMagnitude < 0.0001f)
                return Vector3.up;
            up.Normalize();
            if (Vector3.Dot(up, Vector3.up) < 0f)
                up = -up;
            return up;
        }

        private static Bounds GetObjectBounds(GameObject go)
        {
            if (go.TryGetComponent<Renderer>(out var r))
                return r.bounds;
            if (go.TryGetComponent<Collider>(out var c))
                return c.bounds;
            return new Bounds(go.transform.position, go.transform.lossyScale);
        }
    }
}
