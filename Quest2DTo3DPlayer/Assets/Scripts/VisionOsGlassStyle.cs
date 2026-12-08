using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Shared STAGE3D Spatial Cinema dark glassmorphism palette, material factory,
    /// procedural radial ring sprite generator, and crisp SDF typography helper
    /// for Cinema HUD, Browser UI, and Movable HUD panels.
    /// Tokens derived directly from Stitch project "STAGE3D — Design System".
    /// </summary>
    public static class VisionOsGlassStyle
    {
        public const string ShaderName = "Quest2DTo3D/VisionOsGlassUI";

        // ==================== STAGE3D Design System Tokens ====================
        // Surfaces (deep midnight slate — avoids #000000 halation in VR)
        public static readonly Color SurfaceBg                  = Hex(0x0D1320, 0.94f); // #0D1320
        public static readonly Color SurfaceContainerLowestBg   = Hex(0x080E1B, 0.88f); // #080E1B (Left rail, badges)
        public static readonly Color SurfaceContainerLowBg      = Hex(0x161B29, 0.92f); // #161B29 (Main spatial window)
        public static readonly Color SurfaceContainerBg         = Hex(0x1A1F2D, 0.90f); // #1A1F2D (Cards, dock, status pill)
        public static readonly Color SurfaceContainerHighBg     = Hex(0x242A38, 0.94f); // #242A38 (Secondary buttons, play ring)
        public static readonly Color SurfaceContainerHighestBg  = Hex(0x2F3543, 0.96f); // #2F3543 (Toggle off track, hover)
        public static readonly Color SurfaceBrightBg            = Hex(0x333948, 0.96f); // #333948

        // Brand Accents: Luminous Cyan & Champagne Gold
        public static readonly Color PrimaryCyan                = Hex(0x8AEBFF, 1.00f); // #8AEBFF (Active text/icons/thumb)
        public static readonly Color PrimaryContainerCyan       = Hex(0x22D3EE, 0.98f); // #22D3EE (Primary CTA, progress arc)
        public static readonly Color OnPrimaryContainer         = Hex(0x00363E, 1.00f); // #00363E (Dark text on cyan CTA)
        public static readonly Color PrimaryTintBg              = Hex(0x123242, 0.88f); // ~primary-container/18 over slate
        public static readonly Color SecondaryGold              = Hex(0xDFC390, 0.98f); // #DFC390 (Champagne gold rings/badges)
        public static readonly Color SecondaryContainerGold     = Hex(0x57441C, 0.90f); // #57441C
        public static readonly Color TertiaryAmber              = Hex(0xFFB13B, 0.95f); // #FFB13B
        public static readonly Color ErrorRed                   = Hex(0xFFB4AB, 1.00f); // #FFB4AB
        public static readonly Color ErrorContainerRed          = Hex(0x93000A, 0.92f); // #93000A

        // Typography & Outlines
        public static readonly Color OnSurfaceText              = Hex(0xDDE2F5, 1.00f); // #DDE2F5
        public static readonly Color OnSurfaceVariantText       = Hex(0xBBC9CD, 0.96f); // #BBC9CD
        public static readonly Color OutlineColor               = Hex(0x859397, 0.80f); // #859397
        public static readonly Color OutlineVariantColor        = Hex(0x3C494C, 0.92f); // #3C494C

        // ==================== Legacy / Shared Aliases (keeps BrowserHud & MovableHud synced) ====================
        public static readonly Color PanelGlassBg        = SurfaceContainerLowBg;
        public static readonly Color StatusCapsuleBg     = SurfaceContainerLowestBg;
        public static readonly Color PillNeutralBg       = SurfaceContainerHighBg;
        public static readonly Color PillActiveTealBg    = PrimaryTintBg;
        public static readonly Color PillActiveBlueBg    = PrimaryContainerCyan;
        public static readonly Color PillInactiveDarkBg  = SurfaceContainerBg;
        public static readonly Color PillDangerBg        = ErrorContainerRed;
        public static readonly Color PillAmberBg         = SecondaryContainerGold;
        public static readonly Color PillDawnRoseBg      = new Color(0.520f, 0.255f, 0.310f, 0.92f);
        public static readonly Color PillNightIndigoBg   = new Color(0.115f, 0.195f, 0.440f, 0.92f);
        public static readonly Color PillLateNightBg     = new Color(0.165f, 0.115f, 0.340f, 0.92f);
        public static readonly Color AddressBarBg        = SurfaceContainerLowestBg;
        public static readonly Color SliderTrackBg       = SurfaceContainerHighBg;
        public static readonly Color SliderFillBg        = PrimaryContainerCyan;
        public static readonly Color SliderKnobBg        = PrimaryCyan;
        public static readonly Color GrabBarIdleBg       = Hex(0x22D3EE, 0.72f); // Stitch Spatial Anchor Bar
        public static readonly Color GrabBarHoverBg      = PrimaryCyan;
        public static readonly Color GrabBarActiveBg     = SecondaryGold;
        public static readonly Color DividerLineColor    = Hex(0x3C494C, 0.55f);
        public static readonly Color PrimaryTextColor    = OnSurfaceText;
        public static readonly Color SecondaryTextColor  = OnSurfaceVariantText;

        private static readonly int RectParamsId = Shader.PropertyToID("_RectParams");
        private static readonly int GlassParamsId = Shader.PropertyToID("_GlassParams");
        private static readonly int RimColorId = Shader.PropertyToID("_RimColor");
        private static readonly int RefractParamsId = Shader.PropertyToID("_RefractParams");
        private static readonly int GlassOpticsId = Shader.PropertyToID("_GlassOptics");

        // TMP SDF sharpening shader properties
        private static readonly int FaceDilateId = Shader.PropertyToID("_FaceDilate");
        private static readonly int OutlineSoftnessId = Shader.PropertyToID("_OutlineSoftness");
        private static readonly int UnderlayColorId = Shader.PropertyToID("_UnderlayColor");
        private static readonly int UnderlayOffsetXId = Shader.PropertyToID("_UnderlayOffsetX");
        private static readonly int UnderlayOffsetYId = Shader.PropertyToID("_UnderlayOffsetY");
        private static readonly int UnderlayDilateId = Shader.PropertyToID("_UnderlayDilate");
        private static readonly int UnderlaySoftnessId = Shader.PropertyToID("_UnderlaySoftness");

        private readonly struct MaterialCacheKey : IEquatable<MaterialCacheKey>
        {
            private readonly int _qw, _qh, _qr, _qb, _riKey, _rKey;

            public MaterialCacheKey(int qw, int qh, int qr, int qb, int riKey, int rKey)
            {
                _qw = qw;
                _qh = qh;
                _qr = qr;
                _qb = qb;
                _riKey = riKey;
                _rKey = rKey;
            }

            public bool Equals(MaterialCacheKey other) =>
                _qw == other._qw && _qh == other._qh && _qr == other._qr &&
                _qb == other._qb && _riKey == other._riKey && _rKey == other._rKey;

            public override bool Equals(object obj) => obj is MaterialCacheKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = _qw;
                    hash = (hash * 397) ^ _qh;
                    hash = (hash * 397) ^ _qr;
                    hash = (hash * 397) ^ _qb;
                    hash = (hash * 397) ^ _riKey;
                    hash = (hash * 397) ^ _rKey;
                    return hash;
                }
            }
        }

        private static readonly Dictionary<MaterialCacheKey, Material> RuntimeMaterialCache = new Dictionary<MaterialCacheKey, Material>();
        private static readonly Dictionary<string, Sprite> RuntimeRingSpriteCache = new Dictionary<string, Sprite>();
        private static Sprite _playIconSprite;
        private static Sprite _pauseIconSprite;
        private static Material _crispTmpFontMaterial;

        public static Color Hex(uint rgb, float alpha = 1f)
        {
            float r = ((rgb >> 16) & 0xFF) / 255f;
            float g = ((rgb >> 8) & 0xFF) / 255f;
            float b = (rgb & 0xFF) / 255f;
            return new Color(r, g, b, alpha);
        }

        public static Material CreateMaterial(
            Shader shader,
            float width,
            float height,
            float cornerRadius,
            float borderPx = 1.35f,
            float rimIntensity = 0.58f,
            float sheenIntensity = 0.10f,
            float frostAmount = 0.008f,
            float innerGlow = 0.08f,
            float refractThickness = 0.22f,
            float bevelSlope = 1.55f,
            float blurRadius = 0.0048f,
            float dispersion = 0.22f,
            float ior = 1.50f,
            float envReflect = 0.16f,
            float vibrancy = 1.08f,
            float backdropBlend = 0.88f,
            Color? rimColor = null)
        {
            if (shader == null)
                shader = Shader.Find(ShaderName);
            if (shader == null)
                return null;

            var mat = new Material(shader);
            ConfigureMaterial(
                mat, width, height, cornerRadius, borderPx,
                rimIntensity, sheenIntensity, frostAmount, innerGlow,
                refractThickness, bevelSlope, blurRadius, dispersion,
                ior, envReflect, vibrancy, backdropBlend, rimColor);
            return mat;
        }

        public static void ConfigureMaterial(
            Material mat,
            float width,
            float height,
            float cornerRadius,
            float borderPx = 1.35f,
            float rimIntensity = 0.58f,
            float sheenIntensity = 0.10f,
            float frostAmount = 0.008f,
            float innerGlow = 0.08f,
            float refractThickness = 0.22f,
            float bevelSlope = 1.55f,
            float blurRadius = 0.0048f,
            float dispersion = 0.22f,
            float ior = 1.50f,
            float envReflect = 0.16f,
            float vibrancy = 1.08f,
            float backdropBlend = 0.88f,
            Color? rimColor = null)
        {
            if (mat == null)
                return;

            Color resolvedRim = rimColor ?? new Color(0.55f, 0.72f, 0.78f, 1.0f);
            mat.SetVector(RectParamsId, new Vector4(width, height, cornerRadius, borderPx));
            mat.SetVector(GlassParamsId, new Vector4(rimIntensity, sheenIntensity, frostAmount, innerGlow));
            mat.SetColor(RimColorId, resolvedRim);
            mat.SetVector(RefractParamsId, new Vector4(refractThickness, bevelSlope, blurRadius, dispersion));
            mat.SetVector(GlassOpticsId, new Vector4(ior, envReflect, vibrancy, backdropBlend));
        }

        /// <summary>
        /// Gets or creates a cached runtime STAGE3D dark glass material for dynamic UI,
        /// supporting custom Stitch rim colors (outline-variant, luminous cyan, champagne gold).
        /// </summary>
        public static Material GetOrCreateRuntimeMaterial(
            Shader shader,
            float width,
            float height,
            float cornerRadius,
            float borderPx = 1.35f,
            float rimIntensity = 0.58f,
            float sheenIntensity = 0.08f,
            float frostAmount = 0.006f,
            float innerGlow = 0.06f,
            Color? rimColor = null)
        {
            int qw = Mathf.RoundToInt(width);
            int qh = Mathf.RoundToInt(height);
            int qr = Mathf.RoundToInt(cornerRadius * 10f);
            int qb = Mathf.RoundToInt(borderPx * 10f);
            Color rc = rimColor ?? new Color(0.55f, 0.72f, 0.78f, 1.0f);
            int rKey = (Mathf.RoundToInt(rc.r * 31f) << 10) | (Mathf.RoundToInt(rc.g * 31f) << 5) | Mathf.RoundToInt(rc.b * 31f);
            int riKey = Mathf.RoundToInt(rimIntensity * 100f);
            var key = new MaterialCacheKey(qw, qh, qr, qb, riKey, rKey);

            if (RuntimeMaterialCache.TryGetValue(key, out Material cached) && cached != null)
                return cached;

            bool isLargePanel = width >= 500f && height >= 100f;
            Material mat = CreateMaterial(
                shader, width, height, cornerRadius, borderPx,
                rimIntensity, sheenIntensity, frostAmount, innerGlow,
                refractThickness: isLargePanel ? 0.20f : 0.12f,
                bevelSlope: isLargePanel ? 1.55f : 1.30f,
                blurRadius: isLargePanel ? 0.0048f : 0.0032f,
                dispersion: isLargePanel ? 0.16f : 0.12f,
                ior: 1.48f,
                envReflect: isLargePanel ? 0.14f : 0.16f,
                vibrancy: 1.06f,
                backdropBlend: isLargePanel ? 0.86f : 0.76f,
                rimColor: rc);

            if (mat != null)
            {
                mat.name = $"Stage3DGlass_{key}";
                RuntimeMaterialCache[key] = mat;
            }
            return mat;
        }

        /// <summary>
        /// Generates a crisp anti-aliased ring Sprite for radial progress arcs and dual-tone rings
        /// (pairs cleanly with Image.Type.Filled + FillMethod.Radial360).
        /// </summary>
        public static Sprite GetOrCreateRingSprite(int sizePx = 128, float innerRadiusNorm = 0.78f, float outerRadiusNorm = 0.96f)
        {
            int ir = Mathf.RoundToInt(innerRadiusNorm * 1000f);
            int or = Mathf.RoundToInt(outerRadiusNorm * 1000f);
            string key = $"ring_{sizePx}_{ir}_{or}";
            if (RuntimeRingSpriteCache.TryGetValue(key, out Sprite cached) && cached != null)
                return cached;

            var tex = new Texture2D(sizePx, sizePx, TextureFormat.RGBA32, false)
            {
                name = $"Stage3DRing_{key}",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            Color32[] pixels = new Color32[sizePx * sizePx];
            float half = (sizePx - 1) * 0.5f;
            float invHalf = 1f / Mathf.Max(1f, half);
            float feather = 2.0f * invHalf;

            for (int y = 0; y < sizePx; y++)
            {
                float dy = (y - half) * invHalf;
                int row = y * sizePx;
                for (int x = 0; x < sizePx; x++)
                {
                    float dx = (x - half) * invHalf;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float aIn = Mathf.Clamp01((dist - (innerRadiusNorm - feather)) / feather);
                    float aOut = Mathf.Clamp01(((outerRadiusNorm + feather) - dist) / feather);
                    byte alpha = (byte)Mathf.RoundToInt(aIn * aOut * 255f);
                    pixels[row + x] = new Color32(255, 255, 255, alpha);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);

            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, sizePx, sizePx), new Vector2(0.5f, 0.5f), 100f);
            sprite.name = $"Stage3DRingSprite_{key}";
            RuntimeRingSpriteCache[key] = sprite;
            return sprite;
        }

        /// <summary>
        /// Generates a crisp anti-aliased right-pointing Play triangle Sprite (zero font glyph dependency).
        /// </summary>
        public static Sprite GetOrCreatePlayIconSprite(int sizePx = 64)
        {
            if (_playIconSprite != null)
                return _playIconSprite;

            var tex = new Texture2D(sizePx, sizePx, TextureFormat.RGBA32, false)
            {
                name = "Stage3DPlayIcon",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            Color32[] pixels = new Color32[sizePx * sizePx];
            // Right-pointing equilateral-ish triangle centered slightly right for visual balance
            Vector2 a = new Vector2(0.28f, 0.18f);
            Vector2 b = new Vector2(0.82f, 0.50f);
            Vector2 c = new Vector2(0.28f, 0.82f);
            float feather = 1.6f / sizePx;

            for (int y = 0; y < sizePx; y++)
            {
                float py = (y + 0.5f) / sizePx;
                int row = y * sizePx;
                for (int x = 0; x < sizePx; x++)
                {
                    float px = (x + 0.5f) / sizePx;
                    Vector2 p = new Vector2(px, py);
                    float d = SdTriangle(p, a, b, c);
                    float alpha = Mathf.Clamp01((-d + feather * 0.5f) / feather);
                    pixels[row + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            _playIconSprite = Sprite.Create(tex, new Rect(0, 0, sizePx, sizePx), new Vector2(0.5f, 0.5f), 100f);
            return _playIconSprite;
        }

        /// <summary>
        /// Generates a crisp anti-aliased dual-bar Pause icon Sprite.
        /// </summary>
        public static Sprite GetOrCreatePauseIconSprite(int sizePx = 64)
        {
            if (_pauseIconSprite != null)
                return _pauseIconSprite;

            var tex = new Texture2D(sizePx, sizePx, TextureFormat.RGBA32, false)
            {
                name = "Stage3DPauseIcon",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            Color32[] pixels = new Color32[sizePx * sizePx];
            float feather = 1.6f / sizePx;

            for (int y = 0; y < sizePx; y++)
            {
                float py = (y + 0.5f) / sizePx;
                int row = y * sizePx;
                for (int x = 0; x < sizePx; x++)
                {
                    float px = (x + 0.5f) / sizePx;
                    float dLeft = SdBox(new Vector2(px - 0.34f, py - 0.50f), new Vector2(0.095f, 0.28f));
                    float dRight = SdBox(new Vector2(px - 0.66f, py - 0.50f), new Vector2(0.095f, 0.28f));
                    float d = Mathf.Min(dLeft, dRight);
                    float alpha = Mathf.Clamp01((-d + feather * 0.5f) / feather);
                    pixels[row + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            _pauseIconSprite = Sprite.Create(tex, new Rect(0, 0, sizePx, sizePx), new Vector2(0.5f, 0.5f), 100f);
            return _pauseIconSprite;
        }

        private static float SdBox(Vector2 p, Vector2 b)
        {
            Vector2 d = new Vector2(Mathf.Abs(p.x) - b.x, Mathf.Abs(p.y) - b.y);
            return new Vector2(Mathf.Max(d.x, 0f), Mathf.Max(d.y, 0f)).magnitude + Mathf.Min(Mathf.Max(d.x, d.y), 0f);
        }

        private static float SdTriangle(Vector2 p, Vector2 p0, Vector2 p1, Vector2 p2)
        {
            Vector2 e0 = p1 - p0, e1 = p2 - p1, e2 = p0 - p2;
            Vector2 v0 = p - p0, v1 = p - p1, v2 = p - p2;
            Vector2 pq0 = v0 - e0 * Mathf.Clamp01(Vector2.Dot(v0, e0) / Vector2.Dot(e0, e0));
            Vector2 pq1 = v1 - e1 * Mathf.Clamp01(Vector2.Dot(v1, e1) / Vector2.Dot(e1, e1));
            Vector2 pq2 = v2 - e2 * Mathf.Clamp01(Vector2.Dot(v2, e2) / Vector2.Dot(e2, e2));
            float s = Mathf.Sign(e0.x * e2.y - e0.y * e2.x);
            Vector2 d = Vector2.Min(
                Vector2.Min(
                    new Vector2(Vector2.Dot(pq0, pq0), s * (v0.x * e0.y - v0.y * e0.x)),
                    new Vector2(Vector2.Dot(pq1, pq1), s * (v1.x * e1.y - v1.y * e1.x))),
                new Vector2(Vector2.Dot(pq2, pq2), s * (v2.x * e2.y - v2.y * e2.x)));
            return -Mathf.Sqrt(d.x) * Mathf.Sign(d.y);
        }

        /// <summary>
        /// Configures TextMeshPro SDF labels for maximum VR sharpness, crisp stroke weight,
        /// and a subtle dark drop-shadow underlay so text reads cleanly over any background.
        /// </summary>
        public static void ApplyCrispTypography(TMP_Text tmp)
        {
            if (tmp == null)
                return;

            tmp.extraPadding = true;
            tmp.fontStyle = FontStyles.Normal;
            tmp.characterSpacing = 0.4f;

            if (tmp.font != null && tmp.font.material != null)
            {
                if (_crispTmpFontMaterial == null || _crispTmpFontMaterial.mainTexture != tmp.font.material.mainTexture)
                {
                    _crispTmpFontMaterial = new Material(tmp.font.material) { name = "VisionOsCrispSDF_Mat" };
                    if (_crispTmpFontMaterial.HasProperty(FaceDilateId))
                        _crispTmpFontMaterial.SetFloat(FaceDilateId, 0.0f);
                    if (_crispTmpFontMaterial.HasProperty(OutlineSoftnessId))
                        _crispTmpFontMaterial.SetFloat(OutlineSoftnessId, 0.0f);

                    _crispTmpFontMaterial.EnableKeyword("UNDERLAY_ON");
                    if (_crispTmpFontMaterial.HasProperty(UnderlayColorId))
                        _crispTmpFontMaterial.SetColor(UnderlayColorId, new Color(0f, 0f, 0f, 0.78f));
                    if (_crispTmpFontMaterial.HasProperty(UnderlayOffsetXId))
                        _crispTmpFontMaterial.SetFloat(UnderlayOffsetXId, 0f);
                    if (_crispTmpFontMaterial.HasProperty(UnderlayOffsetYId))
                        _crispTmpFontMaterial.SetFloat(UnderlayOffsetYId, -0.32f);
                    if (_crispTmpFontMaterial.HasProperty(UnderlayDilateId))
                        _crispTmpFontMaterial.SetFloat(UnderlayDilateId, 0.18f);
                    if (_crispTmpFontMaterial.HasProperty(UnderlaySoftnessId))
                        _crispTmpFontMaterial.SetFloat(UnderlaySoftnessId, 0.22f);
                }

                tmp.fontSharedMaterial = _crispTmpFontMaterial;
            }
        }
    }
}
