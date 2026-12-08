using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Spatial ambient soundscape controller for Meta Quest & Editor:
    /// - Beach Environment: Stereo Ocean Waves, 3D-Spatialized Campfire Crackle, Coastal Breeze & Night Crickets
    /// - Cinema Lounge Environment: 3D-Spatialized Open-Air Terrace Breeze (positioned at the front glass railing)
    ///   plus optional, subtle Luxury Lounge Ambient Music (toggleable on/off)
    /// Automatically crossfades cleanly between environments, time-of-day, and toggles, and pauses/stops cleanly on quit.
    /// </summary>
    public class EnvironmentAudioController : MonoBehaviour
    {
        private const int SampleRate = 24000;

        // Beach seamless dual-voice loopers (zero-click, zero-gap equal-power crossfade)
        private SeamlessLoopVoice _oceanVoice;
        private SeamlessLoopVoice _campfireVoice;
        private SeamlessLoopVoice _dayBreezeVoice;
        private SeamlessLoopVoice _nightCricketsVoice;

        // Cinema Lounge seamless dual-voice loopers
        private SeamlessLoopVoice _loungeBreezeVoice;
        private SeamlessLoopVoice _loungeMusicVoice;

        private AudioClip _oceanClip;
        private AudioClip _campfireClip;
        private AudioClip _dayBreezeClip;
        private AudioClip _nightCricketsClip;
        private AudioClip _loungeBreezeClip;
        private AudioClip _loungeMusicClip;
        private bool _oceanClipOwned;
        private bool _campfireClipOwned;
        private bool _dayBreezeClipOwned;
        private bool _nightCricketsClipOwned;

        // Runtime RMS loudness normalization multipliers (calibrates all real recordings to the same baseline level)
        private const float TargetNormalizedRms = 0.09f;
        private float _oceanNormGain = 1f;
        private float _campfireNormGain = 1f;
        private float _dayBreezeNormGain = 1f;
        private float _nightCricketsNormGain = 1f;
        private float _loungeBreezeNormGain = 1f;
        private float _loungeMusicNormGain = 1f;

        private Transform _campfireAnchor;
        private Transform _loungeTerraceAnchor;
        private float _masterVolume = 0.35f;
        private bool _beachActive = true;
        private bool _loungeActive = false;
        private bool _spatialSoundEnabled = true;
        private bool _loungeMusicEnabled = true;
        private BeachTimeOfDay _timeOfDay = BeachTimeOfDay.Day;
        private bool _appSuspended;
        private bool _isShuttingDown;
        private bool _initialized;

        // Smooth crossfade envelopes so switching environments, time-of-day, or dragging the slider never clicks
        private float _currentEnvFade = 0f;
        private float _currentLoungeFade = 0f;
        private float _currentLoungeMusicWeight = 1f;
        private float _currentDayWeight = 1f;
        private float _currentNightWeight = 0f;
        private float _currentCampfireWeight = 0.45f;

        public float Volume => _masterVolume;
        public bool IsSpatialSoundEnabled => _spatialSoundEnabled;
        public bool IsLoungeMusicEnabled => _loungeMusicEnabled;

        public void Initialize(
            Transform campfireAnchor,
            bool beachActive,
            BeachTimeOfDay timeOfDay,
            float initialVolume,
            bool spatialSoundEnabled = true,
            bool loungeActive = false,
            bool loungeMusicEnabled = true,
            Transform loungeTerraceAnchor = null)
        {
            _campfireAnchor = campfireAnchor;
            _loungeTerraceAnchor = loungeTerraceAnchor;
            _beachActive = beachActive;
            _loungeActive = !beachActive && loungeActive;
            _timeOfDay = timeOfDay;
            _masterVolume = Mathf.Clamp01(initialVolume);
            _spatialSoundEnabled = spatialSoundEnabled;
            _loungeMusicEnabled = loungeMusicEnabled;

            if (!_initialized)
            {
                _initialized = true;
                BuildClipsAndSources();
            }

            UpdateTargetWeightsImmediate();
            ApplyVolumesAndPlayback();
        }

        public void SetVolume(float volume)
        {
            _masterVolume = Mathf.Clamp01(volume);
            ApplyVolumesAndPlayback();
        }

        public void SetSpatialSoundEnabled(bool enabled)
        {
            _spatialSoundEnabled = enabled;
            if (!enabled)
            {
                _currentEnvFade = 0f;
                _currentLoungeFade = 0f;
            }
            ApplyVolumesAndPlayback();
        }

        public void SetLoungeMusicEnabled(bool enabled)
        {
            _loungeMusicEnabled = enabled;
            ApplyVolumesAndPlayback();
        }

        public void SetEnvironmentState(bool beachActive, BeachTimeOfDay timeOfDay, bool loungeActive = false)
        {
            _beachActive = beachActive;
            _loungeActive = !beachActive && loungeActive;
            _timeOfDay = timeOfDay;
            ApplyVolumesAndPlayback();
        }

        public void SetAppSuspended(bool suspended)
        {
            _appSuspended = suspended;
            if (suspended)
            {
                PauseAllSources();
            }
            else if (!_isShuttingDown)
            {
                ApplyVolumesAndPlayback();
            }
        }

        public void Shutdown()
        {
            _isShuttingDown = true;
            _appSuspended = true;
            StopAllSources();
        }

        private void Update()
        {
            if (!_initialized || _appSuspended || _isShuttingDown)
                return;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            float rate = dt * 3.5f;

            float targetEnvFade = (_spatialSoundEnabled && _beachActive && _masterVolume > 0.001f) ? 1f : 0f;
            float targetLoungeFade = (_spatialSoundEnabled && _loungeActive && _masterVolume > 0.001f) ? 1f : 0f;
            float targetLoungeMusic = _loungeMusicEnabled ? 1f : 0f;
            float targetDay = _timeOfDay switch
            {
                BeachTimeOfDay.Day => 1.0f,
                BeachTimeOfDay.Dawn => 0.80f,
                BeachTimeOfDay.Sunset => 0.65f,
                _ => 0.25f
            };
            float targetNight = _timeOfDay switch
            {
                BeachTimeOfDay.LateNight => 1.0f,
                BeachTimeOfDay.Night => 0.85f,
                BeachTimeOfDay.Sunset => 0.28f,
                BeachTimeOfDay.Dawn => 0.14f,
                _ => 0f
            };
            float targetCampfire = _timeOfDay switch
            {
                BeachTimeOfDay.Day => 0.35f,
                BeachTimeOfDay.Dawn => 0.55f,
                BeachTimeOfDay.Sunset => 0.75f,
                _ => 1.0f
            };

            _currentEnvFade = Mathf.MoveTowards(_currentEnvFade, targetEnvFade, rate);
            _currentLoungeFade = Mathf.MoveTowards(_currentLoungeFade, targetLoungeFade, rate);
            _currentLoungeMusicWeight = Mathf.MoveTowards(_currentLoungeMusicWeight, targetLoungeMusic, rate * 0.7f);
            _currentDayWeight = Mathf.MoveTowards(_currentDayWeight, targetDay, rate * 0.6f);
            _currentNightWeight = Mathf.MoveTowards(_currentNightWeight, targetNight, rate * 0.6f);
            _currentCampfireWeight = Mathf.MoveTowards(_currentCampfireWeight, targetCampfire, rate * 0.6f);

            if (_campfireAnchor != null && _campfireVoice != null)
                _campfireVoice.Root.position = _campfireAnchor.position;
            if (_loungeTerraceAnchor != null && _loungeBreezeVoice != null)
                _loungeBreezeVoice.Root.position = _loungeTerraceAnchor.position;

            ApplyVolumesAndPlayback();
        }

        private void Awake()
        {
            Application.quitting += Shutdown;
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            // Meta VRC (Audio / Focus): pause ambient audio when headset is removed or app is backgrounded.
            if (!_isShuttingDown)
                SetAppSuspended(pauseStatus);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            // Meta VRC (Audio / Focus): mute ambient audio when Horizon OS universal menu or system overlay has focus.
            if (!_isShuttingDown)
                SetAppSuspended(!hasFocus);
        }

        private void OnApplicationQuit()
        {
            Shutdown();
        }

        private void OnDestroy()
        {
            Application.quitting -= Shutdown;
            Shutdown();
            if (_oceanClipOwned && _oceanClip != null) Destroy(_oceanClip);
            if (_campfireClipOwned && _campfireClip != null) Destroy(_campfireClip);
            if (_dayBreezeClipOwned && _dayBreezeClip != null) Destroy(_dayBreezeClip);
            if (_nightCricketsClipOwned && _nightCricketsClip != null) Destroy(_nightCricketsClip);
        }

        private void UpdateTargetWeightsImmediate()
        {
            _currentEnvFade = (_spatialSoundEnabled && _beachActive && _masterVolume > 0.001f) ? 1f : 0f;
            _currentLoungeFade = (_spatialSoundEnabled && _loungeActive && _masterVolume > 0.001f) ? 1f : 0f;
            _currentLoungeMusicWeight = _loungeMusicEnabled ? 1f : 0f;
            _currentDayWeight = _timeOfDay switch
            {
                BeachTimeOfDay.Day => 1.0f,
                BeachTimeOfDay.Dawn => 0.80f,
                BeachTimeOfDay.Sunset => 0.65f,
                _ => 0.25f
            };
            _currentNightWeight = _timeOfDay switch
            {
                BeachTimeOfDay.LateNight => 1.0f,
                BeachTimeOfDay.Night => 0.85f,
                BeachTimeOfDay.Sunset => 0.28f,
                BeachTimeOfDay.Dawn => 0.14f,
                _ => 0f
            };
            _currentCampfireWeight = _timeOfDay switch
            {
                BeachTimeOfDay.Day => 0.35f,
                BeachTimeOfDay.Dawn => 0.55f,
                BeachTimeOfDay.Sunset => 0.75f,
                _ => 1.0f
            };
        }

        private void ApplyVolumesAndPlayback()
        {
            if (!_initialized)
                return;

            bool audioAllowed = _spatialSoundEnabled && !_appSuspended && !_isShuttingDown && _masterVolume > 0.001f;

            bool shouldPlayBeach = audioAllowed && _currentEnvFade > 0.001f;
            float beachGain = _masterVolume * _currentEnvFade;

            _oceanVoice?.Update(shouldPlayBeach ? Mathf.Clamp01(beachGain * 0.72f * _oceanNormGain) : 0f);
            _campfireVoice?.Update(shouldPlayBeach ? Mathf.Clamp01(beachGain * 0.58f * _currentCampfireWeight * _campfireNormGain) : 0f);
            _dayBreezeVoice?.Update(shouldPlayBeach ? Mathf.Clamp01(beachGain * 0.36f * _currentDayWeight * _dayBreezeNormGain) : 0f);
            _nightCricketsVoice?.Update(shouldPlayBeach ? Mathf.Clamp01(beachGain * 0.26f * _currentNightWeight * _nightCricketsNormGain) : 0f);

            bool shouldPlayLounge = audioAllowed && _currentLoungeFade > 0.001f;
            float loungeGain = _masterVolume * _currentLoungeFade;

            // Gentle open-air terrace breeze + soft, non-intrusive luxury lounge background music
            _loungeBreezeVoice?.Update(shouldPlayLounge ? Mathf.Clamp01(loungeGain * 0.32f * _loungeBreezeNormGain) : 0f);
            _loungeMusicVoice?.Update(shouldPlayLounge ? Mathf.Clamp01(loungeGain * 0.22f * _currentLoungeMusicWeight * _loungeMusicNormGain) : 0f);
        }

        private void PauseAllSources()
        {
            _oceanVoice?.Pause();
            _campfireVoice?.Pause();
            _dayBreezeVoice?.Pause();
            _nightCricketsVoice?.Pause();
            _loungeBreezeVoice?.Pause();
            _loungeMusicVoice?.Pause();
        }

        private void StopAllSources()
        {
            _oceanVoice?.Stop();
            _campfireVoice?.Stop();
            _dayBreezeVoice?.Stop();
            _nightCricketsVoice?.Stop();
            _loungeBreezeVoice?.Stop();
            _loungeMusicVoice?.Stop();
        }

        private void BuildClipsAndSources()
        {
            _oceanClip = Resources.Load<AudioClip>("Audio/OceanWaves");
            if (_oceanClip == null) { _oceanClip = GenerateOceanWavesClip(12.0f); _oceanClipOwned = true; }

            _campfireClip = Resources.Load<AudioClip>("Audio/Campfire");
            if (_campfireClip == null) { _campfireClip = GenerateCampfireClip(8.0f); _campfireClipOwned = true; }

            _dayBreezeClip = Resources.Load<AudioClip>("Audio/CoastalBreeze");
            if (_dayBreezeClip == null) { _dayBreezeClip = GenerateCoastalBreezeClip(10.0f); _dayBreezeClipOwned = true; }

            _nightCricketsClip = Resources.Load<AudioClip>("Audio/NightCrickets");
            if (_nightCricketsClip == null) { _nightCricketsClip = GenerateNightCricketsClip(10.0f); _nightCricketsClipOwned = true; }

            _loungeBreezeClip = Resources.Load<AudioClip>("Audio/LoungeTerraceBreeze");
            _loungeMusicClip = Resources.Load<AudioClip>("Audio/LoungeAmbientMusic");

            _oceanNormGain = ComputeRmsNormalizationGain(_oceanClip, TargetNormalizedRms);
            _campfireNormGain = ComputeRmsNormalizationGain(_campfireClip, TargetNormalizedRms);
            _dayBreezeNormGain = ComputeRmsNormalizationGain(_dayBreezeClip, TargetNormalizedRms);
            _nightCricketsNormGain = ComputeRmsNormalizationGain(_nightCricketsClip, TargetNormalizedRms);
            _loungeBreezeNormGain = ComputeRmsNormalizationGain(_loungeBreezeClip, TargetNormalizedRms);
            _loungeMusicNormGain = ComputeRmsNormalizationGain(_loungeMusicClip, TargetNormalizedRms);

            _oceanVoice = CreateSeamlessVoice("EnvAudio_OceanWaves", transform, Vector3.zero, _oceanClip,
                spatialBlend: 0f, spatialize: false, spread: 0f, minDist: 2f, maxDist: 40f,
                crossfadeSec: 2.2f, silenceRmsThreshold: 0.005f, maxTrimStartSec: 1.5f, maxTrimEndSec: 2.0f);
            _dayBreezeVoice = CreateSeamlessVoice("EnvAudio_CoastalBreeze", transform, Vector3.zero, _dayBreezeClip,
                spatialBlend: 0f, spatialize: false, spread: 0f, minDist: 2f, maxDist: 40f,
                crossfadeSec: 2.2f, silenceRmsThreshold: 0.005f, maxTrimStartSec: 1.5f, maxTrimEndSec: 2.0f);
            _nightCricketsVoice = CreateSeamlessVoice("EnvAudio_NightCrickets", transform, Vector3.zero, _nightCricketsClip,
                spatialBlend: 0f, spatialize: false, spread: 0f, minDist: 2f, maxDist: 40f,
                crossfadeSec: 2.0f, silenceRmsThreshold: 0.004f, maxTrimStartSec: 1.5f, maxTrimEndSec: 2.0f);

            // Campfire crackle is 3D spatialized right at the campfire so turning your head shifts it naturally!
            Vector3 firePos = _campfireAnchor != null ? _campfireAnchor.position : new Vector3(2.2f, 0.3f, 2.8f);
            _campfireVoice = CreateSeamlessVoice("EnvAudio_Campfire", transform, firePos, _campfireClip,
                spatialBlend: 0.88f, spatialize: true, spread: 45f, minDist: 1.6f, maxDist: 24f,
                crossfadeSec: 1.8f, silenceRmsThreshold: 0.005f, maxTrimStartSec: 1.0f, maxTrimEndSec: 1.5f);

            // Cinema Lounge: 3D-spatialized open-air terrace breeze anchored at the front glass railing opening
            if (_loungeBreezeClip != null)
            {
                Vector3 breezePos = _loungeTerraceAnchor != null
                    ? _loungeTerraceAnchor.position
                    : new Vector3(0f, 2.8f, -2.0f);
                _loungeBreezeVoice = CreateSeamlessVoice("EnvAudio_LoungeTerraceBreeze", transform, breezePos, _loungeBreezeClip,
                    spatialBlend: 0.82f, spatialize: true, spread: 65f, minDist: 5.0f, maxDist: 36f,
                    crossfadeSec: 2.5f, silenceRmsThreshold: 0.005f, maxTrimStartSec: 2.0f, maxTrimEndSec: 2.5f);
            }

            // Cinema Lounge: subtle warm stereo background music (Valley Sunset) — equal-power 4s seamless loop
            if (_loungeMusicClip != null)
            {
                _loungeMusicVoice = CreateSeamlessVoice("EnvAudio_LoungeAmbientMusic", transform, Vector3.zero, _loungeMusicClip,
                    spatialBlend: 0f, spatialize: false, spread: 0f, minDist: 2f, maxDist: 40f,
                    crossfadeSec: 4.0f, silenceRmsThreshold: 0.012f, maxTrimStartSec: 3.5f, maxTrimEndSec: 6.0f);
            }
        }

        private static float ComputeRmsNormalizationGain(AudioClip clip, float targetRms)
        {
            if (clip == null || clip.samples <= 0 || clip.channels <= 0)
                return 1f;

            try
            {
                if (clip.loadState == AudioDataLoadState.Unloaded)
                    clip.LoadAudioData();
                if (clip.loadState != AudioDataLoadState.Loaded)
                    return 1f;

                int channels = clip.channels;
                int totalFrames = clip.samples;
                const int windowFrames = 1024;
                const int numWindows = 24;
                int actualWindows = Mathf.Clamp(totalFrames / windowFrames, 1, numWindows);
                int stride = Mathf.Max(1, (totalFrames - windowFrames) / Mathf.Max(1, actualWindows));

                float[] buffer = new float[Mathf.Min(windowFrames, totalFrames) * channels];
                double sumSq = 0.0;
                long sampleCount = 0;

                for (int w = 0; w < actualWindows; w++)
                {
                    int offset = Mathf.Clamp(w * stride, 0, Mathf.Max(0, totalFrames - (buffer.Length / channels)));
                    if (!clip.GetData(buffer, offset))
                        break;

                    for (int i = 0; i < buffer.Length; i++)
                    {
                        float s = buffer[i];
                        sumSq += s * s;
                    }
                    sampleCount += buffer.Length;
                }

                if (sampleCount <= 0)
                    return 1f;

                float rms = Mathf.Sqrt((float)(sumSq / sampleCount));
                if (rms < 0.0005f)
                    return 1f;

                float gain = Mathf.Clamp(targetRms / rms, 0.20f, 3.0f);
                Debug.Log($"[EnvironmentAudio] Normalized '{clip.name}': measured RMS={rms:F4} -> gain={gain:F2}x (target={targetRms:F3})");
                return gain;
            }
            catch
            {
                return 1f;
            }
        }

        private static SeamlessLoopVoice CreateSeamlessVoice(
            string goName,
            Transform parent,
            Vector3 worldPos,
            AudioClip clip,
            float spatialBlend,
            bool spatialize,
            float spread,
            float minDist,
            float maxDist,
            float crossfadeSec,
            float silenceRmsThreshold,
            float maxTrimStartSec,
            float maxTrimEndSec)
        {
            if (clip == null)
                return null;

            var go = new GameObject(goName);
            go.transform.SetParent(parent, false);
            if (worldPos != Vector3.zero)
                go.transform.position = worldPos;

            AudioSource ConfigureVoice(AudioSource src)
            {
                src.clip = clip;
                src.loop = false; // Driven by dual-voice equal-power crossfader for zero-gap looping
                src.playOnAwake = false;
                src.spatialBlend = spatialBlend;
                src.spatialize = spatialize; // Automatically uses Meta XR Audio SDK spatializer when enabled in AudioManager
                src.spread = spread;
                src.dopplerLevel = 0f;
                src.rolloffMode = AudioRolloffMode.Logarithmic;
                src.minDistance = minDist;
                src.maxDistance = maxDist;
                src.volume = 0f;
                return src;
            }

            var voiceA = ConfigureVoice(go.AddComponent<AudioSource>());
            var voiceB = ConfigureVoice(go.AddComponent<AudioSource>());

            DetectActiveLoopBounds(clip, silenceRmsThreshold, maxTrimStartSec, maxTrimEndSec, out float trimStart, out float trimEnd);
            float usableLen = Mathf.Max(0.5f, trimEnd - trimStart);
            float effectiveXfade = Mathf.Clamp(crossfadeSec, 0.25f, usableLen * 0.28f);

            Debug.Log($"[EnvironmentAudio] Seamless loop '{clip.name}': active=[{trimStart:F2}s..{trimEnd:F2}s] / {clip.length:F2}s, xfade={effectiveXfade:F2}s");
            return new SeamlessLoopVoice(go.transform, voiceA, voiceB, trimStart, trimEnd, effectiveXfade);
        }

        /// <summary>
        /// Scans small edge windows at the start and end of an AudioClip to strip MP3 encoder padding
        /// and quiet fade-in/fade-out tails so dual-voice equal-power crossfading has zero silence gaps.
        /// </summary>
        private static void DetectActiveLoopBounds(
            AudioClip clip,
            float rmsThreshold,
            float maxTrimStartSec,
            float maxTrimEndSec,
            out float trimStartSec,
            out float trimEndSec)
        {
            trimStartSec = 0f;
            trimEndSec = clip != null ? clip.length : 0f;
            if (clip == null || clip.samples <= 0 || clip.channels <= 0 || clip.frequency <= 0)
                return;

            try
            {
                if (clip.loadState == AudioDataLoadState.Unloaded)
                    clip.LoadAudioData();
                if (clip.loadState != AudioDataLoadState.Loaded)
                    return;

                int channels = clip.channels;
                int freq = clip.frequency;
                int totalFrames = clip.samples;
                int winFrames = Mathf.Clamp(freq / 20, 256, 2048); // ~50ms window
                if (totalFrames <= winFrames * 4)
                    return;

                float[] buf = new float[winFrames * channels];

                float MeasureWindowRms(int offsetFrames)
                {
                    int clamped = Mathf.Clamp(offsetFrames, 0, totalFrames - winFrames);
                    if (!clip.GetData(buf, clamped))
                        return 1f;
                    double sumSq = 0.0;
                    for (int i = 0; i < buf.Length; i++)
                        sumSq += buf[i] * buf[i];
                    return Mathf.Sqrt((float)(sumSq / buf.Length));
                }

                int maxStartFrames = Mathf.Min(Mathf.RoundToInt(maxTrimStartSec * freq), totalFrames / 4);
                int foundStart = 0;
                for (int f = 0; f < maxStartFrames; f += winFrames)
                {
                    if (MeasureWindowRms(f) >= rmsThreshold)
                    {
                        foundStart = f;
                        break;
                    }
                    foundStart = f;
                }

                int minEndFrames = Mathf.Max(foundStart + winFrames * 4, totalFrames - Mathf.Min(Mathf.RoundToInt(maxTrimEndSec * freq), totalFrames / 3));
                int foundEnd = totalFrames;
                for (int f = totalFrames - winFrames; f >= minEndFrames; f -= winFrames)
                {
                    if (MeasureWindowRms(f) >= rmsThreshold)
                    {
                        foundEnd = Mathf.Min(totalFrames, f + winFrames);
                        break;
                    }
                    foundEnd = f;
                }

                float s = (float)foundStart / freq;
                float e = (float)foundEnd / freq;
                if (e - s >= Mathf.Min(2.0f, clip.length * 0.5f))
                {
                    trimStartSec = s;
                    trimEndSec = e;
                }
            }
            catch
            {
                trimStartSec = 0f;
                trimEndSec = clip.length;
            }
        }

        /// <summary>
        /// Zero-extra-RAM dual-voice equal-power crossfade looper.
        /// Shares a single AudioClip across two AudioSources on the same Transform and overlaps
        /// the outgoing tail with the incoming head using a constant-power cosine/sine curve.
        /// </summary>
        private sealed class SeamlessLoopVoice
        {
            public readonly Transform Root;

            private AudioSource _active;
            private AudioSource _next;
            private readonly float _trimStartSec;
            private readonly float _trimEndSec;
            private readonly float _crossfadeSec;
            private bool _isCrossfading;
            private bool _isPaused;
            private bool _hasStarted;

            public SeamlessLoopVoice(
                Transform root,
                AudioSource voiceA,
                AudioSource voiceB,
                float trimStartSec,
                float trimEndSec,
                float crossfadeSec)
            {
                Root = root;
                _active = voiceA;
                _next = voiceB;
                _trimStartSec = trimStartSec;
                _trimEndSec = trimEndSec;
                _crossfadeSec = crossfadeSec;
            }

            public void Update(float targetVolume)
            {
                if (_active == null || _next == null)
                    return;

                if (targetVolume <= 0.001f)
                {
                    if (!_isPaused)
                        Pause();
                    return;
                }

                if (_isPaused)
                {
                    _isPaused = false;
                    if (_hasStarted)
                    {
                        _active.UnPause();
                        if (_isCrossfading)
                            _next.UnPause();
                    }
                }

                if (!_hasStarted || (!_active.isPlaying && !_isCrossfading))
                {
                    _hasStarted = true;
                    _isCrossfading = false;
                    _next.Stop();
                    _next.volume = 0f;
                    _active.time = _trimStartSec;
                    _active.volume = targetVolume;
                    _active.Play();
                    return;
                }

                float fadeStart = _trimEndSec - _crossfadeSec;
                if (!_isCrossfading && _crossfadeSec > 0.05f && _active.time >= fadeStart)
                {
                    _isCrossfading = true;
                    _next.time = _trimStartSec;
                    _next.volume = 0f;
                    _next.Play();
                }

                if (_isCrossfading)
                {
                    float t = (_active.isPlaying && _crossfadeSec > 0.001f)
                        ? Mathf.Clamp01((_active.time - fadeStart) / _crossfadeSec)
                        : 1f;

                    // Equal-power crossfade keeps perceived loudness completely flat across the loop seam
                    float angle = t * (Mathf.PI * 0.5f);
                    _active.volume = targetVolume * Mathf.Cos(angle);
                    _next.volume = targetVolume * Mathf.Sin(angle);

                    if (t >= 0.995f || !_active.isPlaying || _active.time >= _trimEndSec)
                    {
                        _active.Stop();
                        _active.volume = 0f;
                        (_active, _next) = (_next, _active);
                        _active.volume = targetVolume;
                        _isCrossfading = false;
                    }
                }
                else
                {
                    _active.volume = targetVolume;
                    _next.volume = 0f;
                }
            }

            public void Pause()
            {
                _isPaused = true;
                if (_active != null) { _active.volume = 0f; if (_active.isPlaying) _active.Pause(); }
                if (_next != null) { _next.volume = 0f; if (_next.isPlaying) _next.Pause(); }
            }

            public void Stop()
            {
                _hasStarted = false;
                _isCrossfading = false;
                _isPaused = false;
                if (_active != null) { _active.volume = 0f; _active.Stop(); }
                if (_next != null) { _next.volume = 0f; _next.Stop(); }
            }
        }

        // ==================== Procedural Audio Generators ====================

        private static AudioClip GenerateOceanWavesClip(float durationSec)
        {
            int frames = Mathf.RoundToInt(SampleRate * durationSec);
            float[] data = new float[frames * 2];
            var rng = new System.Random(104729);

            // Pink-ish noise filter states per channel
            float b0L = 0f, b1L = 0f, b2L = 0f, lpL = 0f, subL = 0f;
            float b0R = 0f, b1R = 0f, b2R = 0f, lpR = 0f, subR = 0f;

            for (int i = 0; i < frames; i++)
            {
                float t = (float)i / frames; // 0..1 exact periodic cycle
                float twoPiT = t * Mathf.PI * 2f;

                // Two overlapping natural wave cycles (period 12s & 6s) with subtle stereo L/R travel
                float waveL = 0.50f + 0.34f * Mathf.Sin(twoPiT) + 0.16f * Mathf.Sin(twoPiT * 2f + 1.1f);
                float waveR = 0.50f + 0.34f * Mathf.Sin(twoPiT - 0.38f) + 0.16f * Mathf.Sin(twoPiT * 2f + 0.72f);

                // Foam wash crest rises smoothly on wave peak
                float foamL = Mathf.Pow(Mathf.Clamp01((waveL - 0.42f) / 0.58f), 1.8f);
                float foamR = Mathf.Pow(Mathf.Clamp01((waveR - 0.42f) / 0.58f), 1.8f);

                float wL = (float)(rng.NextDouble() * 2.0 - 1.0);
                float wR = (float)(rng.NextDouble() * 2.0 - 1.0);
                // Blend 25% shared noise for cohesive wide stereo image
                float shared = (float)(rng.NextDouble() * 2.0 - 1.0) * 0.25f;
                wL = wL * 0.75f + shared;
                wR = wR * 0.75f + shared;

                // 3-pole pink noise approximation
                b0L = 0.997f * b0L + wL * 0.029f;
                b1L = 0.985f * b1L + wL * 0.032f;
                b2L = 0.950f * b2L + wL * 0.048f;
                float pinkL = b0L + b1L + b2L + wL * 0.018f;

                b0R = 0.997f * b0R + wR * 0.029f;
                b1R = 0.985f * b1R + wR * 0.032f;
                b2R = 0.950f * b2R + wR * 0.048f;
                float pinkR = b0R + b1R + b2R + wR * 0.018f;

                // Deep surf rumble + airy foam hiss
                subL += 0.035f * (pinkL - subL);
                subR += 0.035f * (pinkR - subR);
                lpL += (0.08f + 0.22f * foamL) * (pinkL - lpL);
                lpR += (0.08f + 0.22f * foamR) * (pinkR - lpR);

                float outL = subL * (1.55f * waveL) + lpL * (0.85f * foamL + 0.18f);
                float outR = subR * (1.55f * waveR) + lpR * (0.85f * foamR + 0.18f);

                data[i * 2] = Mathf.Clamp(outL * 0.65f, -0.95f, 0.95f);
                data[i * 2 + 1] = Mathf.Clamp(outR * 0.65f, -0.95f, 0.95f);
            }

            ApplySeamlessLoopCrossfade(data, frames, channels: 2, fadeSamples: SampleRate / 2);

            var clip = AudioClip.Create("ProceduralOceanWaves", frames, 2, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip GenerateCampfireClip(float durationSec)
        {
            int frames = Mathf.RoundToInt(SampleRate * durationSec);
            float[] data = new float[frames]; // Mono for crisp 3D spatialization
            var rng = new System.Random(224737);

            float rumble = 0f;
            float flameLp = 0f;
            float flameHp = 0f;
            float crackleEnv = 0f;
            float crackleFreq = 2200f;
            float cracklePhase = 0f;

            for (int i = 0; i < frames; i++)
            {
                float t = (float)i / frames;
                float w = (float)(rng.NextDouble() * 2.0 - 1.0);

                // Warm low fire rumble
                rumble += 0.018f * (w - rumble);
                float flicker = 0.72f + 0.28f * Mathf.Sin(t * Mathf.PI * 2f * 5f) * Mathf.Sin(t * Mathf.PI * 2f * 13f + 0.7f);

                // Mid-band flame flutter
                flameLp += 0.12f * (w - flameLp);
                flameHp += 0.025f * (flameLp - flameHp);
                float flameBand = flameLp - flameHp;

                // Random crisp wood crackles & pops
                if (crackleEnv < 0.01f && rng.NextDouble() < 0.00055)
                {
                    crackleEnv = 0.35f + (float)rng.NextDouble() * 0.65f;
                    crackleFreq = 1600f + (float)rng.NextDouble() * 3400f;
                    cracklePhase = 0f;
                }

                float crackle = 0f;
                if (crackleEnv > 0.0005f)
                {
                    cracklePhase += crackleFreq * (Mathf.PI * 2f / SampleRate);
                    crackle = (Mathf.Sin(cracklePhase) * 0.6f + w * 0.4f) * crackleEnv;
                    crackleEnv *= 0.986f;
                }

                float sample = rumble * 2.4f * flicker + flameBand * 0.45f * flicker + crackle * 0.55f;
                data[i] = Mathf.Clamp(sample * 0.70f, -0.95f, 0.95f);
            }

            ApplySeamlessLoopCrossfade(data, frames, channels: 1, fadeSamples: SampleRate / 3);

            var clip = AudioClip.Create("ProceduralCampfire", frames, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip GenerateCoastalBreezeClip(float durationSec)
        {
            int frames = Mathf.RoundToInt(SampleRate * durationSec);
            float[] data = new float[frames * 2];
            var rng = new System.Random(350377);

            float lpL = 0f, hpL = 0f;
            float lpR = 0f, hpR = 0f;

            for (int i = 0; i < frames; i++)
            {
                float t = (float)i / frames;
                float twoPiT = t * Mathf.PI * 2f;

                float gustL = 0.45f + 0.35f * Mathf.Sin(twoPiT) + 0.20f * Mathf.Sin(twoPiT * 3f + 0.8f);
                float gustR = 0.45f + 0.35f * Mathf.Sin(twoPiT + 0.55f) + 0.20f * Mathf.Sin(twoPiT * 3f + 1.4f);

                float wL = (float)(rng.NextDouble() * 2.0 - 1.0);
                float wR = (float)(rng.NextDouble() * 2.0 - 1.0);

                // Band-pass airy palm-leaf swish (~300Hz - 1400Hz)
                lpL += (0.14f + 0.08f * gustL) * (wL - lpL);
                hpL += 0.04f * (lpL - hpL);
                float bandL = lpL - hpL;

                lpR += (0.14f + 0.08f * gustR) * (wR - lpR);
                hpR += 0.04f * (lpR - hpR);
                float bandR = lpR - hpR;

                data[i * 2] = Mathf.Clamp(bandL * gustL * 0.48f, -0.9f, 0.9f);
                data[i * 2 + 1] = Mathf.Clamp(bandR * gustR * 0.48f, -0.9f, 0.9f);
            }

            ApplySeamlessLoopCrossfade(data, frames, channels: 2, fadeSamples: SampleRate / 2);

            var clip = AudioClip.Create("ProceduralCoastalBreeze", frames, 2, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip GenerateNightCricketsClip(float durationSec)
        {
            int frames = Mathf.RoundToInt(SampleRate * durationSec);
            float[] data = new float[frames * 2];

            // Gentle, warm stereo tropical crickets (2 soft voices panned L/R with natural chirp rhythm)
            for (int i = 0; i < frames; i++)
            {
                float sec = (float)i / SampleRate;
                float t = (float)i / frames;

                // Voice 1 (slightly left): 0.85s chirp phrase every ~2.5s (4 cycles in 10s)
                float c1Phase = Mathf.Repeat(t * 4f, 1f);
                float c1Burst = (c1Phase < 0.34f)
                    ? Mathf.Sin((c1Phase / 0.34f) * Mathf.PI) * Mathf.Pow(Mathf.Max(0f, Mathf.Sin(c1Phase * Mathf.PI * 2f * 14f)), 2f)
                    : 0f;
                float s1 = (Mathf.Sin(sec * Mathf.PI * 2f * 4120f) + 0.25f * Mathf.Sin(sec * Mathf.PI * 2f * 8240f)) * c1Burst * 0.16f;

                // Voice 2 (slightly right): offset rhythm (3 cycles in 10s)
                float c2Phase = Mathf.Repeat(t * 3f + 0.42f, 1f);
                float c2Burst = (c2Phase < 0.28f)
                    ? Mathf.Sin((c2Phase / 0.28f) * Mathf.PI) * Mathf.Pow(Mathf.Max(0f, Mathf.Sin(c2Phase * Mathf.PI * 2f * 11f)), 2f)
                    : 0f;
                float s2 = (Mathf.Sin(sec * Mathf.PI * 2f * 4580f) + 0.20f * Mathf.Sin(sec * Mathf.PI * 2f * 9160f)) * c2Burst * 0.13f;

                data[i * 2] = Mathf.Clamp(s1 * 0.78f + s2 * 0.32f, -0.8f, 0.8f);
                data[i * 2 + 1] = Mathf.Clamp(s1 * 0.32f + s2 * 0.78f, -0.8f, 0.8f);
            }

            ApplySeamlessLoopCrossfade(data, frames, channels: 2, fadeSamples: SampleRate / 3);

            var clip = AudioClip.Create("ProceduralNightCrickets", frames, 2, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static void ApplySeamlessLoopCrossfade(float[] data, int frames, int channels, int fadeSamples)
        {
            int n = Mathf.Min(fadeSamples, frames / 4);
            for (int i = 0; i < n; i++)
            {
                float alpha = (float)i / n; // 0 -> 1
                int tailIdx = frames - n + i;
                for (int c = 0; c < channels; c++)
                {
                    float head = data[i * channels + c];
                    float tail = data[tailIdx * channels + c];
                    data[i * channels + c] = head * alpha + tail * (1f - alpha);
                }
            }
        }
    }
}
