using UnityEngine;
using UnityEngine.Rendering;

namespace Quest2DTo3D
{
    /// <summary>
    /// Individual corner handle tag + hover/active visual feedback on CurvedCinemaScreen.
    /// </summary>
    public class ScreenCornerGripHandle : MonoBehaviour
    {
        public CurvedCinemaScreen Screen { get; internal set; }
        public int CornerIndex { get; internal set; }

        private MeshRenderer _renderer;
        private MaterialPropertyBlock _mpb;
        private Vector3 _baseScale = Vector3.one;
        private bool _isHovered;
        private bool _isDragging;
        private float _visibilityAlpha = 0f;

        public bool IsInteracting => _isHovered || _isDragging;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int RimColorId = Shader.PropertyToID("_RimColor");

        private static readonly Color IdleColor = VisionOsGlassStyle.SurfaceContainerHighBg;
        private static readonly Color HoverColor = VisionOsGlassStyle.PrimaryTintBg;
        private static readonly Color ActiveColor = VisionOsGlassStyle.SecondaryContainerGold;

        private static readonly Color IdleRim = VisionOsGlassStyle.GlassRimIce;
        private static readonly Color HoverRim = VisionOsGlassStyle.GlassRimCyan;
        private static readonly Color ActiveRim = VisionOsGlassStyle.GlassRimGold;

        public void Initialize(CurvedCinemaScreen screen, int cornerIndex, MeshRenderer renderer)
        {
            Screen = screen;
            CornerIndex = cornerIndex;
            _renderer = renderer;
            _baseScale = transform.localScale;
            _mpb = new MaterialPropertyBlock();
            ApplyVisualState();
        }

        public void SetBaseScale(Vector3 newBaseScale)
        {
            _baseScale = newBaseScale;
            ApplyVisualState();
        }

        public void SetVisibilityAlpha(float alpha)
        {
            float clamped = Mathf.Clamp01(alpha);
            bool shouldRender = clamped > 0.002f;
            if (Mathf.Abs(_visibilityAlpha - clamped) < 0.002f &&
                (_renderer == null || _renderer.enabled == shouldRender))
                return;
            _visibilityAlpha = clamped;
            ApplyVisualState();
        }

        public void SetHovered(bool hovered)
        {
            if (_isHovered == hovered)
                return;
            _isHovered = hovered;
            if (hovered)
                SpatialUiAudio.PlayHover(transform.position);
            ApplyVisualState();
        }

        public void SetDragging(bool dragging)
        {
            if (_isDragging == dragging)
                return;
            _isDragging = dragging;
            SpatialUiAudio.PlayClick(transform.position);
            ApplyVisualState();
        }

        private void ApplyVisualState()
        {
            Color targetCol = _isDragging ? ActiveColor : (_isHovered ? HoverColor : IdleColor);
            Color targetRim = _isDragging ? ActiveRim : (_isHovered ? HoverRim : IdleRim);
            targetCol.a *= _visibilityAlpha;
            float scaleMult = _isDragging ? 1.24f : (_isHovered ? 1.14f : 1.0f);
            transform.localScale = _baseScale * scaleMult;

            if (_renderer != null)
            {
                bool visible = _visibilityAlpha > 0.002f;
                _renderer.enabled = visible;
                if (visible)
                {
                    if (_mpb == null) _mpb = new MaterialPropertyBlock();
                    _renderer.GetPropertyBlock(_mpb);
                    _mpb.SetColor(BaseColorId, targetCol);
                    _mpb.SetColor(ColorId, targetCol);
                    _mpb.SetColor(RimColorId, targetRim);
                    _renderer.SetPropertyBlock(_mpb);
                }
            }
        }
    }

    /// <summary>
    /// Sleek external visionOS-style grab bar handle floating below CurvedCinemaScreen
    /// for moving/repositioning the screen without accidentally grabbing the screen surface.
    /// </summary>
    public class ScreenMoveBarHandle : MonoBehaviour
    {
        public CurvedCinemaScreen Screen { get; internal set; }

