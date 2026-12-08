using System;
using System.Collections.Generic;
using UnityEngine;
#if META_XR_PLATFORM_SDK
using Oculus.Platform;
using Oculus.Platform.Models;
#endif

namespace Quest2DTo3D
{
    /// <summary>
    /// Handles Meta Horizon Store mandatory compliance:
    ///   1. VRC.Quest.Security.1 — Entitlement Check within 10 seconds of app launch.
    ///      Fails gracefully by pausing media/audio and cleanly exiting if unentitled.
    ///   2. Meta Platform IAP & Subscriptions (Oculus.Platform.IAP) — strictly uses
    ///      Meta's native commerce API with Restore Purchases support (no third-party gateways).
    ///
    /// To activate live Meta Platform calls on Quest:
    ///   1. Install the Meta XR Platform SDK (com.meta.xr.sdk.platform) in Unity.
    ///   2. Set your Meta Quest App ID in Resources/MetaPlatformConfig or Meta > Platform > Edit Settings.
    ///   3. Run Quest 2D-to-3D > 3. Run Meta Quest VRC Compliance Audit (auto-enables META_XR_PLATFORM_SDK).
    /// </summary>
    public class MetaPlatformComplianceManager : MonoBehaviour
    {
        public const string SkuProLifetime = "stage3d_pro_lifetime";
        public const string SkuProMonthly = "stage3d_pro_monthly";
        public const string SkuProYearly = "stage3d_pro_yearly";

        [Header("Meta Horizon Store Configuration")]
        [Tooltip("Paste your numeric Meta Horizon App ID from the Meta Developer Dashboard.")]
        [SerializeField] private string metaQuestAppId = "";

        [Tooltip("Seconds to display the entitlement failure message before cleanly quitting (VRC.Quest.Security.1).")]
        [SerializeField] private float quitDelayOnEntitlementFailure = 3.0f;

        [Header("Monetization Mode")]
        [Tooltip("If true, Pro features require an owned Meta IAP SKU (Freemium model). If false, app is paid upfront.")]
        [SerializeField] private bool useFreemiumProIap = false;

        public static MetaPlatformComplianceManager Instance { get; private set; }

        public bool IsEntitlementCheckComplete { get; private set; }
        public bool IsUserEntitled { get; private set; } = true;
        public bool IsProUnlocked => !useFreemiumProIap || _ownedSkus.Contains(SkuProLifetime) ||
                                     _ownedSkus.Contains(SkuProMonthly) || _ownedSkus.Contains(SkuProYearly);
        public string StatusMessage { get; private set; } = "Initializing Meta Platform...";
        public IReadOnlyCollection<string> OwnedSkus => _ownedSkus;

        public event Action<bool, string> OnEntitlementResolved;
        public event Action OnPurchasesUpdated;

        private readonly HashSet<string> _ownedSkus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _quitScheduled;
        private float _quitTimer;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            if (Instance != null)
                return;

            var go = new GameObject("MetaPlatformComplianceManager");
            DontDestroyOnLoad(go);
            go.AddComponent<MetaPlatformComplianceManager>();
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);
        }

        private void Start()
        {
            if (!IsEntitlementCheckComplete)
                BeginEntitlementCheck();
        }

        private void Update()
        {
            if (!_quitScheduled)
                return;

            _quitTimer -= Time.unscaledDeltaTime;
            if (_quitTimer <= 0f)
            {
                _quitScheduled = false;
                Debug.LogError("[MetaPlatformCompliance] Exiting application after failed Meta entitlement check.");
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false;
#else
                UnityEngine.Application.Quit();
#endif
            }
        }

        /// <summary>
        /// VRC.Quest.Security.1: Must run within 10 seconds of launch.
        /// </summary>
        public void BeginEntitlementCheck()
        {
#if META_XR_PLATFORM_SDK && !UNITY_EDITOR
            try
            {
                if (Core.IsInitialized())
                {
                    RequestEntitlementCheck();
                    return;
                }

                StatusMessage = "Initializing Meta Horizon Platform...";
                var initRequest = !string.IsNullOrWhiteSpace(metaQuestAppId)
                    ? Core.AsyncInitialize(metaQuestAppId.Trim())
                    : Core.AsyncInitialize();

                if (initRequest == null)
                {
                    FailEntitlementGracefully("Unable to initialize Meta Horizon Platform SDK. Please launch from your Quest Library.");
                    return;
                }

                initRequest.OnComplete(HandlePlatformInitializeCallback);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MetaPlatformCompliance] Platform SDK initialization failed: {ex.Message}");
                FailEntitlementGracefully("Unable to verify Meta Horizon Store license. Please launch from your Quest Library.");
            }
