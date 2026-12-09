using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.XR;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.XR;
#endif
using CommonUsages = UnityEngine.XR.CommonUsages;

namespace Quest2DTo3D
{
    /// <summary>
    /// Self-contained OpenXR / Meta Quest 6DoF Head + Touch Controller + Hand Tracking rig.
    /// Seamlessly switches between Quest Touch Controllers and bare-hand OpenXR Hand Tracking:
    ///   - Index-Thumb Pinch: click UI buttons, drag sliders, tap/scroll web browser, type on VR keyboard, resize screen corners
    ///   - Fist / Grasp (or Pinch on HUD/Screen): move HUD panels and Cinema Screen in 6DoF
    ///   - Stabilized low-pass filtered hand aim rays with visual pinch reticle feedback
    ///   - Full Unity Editor Mouse fallback for effortless desktop testing
    /// </summary>
    public class QuestHeadAndControllerRig : MonoBehaviour
    {
        [SerializeField] private Transform headCameraTransform;
        [SerializeField] private Quest2DTo3DPlayerController playerController;
        [SerializeField] private float rayLength = 60.0f;
        [SerializeField] private float triggerThreshold = 0.55f;
        [SerializeField] private float gripThreshold = 0.55f;
        [SerializeField] private float pinchThreshold = 0.78f;
        [SerializeField] private float pinchReleaseThreshold = 0.58f;
        [SerializeField] private float graspThreshold = 0.78f;
        [SerializeField] private float graspReleaseThreshold = 0.58f;
        [SerializeField] private float controllerGripPitchFallbackDegrees = 38.0f;
        [SerializeField] private float browserScrollSpeed = 3.2f;

        [Header("Distance-Scaled Pointer Dot")]
        [SerializeField] private float pointerDotAngularScale = 0.016f;
        [SerializeField] private float pointerDotHoverScaleMultiplier = 1.15f;
        [SerializeField] private float pointerDotMinScale = 0.010f;
        [SerializeField] private float pointerDotMaxScale = 1.25f;

        [Header("Pointer Auto-Hide (idle controller)")]
        [SerializeField] private bool autoHidePointerWhenIdle = true;
        [SerializeField] private float pointerIdleHideDelaySeconds = 4.0f;
        [SerializeField] private float pointerFadeOutDuration = 0.5f;
        [SerializeField] private float pointerFadeInDuration = 0.08f;
        [SerializeField] private float pointerWakeMoveMeters = 0.012f;
        [SerializeField] private float pointerWakeRotateDegrees = 2.5f;

        private static readonly InputFeatureUsage<Vector3> PointerPositionUsage = new InputFeatureUsage<Vector3>("PointerPosition");
        private static readonly InputFeatureUsage<Quaternion> PointerRotationUsage = new InputFeatureUsage<Quaternion>("PointerRotation");

#if ENABLE_INPUT_SYSTEM
        private sealed class CachedInputControls
        {
            public UnityEngine.InputSystem.InputDevice Device;
            public ButtonControl IsTracked;
            public IntegerControl TrackingState;
            public ButtonControl NestedPtrTracked;
            public Vector3Control NestedPos;
            public QuaternionControl NestedRot;
            public Vector3Control PtrPos;
            public QuaternionControl PtrRot;
            public Vector3Control DevPos;
            public QuaternionControl DevRot;
            public AxisControl TriggerAxis;
            public ButtonControl TriggerBtn;
            public ButtonControl PrimaryBtn;
            public AxisControl GripAxis;
            public ButtonControl GripBtn;
            public ButtonControl SecondaryBtn;
            public Vector2Control Thumbstick;
            public AxisControl AimActVal;
            public ButtonControl AimActBtn;
            public AxisControl PinchVal;
            public AxisControl SelectVal;
            public AxisControl GraspVal;

            public void Bind(UnityEngine.InputSystem.InputDevice dev, bool isHand)
            {
                Device = dev;
                if (dev == null)
                    return;

                IsTracked = dev.TryGetChildControl<ButtonControl>("isTracked");
                TrackingState = dev.TryGetChildControl<IntegerControl>("trackingState");
                NestedPtrTracked = dev.TryGetChildControl<ButtonControl>("pointer/isTracked");
                NestedPos = dev.TryGetChildControl<Vector3Control>("pointer/position");
                NestedRot = dev.TryGetChildControl<QuaternionControl>("pointer/rotation");
                PtrPos = dev.TryGetChildControl<Vector3Control>("pointerPosition");
                PtrRot = dev.TryGetChildControl<QuaternionControl>("pointerRotation");
                DevPos = dev.TryGetChildControl<Vector3Control>("devicePosition");
                DevRot = dev.TryGetChildControl<QuaternionControl>("deviceRotation");

                if (!isHand)
                {
                    TriggerAxis = dev.TryGetChildControl<AxisControl>("trigger");
                    TriggerBtn = dev.TryGetChildControl<ButtonControl>("triggerPressed");
                    PrimaryBtn = dev.TryGetChildControl<ButtonControl>("primaryButton");
                    GripAxis = dev.TryGetChildControl<AxisControl>("grip");
                    GripBtn = dev.TryGetChildControl<ButtonControl>("gripPressed");
                    SecondaryBtn = dev.TryGetChildControl<ButtonControl>("secondaryButton");
                    Thumbstick = dev.TryGetChildControl<Vector2Control>("thumbstick")
                                 ?? dev.TryGetChildControl<Vector2Control>("primary2DAxis");
                }
                else
                {
                    AimActVal = dev.TryGetChildControl<AxisControl>("pointerActivateValue");
                    AimActBtn = dev.TryGetChildControl<ButtonControl>("pointerActivated");
                    PinchVal = dev.TryGetChildControl<AxisControl>("pinchValue")
                               ?? dev.TryGetChildControl<AxisControl>("pinchStrengthIndex");
                    SelectVal = dev.TryGetChildControl<AxisControl>("selectValue");
                    GraspVal = dev.TryGetChildControl<AxisControl>("graspValue")
                               ?? dev.TryGetChildControl<AxisControl>("pinchStrengthMiddle");
                }
            }
        }

        private bool _inputDevicesDirty = true;
#endif

        private class ControllerHand
        {
            public XRNode Node;
            public bool IsLeft;
            public Transform Root;
            public LineRenderer Line;
            public GameObject Dot;
            public GameObject HandOriginDot;
            public bool UsingHandTracking;
            public bool HasSeenPointerActivate;
            public bool HasSmoothedPose;
            public Vector3 SmoothedLocalPos;
            public Quaternion SmoothedLocalRot;
            public bool WasTriggerDown;
            public bool WasGripDown;
            public bool WasSecondaryDown;
            public Slider ActiveSlider;
            public Button HoveredButton;
            public HudDragHandle HoveredHudHandle;
            public ScreenCornerGripHandle HoveredCornerGrip;
            public ScreenMoveBarHandle HoveredScreenMoveBar;
            public MovableHudPanel GrabbedHud;
            public bool GrabbedHudWithGrip;
            public ScreenCornerGripHandle ActiveCornerGrip;
            public bool ActiveCornerWithGrip;
            public CurvedCinemaScreen GrabbedScreen;
            public ScreenMoveBarHandle ActiveScreenMoveBar;
            public bool GrabbedWithGrip;
            public bool IsBrowserPointerDown;
            public Vector2 LastBrowserUv;
            public bool HasActivityAnchor;
            public Vector3 ActivityAnchorPos;
            public Quaternion ActivityAnchorRot;
            public float IdleTime;
            public float PointerAlpha = 1f;
            public Material DotMaterial;
            public Color DotBaseColor = Color.white;
#if ENABLE_INPUT_SYSTEM
            public readonly CachedInputControls PhysicalCache = new CachedInputControls();
            public readonly CachedInputControls HandCache = new CachedInputControls();
#endif
            public float LastSliderTickNorm = -1f;
            [System.NonSerialized] public Collider LastHitCollider;
            [System.NonSerialized] public ScreenCornerGrips CachedHitScreenGrips;
            [System.NonSerialized] public HudDragHandle CachedHitHudHandle;
            [System.NonSerialized] public ScreenMoveBarHandle CachedHitMoveBar;
            [System.NonSerialized] public ScreenCornerGripHandle CachedHitCornerGrip;
            [System.NonSerialized] public CinemaHudController CachedHitCinemaHud;
        }