        private MeshRenderer _renderer;
        private MaterialPropertyBlock _mpb;
        private Vector3 _baseScale = Vector3.one;
        private bool _isHovered;
        private bool _isDragging;
        private float _visibilityAlpha = 0f;

        public bool IsInteracting => _isHovered || _isDragging;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int RimColorId = Shader.PropertyToID("_RimColor");

        private static readonly Color IdleColor = VisionOsGlassStyle.SurfaceContainerHighBg;
        private static readonly Color HoverColor = VisionOsGlassStyle.PrimaryTintBg;
        private static readonly Color ActiveColor = VisionOsGlassStyle.SecondaryContainerGold;

        private static readonly Color IdleRim = VisionOsGlassStyle.GlassRimIce;
        private static readonly Color HoverRim = VisionOsGlassStyle.GlassRimCyan;
        private static readonly Color ActiveRim = VisionOsGlassStyle.GlassRimGold;

        public void Initialize(CurvedCinemaScreen screen, MeshRenderer renderer)
        {
            Screen = screen;
            _renderer = renderer;
            _baseScale = transform.localScale;
            _mpb = new MaterialPropertyBlock();
            ApplyVisualState();
        }

        public void SetBaseScale(Vector3 newBaseScale)
        {
            _baseScale = newBaseScale;
            ApplyVisualState();
        }

        public void SetVisibilityAlpha(float alpha)
        {
            float clamped = Mathf.Clamp01(alpha);
            bool shouldRender = clamped > 0.002f;
            if (Mathf.Abs(_visibilityAlpha - clamped) < 0.002f &&
                (_renderer == null || _renderer.enabled == shouldRender))
                return;
            _visibilityAlpha = clamped;
            ApplyVisualState();
        }

        public void SetHovered(bool hovered)
        {
            if (_isHovered == hovered)
                return;
            _isHovered = hovered;
            if (hovered)
                SpatialUiAudio.PlayHover(transform.position);
            ApplyVisualState();
        }

        public void SetDragging(bool dragging)
        {
            if (_isDragging == dragging)
                return;
            _isDragging = dragging;
            SpatialUiAudio.PlayClick(transform.position);
            ApplyVisualState();
        }

        private void ApplyVisualState()
        {
            Color targetCol = _isDragging ? ActiveColor : (_isHovered ? HoverColor : IdleColor);
            Color targetRim = _isDragging ? ActiveRim : (_isHovered ? HoverRim : IdleRim);
            targetCol.a *= _visibilityAlpha;
            float scaleMult = _isDragging ? 1.12f : (_isHovered ? 1.07f : 1.0f);
            transform.localScale = _baseScale * scaleMult;

            if (_renderer != null)
            {
                bool visible = _visibilityAlpha > 0.002f;
                _renderer.enabled = visible;
                if (visible)
                {
                    if (_mpb == null) _mpb = new MaterialPropertyBlock();
                    _renderer.GetPropertyBlock(_mpb);
                    _mpb.SetColor(BaseColorId, targetCol);
                    _mpb.SetColor(ColorId, targetCol);
                    _mpb.SetColor(RimColorId, targetRim);
                    _renderer.SetPropertyBlock(_mpb);
                }
            }
        }
    }

    /// <summary>
    /// Spawns 4 sleek visionOS-style curved L-bracket corner grips and a centered external bottom
    /// Move Bar pill around CurvedCinemaScreen that track curvature, aspect ratio, and scale automatically.
    /// Grabbing any corner grip resizes the screen; grabbing the external bottom bar moves the screen.
    /// </summary>
    [RequireComponent(typeof(CurvedCinemaScreen))]
    public class ScreenCornerGrips : MonoBehaviour
    {
        [SerializeField] private float bracketArcRadius = 0.24f;
        [SerializeField] private float bracketThickness = 0.044f;
        [SerializeField] private float cornerOffsetMeters = 0.085f;
        [SerializeField] private float colliderRadius = 0.28f;

