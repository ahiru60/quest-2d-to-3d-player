using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Shared visionOS-inspired dark smoked spatial glass palette, material factory,
    /// and crisp SDF typography helper for Cinema HUD and Browser UI.
    /// Calibrated for razor-sharp edges, high-contrast legibility, and zero white washout.
    /// </summary>
    public static class VisionOsGlassStyle
    {
        public const string ShaderName = "Quest2DTo3D/VisionOsGlassUI";

        // Smoked dark obsidian/slate spatial glass palette (deep contrast, never all-white!)
        public static readonly Color PanelGlassBg        = new Color(0.032f, 0.044f, 0.068f, 0.82f);
        public static readonly Color StatusCapsuleBg     = new Color(0.022f, 0.032f, 0.052f, 0.86f);
        public static readonly Color PillNeutralBg       = new Color(0.072f, 0.095f, 0.135f, 0.84f);
        public static readonly Color PillActiveTealBg    = new Color(0.065f, 0.380f, 0.350f, 0.90f);
        public static readonly Color PillActiveBlueBg    = new Color(0.085f, 0.310f, 0.580f, 0.90f);
        public static readonly Color PillInactiveDarkBg  = new Color(0.048f, 0.062f, 0.092f, 0.86f);
        public static readonly Color PillDangerBg        = new Color(0.500f, 0.135f, 0.185f, 0.90f);
        public static readonly Color PillAmberBg         = new Color(0.460f, 0.310f, 0.105f, 0.90f);
        public static readonly Color PillNightIndigoBg   = new Color(0.115f, 0.195f, 0.440f, 0.90f);
        public static readonly Color PillLateNightBg     = new Color(0.165f, 0.115f, 0.340f, 0.90f);
        public static readonly Color AddressBarBg        = new Color(0.024f, 0.034f, 0.056f, 0.88f);
        public static readonly Color SliderTrackBg       = new Color(0.085f, 0.112f, 0.160f, 0.82f);
        public static readonly Color SliderFillBg        = new Color(0.240f, 0.720f, 0.940f, 0.95f);
        public static readonly Color SliderKnobBg        = new Color(0.920f, 0.960f, 1.000f, 0.98f);
        public static readonly Color GrabBarIdleBg       = new Color(0.580f, 0.660f, 0.780f, 0.72f);
        public static readonly Color GrabBarHoverBg      = new Color(0.450f, 0.860f, 1.000f, 0.96f);
        public static readonly Color GrabBarActiveBg     = new Color(1.000f, 0.840f, 0.360f, 0.98f);
        public static readonly Color DividerLineColor    = new Color(0.760f, 0.840f, 0.960f, 0.24f);
        public static readonly Color PrimaryTextColor    = new Color(0.965f, 0.980f, 1.000f, 1.00f);
        public static readonly Color SecondaryTextColor  = new Color(0.780f, 0.855f, 0.950f, 0.98f);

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

        private static readonly Dictionary<string, Material> RuntimeMaterialCache = new Dictionary<string, Material>();
        private static Material _crispTmpFontMaterial;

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
            float backdropBlend = 0.88f)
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
                ior, envReflect, vibrancy, backdropBlend);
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
            float backdropBlend = 0.88f)
        {
            if (mat == null)
                return;

            mat.SetVector(RectParamsId, new Vector4(width, height, cornerRadius, borderPx));
            mat.SetVector(GlassParamsId, new Vector4(rimIntensity, sheenIntensity, frostAmount, innerGlow));
            mat.SetColor(RimColorId, new Color(0.86f, 0.92f, 1.0f, 1.0f));
            mat.SetVector(RefractParamsId, new Vector4(refractThickness, bevelSlope, blurRadius, dispersion));
            mat.SetVector(GlassOpticsId, new Vector4(ior, envReflect, vibrancy, backdropBlend));
        }

        /// <summary>
        /// Gets or creates a cached runtime dark smoked glass material for dynamic UI.
        /// </summary>
        public static Material GetOrCreateRuntimeMaterial(
            Shader shader,
            float width,
            float height,
            float cornerRadius,
            float borderPx = 1.35f,
            float rimIntensity = 0.58f,
            float sheenIntensity = 0.10f,
            float frostAmount = 0.008f,
            float innerGlow = 0.08f)
        {
            int qw = Mathf.RoundToInt(width);
            int qh = Mathf.RoundToInt(height);
            int qr = Mathf.RoundToInt(cornerRadius * 10f);
            int qb = Mathf.RoundToInt(borderPx * 10f);
            string key = $"dark_{qw}x{qh}_r{qr}_b{qb}";

            if (RuntimeMaterialCache.TryGetValue(key, out Material cached) && cached != null)
                return cached;

            bool isLargePanel = width >= 600f && height >= 100f;
            Material mat = CreateMaterial(
                shader, width, height, cornerRadius, borderPx,
                rimIntensity, sheenIntensity, frostAmount, innerGlow,
                refractThickness: isLargePanel ? 0.24f : 0.14f,
                bevelSlope: isLargePanel ? 1.65f : 1.35f,
                blurRadius: isLargePanel ? 0.0055f : 0.0036f,
                dispersion: isLargePanel ? 0.24f : 0.18f,
                ior: 1.50f,
                envReflect: isLargePanel ? 0.16f : 0.18f,
                vibrancy: 1.08f,
                backdropBlend: isLargePanel ? 0.88f : 0.78f);

            if (mat != null)
            {
                mat.name = $"RuntimeVisionOsDarkGlass_{key}";
                RuntimeMaterialCache[key] = mat;
            }
            return mat;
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
                        _crispTmpFontMaterial.SetColor(UnderlayColorId, new Color(0f, 0f, 0f, 0.52f));
                    if (_crispTmpFontMaterial.HasProperty(UnderlayOffsetXId))
                        _crispTmpFontMaterial.SetFloat(UnderlayOffsetXId, 0f);
                    if (_crispTmpFontMaterial.HasProperty(UnderlayOffsetYId))
                        _crispTmpFontMaterial.SetFloat(UnderlayOffsetYId, -0.28f);
                    if (_crispTmpFontMaterial.HasProperty(UnderlayDilateId))
                        _crispTmpFontMaterial.SetFloat(UnderlayDilateId, 0.0f);
                    if (_crispTmpFontMaterial.HasProperty(UnderlaySoftnessId))
                        _crispTmpFontMaterial.SetFloat(UnderlaySoftnessId, 0.10f);
                }

                tmp.fontSharedMaterial = _crispTmpFontMaterial;
            }
        }
    }
}