#else
            IsEntitlementCheckComplete = true;
            IsUserEntitled = true;
#if UNITY_EDITOR
            StatusMessage = "Editor Mode (Meta Entitlement bypassed in Editor)";
#else
            StatusMessage = "Meta XR Platform SDK not installed yet (add com.meta.xr.sdk.platform before Horizon Store submission)";
            Debug.LogWarning("[MetaPlatformCompliance] META_XR_PLATFORM_SDK is not defined. Install Meta XR Platform SDK before submitting to Meta Horizon Store.");
#endif
            OnEntitlementResolved?.Invoke(true, StatusMessage);
#endif
        }

        public bool IsSkuOwned(string sku)
        {
            if (string.IsNullOrWhiteSpace(sku))
                return false;
            return _ownedSkus.Contains(sku.Trim());
        }

        /// <summary>
        /// Triggers Meta's native Horizon Store IAP checkout flow (no third-party payment gateways).
        /// </summary>
        public void PurchaseSku(string sku)
        {
            if (string.IsNullOrWhiteSpace(sku))
                return;

#if META_XR_PLATFORM_SDK && !UNITY_EDITOR
            if (!IsUserEntitled)
            {
                StatusMessage = "Cannot purchase: Meta app entitlement check has not passed.";
                return;
            }

            StatusMessage = $"Opening Meta Store checkout for {sku}...";
            var checkoutReq = IAP.LaunchCheckoutFlow(sku);
            if (checkoutReq == null)
            {
                StatusMessage = "Meta Store checkout unavailable (Platform SDK not initialized).";
                Debug.LogWarning($"[MetaPlatformCompliance] IAP.LaunchCheckoutFlow('{sku}') returned null.");
                OnPurchasesUpdated?.Invoke();
                return;
            }

            checkoutReq.OnComplete(msg =>
            {
                if (msg.IsError)
                {
                    StatusMessage = $"Checkout cancelled or failed: {msg.GetError().Message}";
                    Debug.LogWarning($"[MetaPlatformCompliance] IAP checkout failed for {sku}: {msg.GetError().Message}");
                    OnPurchasesUpdated?.Invoke();
                    return;
                }

                Purchase purchase = msg.Data;
                if (purchase != null && !string.IsNullOrEmpty(purchase.Sku))
                {
                    _ownedSkus.Add(purchase.Sku);
                    StatusMessage = $"Unlocked: {purchase.Sku}";
                    Debug.Log($"[MetaPlatformCompliance] Meta IAP purchase succeeded: {purchase.Sku}");
                }

                RestorePurchases();
            });
#else
            StatusMessage = "Meta IAP checkout requires Meta XR Platform SDK on a Quest device.";
            Debug.Log($"[MetaPlatformCompliance] PurchaseSku('{sku}') called without META_XR_PLATFORM_SDK active.");
            OnPurchasesUpdated?.Invoke();
#endif
        }

        public void PurchaseProLifetime() => PurchaseSku(SkuProLifetime);

        /// <summary>
        /// Queries Meta Platform IAP for all purchases owned by the signed-in Meta user.
        /// Required so reinstalls and secondary headsets restore unlocked content.
        /// </summary>
        public void RestorePurchases()
        {
#if META_XR_PLATFORM_SDK && !UNITY_EDITOR
            StatusMessage = "Restoring Meta Store purchases...";
            var purchasesReq = IAP.GetViewerPurchases();
            if (purchasesReq == null)
            {
                StatusMessage = "Meta Store purchase restore unavailable (Platform SDK not initialized).";
                Debug.LogWarning("[MetaPlatformCompliance] IAP.GetViewerPurchases() returned null.");
                OnPurchasesUpdated?.Invoke();
                return;
            }

            purchasesReq.OnComplete(msg =>
            {
                if (msg.IsError)
                {
                    StatusMessage = $"Restore failed: {msg.GetError().Message}";
                    Debug.LogWarning($"[MetaPlatformCompliance] GetViewerPurchases error: {msg.GetError().Message}");
                    OnPurchasesUpdated?.Invoke();
                    return;
                }

                _ownedSkus.Clear();
                PurchaseList purchases = msg.Data;
                if (purchases != null)
                {
                    foreach (Purchase p in purchases)
                    {
                        if (p != null && !string.IsNullOrEmpty(p.Sku))
                            _ownedSkus.Add(p.Sku);
                    }
                }

                StatusMessage = _ownedSkus.Count > 0
                    ? $"Meta Store Verified ({_ownedSkus.Count} add-on{(_ownedSkus.Count == 1 ? "" : "s")} restored)"
                    : "Meta Store Verified (No add-ons found)";
                OnPurchasesUpdated?.Invoke();
            });
#else
            StatusMessage = "Meta Store Verified (Local / Dev Build)";
            OnPurchasesUpdated?.Invoke();
#endif
        }