        [Header("External Screen Move Bar")]
        [SerializeField] private float moveBarWidth = 1.25f;
        [SerializeField] private float moveBarHeight = 0.062f;
        [SerializeField] private float moveBarVerticalOffset = 0.19f;

        [Header("Auto-Hide Visibility")]
        [SerializeField] private float fadeInDuration = 0.20f;
        [SerializeField] private float hideDelayAfterPointerLeaves = 0.60f;
        [SerializeField] private float fadeOutDuration = 2.40f;

        private CurvedCinemaScreen _screen;
        private readonly ScreenCornerGripHandle[] _handles = new ScreenCornerGripHandle[4];
        private ScreenMoveBarHandle _moveBarHandle;
        private Mesh _bracketMesh;
        private Mesh _moveBarMesh;
        private Material _bracketMaterial;
        private Material _moveBarMaterial;
        private bool _pointerOnScreenThisFrame;
        private float _timeSincePointerLeft = 999f;
        private float _currentVisibilityAlpha = 0f;

        // Corner definitions: (u, v, zRotationDegrees for curved L-bracket facing outward)
        private static readonly (string name, float u, float v, float zRot)[] CornerSpecs =
        {
            ("CornerGrip_BottomLeft",  0f, 0f, 180f),
            ("CornerGrip_BottomRight", 1f, 0f, 270f),
            ("CornerGrip_TopRight",    1f, 1f, 0f),
            ("CornerGrip_TopLeft",     0f, 1f, 90f)
        };

        private void Awake()
        {
            _screen = GetComponent<CurvedCinemaScreen>();
            EnsureGripsCreated();
            UpdateGripTransforms();
            ApplyVisibilityToHandles(_currentVisibilityAlpha);
        }

        public bool IsVisible => _currentVisibilityAlpha > 0.005f;

        public void NotifyPointerOnScreen()
        {
            _pointerOnScreenThisFrame = true;
        }

        private void LateUpdate()
        {
            bool anyHandleInteracting = (_moveBarHandle != null && _moveBarHandle.IsInteracting) ||
                                        (_screen != null && _screen.IsBeingMoved);
            if (!anyHandleInteracting)
            {
                for (int i = 0; i < _handles.Length; i++)
                {
                    if (_handles[i] != null && _handles[i].IsInteracting)
                    {
                        anyHandleInteracting = true;
                        break;
                    }
                }
            }

            bool pointerActive = _pointerOnScreenThisFrame || anyHandleInteracting;
            _pointerOnScreenThisFrame = false;

            float prevAlpha = _currentVisibilityAlpha;
            float dt = Time.unscaledDeltaTime;
            if (pointerActive)
            {
                _timeSincePointerLeft = 0f;
                float step = fadeInDuration > 0.001f ? dt / fadeInDuration : 1f;
                _currentVisibilityAlpha = Mathf.MoveTowards(_currentVisibilityAlpha, 1f, step);
            }
            else if (_currentVisibilityAlpha > 0f)
            {
                _timeSincePointerLeft += dt;
                if (_timeSincePointerLeft >= hideDelayAfterPointerLeaves)
                {
                    float step = fadeOutDuration > 0.001f ? dt / fadeOutDuration : 1f;
                    _currentVisibilityAlpha = Mathf.MoveTowards(_currentVisibilityAlpha, 0f, step);
                }
            }

            if (Mathf.Abs(_currentVisibilityAlpha - prevAlpha) > 0.0001f)
                ApplyVisibilityToHandles(_currentVisibilityAlpha);
        }

        private void ApplyVisibilityToHandles(float alpha)
        {
            bool wallSnapped = _screen != null && _screen.IsWallSnapped;
            for (int i = 0; i < _handles.Length; i++)
            {
                if (_handles[i] == null) continue;
                bool shouldBeActive = !wallSnapped;
                if (_handles[i].gameObject.activeSelf != shouldBeActive)
                    _handles[i].gameObject.SetActive(shouldBeActive);
                if (shouldBeActive)
                    _handles[i].SetVisibilityAlpha(alpha);
                else
                    _handles[i].SetVisibilityAlpha(0f);
            }
            _moveBarHandle?.SetVisibilityAlpha(alpha);
        }