        private ControllerHand _leftHand;
        private ControllerHand _rightHand;
        private CinemaHudController _cinemaHud;
#if UNITY_EDITOR && ENABLE_INPUT_SYSTEM
        private Button _editorHoveredButton;
        private bool _editorMouseDownOnBrowser;
        private Vector2 _editorLastBrowserUv;
        private Slider _editorActiveSlider;
        private MovableHudPanel _editorGrabbedHud;
        private bool _editorHudGrabbedWithRightClick;
        private HudDragHandle _editorHoveredHudHandle;
        private ScreenCornerGripHandle _editorHoveredCornerGrip;
        private ScreenCornerGripHandle _editorActiveCornerGrip;
        private ScreenMoveBarHandle _editorHoveredScreenMoveBar;
        private ScreenMoveBarHandle _editorActiveScreenMoveBar;
        private bool _editorScreenGrabbedWithRightClick;
#endif

        private void Awake()
        {
            if (headCameraTransform == null && Camera.main != null)
                headCameraTransform = Camera.main.transform;
            if (playerController == null)
                playerController = FindAnyObjectByType<Quest2DTo3DPlayerController>();
            _cinemaHud = FindAnyObjectByType<CinemaHudController>();

            ConfigureDeviceTrackingOrigin();

            _leftHand = CreateHand(XRNode.LeftHand, true, "LeftControllerRay", new Color(0.35f, 0.78f, 1f, 0.9f));
            _rightHand = CreateHand(XRNode.RightHand, false, "RightControllerRay", new Color(0.35f, 0.78f, 1f, 0.9f));
        }

        private void OnDestroy()
        {
            ReleaseAllGrabs(_leftHand);
            ReleaseAllGrabs(_rightHand);
        }

        private static void ConfigureDeviceTrackingOrigin()
        {
            var subsystems = new List<XRInputSubsystem>();
            SubsystemManager.GetSubsystems(subsystems);
            for (int i = 0; i < subsystems.Count; i++)
            {
                var sub = subsystems[i];
                if (sub == null || !sub.running)
                    continue;
                if ((sub.GetSupportedTrackingOriginModes() & TrackingOriginModeFlags.Device) != 0)
                    sub.TrySetTrackingOriginMode(TrackingOriginModeFlags.Device);
            }
        }

        private static Material CreateTransparentPointerMaterial(Color color, int renderQueue)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            var mat = new Material(shader);
            mat.color = color;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
            if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_SrcBlendAlpha")) mat.SetInt("_SrcBlendAlpha", (int)BlendMode.One);
            if (mat.HasProperty("_DstBlendAlpha")) mat.SetInt("_DstBlendAlpha", (int)BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 0);
            if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 0f);
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = renderQueue;
            return mat;
        }

        private ControllerHand CreateHand(XRNode node, bool isLeft, string name, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);

            // Render pointer ray & dots in the Transparent queue AFTER glass UI so URP's _CameraOpaqueTexture
            // never captures the blue ray or pointer dot into UI glass refraction/blur calculations.
            int pointerQueue = (int)RenderQueue.Transparent + 100;

            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = 0.0036f;
            line.endWidth = 0.0018f;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.material = CreateTransparentPointerMaterial(color, pointerQueue);
            line.startColor = color;
            line.endColor = new Color(color.r, color.g, color.b, 0.35f);

            var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            dot.name = name + "_Dot";
            Destroy(dot.GetComponent<Collider>());
            dot.transform.localScale = Vector3.one * 0.016f;
            var dotMr = dot.GetComponent<MeshRenderer>();
            dotMr.shadowCastingMode = ShadowCastingMode.Off;
            dotMr.receiveShadows = false;
            dotMr.sharedMaterial = CreateTransparentPointerMaterial(Color.white, pointerQueue + 1);
            dot.SetActive(false);

            var originDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            originDot.name = name + "_HandPinchOrb";
            Destroy(originDot.GetComponent<Collider>());
            originDot.transform.localScale = Vector3.one * 0.018f;
            var orbMr = originDot.GetComponent<MeshRenderer>();
            orbMr.shadowCastingMode = ShadowCastingMode.Off;
            orbMr.receiveShadows = false;
            orbMr.sharedMaterial = CreateTransparentPointerMaterial(new Color(0.62f, 0.90f, 1.0f, 0.92f), pointerQueue + 1);
            originDot.SetActive(false);

            var hand = new ControllerHand
            {
                Node = node,
                IsLeft = isLeft,
                Root = go.transform,
                Line = line,
                Dot = dot,
                HandOriginDot = originDot,
                DotMaterial = dotMr.sharedMaterial,
                DotBaseColor = Color.white
            };

            return hand;
        }

        private void Update()
        {
            UpdateHeadPose();
            UpdateHand(_leftHand);
            UpdateHand(_rightHand);
            ApplyPointerVisibility(_leftHand);
            ApplyPointerVisibility(_rightHand);
#if UNITY_EDITOR && ENABLE_INPUT_SYSTEM
            UpdateEditorMouseFallback();
#endif
        }

        private void OnBeforeRender()
        {
            UpdateHeadPose();
        }

        private void OnEnable()
        {
            Application.onBeforeRender += OnBeforeRender;
#if ENABLE_INPUT_SYSTEM
            InputSystem.onDeviceChange += HandleInputDeviceChange;
            _inputDevicesDirty = true;
#endif
        }

        private void OnDisable()
        {
            Application.onBeforeRender -= OnBeforeRender;
#if ENABLE_INPUT_SYSTEM
            InputSystem.onDeviceChange -= HandleInputDeviceChange;
#endif
        }

#if ENABLE_INPUT_SYSTEM
        private void HandleInputDeviceChange(UnityEngine.InputSystem.InputDevice device, InputDeviceChange change)
        {
            _inputDevicesDirty = true;
        }

        private void RefreshCachedInputDevicesIfNeeded()
        {
            if (!_inputDevicesDirty)
                return;
            _inputDevicesDirty = false;

            if (_leftHand != null)
            {
                _leftHand.PhysicalCache.Bind(FindPhysicalControllerDevice(true), isHand: false);
                _leftHand.HandCache.Bind(null, isHand: true);
            }
            if (_rightHand != null)
            {
                _rightHand.PhysicalCache.Bind(FindPhysicalControllerDevice(false), isHand: false);
                _rightHand.HandCache.Bind(null, isHand: true);
            }
        }
#endif

        private void UpdateHeadPose()
        {
            if (headCameraTransform == null)
                return;

            var hmd = InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
            if (!hmd.isValid)
                hmd = InputDevices.GetDeviceAtXRNode(XRNode.Head);

            Vector3 pos = Vector3.zero;
            Quaternion rot = Quaternion.identity;
            bool gotPos = hmd.isValid && hmd.TryGetFeatureValue(CommonUsages.centerEyePosition, out pos);
            bool gotRot = hmd.isValid && hmd.TryGetFeatureValue(CommonUsages.centerEyeRotation, out rot);

            if (!gotPos && hmd.isValid)
                gotPos = hmd.TryGetFeatureValue(CommonUsages.devicePosition, out pos);
            if (!gotRot && hmd.isValid)
                gotRot = hmd.TryGetFeatureValue(CommonUsages.deviceRotation, out rot);

            if (gotPos)
                headCameraTransform.localPosition = pos;
            if (gotRot)
                headCameraTransform.localRotation = rot;
        }