#if META_XR_PLATFORM_SDK
        private void HandlePlatformInitializeCallback(Message<PlatformInitialize> msg)
        {
            if (msg == null || msg.IsError || msg.Data == null || msg.Data.Result != PlatformInitializeResult.Success)
            {
                string resultStr = msg?.Data != null ? msg.Data.Result.ToString() : "NullData";
                string err = msg?.GetError()?.Message ?? "Unknown platform initialization error";
                Debug.LogError($"[MetaPlatformCompliance] Platform SDK async init FAILED ({resultStr}): {err}");
                FailEntitlementGracefully("Unable to initialize Meta Horizon Platform. Please launch STAGE3D from your Meta Quest Library.");
                return;
            }

            RequestEntitlementCheck();
        }

        private void RequestEntitlementCheck()
        {
            try
            {
                StatusMessage = "Verifying Meta Horizon Store entitlement...";
                var req = Entitlements.IsUserEntitledToApplication();
                if (req == null)
                {
                    Debug.LogError("[MetaPlatformCompliance] Entitlements.IsUserEntitledToApplication() returned null (Platform SDK not initialized).");
                    FailEntitlementGracefully("Unable to verify Meta Horizon Store license. Please launch from your Quest Library.");
                    return;
                }

                req.OnComplete(HandleEntitlementCallback);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MetaPlatformCompliance] Entitlement check threw exception: {ex.Message}");
                FailEntitlementGracefully("Unable to verify Meta Horizon Store license. Please launch from your Quest Library.");
            }
        }

        private void HandleEntitlementCallback(Message msg)
        {
            IsEntitlementCheckComplete = true;

            if (msg != null && !msg.IsError)
            {
                IsUserEntitled = true;
                StatusMessage = "Meta Horizon Store Entitlement Verified";
                Debug.Log("[MetaPlatformCompliance] User is entitled to STAGE3D.");
                OnEntitlementResolved?.Invoke(true, StatusMessage);
                RestorePurchases();
            }
            else
            {
                string err = msg != null ? msg.GetError().Message : "Unknown platform error";
                Debug.LogError($"[MetaPlatformCompliance] Entitlement check FAILED: {err}");
                FailEntitlementGracefully("Meta Horizon Store license verification failed. Please purchase or launch STAGE3D from your Meta Quest Library.");
            }
        }
#endif

        private void FailEntitlementGracefully(string reason)
        {
            IsEntitlementCheckComplete = true;
            IsUserEntitled = false;
            StatusMessage = reason;

            // VRC.Quest.Security.1: Silence both Unity audio and native Media3/WebView audio and cleanly exit rather than hanging or crashing.
            AudioListener.pause = true;
            AudioListener.volume = 0f;
            var player = FindAnyObjectByType<Quest2DTo3DPlayerController>();
            player?.EnterIdleBlackScreen();

            OnEntitlementResolved?.Invoke(false, reason);

            _quitScheduled = true;
            _quitTimer = Mathf.Max(0.5f, quitDelayOnEntitlementFailure);
        }
    }
}