        private void OnEnable()
        {
            if (_screen == null) _screen = GetComponent<CurvedCinemaScreen>();
            if (_screen != null)
            {
                _screen.OnMeshRebuilt += UpdateGripTransforms;
                _screen.OnWallSnapChanged += HandleWallSnapChanged;
            }
            UpdateGripTransforms();
        }

        private void OnDisable()
        {
            if (_screen != null)
            {
                _screen.OnMeshRebuilt -= UpdateGripTransforms;
                _screen.OnWallSnapChanged -= HandleWallSnapChanged;
            }
        }

        private void HandleWallSnapChanged(bool isSnapped, bool triggeredManually)
        {
            UpdateGripTransforms();
            ApplyVisibilityToHandles(_currentVisibilityAlpha);
        }

        private void OnDestroy()
        {
            if (_bracketMesh != null) Destroy(_bracketMesh);
            if (_moveBarMesh != null) Destroy(_moveBarMesh);
            if (_bracketMaterial != null) Destroy(_bracketMaterial);
            if (_moveBarMaterial != null) Destroy(_moveBarMaterial);
        }

        private void EnsureGripsCreated()
        {
            if (_bracketMesh == null)
                _bracketMesh = BuildCurvedCornerBracketMesh(bracketArcRadius, bracketThickness, 10);
            if (_moveBarMesh == null)
                _moveBarMesh = BuildRoundedPillBarMesh(moveBarWidth, moveBarHeight, 8);

            if (_bracketMaterial == null || _moveBarMaterial == null)
            {
                Shader glassShader = Shader.Find(VisionOsGlassStyle.ShaderName);
                if (glassShader != null)
                {
                    if (_bracketMaterial == null)
                    {
                        _bracketMaterial = VisionOsGlassStyle.CreateMaterial(
                            glassShader,
                            width: 120f,
                            height: 18f,
                            cornerRadius: 9f,
                            borderPx: 1.5f,
                            rimIntensity: 0.90f,
                            sheenIntensity: 0.18f,
                            frostAmount: 0.012f,
                            innerGlow: 0.14f,
                            refractThickness: 0.22f,
                            bevelSlope: 1.60f,
                            blurRadius: 0.0038f,
                            dispersion: 0.30f,
                            ior: 1.48f,
                            envReflect: 0.30f,
                            vibrancy: 1.06f,
                            backdropBlend: 0.72f,
                            rimColor: VisionOsGlassStyle.GlassRimIce);
                        _bracketMaterial.name = "VisionOsScreenCornerGlassMat";
                        _bracketMaterial.renderQueue = (int)RenderQueue.Transparent + 12;
                    }

                    if (_moveBarMaterial == null)
                    {
                        float barAspect = Mathf.Clamp(moveBarWidth / Mathf.Max(0.01f, moveBarHeight), 4f, 32f);
                        float virtualH = 18f;
                        float virtualW = virtualH * barAspect;
                        _moveBarMaterial = VisionOsGlassStyle.CreateMaterial(
                            glassShader,
                            width: virtualW,
                            height: virtualH,
                            cornerRadius: virtualH * 0.5f,
                            borderPx: 1.5f,
                            rimIntensity: 0.90f,
                            sheenIntensity: 0.18f,
                            frostAmount: 0.012f,
                            innerGlow: 0.14f,
                            refractThickness: 0.22f,
                            bevelSlope: 1.60f,
                            blurRadius: 0.0038f,
                            dispersion: 0.30f,
                            ior: 1.48f,
                            envReflect: 0.30f,
                            vibrancy: 1.06f,
                            backdropBlend: 0.72f,
                            rimColor: VisionOsGlassStyle.GlassRimIce);
                        _moveBarMaterial.name = "VisionOsScreenMoveBarGlassMat";
                        _moveBarMaterial.renderQueue = (int)RenderQueue.Transparent + 12;
                    }
                }
                else
                {
                    Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
                    if (unlit == null) unlit = Shader.Find("Sprites/Default");
                    _bracketMaterial = new Material(unlit) { name = "ScreenCornerGripMat" };
                    _bracketMaterial.SetColor("_BaseColor", new Color(0.92f, 0.96f, 1.00f, 0.86f));
                    _bracketMaterial.SetFloat("_Cull", 0f);
                    _bracketMaterial.SetFloat("_Surface", 1f);
                    _bracketMaterial.SetFloat("_Blend", 0f);
                    _bracketMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                    _bracketMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                    _bracketMaterial.SetInt("_ZWrite", 0);
                    _bracketMaterial.renderQueue = (int)RenderQueue.Transparent + 10;
                    _bracketMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    _moveBarMaterial = new Material(_bracketMaterial) { name = "ScreenMoveBarMat" };
                }
            }

            for (int i = 0; i < 4; i++)
            {
                if (_handles[i] != null)
                    continue;

                Transform existing = transform.Find(CornerSpecs[i].name);
                GameObject go = existing != null ? existing.gameObject : new GameObject(CornerSpecs[i].name);
                go.transform.SetParent(transform, false);

                var mf = go.GetComponent<MeshFilter>();
                if (mf == null) mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = _bracketMesh;

                var mr = go.GetComponent<MeshRenderer>();
                if (mr == null) mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _bracketMaterial;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;

                var col = go.GetComponent<SphereCollider>();
                if (col == null) col = go.AddComponent<SphereCollider>();
                col.radius = colliderRadius;
                col.center = new Vector3(0.04f, 0.04f, 0f);

                var handle = go.GetComponent<ScreenCornerGripHandle>();
                if (handle == null) handle = go.AddComponent<ScreenCornerGripHandle>();
                handle.Initialize(_screen, i, mr);
                _handles[i] = handle;
            }

            // Ensure external bottom Move Bar pill handle exists outside the screen
            if (_moveBarHandle == null)
            {
                Transform existingBar = transform.Find("ScreenMoveBar");
                GameObject barGo = existingBar != null ? existingBar.gameObject : new GameObject("ScreenMoveBar");
                barGo.transform.SetParent(transform, false);

                var barMf = barGo.GetComponent<MeshFilter>();
                if (barMf == null) barMf = barGo.AddComponent<MeshFilter>();
                barMf.sharedMesh = _moveBarMesh;

                var barMr = barGo.GetComponent<MeshRenderer>();
                if (barMr == null) barMr = barGo.AddComponent<MeshRenderer>();
                barMr.sharedMaterial = _moveBarMaterial;
                barMr.shadowCastingMode = ShadowCastingMode.Off;
                barMr.receiveShadows = false;

                var barCol = barGo.GetComponent<BoxCollider>();
                if (barCol == null) barCol = barGo.AddComponent<BoxCollider>();
                // Generous hitbox for effortless VR controller & hand-tracking grabs
                barCol.size = new Vector3(moveBarWidth + 0.24f, moveBarHeight + 0.16f, 0.10f);
                barCol.center = Vector3.zero;

                var moveHandle = barGo.GetComponent<ScreenMoveBarHandle>();
                if (moveHandle == null) moveHandle = barGo.AddComponent<ScreenMoveBarHandle>();
                moveHandle.Initialize(_screen, barMr);
                _moveBarHandle = moveHandle;
            }
        }

