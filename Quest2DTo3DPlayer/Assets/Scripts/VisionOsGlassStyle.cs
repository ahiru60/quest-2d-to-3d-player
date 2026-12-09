using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Quest2DTo3D
{
    public enum SpatialIcon
    {
        Play,
        Pause,
        Stop,
        Rewind15,
        Forward15,
        Home,
        Library,
        Depth3D,
        Settings,
        Browser,
        Theater,
        Back,
        Forward,
        Reload,
        Close,
        Keyboard,
        Expand,
        Sound,
        ThreeDots,
        Bookmarks
    }

    /// <summary>
    /// Low-tint Apple visionOS Spatial Glass design system for STAGE3D VR Cinema.
    /// Features airy translucent neutral-smoked glass, view-reactive dynamic refractive rims,
    /// 20 procedural anti-aliased SDF vector icons (zero font glyph dependency), soft depth shadows,
    /// radial progress rings, and razor-sharp VR SDF typography.
    /// </summary>
    public static class VisionOsGlassStyle
    {
        public const string ShaderName = "Quest2DTo3D/VisionOsGlassUI";

        // ==================== Apple visionOS Ultra-Light Translucent Glass Palette ====================
        // Clear, neutral frosted silver-mist glass (original airy clarity, no darkening)
        public static readonly Color SurfaceBg                  = Hex(0x2E3440, 0.30f); // Airy clear frosted glass
        public static readonly Color SurfaceContainerLowestBg   = Hex(0x262C37, 0.34f); // Floating nav pill / input well
        public static readonly Color SurfaceContainerLowBg      = Hex(0x303744, 0.28f); // Floating window / modal
        public static readonly Color SurfaceContainerBg         = Hex(0x38404F, 0.32f); // Floating cards & playback capsule
        public static readonly Color SurfaceContainerHighBg     = Hex(0x495366, 0.38f); // Elevated pills & buttons
        public static readonly Color SurfaceContainerHighestBg  = Hex(0x5B677C, 0.46f); // Hover / hero ring glass
        public static readonly Color SurfaceBrightBg            = Hex(0x6E7B92, 0.52f); // Focused highlight glass

        // visionOS Dynamic Refractive Edge Rims
        public static readonly Color GlassRimIce                = new Color(0.96f, 0.98f, 1.00f, 1.00f); // Pure visionOS crystal-white rim
        public static readonly Color GlassRimSoft               = new Color(0.88f, 0.92f, 0.98f, 1.00f); // Subtle clear glass rim
        public static readonly Color GlassRimCyan               = new Color(0.62f, 0.94f, 1.00f, 1.00f); // Calm spatial 3D rim
        public static readonly Color GlassRimGold               = new Color(0.96f, 0.88f, 0.72f, 1.00f); // Champagne cinema rim
        public static readonly Color SoftShadowTint             = new Color(0.01f, 0.02f, 0.04f, 0.16f); // Feather-light stereo shadow

        // Calm Spatial Accents: Crisp Ice-Cyan & Champagne Gold
        public static readonly Color PrimaryCyan                = Hex(0xAEF0FF, 1.00f); // Crisp luminous ice-cyan
        public static readonly Color PrimaryContainerCyan       = Hex(0x38BDF8, 0.72f); // Active pill / primary CTA
        public static readonly Color OnPrimaryContainer         = Hex(0x041E2B, 1.00f); // High-contrast dark ink on cyan
        public static readonly Color PrimaryTintBg              = Hex(0x23526E, 0.44f); // Light frosted cyan glass
        public static readonly Color SecondaryGold              = Hex(0xF5E3B8, 0.98f); // Champagne gold cinema accent
        public static readonly Color SecondaryContainerGold     = Hex(0x6B562B, 0.44f); // Light smoked gold glass
        public static readonly Color TertiaryAmber              = Hex(0xFBBF24, 0.88f); // Sunset / warm highlight
        public static readonly Color ErrorRed                   = Hex(0xFFB4B4, 1.00f); // Soft coral red text
        public static readonly Color ErrorContainerRed          = Hex(0x912828, 0.44f); // Light smoked crimson glass

        // Typography & Outlines
        public static readonly Color OnSurfaceText              = Hex(0xFFFFFF, 1.00f); // Pure crisp visionOS white text
        public static readonly Color OnSurfaceVariantText       = Hex(0xDCE5F2, 0.96f); // Bright silver secondary text
        public static readonly Color OutlineColor               = Hex(0xB4C2D6, 0.68f); // Subtle glass divider
        public static readonly Color OutlineVariantColor        = Hex(0x8A99B0, 0.70f); // Subtle border

        // ==================== Shared Aliases (BrowserHud, MovableHud, CinemaHud) ====================
        public static readonly Color PanelGlassBg        = SurfaceContainerLowBg;
        public static readonly Color StatusCapsuleBg     = SurfaceContainerLowestBg;
        public static readonly Color PillNeutralBg       = SurfaceContainerHighBg;
        public static readonly Color PillActiveTealBg    = PrimaryTintBg;
        public static readonly Color PillActiveBlueBg    = PrimaryContainerCyan;
        public static readonly Color PillInactiveDarkBg  = SurfaceContainerBg;
        public static readonly Color PillDangerBg        = ErrorContainerRed;
        public static readonly Color PillAmberBg         = SecondaryContainerGold;
        public static readonly Color PillDawnRoseBg      = new Color(0.520f, 0.275f, 0.340f, 0.66f);
        public static readonly Color PillNightIndigoBg   = new Color(0.140f, 0.220f, 0.460f, 0.66f);
        public static readonly Color PillLateNightBg     = new Color(0.190f, 0.140f, 0.360f, 0.66f);
        public static readonly Color AddressBarBg        = SurfaceContainerLowestBg;
        public static readonly Color SliderTrackBg       = SurfaceContainerHighBg;
        public static readonly Color SliderFillBg        = PrimaryContainerCyan;
        public static readonly Color SliderKnobBg        = OnSurfaceText;
        public static readonly Color GrabBarIdleBg       = new Color(0.92f, 0.95f, 1.00f, 0.48f); // Apple visionOS frosted white pill
        public static readonly Color GrabBarHoverBg      = new Color(0.98f, 0.99f, 1.00f, 0.88f);
        public static readonly Color GrabBarActiveBg     = PrimaryCyan;
        public static readonly Color DividerLineColor    = new Color(0.84f, 0.90f, 0.98f, 0.16f);
        public static readonly Color PrimaryTextColor    = OnSurfaceText;
        public static readonly Color SecondaryTextColor  = OnSurfaceVariantText;

        private static readonly int RectParamsId = Shader.PropertyToID("_RectParams");
        private static readonly int GlassParamsId = Shader.PropertyToID("_GlassParams");
        private static readonly int RimColorId = Shader.PropertyToID("_RimColor");
        private static readonly int RefractParamsId = Shader.PropertyToID("_RefractParams");
        private static readonly int GlassOpticsId = Shader.PropertyToID("_GlassOptics");

        // TMP SDF sharpening + adaptive-contrast shader properties (no drop shadow / no outline)
        private const string AdaptiveTmpShaderResourcePath = "Shaders/VisionOsAdaptiveTMP_SDF";
        private const string AdaptiveTmpShaderName = "Quest2DTo3D/VisionOsAdaptiveTMP_SDF";
        private static readonly int FaceDilateId = Shader.PropertyToID("_FaceDilate");
        private static readonly int AdaptiveBgThresholdId = Shader.PropertyToID("_AdaptiveBgThreshold");
        private static readonly int DarkInkColorId = Shader.PropertyToID("_DarkInkColor");

        private readonly struct RuntimeMaterialKey : IEquatable<RuntimeMaterialKey>
        {
            public readonly int W;
            public readonly int H;
            public readonly int R;
            public readonly int B;
            public readonly int Ri;
            public readonly int ColorKey;

            public RuntimeMaterialKey(int w, int h, int r, int b, int ri, int colorKey)
            {
                W = w; H = h; R = r; B = b; Ri = ri; ColorKey = colorKey;
            }

            public bool Equals(RuntimeMaterialKey other) =>
                W == other.W && H == other.H && R == other.R && B == other.B && Ri == other.Ri && ColorKey == other.ColorKey;

            public override bool Equals(object obj) => obj is RuntimeMaterialKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = W;
                    hash = (hash * 397) ^ H;
                    hash = (hash * 397) ^ R;
                    hash = (hash * 397) ^ B;
                    hash = (hash * 397) ^ Ri;
                    hash = (hash * 397) ^ ColorKey;
                    return hash;
                }
            }
        }

        private static readonly Dictionary<RuntimeMaterialKey, Material> RuntimeMaterialCache = new Dictionary<RuntimeMaterialKey, Material>();
        private static readonly Dictionary<string, Sprite> RuntimeRingSpriteCache = new Dictionary<string, Sprite>();
        private static readonly Dictionary<SpatialIcon, Sprite> RuntimeIconCache = new Dictionary<SpatialIcon, Sprite>();
        private static Sprite _softShadowSprite;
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
            float borderPx = 1.25f,
            float rimIntensity = 0.68f,
            float sheenIntensity = 0.14f,
            float frostAmount = 0.010f,
            float innerGlow = 0.10f,
            float refractThickness = 0.18f,
            float bevelSlope = 1.55f,
            float blurRadius = 0.0038f,
            float dispersion = 0.10f,
            float ior = 1.48f,
            float envReflect = 0.28f,
            float vibrancy = 1.06f,
            float backdropBlend = 0.72f,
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
            float borderPx = 1.25f,
            float rimIntensity = 0.68f,
            float sheenIntensity = 0.14f,
            float frostAmount = 0.010f,
            float innerGlow = 0.10f,
            float refractThickness = 0.18f,
            float bevelSlope = 1.55f,
            float blurRadius = 0.0038f,
            float dispersion = 0.10f,
            float ior = 1.48f,
            float envReflect = 0.28f,
            float vibrancy = 1.06f,
            float backdropBlend = 0.72f,
            Color? rimColor = null)
        {
            if (mat == null)
                return;

            Color resolvedRim = rimColor ?? GlassRimIce;
            mat.SetVector(RectParamsId, new Vector4(width, height, cornerRadius, borderPx));
            mat.SetVector(GlassParamsId, new Vector4(rimIntensity, sheenIntensity, frostAmount, innerGlow));
            mat.SetColor(RimColorId, resolvedRim);
            mat.SetVector(RefractParamsId, new Vector4(refractThickness, bevelSlope, blurRadius, dispersion));
            mat.SetVector(GlassOpticsId, new Vector4(ior, envReflect, vibrancy, backdropBlend));
        }

        public static Material GetOrCreateRuntimeMaterial(
            Shader shader,
            float width,
            float height,
            float cornerRadius,
            float borderPx = 1.25f,
            float rimIntensity = 0.68f,
            float sheenIntensity = 0.14f,
            float frostAmount = 0.010f,
            float innerGlow = 0.10f,
            Color? rimColor = null)
        {
            int qw = Mathf.RoundToInt(width);
            int qh = Mathf.RoundToInt(height);
            int qr = Mathf.RoundToInt(cornerRadius * 10f);
            int qb = Mathf.RoundToInt(borderPx * 10f);
            Color rc = rimColor ?? GlassRimIce;
            int rKey = (Mathf.RoundToInt(rc.r * 31f) << 10) | (Mathf.RoundToInt(rc.g * 31f) << 5) | Mathf.RoundToInt(rc.b * 31f);
            int riKey = Mathf.RoundToInt(rimIntensity * 100f);
            var key = new RuntimeMaterialKey(qw, qh, qr, qb, riKey, rKey);

            if (RuntimeMaterialCache.TryGetValue(key, out Material cached) && cached != null)
                return cached;

            bool isLargePanel = width >= 360f && height >= 80f;
            // Tiny/thin widgets (slider tracks, handles, toggle thumbs, small badges) use the single-tap center fast-path
            bool isTinyWidget = Mathf.Min(width, height) <= 28f;
            Material mat = CreateMaterial(
                shader, width, height, cornerRadius, borderPx,
                rimIntensity: Mathf.Max(rimIntensity, 0.72f),
                sheenIntensity: Mathf.Max(sheenIntensity, 0.15f),
                frostAmount: frostAmount,
                innerGlow: Mathf.Max(innerGlow, isTinyWidget ? 0.10f : 0.15f),
                refractThickness: isTinyWidget ? 0.10f : (isLargePanel ? 0.24f : 0.18f),
                bevelSlope: isLargePanel ? 1.72f : 1.52f,
                blurRadius: isTinyWidget ? 0.0f : (isLargePanel ? 0.0032f : 0.0024f),
                dispersion: isTinyWidget ? 0.03f : (isLargePanel ? 0.11f : 0.08f),
                ior: 1.50f,
                envReflect: isLargePanel ? 0.30f : 0.24f,
                vibrancy: 1.08f,
                backdropBlend: isLargePanel ? 0.80f : 0.72f,
                rimColor: rc);

            if (mat != null)
            {
                mat.name = $"VisionOsDynGlass_{qw}x{qh}";
                RuntimeMaterialCache[key] = mat;
            }
            return mat;
        }

        public static Sprite GetOrCreateSoftShadowSprite(int sizePx = 128)
        {
            if (_softShadowSprite != null)
                return _softShadowSprite;

            var tex = new Texture2D(sizePx, sizePx, TextureFormat.RGBA32, false)
            {
                name = "VisionOsSoftShadow",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            Color32[] pixels = new Color32[sizePx * sizePx];
            Vector2 halfBox = new Vector2(0.28f, 0.28f);
            float cornerR = 0.10f;
            float spread = 0.22f;

            for (int y = 0; y < sizePx; y++)
            {
                float py = ((y + 0.5f) / sizePx) - 0.5f;
                int row = y * sizePx;
                for (int x = 0; x < sizePx; x++)
                {
                    float px = ((x + 0.5f) / sizePx) - 0.5f;
                    float d = SdRoundedBox(new Vector2(px, py), halfBox, cornerR);
                    float t = Mathf.Clamp01(1f - Mathf.Max(0f, d) / spread);
                    float alpha = t * t * (3f - 2f * t);
                    pixels[row + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            float border = sizePx * 0.36f;
            _softShadowSprite = Sprite.Create(
                tex,
                new Rect(0, 0, sizePx, sizePx),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(border, border, border, border));
            _softShadowSprite.name = "VisionOsSoftShadowSprite";
            return _softShadowSprite;
        }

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

        public static Sprite GetOrCreatePlayIconSprite(int sizePx = 64) => GetIconSprite(SpatialIcon.Play, sizePx);
        public static Sprite GetOrCreatePauseIconSprite(int sizePx = 64) => GetIconSprite(SpatialIcon.Pause, sizePx);

        public static Sprite GetIconSprite(SpatialIcon icon, int sizePx = 64)
        {
            if (RuntimeIconCache.TryGetValue(icon, out Sprite cached) && cached != null)
                return cached;

            var tex = new Texture2D(sizePx, sizePx, TextureFormat.RGBA32, false)
            {
                name = $"VisionOsIcon_{icon}",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            Color32[] pixels = new Color32[sizePx * sizePx];
            float feather = 1.8f / sizePx;

            for (int y = 0; y < sizePx; y++)
            {
                float py = (y + 0.5f) / sizePx;
                int row = y * sizePx;
                for (int x = 0; x < sizePx; x++)
                {
                    float px = (x + 0.5f) / sizePx;
                    float d = EvaluateIconSdf(icon, new Vector2(px, py));
                    float alpha = Mathf.Clamp01((-d + feather * 0.5f) / feather);
                    pixels[row + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, sizePx, sizePx), new Vector2(0.5f, 0.5f), 100f);
            sprite.name = $"VisionOsIconSprite_{icon}";
            RuntimeIconCache[icon] = sprite;
            return sprite;
        }

        private static float EvaluateIconSdf(SpatialIcon icon, Vector2 p)
        {
            Vector2 c = p - new Vector2(0.5f, 0.5f);
            switch (icon)
            {
                case SpatialIcon.Play:
                    return SdTriangle(p, new Vector2(0.30f, 0.18f), new Vector2(0.82f, 0.50f), new Vector2(0.30f, 0.82f));

                case SpatialIcon.Pause:
                {
                    float l = SdRoundedBox(p - new Vector2(0.34f, 0.50f), new Vector2(0.09f, 0.28f), 0.03f);
                    float r = SdRoundedBox(p - new Vector2(0.66f, 0.50f), new Vector2(0.09f, 0.28f), 0.03f);
                    return Mathf.Min(l, r);
                }

                case SpatialIcon.Stop:
                    return SdRoundedBox(c, new Vector2(0.24f, 0.24f), 0.06f);

                case SpatialIcon.Rewind15:
                {
                    float t1 = SdTriangle(p, new Vector2(0.48f, 0.24f), new Vector2(0.18f, 0.50f), new Vector2(0.48f, 0.76f));
                    float t2 = SdTriangle(p, new Vector2(0.80f, 0.24f), new Vector2(0.50f, 0.50f), new Vector2(0.80f, 0.76f));
                    return Mathf.Min(t1, t2);
                }

                case SpatialIcon.Forward15:
                {
                    float t1 = SdTriangle(p, new Vector2(0.20f, 0.24f), new Vector2(0.50f, 0.50f), new Vector2(0.20f, 0.76f));
                    float t2 = SdTriangle(p, new Vector2(0.52f, 0.24f), new Vector2(0.82f, 0.50f), new Vector2(0.52f, 0.76f));
                    return Mathf.Min(t1, t2);
                }

                case SpatialIcon.Home:
                {
                    float roofL = SdSegment(p, new Vector2(0.16f, 0.48f), new Vector2(0.50f, 0.80f)) - 0.045f;
                    float roofR = SdSegment(p, new Vector2(0.50f, 0.80f), new Vector2(0.84f, 0.48f)) - 0.045f;
                    float bodyOuter = SdRoundedBox(p - new Vector2(0.50f, 0.36f), new Vector2(0.24f, 0.19f), 0.04f);
                    float bodyInner = SdRoundedBox(p - new Vector2(0.50f, 0.34f), new Vector2(0.16f, 0.12f), 0.02f);
                    float body = Mathf.Max(bodyOuter, -bodyInner);
                    return Mathf.Min(Mathf.Min(roofL, roofR), body);
                }

                case SpatialIcon.Library:
                {
                    float b1 = SdRoundedBox(p - new Vector2(0.32f, 0.68f), new Vector2(0.12f, 0.12f), 0.035f);
                    float b2 = SdRoundedBox(p - new Vector2(0.68f, 0.68f), new Vector2(0.12f, 0.12f), 0.035f);
                    float b3 = SdRoundedBox(p - new Vector2(0.32f, 0.32f), new Vector2(0.12f, 0.12f), 0.035f);
                    float b4 = SdRoundedBox(p - new Vector2(0.68f, 0.32f), new Vector2(0.12f, 0.12f), 0.035f);
                    return Mathf.Min(Mathf.Min(b1, b2), Mathf.Min(b3, b4));
                }

                case SpatialIcon.Depth3D:
                {
                    Vector2 top = new Vector2(0.50f, 0.82f);
                    Vector2 right = new Vector2(0.78f, 0.66f);
                    Vector2 botRight = new Vector2(0.78f, 0.34f);
                    Vector2 bot = new Vector2(0.50f, 0.18f);
                    Vector2 botLeft = new Vector2(0.22f, 0.34f);
                    Vector2 left = new Vector2(0.22f, 0.66f);
                    Vector2 mid = new Vector2(0.50f, 0.50f);
                    float w = 0.036f;
                    float d = SdSegment(p, top, right) - w;
                    d = Mathf.Min(d, SdSegment(p, right, botRight) - w);
                    d = Mathf.Min(d, SdSegment(p, botRight, bot) - w);
                    d = Mathf.Min(d, SdSegment(p, bot, botLeft) - w);
                    d = Mathf.Min(d, SdSegment(p, botLeft, left) - w);
                    d = Mathf.Min(d, SdSegment(p, left, top) - w);
                    d = Mathf.Min(d, SdSegment(p, left, mid) - w * 0.85f);
                    d = Mathf.Min(d, SdSegment(p, right, mid) - w * 0.85f);
                    d = Mathf.Min(d, SdSegment(p, mid, bot) - w * 0.85f);
                    return d;
                }

                case SpatialIcon.Settings:
                {
                    float t1 = SdSegment(p, new Vector2(0.18f, 0.72f), new Vector2(0.82f, 0.72f)) - 0.032f;
                    float t2 = SdSegment(p, new Vector2(0.18f, 0.50f), new Vector2(0.82f, 0.50f)) - 0.032f;
                    float t3 = SdSegment(p, new Vector2(0.18f, 0.28f), new Vector2(0.82f, 0.28f)) - 0.032f;
                    float k1 = Vector2.Distance(p, new Vector2(0.36f, 0.72f)) - 0.075f;
                    float k2 = Vector2.Distance(p, new Vector2(0.66f, 0.50f)) - 0.075f;
                    float k3 = Vector2.Distance(p, new Vector2(0.42f, 0.28f)) - 0.075f;
                    return Mathf.Min(Mathf.Min(t1, t2), Mathf.Min(t3, Mathf.Min(k1, Mathf.Min(k2, k3))));
                }

                case SpatialIcon.Browser:
                {
                    float ring = Mathf.Abs(c.magnitude - 0.30f) - 0.036f;
                    float eq = Mathf.Max(Mathf.Abs(c.y) - 0.028f, c.magnitude - 0.30f);
                    float mer = Mathf.Abs(new Vector2(c.x * 1.9f, c.y).magnitude - 0.30f) - 0.032f;
                    mer = Mathf.Max(mer, c.magnitude - 0.31f);
                    return Mathf.Min(ring, Mathf.Min(eq, mer));
                }

                case SpatialIcon.Theater:
                {
                    float outer = SdRoundedBox(p - new Vector2(0.50f, 0.54f), new Vector2(0.34f, 0.21f), 0.055f);
                    float inner = SdRoundedBox(p - new Vector2(0.50f, 0.54f), new Vector2(0.26f, 0.135f), 0.025f);
                    float frame = Mathf.Max(outer, -inner);
                    float stand = SdRoundedBox(p - new Vector2(0.50f, 0.24f), new Vector2(0.16f, 0.032f), 0.015f);
                    return Mathf.Min(frame, stand);
                }

                case SpatialIcon.Back:
                {
                    float u = SdSegment(p, new Vector2(0.62f, 0.78f), new Vector2(0.34f, 0.50f)) - 0.048f;
                    float l = SdSegment(p, new Vector2(0.34f, 0.50f), new Vector2(0.62f, 0.22f)) - 0.048f;
                    return Mathf.Min(u, l);
                }

                case SpatialIcon.Forward:
                {
                    float u = SdSegment(p, new Vector2(0.38f, 0.78f), new Vector2(0.66f, 0.50f)) - 0.048f;
                    float l = SdSegment(p, new Vector2(0.66f, 0.50f), new Vector2(0.38f, 0.22f)) - 0.048f;
                    return Mathf.Min(u, l);
                }

                case SpatialIcon.Reload:
                {
                    float ang = Mathf.Atan2(c.y, c.x);
                    float ring = Mathf.Abs(c.magnitude - 0.27f) - 0.042f;
                    if (ang > 0.15f && ang < 1.15f)
                        ring = 0.2f;
                    float arrow = SdTriangle(p, new Vector2(0.76f, 0.64f), new Vector2(0.58f, 0.80f), new Vector2(0.84f, 0.82f));
                    return Mathf.Min(ring, arrow);
                }

                case SpatialIcon.Close:
                {
                    float d1 = SdSegment(p, new Vector2(0.26f, 0.26f), new Vector2(0.74f, 0.74f)) - 0.048f;
                    float d2 = SdSegment(p, new Vector2(0.26f, 0.74f), new Vector2(0.74f, 0.26f)) - 0.048f;
                    return Mathf.Min(d1, d2);
                }

                case SpatialIcon.Keyboard:
                {
                    float outer = SdRoundedBox(c, new Vector2(0.36f, 0.22f), 0.05f);
                    float inner = SdRoundedBox(c, new Vector2(0.29f, 0.15f), 0.025f);
                    float frame = Mathf.Max(outer, -inner);
                    float keys = SdRoundedBox(p - new Vector2(0.50f, 0.43f), new Vector2(0.18f, 0.032f), 0.014f);
                    float dot1 = SdRoundedBox(p - new Vector2(0.36f, 0.56f), new Vector2(0.05f, 0.032f), 0.012f);
                    float dot2 = SdRoundedBox(p - new Vector2(0.50f, 0.56f), new Vector2(0.05f, 0.032f), 0.012f);
                    float dot3 = SdRoundedBox(p - new Vector2(0.64f, 0.56f), new Vector2(0.05f, 0.032f), 0.012f);
                    return Mathf.Min(frame, Mathf.Min(keys, Mathf.Min(dot1, Mathf.Min(dot2, dot3))));
                }

                case SpatialIcon.Expand:
                {
                    float b1 = SdSegment(p, new Vector2(0.22f, 0.62f), new Vector2(0.22f, 0.78f)) - 0.042f;
                    float b2 = SdSegment(p, new Vector2(0.22f, 0.78f), new Vector2(0.38f, 0.78f)) - 0.042f;
                    float b3 = SdSegment(p, new Vector2(0.78f, 0.38f), new Vector2(0.78f, 0.22f)) - 0.042f;
                    float b4 = SdSegment(p, new Vector2(0.78f, 0.22f), new Vector2(0.62f, 0.22f)) - 0.042f;
                    return Mathf.Min(Mathf.Min(b1, b2), Mathf.Min(b3, b4));
                }

                case SpatialIcon.Sound:
                {
                    float body = SdRoundedBox(p - new Vector2(0.28f, 0.50f), new Vector2(0.08f, 0.10f), 0.02f);
                    float cone = SdTriangle(p, new Vector2(0.28f, 0.50f), new Vector2(0.52f, 0.74f), new Vector2(0.52f, 0.26f));
                    float wave = Mathf.Abs(Vector2.Distance(p, new Vector2(0.54f, 0.50f)) - 0.16f) - 0.032f;
                    if (p.x < 0.60f || Mathf.Abs(p.y - 0.50f) > 0.15f) wave = 0.2f;
                    return Mathf.Min(Mathf.Min(body, cone), wave);
                }

                case SpatialIcon.ThreeDots:
                {
                    float d1 = Vector2.Distance(p, new Vector2(0.24f, 0.50f)) - 0.078f;
                    float d2 = Vector2.Distance(p, new Vector2(0.50f, 0.50f)) - 0.078f;
                    float d3 = Vector2.Distance(p, new Vector2(0.76f, 0.50f)) - 0.078f;
                    return Mathf.Min(d1, Mathf.Min(d2, d3));
                }

                case SpatialIcon.Bookmarks:
                {
                    float body = SdRoundedBox(p - new Vector2(0.50f, 0.52f), new Vector2(0.22f, 0.30f), 0.05f);
                    float notch = SdTriangle(p, new Vector2(0.28f, 0.18f), new Vector2(0.50f, 0.38f), new Vector2(0.72f, 0.18f));
                    return Mathf.Max(body, -notch);
                }

                default:
                    return c.magnitude - 0.25f;
            }
        }

        private static float SdRoundedBox(Vector2 p, Vector2 b, float r)
        {
            Vector2 q = new Vector2(Mathf.Abs(p.x) - (b.x - r), Mathf.Abs(p.y) - (b.y - r));
            return new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
        }

        private static float SdSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 pa = p - a;
            Vector2 ba = b - a;
            float h = Mathf.Clamp01(Vector2.Dot(pa, ba) / Mathf.Max(1e-5f, Vector2.Dot(ba, ba)));
            return (pa - ba * h).magnitude;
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
        /// Configures TextMeshPro SDF labels for razor-sharp VR legibility over clear translucent glass:
        /// no drop-shadow or outline, automatically switching white text to crisp black over high-white-contrast areas.
        /// </summary>
        public static void ApplyCrispTypography(TMP_Text tmp)
        {
            if (tmp == null)
                return;

            tmp.extraPadding = true;
            tmp.fontStyle = FontStyles.Normal;
            tmp.characterSpacing = 0.35f;

            if (tmp.font != null && tmp.font.material != null)
            {
                if (_crispTmpFontMaterial == null || _crispTmpFontMaterial.mainTexture != tmp.font.material.mainTexture)
                {
                    _crispTmpFontMaterial = new Material(tmp.font.material) { name = "VisionOsAdaptiveSDF_Mat" };

                    Shader adaptiveShader = Resources.Load<Shader>(AdaptiveTmpShaderResourcePath) ?? Shader.Find(AdaptiveTmpShaderName);
                    if (adaptiveShader != null)
                        _crispTmpFontMaterial.shader = adaptiveShader;

                    _crispTmpFontMaterial.DisableKeyword("OUTLINE_ON");
                    _crispTmpFontMaterial.DisableKeyword("UNDERLAY_ON");
                    _crispTmpFontMaterial.DisableKeyword("UNDERLAY_INNER");

                    if (_crispTmpFontMaterial.HasProperty(FaceDilateId))
                        _crispTmpFontMaterial.SetFloat(FaceDilateId, 0.01f);
                    if (_crispTmpFontMaterial.HasProperty(AdaptiveBgThresholdId))
                        _crispTmpFontMaterial.SetVector(AdaptiveBgThresholdId, new Vector4(0.64f, 0.74f, 0f, 0f));
                    if (_crispTmpFontMaterial.HasProperty(DarkInkColorId))
                        _crispTmpFontMaterial.SetColor(DarkInkColorId, new Color(0.03f, 0.035f, 0.05f, 1.0f));
                }

                tmp.fontSharedMaterial = _crispTmpFontMaterial;
            }
        }
    }
}
