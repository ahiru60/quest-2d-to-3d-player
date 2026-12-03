using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Quest2DTo3D
{
    /// <summary>
    /// High-precision 16-bit (R16, 65,536 depth levels) ahead-of-play depth keyframe cache
    /// with ZERO-CPU-LOOP GPU dual-keyframe interpolation.
    ///
    /// Why this eliminates video stutter AND boosts 3D depth detail:
    ///   1. 16-bit depth (RHalf/R16, ~56 KB/frame at 224x126) removes 8-bit cardboard-layer banding
    ///      so faces, hands, and curved surfaces sculpt smoothly in VR.
    ///   2. Maintains two GPU keyframe textures (KeyframeA & KeyframeB) and only calls Texture2D.Apply()
    ///      when the surrounding keyframe index actually changes (~6-10 times/sec instead of 60 times/sec),
    ///      eliminating per-frame Vulkan texture upload stalls!
    ///   3. Every intermediate video frame simply passes a float InterpT [0..1] to the GPU shader.
    /// </summary>
    public sealed class DepthFrameCache : IDisposable
    {
        public int Width { get; private set; }
        public int Height { get; private set; }
        public int CachedCount => _frames.Count;
        public long HighestCachedFrame { get; private set; } = -1;
        public bool HasReadbackInFlight => _readbackInFlight;

        public Texture2D KeyframeTexA => _keyframeTexA;
        public Texture2D KeyframeTexB => _keyframeTexB;
        public float CurrentInterpT { get; private set; }
        public bool InvertDepthForAnalysis { get; set; }
        public ConvergenceFrameMeta CurrentConvergenceMeta { get; private set; } = ConvergenceFrameMeta.Default;

        private readonly Dictionary<long, byte[]> _frames = new Dictionary<long, byte[]>(512);
        private readonly Dictionary<long, ConvergenceFrameMeta> _convergenceMeta = new Dictionary<long, ConvergenceFrameMeta>(512);
        private readonly DynamicConvergenceAnalyzer _convergenceAnalyzer = new DynamicConvergenceAnalyzer();
        private readonly List<long> _sortedKeys = new List<long>(512);
        private bool _keysDirty = false;
        private readonly List<long> _evictScratch = new List<long>(128);
        private readonly Stack<byte[]> _bufferPool = new Stack<byte[]>(128);
        private int _pooledBufferLength = 0;
        private const int MaxPooledBuffers = 256;

        private RenderTexture _packR16RT;
        private Texture2D _keyframeTexA;
        private Texture2D _keyframeTexB;
        private long _uploadedFrameA = -1;
        private long _uploadedFrameB = -1;
        private bool _readbackInFlight;
        private int _clearGeneration;

        public void Configure(int width, int height)
        {
            if (Width == width && Height == height && _packR16RT != null && _keyframeTexA != null && _keyframeTexB != null)
                return;

            ReleaseTextures();
            Clear();

            Width = Mathf.Max(32, width);
            Height = Mathf.Max(32, height);

            // 16-bit single-channel RenderTexture (65,536 depth levels, ~56 KB at 224x126)
            _packR16RT = new RenderTexture(Width, Height, 0, RenderTextureFormat.R16)
            {
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"DepthCachePackR16_{Width}x{Height}"
            };
            _packR16RT.Create();

            _keyframeTexA = new Texture2D(Width, Height, TextureFormat.R16, false, true)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"DepthKeyframeA_R16_{Width}x{Height}"
            };

            _keyframeTexB = new Texture2D(Width, Height, TextureFormat.R16, false, true)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = $"DepthKeyframeB_R16_{Width}x{Height}"
            };
        }

        public bool CaptureFrameAsync(long frameIndex, RenderTexture rawDepthRT, Action<long> onCaptured = null)
        {
            if (rawDepthRT == null || _readbackInFlight)
                return false;

            Configure(rawDepthRT.width, rawDepthRT.height);
            Graphics.Blit(rawDepthRT, _packR16RT);
            _readbackInFlight = true;

            int expectedByteLen = Width * Height * 2; // R16 = 2 bytes per pixel
            int capturedGen = _clearGeneration;
            AsyncGPUReadback.Request(_packR16RT, 0, TextureFormat.R16, request =>
            {
                if (capturedGen != _clearGeneration)
                    return;

                _readbackInFlight = false;
                if (request.hasError)
                    return;

                NativeArray<byte> data = request.GetData<byte>();
                if (data.Length != expectedByteLen)
                    return;

                byte[] copy = RentBuffer(expectedByteLen);
                data.CopyTo(copy);
                if (_frames.TryGetValue(frameIndex, out byte[] existing))
                    ReturnBuffer(existing);
                else
                    _keysDirty = true;
                _frames[frameIndex] = copy;
                _convergenceMeta[frameIndex] = _convergenceAnalyzer.AnalyzeR16DepthBytes(copy, Width, Height, InvertDepthForAnalysis);

                if (frameIndex > HighestCachedFrame)
                    HighestCachedFrame = frameIndex;

                onCaptured?.Invoke(frameIndex);
            });

            return true;
        }

        /// <summary>
        /// Prepares GPU KeyframeTexA, KeyframeTexB, and CurrentInterpT for <paramref name="frameIndex"/>.
        /// Only uploads to Vulkan when keyframeA or keyframeB actually changes (0 uploads on intermediate frames!).
        /// </summary>
        public bool TryBindInterpolatedKeyframes(long frameIndex, int maxGapFrames = 18)
        {
            if (_keyframeTexA == null || _keyframeTexB == null || _frames.Count == 0)
                return false;

            // 1. Exact keyframe hit
            if (_frames.ContainsKey(frameIndex))
            {
                EnsureUploadedA(frameIndex);
                EnsureUploadedB(frameIndex);
                CurrentInterpT = 0f;
                CurrentConvergenceMeta = GetMetaOrDefault(frameIndex);
                return true;
            }

            EnsureSortedKeys();
            if (_sortedKeys.Count == 0)
                return false;

            int idx = _sortedKeys.BinarySearch(frameIndex);
            if (idx >= 0)
            {
                long f = _sortedKeys[idx];
                EnsureUploadedA(f);
                EnsureUploadedB(f);
                CurrentInterpT = 0f;
                CurrentConvergenceMeta = GetMetaOrDefault(f);
                return true;
            }

            int nextIdx = ~idx;
            int prevIdx = nextIdx - 1;

            bool hasPrev = prevIdx >= 0;
            bool hasNext = nextIdx < _sortedKeys.Count;

            if (hasPrev && hasNext)
            {
                long prevFrame = _sortedKeys[prevIdx];
                long nextFrame = _sortedKeys[nextIdx];
                long gap = nextFrame - prevFrame;

                if (gap > 0 && gap <= maxGapFrames)
                {
                    EnsureUploadedA(prevFrame);
                    EnsureUploadedB(nextFrame);
                    float rawT = Mathf.Clamp01((frameIndex - prevFrame) / (float)gap);
                    ConvergenceFrameMeta metaA = GetMetaOrDefault(prevFrame);
                    ConvergenceFrameMeta metaB = GetMetaOrDefault(nextFrame);
                    // Never blend depth textures or convergence across a hard scene cut: snap cleanly together!
                    if (metaB.IsSceneCut)
                    {
                        CurrentInterpT = rawT >= 0.5f ? 1f : 0f;
                        CurrentConvergenceMeta = rawT >= 0.5f ? metaB : metaA;
                    }
                    else
                    {
                        CurrentInterpT = rawT;
                        CurrentConvergenceMeta = ConvergenceFrameMeta.Lerp(in metaA, in metaB, rawT);
                    }
                    return true;
                }
            }

            if (hasPrev && (frameIndex - _sortedKeys[prevIdx]) <= maxGapFrames)
            {
                long f = _sortedKeys[prevIdx];
                EnsureUploadedA(f);
                EnsureUploadedB(f);
                CurrentInterpT = 0f;
                CurrentConvergenceMeta = GetMetaOrDefault(f);
                return true;
            }

            if (hasNext && (_sortedKeys[nextIdx] - frameIndex) <= maxGapFrames)
            {
                long f = _sortedKeys[nextIdx];
                EnsureUploadedA(f);
                EnsureUploadedB(f);
                CurrentInterpT = 0f;
                CurrentConvergenceMeta = GetMetaOrDefault(f);
                return true;
            }

            return false;
        }

        private ConvergenceFrameMeta GetMetaOrDefault(long frameIndex)
        {
            return _convergenceMeta.TryGetValue(frameIndex, out ConvergenceFrameMeta meta)
                ? meta
                : ConvergenceFrameMeta.Default;
        }

        private void EnsureUploadedA(long frameIndex)
        {
            if (_uploadedFrameA == frameIndex)
                return;
            if (!_frames.TryGetValue(frameIndex, out byte[] bytes))
                return;

            _keyframeTexA.LoadRawTextureData(bytes);
            _keyframeTexA.Apply(false, false);
            _uploadedFrameA = frameIndex;
        }

        private void EnsureUploadedB(long frameIndex)
        {
            if (_uploadedFrameB == frameIndex)
                return;
            if (!_frames.TryGetValue(frameIndex, out byte[] bytes))
                return;

            _keyframeTexB.LoadRawTextureData(bytes);
            _keyframeTexB.Apply(false, false);
            _uploadedFrameB = frameIndex;
        }

        private void EnsureSortedKeys()
        {
            if (!_keysDirty)
                return;

            _sortedKeys.Clear();
            foreach (long k in _frames.Keys)
                _sortedKeys.Add(k);
            _sortedKeys.Sort();
            _keysDirty = false;
        }

        public bool HasAnyFrameNear(long frameIndex, int tolerance = 16)
        {
            if (_frames.Count == 0)
                return false;
            EnsureSortedKeys();
            return _sortedKeys.Count > 0 &&
                   _sortedKeys[0] <= frameIndex + tolerance &&
                   HighestCachedFrame >= frameIndex - tolerance;
        }

        public int CountFramesAhead(long currentFrame)
        {
            if (HighestCachedFrame < currentFrame)
                return 0;
            return (int)Math.Max(0, HighestCachedFrame - currentFrame);
        }

        private byte[] RentBuffer(int expectedByteLen)
        {
            if (_pooledBufferLength != expectedByteLen)
            {
                _bufferPool.Clear();
                _pooledBufferLength = expectedByteLen;
            }
            return _bufferPool.Count > 0 ? _bufferPool.Pop() : new byte[expectedByteLen];
        }

        private void ReturnBuffer(byte[] buf)
        {
            if (buf != null && buf.Length == _pooledBufferLength && _bufferPool.Count < MaxPooledBuffers)
                _bufferPool.Push(buf);
        }

        public void EvictOlderThan(long minFrameToKeep)
        {
            if (_frames.Count == 0)
                return;

            _evictScratch.Clear();
            foreach (long key in _frames.Keys)
            {
                if (key < minFrameToKeep && key != _uploadedFrameA && key != _uploadedFrameB)
                    _evictScratch.Add(key);
            }

            if (_evictScratch.Count > 0)
            {
                for (int i = 0; i < _evictScratch.Count; i++)
                {
                    long oldKey = _evictScratch[i];
                    if (_frames.TryGetValue(oldKey, out byte[] oldBuf))
                    {
                        ReturnBuffer(oldBuf);
                        _frames.Remove(oldKey);
                    }
                    _convergenceMeta.Remove(oldKey);
                }
                _keysDirty = true;
            }
        }

        public void Clear()
        {
            foreach (byte[] buf in _frames.Values)
                ReturnBuffer(buf);
            _frames.Clear();
            _convergenceMeta.Clear();
            _convergenceAnalyzer.Reset();
            _sortedKeys.Clear();
            _keysDirty = false;
            HighestCachedFrame = -1;
            _uploadedFrameA = -1;
            _uploadedFrameB = -1;
            CurrentInterpT = 0f;
            CurrentConvergenceMeta = ConvergenceFrameMeta.Default;
            _readbackInFlight = false;
            _clearGeneration++;
        }

        private void ReleaseTextures()
        {
            if (_packR16RT != null)
            {
                _packR16RT.Release();
                UnityEngine.Object.Destroy(_packR16RT);
                _packR16RT = null;
            }

            if (_keyframeTexA != null)
            {
                UnityEngine.Object.Destroy(_keyframeTexA);
                _keyframeTexA = null;
            }

            if (_keyframeTexB != null)
            {
                UnityEngine.Object.Destroy(_keyframeTexB);
                _keyframeTexB = null;
            }

            _uploadedFrameA = -1;
            _uploadedFrameB = -1;
        }

        public void Dispose()
        {
            Clear();
            _convergenceAnalyzer.Dispose();
            ReleaseTextures();
        }
    }
}