        public void UpdateGripTransforms()
        {
            if (_screen == null)
                return;
            EnsureGripsCreated();

            bool wallSnapped = _screen.IsWallSnapped;
            float h = _screen.BaseHeight;
            float cornerInset = Mathf.Clamp(_screen.CornerRadius, 0.01f, 0.20f) * h;

            for (int i = 0; i < 4; i++)
            {
                if (_handles[i] == null) continue;

                // Disable and hide all 4 corner resize grips while snapped to the theater wall
                bool shouldBeActive = !wallSnapped;
                if (_handles[i].gameObject.activeSelf != shouldBeActive)
                    _handles[i].gameObject.SetActive(shouldBeActive);
                if (!shouldBeActive)
                {
                    _handles[i].SetHovered(false);
                    _handles[i].SetDragging(false);
                    continue;
                }

                var spec = CornerSpecs[i];
                _screen.EvaluateSurfacePointLocal(spec.u, spec.v, out Vector3 cornerPos, out Vector3 rightDir, out Vector3 towardViewer);

                float xSign = spec.u > 0.5f ? 1f : -1f;
                float ySign = spec.v > 0.5f ? 1f : -1f;

                // Place curved bracket cleanly hugging the outside of the rounded corner
                Vector3 pos = cornerPos
                    + rightDir * (xSign * (cornerOffsetMeters - cornerInset * 0.42f))
                    + Vector3.up * (ySign * (cornerOffsetMeters - cornerInset * 0.42f))
                    + towardViewer * 0.025f;

                // Align bracket plane tangent to the screen surface (facing viewer)
                Quaternion surfaceRot = Quaternion.LookRotation(-towardViewer, Vector3.up);
                _handles[i].transform.localPosition = pos;
                _handles[i].transform.localRotation = surfaceRot * Quaternion.Euler(0f, 0f, spec.zRot);
            }

            if (_moveBarHandle != null)
            {
                // Keep the external Move Bar active & ergonomically scaled on huge theater walls so the user can always pull the screen out
                float barScale = wallSnapped ? Mathf.Clamp(_screen.BaseWidth / 5.34f, 1.0f, 3.0f) : 1.0f;
                _moveBarHandle.SetBaseScale(Vector3.one * barScale);

                _screen.EvaluateSurfacePointLocal(0.5f, 0f, out Vector3 bottomCenter, out _, out Vector3 towardViewer);
                float vertOffset = wallSnapped ? Mathf.Max(moveBarVerticalOffset, moveBarVerticalOffset * barScale * 0.65f) : moveBarVerticalOffset;
                Vector3 barPos = bottomCenter
                    - Vector3.up * vertOffset
                    + towardViewer * (wallSnapped ? 0.06f : 0.025f);
                Quaternion barRot = Quaternion.LookRotation(-towardViewer, Vector3.up);
                _moveBarHandle.transform.localPosition = barPos;
                _moveBarHandle.transform.localRotation = barRot;
            }
        }