#if ENABLE_INPUT_SYSTEM
        private static UnityEngine.InputSystem.InputDevice FindHandInteractionDevice(bool isLeft)
        {
            var usage = isLeft ? UnityEngine.InputSystem.CommonUsages.LeftHand : UnityEngine.InputSystem.CommonUsages.RightHand;
            var devices = InputSystem.devices;
            for (int i = 0; i < devices.Count; i++)
            {
                var dev = devices[i];
                if (dev == null || !dev.enabled || !dev.added)
                    continue;
                string layout = dev.layout;
                if (layout != "HandInteraction" && layout != "MetaAimHand")
                    continue;

                var usages = dev.usages;
                for (int u = 0; u < usages.Count; u++)
                {
                    if (usages[u] == usage)
                        return dev;
                }
            }
            return null;
        }

        private static UnityEngine.InputSystem.InputDevice FindPhysicalControllerDevice(bool isLeft)
        {
            var usage = isLeft ? UnityEngine.InputSystem.CommonUsages.LeftHand : UnityEngine.InputSystem.CommonUsages.RightHand;
            var devices = InputSystem.devices;
            for (int i = 0; i < devices.Count; i++)
            {
                var dev = devices[i];
                if (dev == null || !dev.enabled || !dev.added)
                    continue;
                // Only real physical VR controllers (OculusTouch, QuestTouchPlus, QuestTouchPro) inherit XRControllerWithRumble
                // AND expose a trigger control. This strictly excludes HandInteraction, HandCommonPoses, and PalmPose!
                if (!(dev is XRControllerWithRumble))
                    continue;
                if (dev.TryGetChildControl<AxisControl>("trigger") == null &&
                    dev.TryGetChildControl<ButtonControl>("triggerPressed") == null)
                    continue;

                var usages = dev.usages;
                for (int u = 0; u < usages.Count; u++)
                {
                    if (usages[u] == usage)
                        return dev;
                }
            }
            return null;
        }

        private static bool TryReadPoseFromCached(
            CachedInputControls cache,
            out Vector3 pos,
            out Quaternion rot,
            out bool isAimPose)
        {
            pos = Vector3.zero;
            rot = Quaternion.identity;
            isAimPose = false;

            // 1. Nested PoseControl "pointer/position" & "pointer/rotation" (OpenXR HandInteraction & TouchPlus/OculusTouch aim pose!)
            if (cache.NestedPos != null && cache.NestedRot != null)
            {
                if (cache.NestedPtrTracked == null || cache.NestedPtrTracked.isPressed)
                {
                    Vector3 ap = cache.NestedPos.ReadValue();
                    Quaternion ar = cache.NestedRot.ReadValue();
                    if ((ar.x * ar.x + ar.y * ar.y + ar.z * ar.z + ar.w * ar.w) > 0.01f && ap.sqrMagnitude > 0.00001f)
                    {
                        pos = ap;
                        rot = ar;
                        isAimPose = true;
                        return true;
                    }
                }
            }

            // 2. Top-level XRSDK compat "pointerPosition" & "pointerRotation"
            if (cache.PtrPos != null && cache.PtrRot != null)
            {
                Vector3 ap = cache.PtrPos.ReadValue();
                Quaternion ar = cache.PtrRot.ReadValue();
                if ((ar.x * ar.x + ar.y * ar.y + ar.z * ar.z + ar.w * ar.w) > 0.01f && ap.sqrMagnitude > 0.00001f)
                {
                    pos = ap;
                    rot = ar;
                    isAimPose = true;
                    return true;
                }
            }

            // 3. Fallback: devicePosition & deviceRotation (grip/wrist pose)
            if (cache.DevPos != null && cache.DevRot != null)
            {
                Vector3 dp = cache.DevPos.ReadValue();
                Quaternion dr = cache.DevRot.ReadValue();
                if ((dr.x * dr.x + dr.y * dr.y + dr.z * dr.z + dr.w * dr.w) > 0.01f && dp.sqrMagnitude > 0.00001f)
                {
                    pos = dp;
                    rot = dr;
                    isAimPose = false;
                    return true;
                }
            }

            return false;
        }

        private bool TrySamplePhysicalControllerFromInputSystem(
            ControllerHand hand,
            out Vector3 localPos,
            out Quaternion localRot,
            out bool triggerDown,
            out float triggerStrength,
            out bool gripDown,
            out bool secondaryDown,
            out Vector2 thumbstick)
        {
            localPos = Vector3.zero;
            localRot = Quaternion.identity;
            triggerDown = false;
            triggerStrength = 0f;
            gripDown = false;
            secondaryDown = false;
            thumbstick = Vector2.zero;

            var cache = hand.PhysicalCache;
            if (cache.Device == null || !cache.Device.added || !cache.Device.enabled)
                return false;

            if (cache.IsTracked == null || !cache.IsTracked.isPressed)
                return false;

            if (cache.TrackingState != null && cache.TrackingState.ReadValue() == 0)
                return false;

            if (!TryReadPoseFromCached(cache, out localPos, out localRot, out bool gotAim))
                return false;

            if (!gotAim && Mathf.Abs(controllerGripPitchFallbackDegrees) > 0.1f)
                localRot = localRot * Quaternion.Euler(controllerGripPitchFallbackDegrees, 0f, 0f);

            if (cache.TriggerAxis != null)
            {
                triggerStrength = Mathf.Clamp01(cache.TriggerAxis.ReadValue());
                if (triggerStrength > triggerThreshold)
                    triggerDown = true;
            }
            if (cache.TriggerBtn != null && cache.TriggerBtn.isPressed)
            {
                triggerDown = true;
                triggerStrength = 1f;
            }
            if (cache.PrimaryBtn != null && cache.PrimaryBtn.isPressed)
                triggerDown = true;

            if (cache.GripAxis != null && cache.GripAxis.ReadValue() > gripThreshold)
                gripDown = true;
            if (cache.GripBtn != null && cache.GripBtn.isPressed)
                gripDown = true;

            if (cache.SecondaryBtn != null && cache.SecondaryBtn.isPressed)
                secondaryDown = true;

            if (cache.Thumbstick != null)
                thumbstick = cache.Thumbstick.ReadValue();

            return true;
        }
