using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Quest2DTo3D
{
    /// <summary>
    /// Per-frame stereo convergence and adaptive depth-strength metadata derived from the depth map.
    /// Classifies shot scale (wide-angle vs. close-up), computes a VR-comfortable zero-parallax
    /// convergence target, measures depth span / volumetric spread / horizontal disocclusion cliffs /
    /// side-border window violations, and detects hard scene cuts.
    /// </summary>
    public struct ConvergenceFrameMeta
    {
        public float TargetConvergence;
        public float FarDepth;          // P05 active depth (far plane)
        public float NearDepth;         // P95 active depth (near plane)
        public float DepthSpan;         // NearDepth - FarDepth (active dynamic depth range)
        public float DepthIqr;          // P75 - P25 (volumetric mid-depth spread)
        public float MaxHorizontalJump; // P95 horizontal depth discontinuity (epipolar tear risk)
        public float DisocclusionRisk;  // 0 = smooth gradients, 1 = harsh foreground-background cliffs
        public float SideBorderNear;    // P85 near depth along left/right inner edges (window violation)
        public float CloseUpScore;      // 0 = Wide-Angle, 1 = Close-Up / Short shot
        public float MotionLevel;       // 0 = Static camera, 1 = Strong handheld / pan motion (excluding hard cuts)
        public bool IsSceneCut;
        public bool IsValid;

        public static ConvergenceFrameMeta Default => new ConvergenceFrameMeta
        {
            TargetConvergence = 0.5f,
            FarDepth = 0.08f,
            NearDepth = 0.85f,
            DepthSpan = 0.77f,
            DepthIqr = 0.35f,
            MaxHorizontalJump = 0.20f,
            DisocclusionRisk = 0.20f,
            SideBorderNear = 0.45f,
            CloseUpScore = 0.5f,
            MotionLevel = 0f,
            IsSceneCut = false,
            IsValid = false
        };

        public static ConvergenceFrameMeta Lerp(in ConvergenceFrameMeta a, in ConvergenceFrameMeta b, float t)
        {
            if (!a.IsValid) return b;
            if (!b.IsValid) return a;

            // Never interpolate across a hard scene cut: snap cleanly at the midpoint
            if (b.IsSceneCut)
            {
                return t >= 0.5f ? b : a;
            }

            return new ConvergenceFrameMeta
            {
                TargetConvergence = Mathf.Lerp(a.TargetConvergence, b.TargetConvergence, t),
                FarDepth = Mathf.Lerp(a.FarDepth, b.FarDepth, t),
                NearDepth = Mathf.Lerp(a.NearDepth, b.NearDepth, t),
                DepthSpan = Mathf.Lerp(a.DepthSpan, b.DepthSpan, t),
                DepthIqr = Mathf.Lerp(a.DepthIqr, b.DepthIqr, t),
                MaxHorizontalJump = Mathf.Lerp(a.MaxHorizontalJump, b.MaxHorizontalJump, t),
                DisocclusionRisk = Mathf.Lerp(a.DisocclusionRisk, b.DisocclusionRisk, t),
                SideBorderNear = Mathf.Lerp(a.SideBorderNear, b.SideBorderNear, t),
                CloseUpScore = Mathf.Lerp(a.CloseUpScore, b.CloseUpScore, t),
                MotionLevel = Mathf.Lerp(a.MotionLevel, b.MotionLevel, t),
                IsSceneCut = false,
                IsValid = true
            };
        }
    }

    /// <summary>
    /// Zero-GC, lightweight depth-distribution analyzer for Meta Quest VR.
    /// Distinguishes wide-angle/establishing shots from tight close-up shots using
    /// a 16x9 subsampled depth grid (~0.03 ms CPU) and outputs a VR-safe convergence target.
    /// </summary>
    public sealed class DynamicConvergenceAnalyzer : IDisposable
    {
        private const int GridW = 16;
        private const int GridH = 9;
        private const int GridCount = GridW * GridH;
        private const float SceneCutMadThreshold = 0.14f;

        private readonly float[] _currGrid = new float[GridCount];
        private readonly float[] _prevGrid = new float[GridCount];
        private readonly float[] _sortedActive = new float[GridCount];
        private readonly float[] _horizontalJumps = new float[GridCount];
        private readonly float[] _centerSamples = new float[64];
        private readonly float[] _sideBorderSamples = new float[32];
        private bool _hasPrevGrid;

        // Live/Demo mode tiny GPU downsample target (16x9 R16 = 288 bytes)
        private RenderTexture _liveDownsampleRT;
        private bool _liveReadbackInFlight;

        public bool HasLiveReadbackInFlight => _liveReadbackInFlight;

        public void Reset()
        {
            _hasPrevGrid = false;
        }

        /// <summary>
        /// Zero-GC, zero-GPU-readback helper that subsamples a bottom-up RFloat native depth buffer
        /// (already in CPU RAM from QuestLiteRTDepthEngine) directly into a 16x9 float grid (~3 us!).
        /// </summary>
        public static unsafe bool SampleRFloatBottomUpToGrid16x9(IntPtr rFloatPtr, int width, int height, float[] dstGrid144)
        {
            if (rFloatPtr == IntPtr.Zero || width < 4 || height < 4 || dstGrid144 == null || dstGrid144.Length < GridCount)
                return false;

            float* ptr = (float*)rFloatPtr.ToPointer();
            for (int gy = 0; gy < GridH; gy++)
            {
                // Native LiteRT paired output is bottom-up (row 0 = bottom/ground, row H-1 = top/sky), matching _currGrid!
                int py = Mathf.Clamp((int)(((gy + 0.5f) / GridH) * height), 0, height - 1);
                int rowOffset = py * width;
                int dstRow = gy * GridW;
                for (int gx = 0; gx < GridW; gx++)
                {
                    int px = Mathf.Clamp((int)(((gx + 0.5f) / GridW) * width), 0, width - 1);
                    float d = ptr[rowOffset + px];
                    dstGrid144[dstRow + gx] = float.IsFinite(d) ? Mathf.Clamp01(d) : 0.5f;
                }
            }
            return true;
        }

        /// <summary>
        /// Analyzes a pre-sampled 16x9 bottom-up depth grid directly on CPU with ZERO GPU blit and ZERO AsyncGPUReadback!
        /// </summary>
        public ConvergenceFrameMeta AnalyzePreSampledGrid16x9(float[] srcGrid144, bool invertDepth)
        {
            if (srcGrid144 == null || srcGrid144.Length < GridCount)
                return ConvergenceFrameMeta.Default;

            for (int i = 0; i < GridCount; i++)
            {
                float d = srcGrid144[i];
                _currGrid[i] = invertDepth ? (1f - d) : d;
            }
            return ComputeMetaFromGrid();
        }

        /// <summary>
        /// Analyzes an already-read-back R16 (little-endian ushort) depth buffer from DepthFrameCache.
        /// Zero extra GPU passes or allocations.
        /// </summary>
        public ConvergenceFrameMeta AnalyzeR16DepthBytes(byte[] r16Bytes, int width, int height, bool invertDepth)
        {
            if (r16Bytes == null || width < 4 || height < 4 || r16Bytes.Length < width * height * 2)
                return ConvergenceFrameMeta.Default;

            const float invU16 = 1f / 65535f;
            bool uvTopIsZero = SystemInfo.graphicsUVStartsAtTop;

            for (int gy = 0; gy < GridH; gy++)
            {
                // Normalize grid so gy = 0 is ALWAYS bottom of frame (ground) and gy = GridH-1 is ALWAYS top (sky)
                int srcGy = uvTopIsZero ? (GridH - 1 - gy) : gy;
                int py = Mathf.Clamp((int)(((srcGy + 0.5f) / GridH) * height), 0, height - 1);
                int rowOffset = py * width;
                for (int gx = 0; gx < GridW; gx++)
                {
                    int px = Mathf.Clamp((int)(((gx + 0.5f) / GridW) * width), 0, width - 1);
                    int byteIdx = (rowOffset + px) * 2;
                    int raw = r16Bytes[byteIdx] | (r16Bytes[byteIdx + 1] << 8);
                    float d = raw * invU16;
                    if (invertDepth) d = 1f - d;
                    _currGrid[gy * GridW + gx] = d;
                }
            }

            return ComputeMetaFromGrid();
        }

        /// <summary>
        /// Live/Demo mode async analysis: blits rawDepthTex into a tiny 16x9 R16 RenderTexture
        /// and performs a non-blocking AsyncGPUReadback (288 bytes).
        /// </summary>
        public bool RequestLiveAnalysis(Texture rawDepthTex, bool invertDepth, Action<ConvergenceFrameMeta> onReady)
        {
            if (rawDepthTex == null || _liveReadbackInFlight || onReady == null)
                return false;

            EnsureLiveDownsampleRT();
            Graphics.Blit(rawDepthTex, _liveDownsampleRT);
            _liveReadbackInFlight = true;
            bool uvTopIsZero = SystemInfo.graphicsUVStartsAtTop;

            AsyncGPUReadback.Request(_liveDownsampleRT, 0, TextureFormat.R16, request =>
            {
                _liveReadbackInFlight = false;
                if (request.hasError)
                    return;

                NativeArray<ushort> data = request.GetData<ushort>();
                if (data.Length != GridCount)
                    return;

                const float invU16 = 1f / 65535f;
                for (int gy = 0; gy < GridH; gy++)
                {
                    int srcGy = uvTopIsZero ? (GridH - 1 - gy) : gy;
                    int srcRow = srcGy * GridW;
                    int dstRow = gy * GridW;
                    for (int gx = 0; gx < GridW; gx++)
                    {
                        float d = data[srcRow + gx] * invU16;
                        if (invertDepth) d = 1f - d;
                        _currGrid[dstRow + gx] = d;
                    }
                }

                ConvergenceFrameMeta meta = ComputeMetaFromGrid();
                onReady.Invoke(meta);
            });

            return true;
        }

        private bool IsFlatLetterboxRow(int gy)
        {
            int rowOffset = gy * GridW;
            float minV = 1f;
            float maxV = 0f;
            for (int gx = 1; gx < GridW - 1; gx++)
            {
                float d = _currGrid[rowOffset + gx];
                if (d < minV) minV = d;
                if (d > maxV) maxV = d;
            }
            return (maxV - minV) < 0.025f;
        }

        private ConvergenceFrameMeta ComputeMetaFromGrid()
        {
            // 1. Detect active vertical bounds (skipping flat letterbox bars & top/bottom web player chrome)
            int activeMinY = 1;
            int activeMaxY = GridH - 2;
            if (IsFlatLetterboxRow(activeMinY) && activeMinY + 1 < activeMaxY - 1)
                activeMinY++;
            if (IsFlatLetterboxRow(activeMaxY) && activeMaxY - 1 > activeMinY + 1)
                activeMaxY--;

            // 2. Scene-cut detection + handheld camera motion intensity over active picture region
            bool isSceneCut = false;
            float motionLevel = 0f;
            if (_hasPrevGrid)
            {
                float mad = 0f;
                int madCount = 0;
                for (int gy = activeMinY; gy <= activeMaxY; gy++)
                {
                    int row = gy * GridW;
                    for (int gx = 1; gx <= GridW - 2; gx++)
                    {
                        mad += Mathf.Abs(_currGrid[row + gx] - _prevGrid[row + gx]);
                        madCount++;
                    }
                }
                mad = madCount > 0 ? (mad / madCount) : 0f;
                isSceneCut = mad > SceneCutMadThreshold;
                if (!isSceneCut)
                    motionLevel = Mathf.Clamp01(Mathf.InverseLerp(0.022f, 0.110f, mad));
            }

            Array.Copy(_currGrid, _prevGrid, GridCount);
            _hasPrevGrid = true;

            // 3. Active-picture percentiles (immune to 21:9 letterbox bars & web UI overlays)
            int activeCount = 0;
            for (int gy = activeMinY; gy <= activeMaxY; gy++)
            {
                int row = gy * GridW;
                for (int gx = 1; gx <= GridW - 2; gx++)
                {
                    _sortedActive[activeCount++] = _currGrid[row + gx];
                }
            }
            if (activeCount < 8)
                return ConvergenceFrameMeta.Default;

            Array.Sort(_sortedActive, 0, activeCount);
            float dFar = _sortedActive[Mathf.Clamp((int)(activeCount * 0.05f), 0, activeCount - 1)];
            float dP25 = _sortedActive[Mathf.Clamp((int)(activeCount * 0.25f), 0, activeCount - 1)];
            float dMedian = _sortedActive[Mathf.Clamp((int)(activeCount * 0.50f), 0, activeCount - 1)];
            float dP75 = _sortedActive[Mathf.Clamp((int)(activeCount * 0.75f), 0, activeCount - 1)];
            float dNearP90 = _sortedActive[Mathf.Clamp((int)(activeCount * 0.90f), 0, activeCount - 1)];
            float dNear = _sortedActive[Mathf.Clamp((int)(activeCount * 0.95f), 0, activeCount - 1)];
            float depthSpan = Mathf.Max(0f, dNear - dFar);
            float depthIqr = Mathf.Max(0f, dP75 - dP25);

            // 3b. Horizontal epipolar depth-discontinuity analysis (detects foreground-background cliffs
            //     that would tear / halo in StereoViewSynthesis if depthStrength is pushed too aggressively)
            int hJumpCount = 0;
            int steepEdgeCount = 0;
            for (int gy = activeMinY; gy <= activeMaxY; gy++)
            {
                int row = gy * GridW;
                for (int gx = 1; gx < GridW - 2; gx++)
                {
                    float jump = Mathf.Abs(_currGrid[row + gx + 1] - _currGrid[row + gx]);
                    _horizontalJumps[hJumpCount++] = jump;
                    if (jump > 0.22f)
                        steepEdgeCount++;
                }
            }

            float maxHorizontalJump = 0.15f;
            float disocclusionRisk = 0f;
            if (hJumpCount > 0)
            {
                Array.Sort(_horizontalJumps, 0, hJumpCount);
                maxHorizontalJump = _horizontalJumps[Mathf.Clamp((int)(hJumpCount * 0.95f), 0, hJumpCount - 1)];
                float steepRatio = steepEdgeCount / (float)hJumpCount;
                float jumpSeverity = Mathf.InverseLerp(0.18f, 0.58f, maxHorizontalJump);
                float densitySeverity = Mathf.InverseLerp(0.04f, 0.28f, steepRatio);
                disocclusionRisk = Mathf.Clamp01(0.68f * jumpSeverity + 0.32f * densitySeverity);
            }

            // 4. Center subject saliency, foreground mass ratio, ground-to-sky vertical gradient,
            //    and side-edge window violation check (left/right inner edges, excluding ground row)
            int centerCount = 0;
            float centerWeightedSum = 0f;
            float centerWeightTotal = 0f;

            int fgCount = 0;
            float bottomSum = 0f;
            int bottomCount = 0;
            float topSum = 0f;
            int topCount = 0;

            int sideBorderCount = 0;
            float centerY = (activeMinY + activeMaxY) * 0.5f;
            float halfY = Mathf.Max(1.5f, (activeMaxY - activeMinY) * 0.5f);

            for (int gy = activeMinY; gy <= activeMaxY; gy++)
            {
                int row = gy * GridW;
                for (int gx = 1; gx <= GridW - 2; gx++)
                {
                    float d = _currGrid[row + gx];

                    if (d > 0.62f || (d > dMedian + 0.14f && d > 0.50f))
                        fgCount++;

                    // gy == activeMinY is bottom of active picture (ground); activeMaxY is top (sky)
                    if (gy <= activeMinY + 1)
                    {
                        bottomSum += d;
                        bottomCount++;
                    }
                    else if (gy >= activeMaxY - 1)
                    {
                        topSum += d;
                        topCount++;
                    }

                    // Side borders only (left/right inner edges above ground row) for true stereo window violations
                    if ((gx == 1 || gx == GridW - 2) && gy > activeMinY)
                    {
                        if (sideBorderCount < _sideBorderSamples.Length)
                            _sideBorderSamples[sideBorderCount++] = d;
                    }

                    // Central subject saliency window
                    if (gx >= 4 && gx <= 11 && gy >= activeMinY + 1 && gy <= activeMaxY - 1)
                    {
                        float dx = (gx - 7.5f) / 4.0f;
                        float dy = (gy - centerY) / halfY;
                        float w = Mathf.Exp(-(dx * dx + dy * dy) * 0.70f);
                        centerWeightedSum += d * w;
                        centerWeightTotal += w;

                        if (centerCount < _centerSamples.Length)
                            _centerSamples[centerCount++] = d;
                    }
                }
            }

            float centerMean = centerWeightTotal > 0f ? (centerWeightedSum / centerWeightTotal) : dMedian;
            float centerP75 = centerMean;
            if (centerCount > 0)
            {
                Array.Sort(_centerSamples, 0, centerCount);
                int p75Idx = Mathf.Clamp((int)(centerCount * 0.75f), 0, centerCount - 1);
                centerP75 = _centerSamples[p75Idx];
            }
            float dSubject = Mathf.Lerp(centerMean, centerP75, 0.45f);

            float fgRatio = fgCount / (float)activeCount;
            float vertGrad = (bottomCount > 0 ? bottomSum / bottomCount : 0f) -
                             (topCount > 0 ? topSum / topCount : 0f);
            float centerLead = dSubject - dMedian;

            float sideBorderNear = dMedian;
            if (sideBorderCount > 0)
            {
                Array.Sort(_sideBorderSamples, 0, sideBorderCount);
                int p85Idx = Mathf.Clamp((int)(sideBorderCount * 0.85f), 0, sideBorderCount - 1);
                sideBorderNear = _sideBorderSamples[p85Idx];
            }

            // 5. Accurate shot-scale classifier for mean-normalized depth models (0 = Wide Vista, 1 = Tight Close-Up)
            float subjectSignal = Mathf.InverseLerp(0.32f, 0.78f, dSubject);
            float leadSignal    = Mathf.InverseLerp(-0.12f, 0.22f, centerLead);
            float massSignal    = Mathf.InverseLerp(0.10f, 0.52f, fgRatio);
            float vistaSignal   = Mathf.InverseLerp(0.08f, 0.40f, vertGrad); // high on open ground-to-sky wide shots

            float closeUpScore = Mathf.Clamp01(
                0.38f * subjectSignal +
                0.27f * leadSignal +
                0.20f * massSignal +
                0.15f * (1f - vistaSignal)
            );

            // 6. Full-range dynamic zero-parallax convergence [0.00 .. 0.85]:
            //    - Wide-angle / deep horizon shots: 0.00 .. 0.28 (zero far divergence, rich cinematic depth)
            //    - Mid-shots:                       0.28 .. 0.60 (anchored cleanly on central subject)
            //    - Tight close-ups:                 0.58 .. 0.85 (pulls forward to keep faces comfortable at screen plane)
            float wideTarget = Mathf.Clamp(
                Mathf.Lerp(0.00f, 0.28f, Mathf.InverseLerp(0.22f, 0.52f, dSubject)) - Mathf.Clamp01(vistaSignal - 0.4f) * 0.12f,
                0.00f, 0.30f);
            float closeUpTarget = Mathf.Clamp(
                Mathf.Lerp(dSubject, Mathf.Max(dSubject, dNearP90 * 0.92f), 0.35f),
                0.55f, 0.85f);

            float targetConv = Mathf.Lerp(wideTarget, closeUpTarget, closeUpScore);

            // Side-edge stereo window-violation guardrail (only triggers when near foreground touches left/right edges)
            if (sideBorderNear > 0.72f)
                targetConv = Mathf.Max(targetConv, sideBorderNear - 0.10f);

            targetConv = Mathf.Clamp(targetConv, 0.00f, 0.85f);

            return new ConvergenceFrameMeta
            {
                TargetConvergence = targetConv,
                FarDepth = dFar,
                NearDepth = dNear,
                DepthSpan = depthSpan,
                DepthIqr = depthIqr,
                MaxHorizontalJump = maxHorizontalJump,
                DisocclusionRisk = disocclusionRisk,
                SideBorderNear = sideBorderNear,
                CloseUpScore = closeUpScore,
                MotionLevel = motionLevel,
                IsSceneCut = isSceneCut,
                IsValid = true
            };
        }

        private void EnsureLiveDownsampleRT()
        {
            if (_liveDownsampleRT != null)
                return;

            _liveDownsampleRT = new RenderTexture(GridW, GridH, 0, RenderTextureFormat.R16)
            {
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "LiveConvergenceDownsample_16x9"
            };
            _liveDownsampleRT.Create();
        }

        public void Dispose()
        {
            if (_liveDownsampleRT != null)
            {
                _liveDownsampleRT.Release();
                UnityEngine.Object.Destroy(_liveDownsampleRT);
                _liveDownsampleRT = null;
            }
            _liveReadbackInFlight = false;
            _hasPrevGrid = false;
        }
    }
}
