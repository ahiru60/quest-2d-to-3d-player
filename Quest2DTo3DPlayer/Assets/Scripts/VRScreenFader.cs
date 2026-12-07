using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Quest2DTo3D
{
    /// <summary>
    /// Stereo-safe VR black fade overlay attached to the Main Camera.
    /// Renders an unlit overlay sphere around the eye with ZTest Always during transitions,
    /// and disables its MeshRenderer completely at alpha == 0 for zero Quest GPU overhead.
    /// </summary>
    public class VRScreenFader : MonoBehaviour
    {
        [SerializeField] private Color fadeColor = Color.black;
        [SerializeField] private float sphereRadius = 0.22f;

        private GameObject _fadeSphere;
        private MeshRenderer _renderer;
        private Material _material;
        private Shader _overrideShader;
        private MaterialPropertyBlock _mpb;
        private float _currentAlpha;

        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public float CurrentAlpha => _currentAlpha;
        public bool IsOpaque => _currentAlpha >= 0.995f;

        public static VRScreenFader GetOrCreate(Camera cam, Shader overrideShader = null)
        {
            if (cam == null)
                cam = Camera.main;
            if (cam == null)
                return null;

            var fader = cam.GetComponent<VRScreenFader>();
            if (fader == null)
                fader = cam.gameObject.AddComponent<VRScreenFader>();
            if (overrideShader != null)
                fader._overrideShader = overrideShader;
            fader.EnsureOverlayCreated();
            return fader;
        }

        private void Awake()
        {
            EnsureOverlayCreated();
            SetAlpha(0f);
        }

        private void EnsureOverlayCreated()
        {
            if (_fadeSphere != null && _renderer != null && _material != null)
                return;

            Transform existing = transform.Find("VRScreenFade_Overlay");
            if (existing != null)
            {
                _fadeSphere = existing.gameObject;
                _renderer = _fadeSphere.GetComponent<MeshRenderer>();
            }
            else
            {
                _fadeSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                _fadeSphere.name = "VRScreenFade_Overlay";
                _fadeSphere.transform.SetParent(transform, false);
                _fadeSphere.transform.localPosition = Vector3.zero;
                _fadeSphere.transform.localRotation = Quaternion.identity;
                _fadeSphere.transform.localScale = Vector3.one * (sphereRadius * 2f);

                // Remove collider so it never interferes with raycasts or screen collision checks
                var col = _fadeSphere.GetComponent<Collider>();
                if (col != null)
                {
                    if (Application.isPlaying) Destroy(col);
                    else DestroyImmediate(col);
                }

                _renderer = _fadeSphere.GetComponent<MeshRenderer>();
            }

            Shader shader = _overrideShader != null ? _overrideShader : Shader.Find("Quest2DTo3D/VRScreenFade");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Unlit");

            _material = new Material(shader) { name = "RuntimeVRScreenFadeMat" };
            if (shader != null && shader.name != "Quest2DTo3D/VRScreenFade")
            {
                _material.SetFloat("_Surface", 1f);
                _material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                _material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                _material.SetFloat("_ZWrite", 0f);
                _material.renderQueue = (int)RenderQueue.Overlay + 100;
            }

            if (_renderer != null)
            {
                _renderer.sharedMaterial = _material;
                _renderer.shadowCastingMode = ShadowCastingMode.Off;
                _renderer.receiveShadows = false;
                _renderer.lightProbeUsage = LightProbeUsage.Off;
                _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                _renderer.allowOcclusionWhenDynamic = false;
            }

            _mpb ??= new MaterialPropertyBlock();
        }

        public void SetAlpha(float alpha)
        {
            EnsureOverlayCreated();
            _currentAlpha = Mathf.Clamp01(alpha);

            if (_renderer == null)
                return;

            bool visible = _currentAlpha > 0.002f;
            _renderer.enabled = visible;
            if (!visible)
                return;

            Color c = new Color(fadeColor.r, fadeColor.g, fadeColor.b, _currentAlpha);
            _mpb ??= new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_mpb);
            _mpb.SetColor(ColorId, c);
            _mpb.SetColor(BaseColorId, c);
            _renderer.SetPropertyBlock(_mpb);
        }

        public IEnumerator FadeTo(float targetAlpha, float duration)
        {
            EnsureOverlayCreated();
            float startAlpha = _currentAlpha;
            targetAlpha = Mathf.Clamp01(targetAlpha);

            if (duration <= 0.01f)
            {
                SetAlpha(targetAlpha);
                yield break;
            }

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                // Smoothstep ease for comfortable VR fade
                float smooth = t * t * (3f - 2f * t);
                SetAlpha(Mathf.Lerp(startAlpha, targetAlpha, smooth));
                yield return null;
            }

            SetAlpha(targetAlpha);
        }

        public IEnumerator FadeOut(float duration = 0.28f) => FadeTo(1f, duration);
        public IEnumerator FadeIn(float duration = 0.34f) => FadeTo(0f, duration);

        private void OnDestroy()
        {
            if (_material != null)
            {
                Destroy(_material);
                _material = null;
            }
        }
    }
}
