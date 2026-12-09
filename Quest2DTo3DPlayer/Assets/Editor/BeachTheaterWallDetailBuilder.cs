using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Adds clean, low-poly, Quest-friendly architectural details to the BeachEnvironment theater walls:
    /// - Overhanging wooden top planks (coping + under-trim) on all 4 side walls and the Screen wall.
    /// - Vertical wooden pilaster columns dividing each side wall into architectural bays.
    /// - Inward-facing theater wall decors: framed acoustic slat panels and warm emissive wall sconces.
    /// - Proscenium wood frame, flanking vertical acoustic slats, and accent sconces on the Screen wall
    ///   (keeping the central projection area unobstructed).
    /// Zero colliders are added so VR laser pointers remain unobstructed.
    /// </summary>
    public static class BeachTheaterWallDetailBuilder
    {
        private const string DetailsRootName = "BeachTheaterWallDetails";
        private const string MatDir = "Assets/Environment/Beach/Materials";

        [MenuItem("Quest 2D-to-3D/5. Build Beach Wall Planks & Theater Decors")]
        public static void BuildDetailsInActiveScene()
        {
            var beachRoot = GameObject.Find("RealisticBeach_Root");
            if (beachRoot == null)
            {
                Debug.LogError("[BeachTheaterWallDetailBuilder] Could not find 'RealisticBeach_Root' in the active scene.");
                return;
            }

            var grove = beachRoot.transform.Find("CoconutPalmGrove");
            if (grove == null)
            {
                Debug.LogError("[BeachTheaterWallDetailBuilder] Could not find 'CoconutPalmGrove' under RealisticBeach_Root.");
                return;
            }

            // Remove any previous generated details so this is safely idempotent
            var existing = beachRoot.transform.Find(DetailsRootName);
            if (existing != null)
            {
                Undo.DestroyObjectImmediate(existing.gameObject);
            }

            // Load existing Beach PBR materials
            Material plankMat = LoadMat("DeckPlanks", "TeakWood");
            Material trimMat = LoadMat("DeckTrim", "TeakWood");
            Material teakMat = LoadMat("TeakWood", "DeckPlanks");
            Material metalMat = LoadMat("Brushed Aluminum 3", "DeckTrim");
            Material glowMat = LoadMat("LanternCandleGlow", "CampfireEmbers");

            var detailsRoot = new GameObject(DetailsRootName);
            Undo.RegisterCreatedObjectUndo(detailsRoot, "Build Beach Wall Planks & Theater Decors");
            detailsRoot.transform.SetParent(beachRoot.transform, false);

            // Reference point for the viewer deck so side-wall decors always face inward
            var deck = beachRoot.transform.Find("BeachDeck_Terrace");
            Vector3 viewerCenter = deck != null ? deck.position : new Vector3(0f, 1.0f, -10.55f);

            int sideWallCount = 0;
            bool builtScreenWall = false;

            foreach (Transform child in grove)
            {
                if (!child.gameObject.activeInHierarchy)
                    continue;

                if (child.name == "Screen wall")
                {
                    BuildScreenWallDetails(child, detailsRoot.transform, viewerCenter, plankMat, trimMat, teakMat, metalMat, glowMat);
                    builtScreenWall = true;
                }
                else if (child.name.StartsWith("Cube"))
                {
                    BuildSideWallDetails(child, detailsRoot.transform, viewerCenter, plankMat, trimMat, teakMat, metalMat, glowMat);
                    sideWallCount++;
                }
            }

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            EditorSceneManager.SaveOpenScenes();
            Debug.Log($"[BeachTheaterWallDetailBuilder] Built wall top planks and theater decors for {sideWallCount} side walls and Screen wall={builtScreenWall}.");
        }

        private static void BuildSideWallDetails(
            Transform wall,
            Transform parent,
            Vector3 viewerCenter,
            Material plankMat,
            Material trimMat,
            Material teakMat,
            Material metalMat,
            Material glowMat)
        {
            var group = new GameObject($"Details_{wall.name}");
            group.transform.SetParent(parent, false);
            group.transform.position = wall.position;
            group.transform.rotation = wall.rotation;

            Vector3 size = wall.lossyScale; // (length X, height Y, thickness Z)
            float len = size.x;
            float height = size.y;
            float thick = size.z;

            // Determine which local Z direction (+1 or -1) faces the viewer deck
            Vector3 toViewer = viewerCenter - wall.position;
            float inwardSign = Vector3.Dot(wall.forward, toViewer) >= 0f ? 1f : -1f;

            // 1. Wall Top Planks (overhanging wooden coping + darker under-trim)
            CreateBox("TopPlank_Main", group.transform,
                new Vector3(0f, height * 0.5f + 0.08f, 0f),
                new Vector3(len + 0.36f, 0.16f, thick + 0.34f),
                plankMat);

            CreateBox("TopPlank_UnderTrim", group.transform,
                new Vector3(0f, height * 0.5f - 0.03f, 0f),
                new Vector3(len + 0.20f, 0.08f, thick + 0.18f),
                trimMat);

            // Subtle plank seam dividers along the top coping
            int plankJoints = 5;
            for (int i = 1; i < plankJoints; i++)
            {
                float x = Mathf.Lerp(-len * 0.48f, len * 0.48f, i / (float)plankJoints);
                CreateBox($"TopPlank_Joint_{i}", group.transform,
                    new Vector3(x, height * 0.5f + 0.165f, 0f),
                    new Vector3(0.06f, 0.02f, thick + 0.36f),
                    trimMat);
            }

            // 2. Vertical Wooden Pilasters (dividing wall into 3 clean theater bays)
            float[] pilasterXs = { -len * 0.48f, -len * 0.16f, len * 0.16f, len * 0.48f };
            for (int i = 0; i < pilasterXs.Length; i++)
            {
                float px = pilasterXs[i];
                CreateBox($"Pilaster_{i}", group.transform,
                    new Vector3(px, 0f, inwardSign * (thick * 0.5f + 0.05f)),
                    new Vector3(0.28f, height - 0.06f, 0.14f),
                    trimMat);

                // Small cap block at top of each pilaster
                CreateBox($"PilasterCap_{i}", group.transform,
                    new Vector3(px, height * 0.5f - 0.14f, inwardSign * (thick * 0.5f + 0.08f)),
                    new Vector3(0.36f, 0.14f, 0.20f),
                    teakMat);
            }

            // 3. Horizontal Dado / Mid-rail Molding on the inward face
            CreateBox("Inward_UpperRail", group.transform,
                new Vector3(0f, height * 0.32f, inwardSign * (thick * 0.5f + 0.03f)),
                new Vector3(len - 0.2f, 0.10f, 0.07f),
                teakMat);

            // 4. Theater Wall Decors in each of the 3 bays (framed acoustic slats + warm sconce)
            for (int b = 0; b < 3; b++)
            {
                float bayCenterX = (pilasterXs[b] + pilasterXs[b + 1]) * 0.5f;
                float bayWidth = (pilasterXs[b + 1] - pilasterXs[b]) - 0.85f;
                float panelHeight = Mathf.Min(height * 0.42f, 2.35f);
                float panelY = height * 0.05f;
                float faceZ = inwardSign * (thick * 0.5f + 0.035f);

                // Framed dark backing
                CreateBox($"BayDecor_Frame_{b}", group.transform,
                    new Vector3(bayCenterX, panelY, faceZ),
                    new Vector3(bayWidth, panelHeight, 0.06f),
                    trimMat);

                // Vertical wooden acoustic slats inside the frame
                int slatCount = 7;
                for (int s = 0; s < slatCount; s++)
                {
                    float t = (s + 0.5f) / slatCount;
                    float sx = Mathf.Lerp(bayCenterX - bayWidth * 0.44f, bayCenterX + bayWidth * 0.44f, t);
                    CreateBox($"BayDecor_Slat_{b}_{s}", group.transform,
                        new Vector3(sx, panelY, faceZ + inwardSign * 0.04f),
                        new Vector3(0.11f, panelHeight - 0.22f, 0.05f),
                        teakMat);
                }

                // Warm Theater Wall Sconce mounted above the bay panel
                float sconceY = height * 0.32f;
                float sconceZ = inwardSign * (thick * 0.5f + 0.09f);
                CreateBox($"WallSconce_Housing_{b}", group.transform,
                    new Vector3(bayCenterX, sconceY, sconceZ),
                    new Vector3(0.22f, 0.44f, 0.14f),
                    metalMat);

                CreateBox($"WallSconce_GlowTop_{b}", group.transform,
                    new Vector3(bayCenterX, sconceY + 0.23f, sconceZ + inwardSign * 0.01f),
                    new Vector3(0.18f, 0.05f, 0.11f),
                    glowMat);

                CreateBox($"WallSconce_GlowBottom_{b}", group.transform,
                    new Vector3(bayCenterX, sconceY - 0.23f, sconceZ + inwardSign * 0.01f),
                    new Vector3(0.18f, 0.05f, 0.11f),
                    glowMat);
            }
        }

        private static void BuildScreenWallDetails(
            Transform wall,
            Transform parent,
            Vector3 viewerCenter,
            Material plankMat,
            Material trimMat,
            Material teakMat,
            Material metalMat,
            Material glowMat)
        {
            var group = new GameObject("Details_ScreenWall");
            group.transform.SetParent(parent, false);
            group.transform.position = wall.position;
            group.transform.rotation = wall.rotation;

            Vector3 size = wall.lossyScale; // (~32.78, 13.34, 0.63)
            float width = size.x;
            float height = size.y;
            float thick = size.z;

            Vector3 toViewer = viewerCenter - wall.position;
            float inwardSign = Vector3.Dot(wall.forward, toViewer) >= 0f ? 1f : -1f;
            float frontZ = inwardSign * (thick * 0.5f + 0.08f);

            // 1. Top Coping Plank & Under-Trim across the entire Screen Wall
            CreateBox("ScreenWall_TopPlank", group.transform,
                new Vector3(0f, height * 0.5f + 0.14f, 0f),
                new Vector3(width + 0.60f, 0.28f, thick + 0.50f),
                plankMat);

            CreateBox("ScreenWall_TopUnderTrim", group.transform,
                new Vector3(0f, height * 0.5f - 0.04f, 0f),
                new Vector3(width + 0.30f, 0.14f, thick + 0.28f),
                trimMat);

            // 2. Proscenium Outer Border Frame (left, right, bottom ledge)
            CreateBox("ScreenWall_FrameLeft", group.transform,
                new Vector3(-width * 0.5f + 0.22f, 0f, frontZ),
                new Vector3(0.44f, height, 0.24f),
                trimMat);

            CreateBox("ScreenWall_FrameRight", group.transform,
                new Vector3(width * 0.5f - 0.22f, 0f, frontZ),
                new Vector3(0.44f, height, 0.24f),
                trimMat);

            CreateBox("ScreenWall_BaseLedge", group.transform,
                new Vector3(0f, -height * 0.5f + 0.24f, frontZ),
                new Vector3(width, 0.48f, 0.30f),
                trimMat);

            // 3. Flanking Acoustic Wood Slat Wings (outer 4.2m on left & right, leaving center ~23m open for the screen)
            float wingWidth = 4.0f;
            float wingInnerX = width * 0.5f - 0.55f - wingWidth; // ~11.8m from center
            float wingOuterX = width * 0.5f - 0.55f;             // ~15.8m from center
            int slatsPerWing = 9;

            for (int side = -1; side <= 1; side += 2)
            {
                string sideLabel = side < 0 ? "Left" : "Right";
                float wingCenterX = side * ((wingInnerX + wingOuterX) * 0.5f);

                // Inner vertical divider column separating wing decor from central screen area
                CreateBox($"ScreenWall_InnerColumn_{sideLabel}", group.transform,
                    new Vector3(side * (wingInnerX - 0.18f), 0f, frontZ + inwardSign * 0.04f),
                    new Vector3(0.28f, height - 0.55f, 0.22f),
                    trimMat);

                // Vertical fluted teak slats in the wing
                for (int s = 0; s < slatsPerWing; s++)
                {
                    float t = (s + 0.5f) / slatsPerWing;
                    float sx = side * Mathf.Lerp(wingInnerX + 0.15f, wingOuterX - 0.15f, t);
                    CreateBox($"ScreenWall_Slat_{sideLabel}_{s}", group.transform,
                        new Vector3(sx, 0.1f, frontZ),
                        new Vector3(0.18f, height - 1.2f, 0.10f),
                        teakMat);
                }

                // Two stacked warm architectural wall sconces on each wing
                float[] sconceYs = { -height * 0.16f, height * 0.20f };
                for (int k = 0; k < sconceYs.Length; k++)
                {
                    float sy = sconceYs[k];
                    float sz = frontZ + inwardSign * 0.12f;

                    CreateBox($"ScreenWall_Sconce_{sideLabel}_{k}", group.transform,
                        new Vector3(wingCenterX, sy, sz),
                        new Vector3(0.32f, 0.85f, 0.18f),
                        metalMat);

                    CreateBox($"ScreenWall_SconceGlowTop_{sideLabel}_{k}", group.transform,
                        new Vector3(wingCenterX, sy + 0.45f, sz + inwardSign * 0.01f),
                        new Vector3(0.26f, 0.08f, 0.14f),
                        glowMat);

                    CreateBox($"ScreenWall_SconceGlowBot_{sideLabel}_{k}", group.transform,
                        new Vector3(wingCenterX, sy - 0.45f, sz + inwardSign * 0.01f),
                        new Vector3(0.26f, 0.08f, 0.14f),
                        glowMat);
                }
            }
        }

        private static GameObject CreateBox(string name, Transform parent, Vector3 localPos, Vector3 localScale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            var col = go.GetComponent<Collider>();
            if (col != null)
                Object.DestroyImmediate(col);

            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = localScale;

            var rend = go.GetComponent<MeshRenderer>();
            if (rend != null && mat != null)
                rend.sharedMaterial = mat;

            return go;
        }

        private static Material LoadMat(string primaryName, string fallbackName)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{primaryName}.mat");
            if (mat == null && !string.IsNullOrEmpty(fallbackName))
                mat = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{fallbackName}.mat");
            return mat;
        }
    }
}