        /// <summary>
        /// Builds a sleek Apple visionOS-style horizontal rounded capsule/pill bar mesh
        /// used as the external screen grab-and-move handle below CurvedCinemaScreen.
        /// </summary>
        private static Mesh BuildRoundedPillBarMesh(float width, float height, int capSegments)
        {
            float r = height * 0.5f;
            float halfStraight = Mathf.Max(0.01f, width * 0.5f - r);
            int capVerts = capSegments + 1;
            int perimeterCount = capVerts * 2;
            var verts = new Vector3[perimeterCount + 1];
            var uvs = new Vector2[perimeterCount + 1];
            var tris = new int[perimeterCount * 3];

            // Center vertex
            verts[0] = Vector3.zero;
            uvs[0] = new Vector2(0.5f, 0.5f);

            int idx = 1;
            // Right semicircle (-90 deg to +90 deg)
            for (int i = 0; i <= capSegments; i++)
            {
                float t = (float)i / capSegments;
                float ang = Mathf.Lerp(-Mathf.PI * 0.5f, Mathf.PI * 0.5f, t);
                float x = halfStraight + Mathf.Cos(ang) * r;
                float y = Mathf.Sin(ang) * r;
                verts[idx] = new Vector3(x, y, 0f);
                uvs[idx] = new Vector2(x / width + 0.5f, y / height + 0.5f);
                idx++;
            }

            // Left semicircle (+90 deg to +270 deg)
            for (int i = 0; i <= capSegments; i++)
            {
                float t = (float)i / capSegments;
                float ang = Mathf.Lerp(Mathf.PI * 0.5f, Mathf.PI * 1.5f, t);
                float x = -halfStraight + Mathf.Cos(ang) * r;
                float y = Mathf.Sin(ang) * r;
                verts[idx] = new Vector3(x, y, 0f);
                uvs[idx] = new Vector2(x / width + 0.5f, y / height + 0.5f);
                idx++;
            }

            int ti = 0;
            for (int i = 0; i < perimeterCount; i++)
            {
                int cur = i + 1;
                int next = (i + 1) % perimeterCount + 1;
                tris[ti++] = 0;
                tris[ti++] = next;
                tris[ti++] = cur;
            }

            var mesh = new Mesh { name = "VisionOsScreenMoveBarMesh" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            var colors = new Color[verts.Length];
            for (int i = 0; i < colors.Length; i++) colors[i] = Color.white;
            mesh.colors = colors;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// Builds a smooth, rounded visionOS-style quarter-arc corner resize handle mesh
        /// centered around the top-right quadrant (rotated for all 4 corners).
        /// </summary>
        private static Mesh BuildCurvedCornerBracketMesh(float arcRadius, float thickness, int arcSegments)
        {
            // Quarter-arc from -10 deg to +100 deg with smooth rounded caps
            float startDeg = -8f;
            float endDeg = 98f;
            int rings = arcSegments + 1;
            int vertsPerRing = 2;
            var verts = new Vector3[rings * vertsPerRing];
            var uvs = new Vector2[rings * vertsPerRing];
            var tris = new int[arcSegments * 6];

            float innerR = Mathf.Max(0.02f, arcRadius - thickness * 0.5f);
            float outerR = arcRadius + thickness * 0.5f;

            // Offset arc center slightly inward so the outer arc sits right at the corner
            Vector2 arcCenter = new Vector2(-arcRadius * 0.55f, -arcRadius * 0.55f);

            for (int i = 0; i < rings; i++)
            {
                float t = (float)i / arcSegments;
                float ang = Mathf.Lerp(startDeg, endDeg, t) * Mathf.Deg2Rad;
                float c = Mathf.Cos(ang);
                float s = Mathf.Sin(ang);

                // Taper tips slightly for an Apple visionOS capsule-arc silhouette (clamp >= 0 to avoid float Sin(PI) < 0 NaN!)
                float endTaper = Mathf.Clamp01(Mathf.Sin(t * Mathf.PI));
                float halfW = thickness * Mathf.Lerp(0.32f, 0.52f, Mathf.Pow(endTaper, 0.35f));
                float rIn = arcRadius - halfW;
                float rOut = arcRadius + halfW;

                verts[i * 2 + 0] = new Vector3(arcCenter.x + c * rIn, arcCenter.y + s * rIn, 0f);
                verts[i * 2 + 1] = new Vector3(arcCenter.x + c * rOut, arcCenter.y + s * rOut, 0f);
                uvs[i * 2 + 0] = new Vector2(t, 0f);
                uvs[i * 2 + 1] = new Vector2(t, 1f);
            }

            int ti = 0;
            for (int i = 0; i < arcSegments; i++)
            {
                int i0 = i * 2;
                int i1 = i0 + 1;
                int i2 = i0 + 2;
                int i3 = i0 + 3;

                // Front face toward -Z (viewer)
                tris[ti++] = i0; tris[ti++] = i2; tris[ti++] = i1;
                tris[ti++] = i1; tris[ti++] = i2; tris[ti++] = i3;
            }

            var mesh = new Mesh { name = "VisionOsCornerBracketMesh" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            var colors = new Color[verts.Length];
            for (int i = 0; i < colors.Length; i++) colors[i] = Color.white;
            mesh.colors = colors;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