#endif

        private bool TrySampleHandOrControllerInput(
            ControllerHand hand,
            out Vector3 localPos,
            out Quaternion localRot,
            out bool triggerDown,
            out float pinchStrength,
            out bool gripDown,
            out bool secondaryDown,
            out Vector2 thumbstick,
            out bool isHandTracking)
        {
            localPos = Vector3.zero;
            localRot = Quaternion.identity;
            triggerDown = false;
            pinchStrength = 0f;
            gripDown = false;
            secondaryDown = false;
            thumbstick = Vector2.zero;
            isHandTracking = false;

#if ENABLE_INPUT_SYSTEM
            RefreshCachedInputDevicesIfNeeded();

            // 1. Physical Touch Controller (controller-required app; hand tracking is disabled)
            if (TrySamplePhysicalControllerFromInputSystem(
                    hand,
                    out localPos,
                    out localRot,
                    out triggerDown,
                    out pinchStrength,
                    out gripDown,
                    out secondaryDown,
                    out thumbstick))
            {
                isHandTracking = false;
                return true;
            }
#endif

            // 2. Fallback: Legacy XR InputDevices (physical controllers ONLY; strictly reject hand tracking)
            var device = InputDevices.GetDeviceAtXRNode(hand.Node);
            if (!device.isValid)
                return false;

            if ((device.characteristics & InputDeviceCharacteristics.HandTracking) != 0 ||
                (device.characteristics & InputDeviceCharacteristics.Controller) == 0)
                return false;

            if (device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && !tracked)
                return false;

            isHandTracking = false;

            bool gotAimPose = false;
            if (device.TryGetFeatureValue(PointerPositionUsage, out Vector3 xrAimPos) &&
                device.TryGetFeatureValue(PointerRotationUsage, out Quaternion xrAimRot) &&
                (xrAimRot.x * xrAimRot.x + xrAimRot.y * xrAimRot.y + xrAimRot.z * xrAimRot.z + xrAimRot.w * xrAimRot.w) > 0.01f)
            {
                localPos = xrAimPos;
                localRot = xrAimRot;
                gotAimPose = true;
            }

            if (!gotAimPose)
            {
                bool hasPos = device.TryGetFeatureValue(CommonUsages.devicePosition, out localPos);
                bool hasRot = device.TryGetFeatureValue(CommonUsages.deviceRotation, out localRot);
                if (!hasPos || !hasRot)
                    return false;

                if (!isHandTracking && Mathf.Abs(controllerGripPitchFallbackDegrees) > 0.1f)
                    localRot = localRot * Quaternion.Euler(controllerGripPitchFallbackDegrees, 0f, 0f);
            }

            if (device.TryGetFeatureValue(CommonUsages.trigger, out float triggerVal))
            {
                pinchStrength = Mathf.Clamp01(triggerVal);
                if (triggerVal > triggerThreshold)
                    triggerDown = true;
            }
            if (device.TryGetFeatureValue(CommonUsages.triggerButton, out bool triggerBtn) && triggerBtn)
            {
                triggerDown = true;
                pinchStrength = 1f;
            }
            if (device.TryGetFeatureValue(CommonUsages.primaryButton, out bool aBtn) && aBtn)
                triggerDown = true;

            if (device.TryGetFeatureValue(CommonUsages.grip, out float gripVal) && gripVal > gripThreshold)
                gripDown = true;
            if (device.TryGetFeatureValue(CommonUsages.gripButton, out bool gripBtn) && gripBtn)
                gripDown = true;

            if (device.TryGetFeatureValue(CommonUsages.secondaryButton, out bool bBtn) && bBtn)
                secondaryDown = true;

            device.TryGetFeatureValue(CommonUsages.primary2DAxis, out thumbstick);
            return true;
        }

        private void UpdateHand(ControllerHand hand)
        {
            if (!TrySampleHandOrControllerInput(
                    hand,
                    out Vector3 localPos,
                    out Quaternion localRot,
                    out bool triggerDown,
                    out float pinchStrength,
                    out bool gripDown,
                    out bool secondaryDown,
                    out Vector2 thumbstick,
                    out bool isHandTracking))
            {
                ReleaseAllGrabs(hand);
                CancelBrowserPointerIfActive(hand);
                SetHoveredButton(hand, null);
                SetHoveredHudHandle(hand, null);
                SetHoveredCornerGrip(hand, null);
                SetHoveredScreenMoveBar(hand, null);
                hand.WasTriggerDown = false;
                hand.WasGripDown = false;
                hand.WasSecondaryDown = false;
                hand.ActiveSlider = null;
                hand.Line.enabled = false;
                hand.Dot.SetActive(false);
                if (hand.HandOriginDot != null) hand.HandOriginDot.SetActive(false);
                hand.HasSmoothedPose = false;
                hand.UsingHandTracking = false;
                hand.HasActivityAnchor = false;
                return;
            }

            UpdatePointerActivity(hand, localPos, localRot, triggerDown || gripDown || secondaryDown || pinchStrength > 0.2f, thumbstick);

            // Cleanly reset all latched button/grab/hover state whenever switching between Hand Tracking and Touch Controller!
            if (isHandTracking != hand.UsingHandTracking)
            {
                ReleaseAllGrabs(hand);
                CancelBrowserPointerIfActive(hand);
                SetHoveredButton(hand, null);
                SetHoveredHudHandle(hand, null);
                SetHoveredCornerGrip(hand, null);
                SetHoveredScreenMoveBar(hand, null);
                hand.ActiveSlider = null;
                hand.WasTriggerDown = false;
                hand.WasGripDown = false;
                hand.WasSecondaryDown = false;
                hand.HasSmoothedPose = false;
                hand.HasSeenPointerActivate = false;
            }

            hand.UsingHandTracking = isHandTracking;

            // Smooth hand aim ray to eliminate finger-pinch micro-jitter when clicking UI or typing on keyboard
            if (isHandTracking)
            {
                if (!hand.HasSmoothedPose)
                {
                    hand.SmoothedLocalPos = localPos;
                    hand.SmoothedLocalRot = localRot;
                    hand.HasSmoothedPose = true;
                }
                else
                {
                    // Tighter damping while pinching so click position stays rock-steady during pinch release
                    float posRate = pinchStrength > 0.35f ? 10f : 18f;
                    float rotRate = pinchStrength > 0.35f ? 9f : 16f;
                    float posT = 1f - Mathf.Exp(-posRate * Time.unscaledDeltaTime);
                    float rotT = 1f - Mathf.Exp(-rotRate * Time.unscaledDeltaTime);
                    hand.SmoothedLocalPos = Vector3.Lerp(hand.SmoothedLocalPos, localPos, posT);
                    hand.SmoothedLocalRot = Quaternion.Slerp(hand.SmoothedLocalRot, localRot, rotT);
                }

                hand.Root.localPosition = hand.SmoothedLocalPos;
                hand.Root.localRotation = hand.SmoothedLocalRot;
            }
            else
            {
                hand.HasSmoothedPose = false;
                hand.Root.localPosition = localPos;
                hand.Root.localRotation = localRot;
            }

            hand.Line.enabled = true;
            hand.Line.startWidth = isHandTracking ? 0.0024f : 0.0038f;
            hand.Line.endWidth = isHandTracking ? 0.0012f : 0.0018f;

            Vector3 origin = hand.Root.position;
            Vector3 dir = hand.Root.forward;
            Ray handRay = new Ray(origin, dir);

            // Show subtle glowing pinch orb at tracked hand aim origin
            if (hand.HandOriginDot != null)
            {
                hand.HandOriginDot.SetActive(isHandTracking);
                if (isHandTracking)
                {
                    hand.HandOriginDot.transform.position = origin;
                    float orbScale = Mathf.Lerp(0.016f, 0.009f, pinchStrength);
                    hand.HandOriginDot.transform.localScale = Vector3.one * orbScale;
                }
            }

            bool triggerJustPressed = triggerDown && !hand.WasTriggerDown;
            bool triggerJustReleased = !triggerDown && hand.WasTriggerDown;
            bool gripJustPressed = gripDown && !hand.WasGripDown;
            bool secondaryJustPressed = secondaryDown && !hand.WasSecondaryDown;

            hand.WasTriggerDown = triggerDown;
            hand.WasGripDown = gripDown;
            hand.WasSecondaryDown = secondaryDown;

            // 1. Active Movable HUD drag
            if (hand.GrabbedHud != null)
            {
                NotifyHudPointerActive();
                bool stillHolding = hand.GrabbedHudWithGrip ? gripDown : triggerDown;
                if (stillHolding)
                {
                    hand.GrabbedHud.UpdateGrab(handRay, headCameraTransform, thumbstick, Time.unscaledDeltaTime);
                    float distToHud = Vector3.Distance(origin, hand.GrabbedHud.transform.position);
                    Vector3 grabEnd = origin + dir * Mathf.Clamp(distToHud, 0.6f, rayLength);
                    hand.Line.SetPosition(0, origin);
                    hand.Line.SetPosition(1, grabEnd);
                    hand.Line.startColor = new Color(1.0f, 0.85f, 0.34f, 0.96f);
                    UpdatePointerDot(hand, grabEnd, dir, isHoveringInteractable: true, minPullback: 0.01f);
                    return;
                }
                else
                {
                    ReleaseGrabbedHud(hand);
                }
            }

            // 2. Active 3D Screen Corner-Grip resize
            if (hand.ActiveCornerGrip != null && hand.ActiveCornerGrip.Screen != null)
            {
                hand.ActiveCornerGrip.Screen.GetComponent<ScreenCornerGrips>()?.NotifyPointerOnScreen();
                bool stillHolding = hand.ActiveCornerWithGrip ? gripDown : triggerDown;
                if (stillHolding)
                {
                    hand.ActiveCornerGrip.Screen.UpdateCornerResize(handRay, headCameraTransform, Time.unscaledDeltaTime);
                    Vector3 gripPos = hand.ActiveCornerGrip.transform.position;
                    hand.Line.SetPosition(0, origin);
                    hand.Line.SetPosition(1, gripPos);
                    hand.Line.startColor = new Color(1.0f, 0.88f, 0.40f, 0.96f);
                    UpdatePointerDot(hand, gripPos, dir, isHoveringInteractable: true, minPullback: 0.01f);
                    return;
                }
                else
                {
                    ReleaseActiveCornerGrip(hand);
                }
            }

            // 3. Active curved screen drag
            if (hand.GrabbedScreen != null)
            {
                hand.GrabbedScreen.GetComponent<ScreenCornerGrips>()?.NotifyPointerOnScreen();
                bool stillHolding = hand.GrabbedWithGrip ? gripDown : triggerDown;
                if (secondaryJustPressed)
                {
                    if (playerController != null)
                        playerController.RecenterScreen();
                    else
                        hand.GrabbedScreen.RecenterInFrontOfHead(headCameraTransform);
                    ReleaseGrabbedScreen(hand);
                }
                else if (stillHolding)
                {
                    hand.GrabbedScreen.UpdateGrab(handRay, headCameraTransform, thumbstick, Time.unscaledDeltaTime);
                    if (!hand.GrabbedScreen.IsBeingMoved)
                    {
                        ReleaseGrabbedScreen(hand);
                        return;
                    }
                    Vector3 screenCenter = hand.GrabbedScreen.GetScreenCenterWorld();
                    float distToScreen = Vector3.Distance(origin, screenCenter);
                    Vector3 grabEnd = origin + dir * Mathf.Clamp(distToScreen, 1.0f, rayLength);

                    hand.Line.SetPosition(0, origin);
                    hand.Line.SetPosition(1, grabEnd);
                    hand.Line.startColor = new Color(1.0f, 0.82f, 0.28f, 0.95f);
                    UpdatePointerDot(hand, grabEnd, dir, isHoveringInteractable: true, minPullback: 0.01f);
                    return;
                }
                else
                {
                    ReleaseGrabbedScreen(hand);
                }
            }

            if (secondaryJustPressed)
                WakeHud();

            Vector3 endPoint = origin + dir * rayLength;
            bool hitInteractable = false;
            bool hitBrowserScreen = false;
            bool hasHitPoint = false;
            Vector3 lastHitPoint = endPoint;
            bool browserActive = playerController != null && playerController.IsBrowserMode && playerController.BrowserBackend != null;

            if (Physics.Raycast(origin, dir, out RaycastHit hit, rayLength))
            {
                endPoint = hit.point;
                hasHitPoint = true;
                lastHitPoint = hit.point;

                // Cache GetComponentInParent lookups per hovered collider (0 hierarchy walks while pointing at same collider!)
                if (hit.collider != hand.LastHitCollider)
                {
                    hand.LastHitCollider = hit.collider;
                    hand.CachedHitScreenGrips = hit.collider.GetComponentInParent<ScreenCornerGrips>();
                    hand.CachedHitHudHandle = hit.collider.GetComponentInParent<HudDragHandle>();
                    hand.CachedHitMoveBar = hit.collider.GetComponentInParent<ScreenMoveBarHandle>();
                    hand.CachedHitCornerGrip = hit.collider.GetComponentInParent<ScreenCornerGripHandle>();
                    hand.CachedHitCinemaHud = hit.collider.GetComponentInParent<CinemaHudController>();
                }

                // Reveal screen corner resize grips & move bar whenever pointer is on the screen or its handles
                if (hand.CachedHitScreenGrips != null)
                    hand.CachedHitScreenGrips.NotifyPointerOnScreen();

                // Keep Cinema HUD visible (or fade it back in) whenever pointer hits any part of the HUD
                bool hudWasHiddenBeforeHover = false;
                if (hand.CachedHitCinemaHud != null)
                {
                    hudWasHiddenBeforeHover = !hand.CachedHitCinemaHud.IsHudVisible;
                    hand.CachedHitCinemaHud.NotifyPointerOnHud();
                }

                // Priority A: Dedicated HUD Grab Bar Handle
                var hudHandle = hand.CachedHitHudHandle;
                if (hudHandle != null && hudHandle.TargetPanel != null)
                {
                    hitInteractable = true;
                    SetHoveredButton(hand, null);
                    SetHoveredCornerGrip(hand, null);
                    SetHoveredScreenMoveBar(hand, null);
                    SetHoveredHudHandle(hand, hudHandle);

                    if (!hudWasHiddenBeforeHover && (triggerJustPressed || gripJustPressed) && !hudHandle.TargetPanel.IsBeingMoved)
                    {
                        hand.GrabbedHud = hudHandle.TargetPanel;
                        hand.GrabbedHudWithGrip = gripJustPressed;
                        hudHandle.TargetPanel.BeginGrab(handRay, headCameraTransform);
                    }
                }
                else
                {
                    SetHoveredHudHandle(hand, null);

                    // Priority B: External Screen Move Bar (outside bottom of screen)
                    var screenMoveBar = hand.CachedHitMoveBar;
                    if (screenMoveBar != null && screenMoveBar.Screen != null && screenMoveBar.Screen.AllowRepositioning)
                    {
                        hitInteractable = true;
                        SetHoveredButton(hand, null);
                        SetHoveredCornerGrip(hand, null);
                        SetHoveredScreenMoveBar(hand, screenMoveBar);

                        if ((triggerJustPressed || gripJustPressed) && !screenMoveBar.Screen.IsBeingMoved)
                        {
                            CancelBrowserPointerIfActive(hand);
                            hand.GrabbedScreen = screenMoveBar.Screen;
                            hand.ActiveScreenMoveBar = screenMoveBar;
                            hand.GrabbedWithGrip = gripJustPressed;
                            screenMoveBar.SetDragging(true);
                            screenMoveBar.Screen.BeginGrab(handRay, headCameraTransform);
                        }
                        else if (Mathf.Abs(thumbstick.y) > 0.14f || Mathf.Abs(thumbstick.x) > 0.16f)
                        {
                            screenMoveBar.Screen.AdjustDistanceAndScale(headCameraTransform, thumbstick, Time.unscaledDeltaTime);
                        }
                    }
                    else
                    {
                        SetHoveredScreenMoveBar(hand, null);

                        // Priority C: Interactive 3D Screen Corner Resize Grips
                        var cornerGrip = hand.CachedHitCornerGrip;
                        if (cornerGrip != null && cornerGrip.Screen != null)
                        {
                            hitInteractable = true;
                            SetHoveredButton(hand, null);
                            SetHoveredCornerGrip(hand, cornerGrip);

                            if ((triggerJustPressed || gripJustPressed) && !cornerGrip.Screen.IsBeingMoved)
                            {
                                hand.ActiveCornerGrip = cornerGrip;
                                hand.ActiveCornerWithGrip = gripJustPressed;
                                cornerGrip.SetDragging(true);
                                cornerGrip.Screen.BeginCornerResize(handRay, headCameraTransform);
                            }
                        }
                        else
                        {
                            SetHoveredCornerGrip(hand, null);

                            // Priority D: Sliders, Buttons, or Grip-anywhere Movable HUD
                            var slider = hit.collider.GetComponentInParent<Slider>();
                            var button = hit.collider.GetComponentInParent<Button>();
                            var movableHud = hit.collider.GetComponentInParent<MovableHudPanel>();

                            if (movableHud != null && !hudWasHiddenBeforeHover && gripJustPressed && !movableHud.IsBeingMoved)
                            {
                                hitInteractable = true;
                                SetHoveredButton(hand, null);
                                hand.GrabbedHud = movableHud;
                                hand.GrabbedHudWithGrip = true;
                                movableHud.BeginGrab(handRay, headCameraTransform);
                            }
                            else if (slider != null || button != null)
                            {
                                bool sliderActive = slider != null && slider.interactable;
                                bool buttonActive = button != null && button.interactable;
                                hitInteractable = sliderActive || buttonActive;
                                if (!hudWasHiddenBeforeHover)
                                {
                                    if (sliderActive && triggerJustPressed)
                                        hand.ActiveSlider = slider;

                                    SetHoveredButton(hand, buttonActive ? button : null);
                                    if (buttonActive && triggerJustPressed)
                                    {
                                        button.GetComponent<SpatialUiInteractable>()?.TriggerPress();
                                        SpatialUiAudio.PlayClick(hit.point);
                                        SpatialUiAudio.SendHaptic(hand.Node, 0.24f, 0.032f);
                                        button.onClick?.Invoke();
                                    }
                                }
                            }
                            else if (movableHud != null)
                            {
                                // Pointing at HUD panel glass background (Trigger or Grip moves HUD!)
                                hitInteractable = true;
                                SetHoveredButton(hand, null);
                                if (!hudWasHiddenBeforeHover && (triggerJustPressed || gripJustPressed) && !movableHud.IsBeingMoved)
                                {
                                    hand.GrabbedHud = movableHud;
                                    hand.GrabbedHudWithGrip = gripJustPressed;
                                    movableHud.BeginGrab(handRay, headCameraTransform);
                                }
                            }
                            else
                            {
                                SetHoveredButton(hand, null);

                                // Priority E: Cinema Screen (Browser interaction only; screen moving is via external ScreenMoveBar!)
                                var screen = hit.collider.GetComponentInParent<CurvedCinemaScreen>();
                                if (screen != null && browserActive)
                                {
                                    hitInteractable = true;
                                    hitBrowserScreen = true;
                                    Vector2 uv = hit.textureCoord;
                                    hand.LastBrowserUv = uv;

                                    var browser = playerController.BrowserBackend;
                                    if (triggerJustPressed)
                                    {
                                        hand.IsBrowserPointerDown = true;
                                        browser.SendPointerDown(uv);
                                    }
                                    else if (triggerDown && hand.IsBrowserPointerDown)
                                    {
                                        browser.SendPointerMove(uv);
                                    }
                                    else if (triggerJustReleased && hand.IsBrowserPointerDown)
                                    {
                                        hand.IsBrowserPointerDown = false;
                                        browser.SendPointerUp(uv);
                                    }

                                    if (Mathf.Abs(thumbstick.y) > 0.16f || Mathf.Abs(thumbstick.x) > 0.25f)
                                    {
                                        float sx = Mathf.Abs(thumbstick.x) > 0.25f ? thumbstick.x * browserScrollSpeed * Time.unscaledDeltaTime * 6f : 0f;
                                        float sy = Mathf.Abs(thumbstick.y) > 0.16f ? thumbstick.y * browserScrollSpeed * Time.unscaledDeltaTime * 6f : 0f;
                                        browser.SendScroll(uv, sx, sy);
                                    }
                                }
                                else if (triggerJustPressed)
                                {
                                    // Clicking on non-browser screen or environment wakes the auto-hidden HUD
                                    WakeHud();
                                }
                            }
                        }
                    }
                }
            }
            else
            {
                hand.Dot.SetActive(false);
                SetHoveredButton(hand, null);
                SetHoveredHudHandle(hand, null);
                SetHoveredCornerGrip(hand, null);
                SetHoveredScreenMoveBar(hand, null);
                if (triggerJustPressed)
                    WakeHud();
            }

            if (hasHitPoint)
            {
                UpdatePointerDot(hand, lastHitPoint, dir, hitInteractable, minPullback: 0.005f);
            }

            if (!hitBrowserScreen && hand.IsBrowserPointerDown)
            {
                if (!browserActive)
                {
                    hand.IsBrowserPointerDown = false;
                }
                else if (triggerJustReleased || !triggerDown)
                {
                    hand.IsBrowserPointerDown = false;
                    playerController.BrowserBackend.SendPointerUp(hand.LastBrowserUv);
                }
            }

            if (hand.ActiveSlider != null && triggerDown)
            {
                NotifyHudPointerActive();
                float prevNorm = hand.ActiveSlider.normalizedValue;
                UpdateSliderFromRay(hand.ActiveSlider, handRay);
                float nextNorm = hand.ActiveSlider.normalizedValue;
                if (hand.LastSliderTickNorm < 0f || Mathf.Abs(nextNorm - hand.LastSliderTickNorm) >= 0.05f)
                {
                    hand.LastSliderTickNorm = nextNorm;
                    if (Mathf.Abs(nextNorm - prevNorm) > 0.001f)
                    {
                        SpatialUiAudio.PlaySliderTick(hand.ActiveSlider.transform.position);
                        SpatialUiAudio.SendHaptic(hand.Node, 0.06f, 0.012f);
                    }
                }
            }
            if (triggerJustReleased)
            {
                hand.ActiveSlider = null;
                hand.LastSliderTickNorm = -1f;
            }

            hand.Line.SetPosition(0, origin);
            hand.Line.SetPosition(1, endPoint);
            Color idleColor = isHandTracking
                ? new Color(0.65f, 0.88f, 1.0f, 0.72f)
                : new Color(0.35f, 0.78f, 1.0f, 0.90f);
            Color activeColor = hitBrowserScreen
                ? new Color(0.45f, 0.96f, 0.65f, 0.95f)
                : (hitInteractable ? Color.white : idleColor);
            if (isHandTracking && pinchStrength > 0.25f)
                activeColor = Color.Lerp(activeColor, new Color(0.35f, 0.95f, 1.0f, 1.0f), pinchStrength);
            hand.Line.startColor = activeColor;
        }

        private void UpdatePointerDot(ControllerHand hand, Vector3 worldHitPos, Vector3 rayDir, bool isHoveringInteractable, float minPullback = 0.005f)
        {
            if (hand == null || hand.Dot == null)
                return;

            Vector3 eyePos = headCameraTransform != null ? headCameraTransform.position : hand.Root.position;
            float viewDist = Mathf.Max(0.25f, Vector3.Distance(eyePos, worldHitPos));
            float angularScale = isHoveringInteractable
                ? pointerDotAngularScale * pointerDotHoverScaleMultiplier
                : pointerDotAngularScale;
            float dotScale = Mathf.Clamp(viewDist * angularScale, pointerDotMinScale, pointerDotMaxScale);

            // Pull the dot slightly toward the viewer proportional to its scaled radius so it never clips into distant screens/UI
            float pullback = Mathf.Max(minPullback, dotScale * 0.55f);
            hand.Dot.SetActive(true);
            hand.Dot.transform.position = worldHitPos - rayDir * pullback;
            hand.Dot.transform.localScale = Vector3.one * dotScale;

            if (hand.Line != null)
                hand.Line.endWidth = Mathf.Clamp(viewDist * 0.0022f, 0.0018f, 0.045f);
        }

        private void UpdatePointerActivity(ControllerHand hand, Vector3 localPos, Quaternion localRot, bool anyButton, Vector2 thumbstick)
        {
            bool active = anyButton || thumbstick.sqrMagnitude > 0.02f ||
                          hand.GrabbedHud != null || hand.GrabbedScreen != null ||
                          hand.ActiveCornerGrip != null || hand.ActiveSlider != null || hand.IsBrowserPointerDown;

            if (!hand.HasActivityAnchor)
            {
                hand.HasActivityAnchor = true;
                hand.ActivityAnchorPos = localPos;
                hand.ActivityAnchorRot = localRot;
                active = true;
            }
            else if (Vector3.Distance(localPos, hand.ActivityAnchorPos) > pointerWakeMoveMeters ||
                     Quaternion.Angle(localRot, hand.ActivityAnchorRot) > pointerWakeRotateDegrees)
            {
                active = true;
            }

            if (active)
            {
                hand.ActivityAnchorPos = localPos;
                hand.ActivityAnchorRot = localRot;
                hand.IdleTime = 0f;
            }
            else
            {
                hand.IdleTime += Time.unscaledDeltaTime;
            }
        }

        private void ApplyPointerVisibility(ControllerHand hand)
        {
            if (hand == null || hand.Line == null)
                return;

            float dt = Time.unscaledDeltaTime;
            bool shouldShow = !autoHidePointerWhenIdle || hand.IdleTime < pointerIdleHideDelaySeconds;
            if (shouldShow)
                hand.PointerAlpha = Mathf.MoveTowards(hand.PointerAlpha, 1f, pointerFadeInDuration > 0.001f ? dt / pointerFadeInDuration : 1f);
            else
                hand.PointerAlpha = Mathf.MoveTowards(hand.PointerAlpha, 0f, pointerFadeOutDuration > 0.001f ? dt / pointerFadeOutDuration : 1f);

            float a = hand.PointerAlpha;
            bool visible = a > 0.005f;

            if (hand.Line.enabled)
            {
                if (!visible)
                {
                    hand.Line.enabled = false;
                }
                else
                {
                    Color s = hand.Line.startColor;
                    s.a *= a;
                    hand.Line.startColor = s;
                    hand.Line.endColor = new Color(s.r, s.g, s.b, 0.35f * a);
                }
            }

            if (hand.Dot != null && hand.Dot.activeSelf)
            {
                if (!visible)
                    hand.Dot.SetActive(false);
                else if (hand.DotMaterial != null)
                {
                    Color c = hand.DotBaseColor;
                    c.a *= a;
                    hand.DotMaterial.color = c;
                    if (hand.DotMaterial.HasProperty("_BaseColor")) hand.DotMaterial.SetColor("_BaseColor", c);
                }
            }

            if (!visible && hand.HandOriginDot != null && hand.HandOriginDot.activeSelf)
                hand.HandOriginDot.SetActive(false);
        }

        private void NotifyHudPointerActive()
        {
            if (_cinemaHud == null)
                _cinemaHud = FindAnyObjectByType<CinemaHudController>();
            _cinemaHud?.NotifyPointerOnHud();
        }

        private void WakeHud()
        {
            if (_cinemaHud == null)
                _cinemaHud = FindAnyObjectByType<CinemaHudController>();
            _cinemaHud?.WakeHud();
        }

        private void SetHoveredButton(ControllerHand hand, Button newHovered)
        {
            if (hand.HoveredButton == newHovered)
                return;

            if (hand.HoveredButton != null)
            {
                bool otherHandHovering = (_leftHand != null && _leftHand != hand && _leftHand.HoveredButton == hand.HoveredButton) ||
                                         (_rightHand != null && _rightHand != hand && _rightHand.HoveredButton == hand.HoveredButton);
                if (!otherHandHovering)
                {
                    var oldSpatial = hand.HoveredButton.GetComponent<SpatialUiInteractable>();
                    if (oldSpatial != null) oldSpatial.SetHovered(false);
                    else hand.HoveredButton.transform.localScale = Vector3.one;
                }
            }

            hand.HoveredButton = newHovered;
            if (newHovered != null)
            {
                var newSpatial = newHovered.GetComponent<SpatialUiInteractable>();
                if (newSpatial != null) newSpatial.SetHovered(true);
                else newHovered.transform.localScale = Vector3.one * 1.045f;

                SpatialUiAudio.PlayHover(newHovered.transform.position);
                SpatialUiAudio.SendHaptic(hand.Node, 0.08f, 0.018f);
            }
        }

        private void SetHoveredHudHandle(ControllerHand hand, HudDragHandle newHovered)
        {
            if (hand.HoveredHudHandle == newHovered)
                return;
            if (hand.HoveredHudHandle != null)
                hand.HoveredHudHandle.SetHovered(false);
            hand.HoveredHudHandle = newHovered;
            if (newHovered != null)
                newHovered.SetHovered(true);
        }

        private void SetHoveredCornerGrip(ControllerHand hand, ScreenCornerGripHandle newHovered)
        {
            if (hand.HoveredCornerGrip == newHovered)
                return;
            if (hand.HoveredCornerGrip != null)
                hand.HoveredCornerGrip.SetHovered(false);
            hand.HoveredCornerGrip = newHovered;
            if (newHovered != null)
                newHovered.SetHovered(true);
        }

        private void SetHoveredScreenMoveBar(ControllerHand hand, ScreenMoveBarHandle newHovered)
        {
            if (hand.HoveredScreenMoveBar == newHovered)
                return;
            if (hand.HoveredScreenMoveBar != null)
                hand.HoveredScreenMoveBar.SetHovered(false);
            hand.HoveredScreenMoveBar = newHovered;
            if (newHovered != null)
                newHovered.SetHovered(true);
        }

        private void CancelBrowserPointerIfActive(ControllerHand hand)
        {
            if (hand.IsBrowserPointerDown)
            {
                hand.IsBrowserPointerDown = false;
                if (playerController != null && playerController.BrowserBackend != null)
                    playerController.BrowserBackend.SendPointerCancel(hand.LastBrowserUv);
            }
        }

        private static void ReleaseAllGrabs(ControllerHand hand)
        {
            if (hand == null)
                return;
            ReleaseGrabbedScreen(hand);
            ReleaseGrabbedHud(hand);
            ReleaseActiveCornerGrip(hand);
        }

        private static void ReleaseGrabbedHud(ControllerHand hand)
        {
            if (hand.GrabbedHud != null)
            {
                hand.GrabbedHud.EndGrab();
                hand.GrabbedHud = null;
            }
            hand.GrabbedHudWithGrip = false;
        }

        private static void ReleaseActiveCornerGrip(ControllerHand hand)
        {
            if (hand.ActiveCornerGrip != null)
            {
                hand.ActiveCornerGrip.SetDragging(false);
                hand.ActiveCornerGrip.Screen?.EndCornerResize();
                hand.ActiveCornerGrip = null;
            }
            hand.ActiveCornerWithGrip = false;
        }

        private static void ReleaseGrabbedScreen(ControllerHand hand)
        {
            if (hand.ActiveScreenMoveBar != null)
            {
                hand.ActiveScreenMoveBar.SetDragging(false);
                hand.ActiveScreenMoveBar = null;
            }
            if (hand.GrabbedScreen != null)
            {
                hand.GrabbedScreen.EndGrab();
                hand.GrabbedScreen = null;
            }
            hand.GrabbedWithGrip = false;
        }

        private static void UpdateSliderFromRay(Slider slider, Ray ray)
        {
            var rt = slider.GetComponent<RectTransform>();
            if (rt == null) return;

            var plane = new Plane(rt.forward, rt.position);
            if (plane.Raycast(ray, out float enter))
            {
                Vector3 worldHit = ray.GetPoint(enter);
                Vector3 localHit = rt.InverseTransformPoint(worldHit);
                Rect rect = rt.rect;
                if (rect.width > 0.001f)
                {
                    float norm = Mathf.InverseLerp(rect.xMin, rect.xMax, localHit.x);
                    slider.value = Mathf.Lerp(slider.minValue, slider.maxValue, norm);
                }
            }
        }

