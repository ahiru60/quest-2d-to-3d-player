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
            // Place screen 6cm in front of Cutout_BackWall's front face (behind the cove LEDs at z=-17.51)
            float surfaceZ = backBounds.max.z + 0.06f;

            info = new TheaterWallInfo
            {
                SceneWallName = backWall.name,
                WallTransform = backWall.transform,
                SurfaceCenter = new Vector3(backBounds.center.x, centerY, surfaceZ),
                FacingNormal = Vector3.forward,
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
            Bounds wallBounds = GetObjectBounds(screenWall);
            if (wallBounds.size.x < 1f || wallBounds.size.y < 1f)
                return false;

            // Place screen 7cm in front of the Beach Screen wall front face so it never z-fights
            float surfaceZ = wallBounds.max.z + 0.07f;

            info = new TheaterWallInfo
            {
                SceneWallName = screenWall.name,
                WallTransform = screenWall.transform,
                SurfaceCenter = new Vector3(wallBounds.center.x, wallBounds.center.y, surfaceZ),
                FacingNormal = Vector3.forward,
                Width = wallBounds.size.x,
                Height = wallBounds.size.y,
                SnapTriggerDistance = 6.0f,
                EdgeMargin = 3.2f
            };
            return true;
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
