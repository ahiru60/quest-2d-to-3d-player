using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

namespace Quest2DTo3D
{
    /// <summary>
    /// Self-contained OpenXR / Meta Quest 6DoF Head + Left/Right Touch Controller rig
    /// with visible laser rays, hit dots, and direct World-Space uGUI Button & Slider interaction.
    /// Uses UnityEngine.XR.InputDevices directly so tracking works reliably with zero missing InputAction bindings.
    /// </summary>
    public class QuestHeadAndControllerRig : MonoBehaviour
    {
        [SerializeField] private Transform headCameraTransform;
        [SerializeField] private float rayLength = 6.0f;
        [SerializeField] private float triggerThreshold = 0.55f;

        private class ControllerHand
        {
            public XRNode Node;
            public Transform Root;
            public LineRenderer Line;
            public GameObject Dot;
            public bool WasTriggerDown;
            public Slider ActiveSlider;
            public Button HoveredButton;
        }

        private ControllerHand _leftHand;
        private ControllerHand _rightHand;
        private readonly List<XRNodeState> _nodeStates = new List<XRNodeState>();

        private void Awake()
        {
            if (headCameraTransform == null && Camera.main != null)
                headCameraTransform = Camera.main.transform;

            _leftHand = CreateHand(XRNode.LeftHand, "LeftControllerRay", new Color(0.35f, 0.78f, 1f, 0.9f));
            _rightHand = CreateHand(XRNode.RightHand, "RightControllerRay", new Color(0.35f, 0.78f, 1f, 0.9f));
        }

        private ControllerHand CreateHand(XRNode node, string name, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);

            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = 0.004f;
            line.endWidth = 0.002f;
            line.material = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default"));
            line.material.color = color;
            line.startColor = color;
            line.endColor = new Color(color.r, color.g, color.b, 0.35f);

            var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            dot.name = name + "_Dot";
            Destroy(dot.GetComponent<Collider>());
            dot.transform.localScale = Vector3.one * 0.018f;
            var dotMat = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default"));
            dotMat.color = Color.white;
            dot.GetComponent<MeshRenderer>().sharedMaterial = dotMat;
            dot.SetActive(false);

            return new ControllerHand
            {
                Node = node,
                Root = go.transform,
                Line = line,
                Dot = dot
            };
        }

        private void Update()
        {
            UpdateHeadPose();
            UpdateHand(_leftHand);
            UpdateHand(_rightHand);
        }

        private void OnBeforeRender()
        {
            UpdateHeadPose();
        }

        private void OnEnable()
        {
            Application.onBeforeRender += OnBeforeRender;
        }

        private void OnDisable()
        {
            Application.onBeforeRender -= OnBeforeRender;
        }

        private void UpdateHeadPose()
        {
            if (headCameraTransform == null)
                return;

            // Primary: XR InputDevices CenterEye (Meta Quest OpenXR)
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

        private void UpdateHand(ControllerHand hand)
        {
            var device = InputDevices.GetDeviceAtXRNode(hand.Node);
            if (!device.isValid)
            {
                hand.Line.enabled = false;
                hand.Dot.SetActive(false);
                return;
            }

            bool hasPos = device.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 localPos);
            bool hasRot = device.TryGetFeatureValue(CommonUsages.deviceRotation, out Quaternion localRot);

            if (!hasPos || !hasRot)
            {
                hand.Line.enabled = false;
                hand.Dot.SetActive(false);
                return;
            }

            hand.Line.enabled = true;
            hand.Root.localPosition = localPos;
            hand.Root.localRotation = localRot;

            Vector3 origin = hand.Root.position;
            Vector3 dir = hand.Root.forward;

            // Read trigger or primary button (works for Quest Touch trigger AND hand-tracking pinch)
            bool triggerDown = false;
            if (device.TryGetFeatureValue(CommonUsages.trigger, out float triggerVal) && triggerVal > triggerThreshold)
                triggerDown = true;
            if (device.TryGetFeatureValue(CommonUsages.triggerButton, out bool triggerBtn) && triggerBtn)
                triggerDown = true;
            if (device.TryGetFeatureValue(CommonUsages.primaryButton, out bool aBtn) && aBtn)
                triggerDown = true;

            bool triggerJustPressed = triggerDown && !hand.WasTriggerDown;
            bool triggerJustReleased = !triggerDown && hand.WasTriggerDown;
            hand.WasTriggerDown = triggerDown;

            Vector3 endPoint = origin + dir * rayLength;
            bool hitUi = false;

            if (Physics.Raycast(origin, dir, out RaycastHit hit, rayLength))
            {
                endPoint = hit.point;
                hand.Dot.SetActive(true);
                hand.Dot.transform.position = hit.point - dir * 0.005f;
                hitUi = true;

                // Handle Slider dragging
                var slider = hit.collider.GetComponentInParent<Slider>();
                if (slider != null)
                {
                    if (triggerJustPressed)
                        hand.ActiveSlider = slider;
                }

                // Handle Button clicks
                var button = hit.collider.GetComponentInParent<Button>();
                hand.HoveredButton = button;
                if (button != null && triggerJustPressed)
                {
                    button.onClick?.Invoke();
                }
            }
            else
            {
                hand.Dot.SetActive(false);
                hand.HoveredButton = null;
            }

            // Continue dragging active slider smoothly even if ray drifts slightly off collider vertically
            if (hand.ActiveSlider != null && triggerDown)
            {
                UpdateSliderFromRay(hand.ActiveSlider, new Ray(origin, dir));
            }
            if (triggerJustReleased)
            {
                hand.ActiveSlider = null;
            }

            hand.Line.SetPosition(0, origin);
            hand.Line.SetPosition(1, endPoint);
            hand.Line.startColor = hitUi ? Color.white : new Color(0.35f, 0.78f, 1f, 0.9f);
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
    }
}