#if UNITY_EDITOR && ENABLE_INPUT_SYSTEM
        private void UpdateEditorMouseFallback()
        {
            var mouse = UnityEngine.InputSystem.Mouse.current;
            var cam = Camera.main;
            if (mouse == null || cam == null)
                return;

            Vector2 mousePos = mouse.position.ReadValue();
            Ray ray = cam.ScreenPointToRay(mousePos);

            bool leftPressed = mouse.leftButton.wasPressedThisFrame;
            bool leftHeld = mouse.leftButton.isPressed;
            bool leftReleased = mouse.leftButton.wasReleasedThisFrame;

            bool rightPressed = mouse.rightButton.wasPressedThisFrame;
            bool rightHeld = mouse.rightButton.isPressed;
            bool rightReleased = mouse.rightButton.wasReleasedThisFrame;

            Vector2 scroll = mouse.scroll.ReadValue();
            Transform head = headCameraTransform != null ? headCameraTransform : cam.transform;

            // Active Editor HUD Drag
            if (_editorGrabbedHud != null)
            {
                NotifyHudPointerActive();
                bool held = _editorHudGrabbedWithRightClick ? rightHeld : leftHeld;
                if (held)
                {
                    _editorGrabbedHud.UpdateGrab(ray, head, new Vector2(0f, scroll.y * 0.08f), Time.unscaledDeltaTime);
                    return;
                }
                else
                {
                    _editorGrabbedHud.EndGrab();
                    _editorGrabbedHud = null;
                }
            }

            // Active Editor Screen Move Bar Drag
            if (_editorActiveScreenMoveBar != null && _editorActiveScreenMoveBar.Screen != null)
            {
                _editorActiveScreenMoveBar.Screen.GetComponent<ScreenCornerGrips>()?.NotifyPointerOnScreen();
                bool held = _editorScreenGrabbedWithRightClick ? rightHeld : leftHeld;
                if (held)
                {
                    _editorActiveScreenMoveBar.Screen.UpdateGrab(ray, head, new Vector2(0f, scroll.y * 0.08f), Time.unscaledDeltaTime);
                    if (!_editorActiveScreenMoveBar.Screen.IsBeingMoved)
                    {
                        _editorActiveScreenMoveBar.SetDragging(false);
                        _editorActiveScreenMoveBar = null;
                    }
                    return;
                }
                else
                {
                    _editorActiveScreenMoveBar.SetDragging(false);
                    _editorActiveScreenMoveBar.Screen.EndGrab();
                    _editorActiveScreenMoveBar = null;
                }
            }

            // Active Editor Corner-Grip Resize
            if (_editorActiveCornerGrip != null && _editorActiveCornerGrip.Screen != null)
            {
                _editorActiveCornerGrip.Screen.GetComponent<ScreenCornerGrips>()?.NotifyPointerOnScreen();
                if (leftHeld)
                {
                    _editorActiveCornerGrip.Screen.UpdateCornerResize(ray, head, Time.unscaledDeltaTime);
                    return;
                }
                else
                {
                    _editorActiveCornerGrip.SetDragging(false);
                    _editorActiveCornerGrip.Screen.EndCornerResize();
                    _editorActiveCornerGrip = null;
                }
            }

            bool browserActive = playerController != null && playerController.IsBrowserMode && playerController.BrowserBackend != null;

            if (Physics.Raycast(ray, out RaycastHit hit, rayLength))
            {
                var hitScreenGrips = hit.collider.GetComponentInParent<ScreenCornerGrips>();
                if (hitScreenGrips != null)
                    hitScreenGrips.NotifyPointerOnScreen();

                var hitCinemaHud = hit.collider.GetComponentInParent<CinemaHudController>();
                if (hitCinemaHud != null)
                    hitCinemaHud.NotifyPointerOnHud();

                var hudHandle = hit.collider.GetComponentInParent<HudDragHandle>();
                if (_editorHoveredHudHandle != hudHandle)
                {
                    _editorHoveredHudHandle?.SetHovered(false);
                    _editorHoveredHudHandle = hudHandle;
                    _editorHoveredHudHandle?.SetHovered(true);
                }

                var screenMoveBar = hit.collider.GetComponentInParent<ScreenMoveBarHandle>();
                if (_editorHoveredScreenMoveBar != screenMoveBar)
                {
                    _editorHoveredScreenMoveBar?.SetHovered(false);
                    _editorHoveredScreenMoveBar = screenMoveBar;
                    _editorHoveredScreenMoveBar?.SetHovered(true);
                }

                var cornerGrip = hit.collider.GetComponentInParent<ScreenCornerGripHandle>();
                if (_editorHoveredCornerGrip != cornerGrip)
                {
                    _editorHoveredCornerGrip?.SetHovered(false);
                    _editorHoveredCornerGrip = cornerGrip;
                    _editorHoveredCornerGrip?.SetHovered(true);
                }

                if (hudHandle != null && hudHandle.TargetPanel != null && (leftPressed || rightPressed))
                {
                    _editorGrabbedHud = hudHandle.TargetPanel;
                    _editorHudGrabbedWithRightClick = rightPressed;
                    _editorGrabbedHud.BeginGrab(ray, head);
                    return;
                }

                if (screenMoveBar != null && screenMoveBar.Screen != null && screenMoveBar.Screen.AllowRepositioning && (leftPressed || rightPressed))
                {
                    _editorActiveScreenMoveBar = screenMoveBar;
                    _editorScreenGrabbedWithRightClick = rightPressed;
                    _editorActiveScreenMoveBar.SetDragging(true);
                    _editorActiveScreenMoveBar.Screen.BeginGrab(ray, head);
                    return;
                }

                if (cornerGrip != null && cornerGrip.Screen != null && leftPressed)
                {
                    _editorActiveCornerGrip = cornerGrip;
                    _editorActiveCornerGrip.SetDragging(true);
                    _editorActiveCornerGrip.Screen.BeginCornerResize(ray, head);
                    return;
                }

                var movableHud = hit.collider.GetComponentInParent<MovableHudPanel>();
                if (movableHud != null && rightPressed)
                {
                    _editorGrabbedHud = movableHud;
                    _editorHudGrabbedWithRightClick = true;
                    _editorGrabbedHud.BeginGrab(ray, head);
                    return;
                }

                var slider = hit.collider.GetComponentInParent<Slider>();
                var button = hit.collider.GetComponentInParent<Button>();

                Button nextEditorHover = (button != null && button.interactable) ? button : null;
                if (_editorHoveredButton != nextEditorHover)
                {
                    if (_editorHoveredButton != null)
                    {
                        var oldSpatial = _editorHoveredButton.GetComponent<SpatialUiInteractable>();
                        if (oldSpatial != null) oldSpatial.SetHovered(false);
                        else _editorHoveredButton.transform.localScale = Vector3.one;
                    }
                    _editorHoveredButton = nextEditorHover;
                    if (_editorHoveredButton != null)
                    {
                        var newSpatial = _editorHoveredButton.GetComponent<SpatialUiInteractable>();
                        if (newSpatial != null) newSpatial.SetHovered(true);
                        else _editorHoveredButton.transform.localScale = Vector3.one * 1.045f;
                        SpatialUiAudio.PlayHover(_editorHoveredButton.transform.position);
                    }
                }

                if (slider != null || button != null)
                {
                    if (slider != null && slider.interactable && leftPressed)
                        _editorActiveSlider = slider;
                    if (button != null && button.interactable && leftPressed)
                    {
                        button.GetComponent<SpatialUiInteractable>()?.TriggerPress();
                        SpatialUiAudio.PlayClick(hit.point);
                        button.onClick?.Invoke();
                    }
                }
                else if (movableHud != null && leftPressed)
                {
                    _editorGrabbedHud = movableHud;
                    _editorHudGrabbedWithRightClick = false;
                    _editorGrabbedHud.BeginGrab(ray, head);
                }
                else if (browserActive && hit.collider.GetComponentInParent<CurvedCinemaScreen>() != null)
                {
                    Vector2 uv = hit.textureCoord;
                    _editorLastBrowserUv = uv;
                    var browser = playerController.BrowserBackend;

                    if (leftPressed)
                    {
                        _editorMouseDownOnBrowser = true;
                        browser.SendPointerDown(uv);
                    }
                    else if (leftHeld && _editorMouseDownOnBrowser)
                    {
                        browser.SendPointerMove(uv);
                    }
                    else if (leftReleased && _editorMouseDownOnBrowser)
                    {
                        _editorMouseDownOnBrowser = false;
                        browser.SendPointerUp(uv);
                    }

                    if (Mathf.Abs(scroll.y) > 0.01f || Mathf.Abs(scroll.x) > 0.01f)
                        browser.SendScroll(uv, scroll.x * 0.01f, scroll.y * 0.01f);
                }
            }
            else
            {
                if (_editorHoveredButton != null)
                {
                    var oldSpatial = _editorHoveredButton.GetComponent<SpatialUiInteractable>();
                    if (oldSpatial != null) oldSpatial.SetHovered(false);
                    else _editorHoveredButton.transform.localScale = Vector3.one;
                    _editorHoveredButton = null;
                }
                if (_editorHoveredHudHandle != null)
                {
                    _editorHoveredHudHandle.SetHovered(false);
                    _editorHoveredHudHandle = null;
                }
                if (_editorHoveredCornerGrip != null)
                {
                    _editorHoveredCornerGrip.SetHovered(false);
                    _editorHoveredCornerGrip = null;
                }
                if (_editorHoveredScreenMoveBar != null)
                {
                    _editorHoveredScreenMoveBar.SetHovered(false);
                    _editorHoveredScreenMoveBar = null;
                }
            }

            if (_editorActiveSlider != null && leftHeld)
            {
                NotifyHudPointerActive();
                UpdateSliderFromRay(_editorActiveSlider, ray);
            }
            if (leftReleased)
            {
                _editorActiveSlider = null;
                if (_editorMouseDownOnBrowser)
                {
                    _editorMouseDownOnBrowser = false;
                    if (browserActive)
                        playerController.BrowserBackend.SendPointerUp(_editorLastBrowserUv);
                }
            }
        }
#endif
    }
}
