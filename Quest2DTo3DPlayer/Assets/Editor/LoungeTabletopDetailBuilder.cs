using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Quest2DTo3D.Editor
{
    /// <summary>
    /// Generates high-detail sculpted procedural meshes (lathe-revolved fluted ceramic vase with hollow neck,
    /// beveled brushed-gold serving tray, multi-part hardcover coffee-table books with curved spines & inset pages,
    /// fluted luxury glass candle with recessed wax & teardrop flame, and interlocking brushed-gold sculptural rings)
    /// to replace placeholder primitives in CinemaLounge.unity.
    /// </summary>
    public static class LoungeTabletopDetailBuilder
    {
        private const string LoungeScenePath = "Assets/Scenes/CinemaLounge.unity";
        private const string PropMeshFolder = "Assets/Environment/CinemaLounge/Models/TabletopProps";
        private const string MatFolder = "Assets/Environment/CinemaLounge/Materials";

        [MenuItem("Stage3D/Upgrade CinemaLounge Tabletop Props")]
        public static void UpgradeTabletopProps()
        {
            EnsureFolder("Assets/Environment/CinemaLounge/Models", "TabletopProps");
            EnsureFolder("Assets/Environment/CinemaLounge", "Materials");

            // Load/create rich materials
            Material goldMat = AssetDatabase.LoadAssetAtPath<Material>($"{MatFolder}/LoungeBrushedGold.mat")
                ?? CreateLitMat($"{MatFolder}/LoungeBrushedGold.mat", new Color(0.84f, 0.69f, 0.40f, 1f), 0.88f, 0.74f);
            Material travertineMat = CreateLitMat($"{MatFolder}/PropTravertineCeramic.mat", new Color(0.87f, 0.84f, 0.78f, 1f), 0.02f, 0.32f);
            Material charcoalCeramicMat = CreateLitMat($"{MatFolder}/PropCharcoalCeramic.mat", new Color(0.16f, 0.17f, 0.19f, 1f), 0.06f, 0.42f);
            Material bookCoverDarkMat = CreateLitMat($"{MatFolder}/PropBookLinenDark.mat", new Color(0.13f, 0.15f, 0.18f, 1f), 0.0f, 0.14f);
            Material bookCoverSandMat = CreateLitMat($"{MatFolder}/PropBookLinenSand.mat", new Color(0.76f, 0.72f, 0.65f, 1f), 0.0f, 0.12f);
            Material bookPagesMat = CreateLitMat($"{MatFolder}/PropBookPagesCream.mat", new Color(0.93f, 0.90f, 0.84f, 1f), 0.0f, 0.08f);
            Material candleWaxMat = CreateLitMat($"{MatFolder}/PropCandleWax.mat", new Color(0.96f, 0.92f, 0.84f, 1f), 0.0f, 0.48f);
            Material candleGlassMat = CreateLitMat($"{MatFolder}/PropSmokedAmberGlass.mat", new Color(0.32f, 0.22f, 0.14f, 1f), 0.15f, 0.88f);
            Material flameMat = AssetDatabase.LoadAssetAtPath<Material>($"{MatFolder}/LoungeCoveStrip.mat");

            // Generate smooth sculpted meshes
            Mesh vaseMesh = CreateOrSaveFlutedVaseMesh($"{PropMeshFolder}/SculptedFlutedVase.asset", 40, 28);
            Mesh trayMesh = CreateOrSaveTrayMesh($"{PropMeshFolder}/BeveledServingTray.asset", 44);
            Mesh candleJarMesh = CreateOrSaveCandleJarMesh($"{PropMeshFolder}/FlutedCandleJar.asset", 32);
            Mesh flameMesh = CreateOrSaveTeardropMesh($"{PropMeshFolder}/CandleFlame.asset", 18, 12);
            Mesh torusMesh = CreateOrSaveTorusMesh($"{PropMeshFolder}/SculpturalRing.asset", 0.055f, 0.011f, 36, 16);
            Mesh spineMesh = CreateOrSaveHalfCylinderMesh($"{PropMeshFolder}/BookCurvedSpine.asset", 16);

            // Open CinemaLounge scene (additive if QuestCinema is open)
            Scene sc = SceneManager.GetSceneByPath(LoungeScenePath);
            bool openedHere = false;
            if (!sc.isLoaded)
            {
                sc = EditorSceneManager.OpenScene(LoungeScenePath, OpenSceneMode.Additive);
                openedHere = true;
            }

            // Locate coffee table top Y & center
            Vector3 tableCenter = new Vector3(0.08f, 1.491f, -8.55f);
            GameObject decorRoot = null;
            CinemaLoungeSceneBindings bindings = null;

            foreach (var r in sc.GetRootGameObjects())
            {
                bindings ??= r.GetComponent<CinemaLoungeSceneBindings>();
                var d = r.transform.Find("Decor");
                if (d != null) decorRoot = d.gameObject;

                var tableObj = r.transform.Find("Decor/CoffeeTable_NimbusGold");
                if (tableObj != null)
                {
                    var rends = tableObj.GetComponentsInChildren<MeshRenderer>(true);
                    if (rends.Length > 0)
                    {
                        Bounds b = rends[0].bounds;
                        for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
                        tableCenter = new Vector3(b.center.x, b.max.y, b.center.z);
                    }
                }
            }

            if (decorRoot == null)
            {
                Debug.LogWarning("[LoungeTabletopDetailBuilder] Decor root not found in CinemaLounge.");
                return;
            }

            // Replace old placeholder CoffeeTable_Styling
            var oldStyling = decorRoot.transform.Find("CoffeeTable_Styling");
            if (oldStyling != null)
                Object.DestroyImmediate(oldStyling.gameObject);

            GameObject styling = new GameObject("CoffeeTable_Styling");
            styling.transform.SetParent(decorRoot.transform, false);
            styling.transform.position = tableCenter;

            var newEmissives = new List<Renderer>();

            // 1. Stacked Designer Hardcover Coffee-Table Books (left side of tabletop)
            Vector3 bookPos = tableCenter + new Vector3(-0.20f, 0f, 0.05f);
            BuildDetailedHardcoverBook("ArtBook_Bottom", styling.transform,
                bookPos, 16f, 0.29f, 0.032f, 0.23f,
                bookCoverDarkMat, bookPagesMat, goldMat, spineMesh);
            BuildDetailedHardcoverBook("ArtBook_Top", styling.transform,
                bookPos + new Vector3(0.01f, 0.032f, -0.008f), 9f, 0.25f, 0.025f, 0.20f,
                bookCoverSandMat, bookPagesMat, goldMat, spineMesh);

            // 2. Sculptural Interlocking Brushed-Gold Rings resting atop the upper book
            GameObject sculpture = new GameObject("SculpturalGoldKnot");
            sculpture.transform.SetParent(styling.transform, false);
            Vector3 knotPos = bookPos + new Vector3(0.01f, 0.057f + 0.054f, -0.008f);
            CreateMeshObject("GoldRing_A", sculpture.transform, knotPos, new Vector3(32f, 22f, 15f), Vector3.one, torusMesh, goldMat);
            CreateMeshObject("GoldRing_B", sculpture.transform, knotPos + new Vector3(0.028f, -0.004f, 0.01f), new Vector3(-28f, 108f, 20f), Vector3.one * 0.94f, torusMesh, goldMat);

            // 3. Beveled Brushed-Gold Serving Tray (right-front quadrant, anchoring vase & candle)
            Vector3 trayPos = tableCenter + new Vector3(0.17f, 0.001f, -0.02f);
            CreateMeshObject("BeveledGoldTray", styling.transform, trayPos, Vector3.zero, Vector3.one, trayMesh, goldMat);
            // Matte charcoal stone inset pad inside the tray
            var pad = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pad.name = "TrayInsetPad";
            pad.transform.SetParent(styling.transform, false);
            pad.transform.position = trayPos + new Vector3(0f, 0.008f, 0f);
            pad.transform.localScale = new Vector3(0.37f, 0.004f, 0.37f);
            Object.DestroyImmediate(pad.GetComponent<Collider>());
            pad.GetComponent<Renderer>().sharedMaterial = charcoalCeramicMat;

            float traySurfaceY = trayPos.y + 0.012f;

            // 4. Sculpted Fluted Travertine Ceramic Vase with real hollow neck inside the tray
            CreateMeshObject("SculptedCeramicVase", styling.transform,
                new Vector3(trayPos.x + 0.04f, traySurfaceY, trayPos.z - 0.04f),
                new Vector3(0f, 25f, 0f),
                Vector3.one,
                vaseMesh,
                travertineMat);

            // 5. Fluted Smoked-Amber Luxury Glass Candle with recessed wax pool, wick & glowing teardrop flame
            Vector3 candlePos = new Vector3(trayPos.x - 0.085f, traySurfaceY, trayPos.z + 0.065f);
            GameObject candle = new GameObject("LuxuryGlassCandle");
            candle.transform.SetParent(styling.transform, false);
            CreateMeshObject("CandleJar", candle.transform, candlePos, Vector3.zero, Vector3.one, candleJarMesh, candleGlassMat);

            var wax = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            wax.name = "CandleWax";
            wax.transform.SetParent(candle.transform, false);
            wax.transform.position = candlePos + new Vector3(0f, 0.036f, 0f);
            wax.transform.localScale = new Vector3(0.072f, 0.032f, 0.072f);
            Object.DestroyImmediate(wax.GetComponent<Collider>());
            wax.GetComponent<Renderer>().sharedMaterial = candleWaxMat;

            var wick = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            wick.name = "CandleWick";
            wick.transform.SetParent(candle.transform, false);
            wick.transform.position = candlePos + new Vector3(0f, 0.073f, 0f);
            wick.transform.localScale = new Vector3(0.004f, 0.008f, 0.004f);
            Object.DestroyImmediate(wick.GetComponent<Collider>());
            wick.GetComponent<Renderer>().sharedMaterial = charcoalCeramicMat;

            var flameRend = CreateMeshObject("CandleFlameGlow", candle.transform,
                candlePos + new Vector3(0f, 0.080f, 0f),
                Vector3.zero,
                Vector3.one,
                flameMesh,
                flameMat,
                ShadowCastingMode.Off);
            if (flameRend != null) newEmissives.Add(flameRend);

            // 6. Also upgrade the two placeholder DecorVase cylinders on SideCredenza_Left & SideCredenza_Right!
            foreach (string credName in new[] { "SideCredenza_Left", "SideCredenza_Right" })
            {
                var cred = decorRoot.transform.Find(credName);
                if (cred == null) continue;
                var oldVase = cred.Find("DecorVase");
                if (oldVase != null)
                {
                    Vector3 vPos = new Vector3(oldVase.position.x, oldVase.position.y - 0.16f, oldVase.position.z);
                    Object.DestroyImmediate(oldVase.gameObject);
                    CreateMeshObject("SculptedCredenzaVase", cred, vPos, new Vector3(0f, 40f, 0f),
                        Vector3.one * 1.45f, vaseMesh, travertineMat);
                }
            }

            // Refresh bindings emissive array (remove destroyed refs, add new candle flame)
            if (bindings != null)
            {
                var valid = new List<Renderer>();
                if (bindings.accentEmissiveRenderers != null)
                {
                    foreach (var r in bindings.accentEmissiveRenderers)
                        if (r != null) valid.Add(r);
                }
                valid.AddRange(newEmissives);
                bindings.accentEmissiveRenderers = valid.ToArray();
                EditorUtility.SetDirty(bindings);
            }

            AssetDatabase.SaveAssets();
            EditorSceneManager.SaveScene(sc);
            if (openedHere)
                EditorSceneManager.CloseScene(sc, true);

            Debug.Log("[LoungeTabletopDetailBuilder] Upgraded coffee table & credenza props with detailed sculpted meshes!");
        }

        private static void BuildDetailedHardcoverBook(
            string name,
            Transform parent,
            Vector3 bottomCenter,
            float yawDeg,
            float width,
            float thickness,
            float depth,
            Material coverMat,
            Material pagesMat,
            Material goldMat,
            Mesh spineMesh)
        {
            GameObject book = new GameObject(name);
            book.transform.SetParent(parent, false);
            book.transform.position = bottomCenter;
            book.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);

            const float coverT = 0.0042f;
            float pageH = Mathf.Max(0.008f, thickness - coverT * 2f);

            // Bottom & top overhanging hardcover boards
            CreateLocalBox("Cover_Bottom", book.transform, new Vector3(0f, coverT * 0.5f, 0f), new Vector3(width, coverT, depth), coverMat);
            CreateLocalBox("Cover_Top", book.transform, new Vector3(0f, thickness - coverT * 0.5f, 0f), new Vector3(width, coverT, depth), coverMat);

            // Inset cream paper page block (recessed 5mm inside cover overhang on 3 edges)
            CreateLocalBox("PagesBlock", book.transform, new Vector3(0.002f, thickness * 0.5f, 0f),
                new Vector3(width - 0.010f, pageH, depth - 0.010f), pagesMat);

            // Curved rounded spine along the -X edge
            GameObject sp = new GameObject("CurvedSpine");
            sp.transform.SetParent(book.transform, false);
            sp.transform.localPosition = new Vector3(-width * 0.5f, thickness * 0.5f, 0f);
            sp.transform.localScale = new Vector3(thickness * 0.52f, thickness * 0.5f, depth);
            sp.AddComponent<MeshFilter>().sharedMesh = spineMesh;
            var smr = sp.AddComponent<MeshRenderer>();
            smr.sharedMaterial = coverMat;
            smr.shadowCastingMode = ShadowCastingMode.On;

            // Two subtle brushed-gold foil spine accent bands
            CreateLocalBox("SpineGoldBand_1", book.transform, new Vector3(-width * 0.5f - thickness * 0.25f, thickness * 0.5f, -depth * 0.30f),
                new Vector3(0.003f, thickness * 0.72f, 0.006f), goldMat);
            CreateLocalBox("SpineGoldBand_2", book.transform, new Vector3(-width * 0.5f - thickness * 0.25f, thickness * 0.5f, depth * 0.30f),
                new Vector3(0.003f, thickness * 0.72f, 0.006f), goldMat);
        }

        private static void CreateLocalBox(string name, Transform parent, Vector3 localPos, Vector3 localScale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            var r = go.GetComponent<Renderer>();
            if (mat != null) r.sharedMaterial = mat;
        }

        private static Renderer CreateMeshObject(
            string name,
            Transform parent,
            Vector3 worldPos,
            Vector3 euler,
            Vector3 scale,
            Mesh mesh,
            Material mat,
            ShadowCastingMode shadowMode = ShadowCastingMode.On)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = worldPos;
            go.transform.eulerAngles = euler;
            go.transform.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            if (mat != null) mr.sharedMaterial = mat;
            mr.shadowCastingMode = shadowMode;
            mr.receiveShadows = true;
            return mr;
        }

        /// <summary>
        /// Smooth lathe-revolved designer fluted ceramic vase with tapered foot, rounded belly,
        /// slender neck, flared lip, and real hollow interior depth.
        /// </summary>
        private static Mesh CreateOrSaveFlutedVaseMesh(string path, int radialSegs, int fluteCount)
        {
            // (radius, height) profile from bottom center -> outer foot -> belly -> neck -> lip -> inner hollow cavity
            Vector2[] profile =
            {
                new Vector2(0.000f, 0.000f),
                new Vector2(0.044f, 0.000f),
                new Vector2(0.046f, 0.010f),
                new Vector2(0.068f, 0.042f),
                new Vector2(0.084f, 0.085f),
                new Vector2(0.086f, 0.125f),
                new Vector2(0.074f, 0.165f),
                new Vector2(0.048f, 0.198f),
                new Vector2(0.036f, 0.226f),
                new Vector2(0.041f, 0.246f),
                new Vector2(0.044f, 0.252f), // Outer lip
                new Vector2(0.036f, 0.253f), // Top rim
                new Vector2(0.031f, 0.242f), // Inner neck
                new Vector2(0.028f, 0.180f), // Inner cavity
                new Vector2(0.000f, 0.175f)  // Inner floor
            };

            return BuildLatheMesh(path, "SculptedFlutedVase", profile, radialSegs, (ring, ang) =>
            {
                // Subtle architectural fluting along the belly (rings 3..8)
                if (ring >= 3 && ring <= 8)
                {
                    float weight = Mathf.Sin((ring - 2f) / 7f * Mathf.PI);
                    return 1f + 0.028f * weight * Mathf.Cos(ang * fluteCount);
                }
                return 1f;
            });
        }

        private static Mesh CreateOrSaveTrayMesh(string path, int radialSegs)
        {
            Vector2[] profile =
            {
                new Vector2(0.000f, 0.000f),
                new Vector2(0.188f, 0.000f),
                new Vector2(0.198f, 0.006f),
                new Vector2(0.202f, 0.024f),
                new Vector2(0.196f, 0.027f),
                new Vector2(0.189f, 0.024f),
                new Vector2(0.186f, 0.008f),
                new Vector2(0.000f, 0.008f)
            };
            return BuildLatheMesh(path, "BeveledServingTray", profile, radialSegs, null);
        }

        private static Mesh CreateOrSaveCandleJarMesh(string path, int radialSegs)
        {
            Vector2[] profile =
            {
                new Vector2(0.000f, 0.000f),
                new Vector2(0.036f, 0.000f),
                new Vector2(0.041f, 0.008f),
                new Vector2(0.043f, 0.052f),
                new Vector2(0.042f, 0.088f),
                new Vector2(0.038f, 0.090f),
                new Vector2(0.036f, 0.086f),
                new Vector2(0.036f, 0.062f),
                new Vector2(0.000f, 0.062f)
            };
            return BuildLatheMesh(path, "FlutedCandleJar", profile, radialSegs, (ring, ang) =>
            {
                if (ring >= 2 && ring <= 4)
                    return 1f + 0.032f * Mathf.Cos(ang * 18f);
                return 1f;
            });
        }

        private static Mesh CreateOrSaveTeardropMesh(string path, int radialSegs, int rings)
        {
            var profile = new Vector2[rings + 1];
            for (int i = 0; i <= rings; i++)
            {
                float t = (float)i / rings; // 0 = base, 1 = tip
                float y = t * 0.028f;
                float r = 0.0085f * Mathf.Sin(t * Mathf.PI) * (1f - 0.55f * t);
                profile[i] = new Vector2(r, y);
            }
            return BuildLatheMesh(path, "CandleFlame", profile, radialSegs, null);
        }

        private static Mesh CreateOrSaveTorusMesh(string path, float majorR, float minorR, int majSegs, int minSegs)
        {
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            for (int i = 0; i <= majSegs; i++)
            {
                float u = (float)i / majSegs;
                float theta = u * Mathf.PI * 2f;
                Vector3 center = new Vector3(Mathf.Cos(theta) * majorR, 0f, Mathf.Sin(theta) * majorR);
                Vector3 radial = new Vector3(Mathf.Cos(theta), 0f, Mathf.Sin(theta));

                for (int j = 0; j <= minSegs; j++)
                {
                    float v = (float)j / minSegs;
                    float phi = v * Mathf.PI * 2f;
                    Vector3 n = (radial * Mathf.Cos(phi) + Vector3.up * Mathf.Sin(phi)).normalized;
                    verts.Add(center + n * minorR);
                    norms.Add(n);
                    uvs.Add(new Vector2(u, v));
                }
            }

            int stride = minSegs + 1;
            for (int i = 0; i < majSegs; i++)
            {
                for (int j = 0; j < minSegs; j++)
                {
                    int a = i * stride + j;
                    int b = (i + 1) * stride + j;
                    int c = (i + 1) * stride + (j + 1);
                    int d = i * stride + (j + 1);
                    tris.Add(a); tris.Add(d); tris.Add(c);
                    tris.Add(a); tris.Add(c); tris.Add(b);
                }
            }

            return SaveMeshAsset(path, "SculpturalRing", verts, norms, uvs, tris);
        }

        private static Mesh CreateOrSaveHalfCylinderMesh(string path, int segs)
        {
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            for (int i = 0; i <= segs; i++)
            {
                float t = (float)i / segs;
                float ang = Mathf.Lerp(-Mathf.PI * 0.5f, Mathf.PI * 0.5f, t);
                float x = -Mathf.Cos(ang) * 0.5f;
                float y = Mathf.Sin(ang);
                Vector3 n = new Vector3(-Mathf.Cos(ang), Mathf.Sin(ang), 0f).normalized;

                verts.Add(new Vector3(x, y, -0.5f)); norms.Add(n); uvs.Add(new Vector2(0f, t));
                verts.Add(new Vector3(x, y,  0.5f)); norms.Add(n); uvs.Add(new Vector2(1f, t));
            }
            for (int i = 0; i < segs; i++)
            {
                int a = i * 2;
                int b = a + 1;
                int c = a + 3;
                int d = a + 2;
                tris.Add(a); tris.Add(c); tris.Add(b);
                tris.Add(a); tris.Add(d); tris.Add(c);
            }
            return SaveMeshAsset(path, "BookCurvedSpine", verts, norms, uvs, tris);
        }

        private static Mesh BuildLatheMesh(string path, string meshName, Vector2[] profile, int radialSegs, System.Func<int, float, float> radiusMod)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            int rings = profile.Length;
            for (int r = 0; r < rings; r++)
            {
                float v = (float)r / (rings - 1);
                float baseRad = profile[r].x;
                float y = profile[r].y;
                for (int s = 0; s <= radialSegs; s++)
                {
                    float u = (float)s / radialSegs;
                    float ang = u * Mathf.PI * 2f;
                    float rad = baseRad * (radiusMod != null ? radiusMod(r, ang) : 1f);
                    verts.Add(new Vector3(Mathf.Cos(ang) * rad, y, Mathf.Sin(ang) * rad));
                    uvs.Add(new Vector2(u, v));
                }
            }

            int stride = radialSegs + 1;
            for (int r = 0; r < rings - 1; r++)
            {
                for (int s = 0; s < radialSegs; s++)
                {
                    int a = r * stride + s;
                    int b = a + 1;
                    int c = (r + 1) * stride + s + 1;
                    int d = (r + 1) * stride + s;
                    tris.Add(a); tris.Add(d); tris.Add(c);
                    tris.Add(a); tris.Add(c); tris.Add(b);
                }
            }

            return SaveMeshAsset(path, meshName, verts, null, uvs, tris);
        }

        private static Mesh SaveMeshAsset(string path, string meshName, List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris)
        {
            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (mesh == null)
            {
                mesh = new Mesh { name = meshName };
                AssetDatabase.CreateAsset(mesh, path);
            }
            else
            {
                mesh.Clear();
            }
            mesh.SetVertices(verts);
            if (norms != null) mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            if (norms == null) mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            EditorUtility.SetDirty(mesh);
            return mesh;
        }

        private static Material CreateLitMat(string path, Color color, float metallic, float smoothness)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void EnsureFolder(string parent, string child)
        {
            string full = $"{parent}/{child}";
            if (!AssetDatabase.IsValidFolder(full))
                AssetDatabase.CreateFolder(parent, child);
        }
    }
}
