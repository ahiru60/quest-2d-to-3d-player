namespace Quest2DTo3D
{
    /// <summary>
    /// Centralized Privacy Policy, Data Use Disclosure, and Open-Source License attributions
    /// surfaced in the STAGE3D Settings tab for Meta Horizon Store compliance.
    /// </summary>
    public static class LegalAndComplianceNotices
    {
        // Public Privacy Policy & Support URLs (served from /docs via GitHub Pages).
        public const string PrivacyPolicyUrl = "https://ahiru60.github.io/quest-2d-to-3d-player/privacy.html";
        public const string SupportUrl = "https://ahiru60.github.io/quest-2d-to-3d-player/support.html";

        public const string PrivacySummary =
            "PRIVACY & ON-DEVICE AI DISCLOSURE\n" +
            "• 100% On-Device Processing: All video decoding and AI 2D-to-3D depth estimation run locally on your Meta Quest GPU/CPU. " +
            "No video frames, local files, or browsing history are uploaded to external servers.\n" +
            "• Storage Permission (READ_MEDIA_VIDEO): Used solely to list and play video files stored on your headset.\n" +
            "• In-App Web Browser: Connects directly to websites you choose to visit. STAGE3D does not bypass ads or DRM.\n" +
            "• Purchases & Licensing: Handled exclusively via Meta Horizon Store & Meta Platform IAP.\n" +
            "• Full Privacy Policy: " + PrivacyPolicyUrl;

        public const string OpenSourceLicenses =
            "OPEN-SOURCE LICENSES & ATTRIBUTIONS\n" +
            "• MiDaS v2.1 Small (Intel ISL) — MIT License\n" +
            "• Google LiteRT / TensorFlow Lite — Apache License 2.0\n" +
            "• AndroidX Media3 (ExoPlayer) — Apache License 2.0\n" +
            "• AndroidX WebKit — Apache License 2.0\n" +
            "• NextLib / FFmpeg Media3 Extension — GNU LGPL v2.1+ (hardware MediaCodec prioritized)\n" +
            "• Unity OpenXR & XR Composition Layers — Unity Companion License";
    }
}
