using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Video;

namespace Quest2DTo3D
{
    public sealed class LocalMediaItem
    {
        public string PathOrUri;
        public string DisplayName;
        public string FolderName;
        public long SizeBytes;
        public long DurationMs;

        public string FormattedDuration => FormatDuration(DurationMs);

        public string FormattedFolderAndSize
        {
            get
            {
                string size = FormatSize(SizeBytes);
                if (!string.IsNullOrEmpty(size))
                    return $"{FolderName}  •  {size}";
                return FolderName;
            }
        }

        public string FormattedMeta
        {
            get
            {
                string dur = FormatDuration(DurationMs);
                string size = FormatSize(SizeBytes);
                if (!string.IsNullOrEmpty(dur) && !string.IsNullOrEmpty(size))
                    return $"{FolderName}  •  {dur}  •  {size}";
                if (!string.IsNullOrEmpty(size))
                    return $"{FolderName}  •  {size}";
                return FolderName;
            }
        }

        private static string FormatDuration(long ms)
        {
            if (ms <= 0) return "";
            long totalSec = ms / 1000;
            long h = totalSec / 3600;
            long m = (totalSec % 3600) / 60;
            long s = totalSec % 60;
            return h > 0 ? $"{h}:{m:D2}:{s:D2}" : $"{m}:{s:D2}";
        }

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "";
            const double mb = 1024.0 * 1024.0;
            const double gb = mb * 1024.0;
            if (bytes >= gb) return $"{bytes / gb:F1} GB";
            if (bytes >= mb) return $"{bytes / mb:F0} MB";
            return $"{Math.Max(1, bytes / 1024)} KB";
        }
    }

    /// <summary>
    /// Discovers local videos on Meta Quest (Android MediaStore + direct storage folders)
    /// and desktop/Editor (My Videos, Downloads, persistentDataPath).
    /// </summary>
    public static class LocalMediaLibrary
    {
        private static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".m4v", ".mkv", ".webm", ".mov", ".avi", ".flv", ".f4v",
            ".ts", ".m2ts", ".mts", ".wmv", ".asf", ".ogv", ".ogg",
            ".3gp", ".3g2", ".mpg", ".mpeg", ".vob", ".rmvb"
        };

        public static List<LocalMediaItem> ScanAllLocalVideos()
        {
            var results = new List<LocalMediaItem>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

#if UNITY_ANDROID && !UNITY_EDITOR
            QueryAndroidMediaStore(results, seenKeys);

            string[] searchDirs =
            {
                "/sdcard/Movies",
                "/sdcard/Download",
                "/sdcard/Videos",
                "/sdcard/DCIM",
                "/sdcard/DCIM/Camera",
                "/sdcard/Oculus/VideoShots",
                "/sdcard/Pictures",
                Application.persistentDataPath
            };

            foreach (string dir in searchDirs)
            {
                bool recurse = dir.EndsWith("Movies", StringComparison.OrdinalIgnoreCase) ||
                               dir.EndsWith("Download", StringComparison.OrdinalIgnoreCase) ||
                               dir.EndsWith("Videos", StringComparison.OrdinalIgnoreCase) ||
                               dir.EndsWith("DCIM", StringComparison.OrdinalIgnoreCase);
                ScanDirectory(dir, recurse, results, seenKeys);
            }
#else
            var searchDirs = new List<string> { Application.persistentDataPath };
            try
            {
                string myVideos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                if (!string.IsNullOrEmpty(myVideos)) searchDirs.Add(myVideos);
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(userProfile))
                    searchDirs.Add(Path.Combine(userProfile, "Downloads"));
            }
            catch { }

            foreach (string dir in searchDirs)
                ScanDirectory(dir, includeSubdirs: true, results, seenKeys);
#endif

            results.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return results;
        }

        private static void ScanDirectory(string dir, bool includeSubdirs, List<LocalMediaItem> results, HashSet<string> seenKeys)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                    return;

                foreach (string file in Directory.GetFiles(dir))
                {
                    string ext = Path.GetExtension(file);
                    if (string.IsNullOrEmpty(ext) || !SupportedExtensions.Contains(ext))
                        continue;

                    string key = file;
                    if (!seenKeys.Add(key))
                        continue;

                    long size = 0;
                    try { size = new FileInfo(file).Length; } catch { }

                    string folder = Path.GetFileName(Path.GetDirectoryName(file) ?? "");
                    if (string.IsNullOrEmpty(folder)) folder = "Storage";

                    results.Add(new LocalMediaItem
                    {
                        PathOrUri = file,
                        DisplayName = CleanDisplayName(Path.GetFileNameWithoutExtension(file)),
                        FolderName = NormalizeFolderLabel(folder),
                        SizeBytes = size,
                        DurationMs = 0
                    });
                }

                if (includeSubdirs)
                {
                    foreach (string subDir in Directory.GetDirectories(dir))
                    {
                        string name = Path.GetFileName(subDir);
                        if (!string.IsNullOrEmpty(name) && !name.StartsWith("."))
                            ScanDirectory(subDir, includeSubdirs: false, results, seenKeys);
                    }
                }
            }
            catch
            {
                // Ignore restricted folders
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static void QueryAndroidMediaStore(List<LocalMediaItem> results, HashSet<string> seenKeys)
        {
            try
            {
                using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                if (activity == null) return;

                using var resolver = activity.Call<AndroidJavaObject>("getContentResolver");
                if (resolver == null) return;

                using var mediaStoreVideo = new AndroidJavaClass("android.provider.MediaStore$Video$Media");
                using var externalUri = mediaStoreVideo.GetStatic<AndroidJavaObject>("EXTERNAL_CONTENT_URI");
                if (externalUri == null) return;

                string[] projection =
                {
                    "_id",
                    "_data",
                    "_display_name",
                    "duration",
                    "_size",
                    "bucket_display_name"
                };

                using var cursor = resolver.Call<AndroidJavaObject>("query", externalUri, projection, null, null, "date_modified DESC");
                if (cursor == null) return;

                try
                {
                    int colId = cursor.Call<int>("getColumnIndex", "_id");
                    int colData = cursor.Call<int>("getColumnIndex", "_data");
                    int colName = cursor.Call<int>("getColumnIndex", "_display_name");
                    int colDur = cursor.Call<int>("getColumnIndex", "duration");
                    int colSize = cursor.Call<int>("getColumnIndex", "_size");
                    int colBucket = cursor.Call<int>("getColumnIndex", "bucket_display_name");

                    using var contentUris = new AndroidJavaClass("android.content.ContentUris");

                    while (cursor.Call<bool>("moveToNext"))
                    {
                        long id = colId >= 0 ? cursor.Call<long>("getLong", colId) : -1;
                        string dataPath = colData >= 0 ? cursor.Call<string>("getString", colData) : "";
                        string dispName = colName >= 0 ? cursor.Call<string>("getString", colName) : "";
                        long duration = colDur >= 0 ? cursor.Call<long>("getLong", colDur) : 0;
                        long size = colSize >= 0 ? cursor.Call<long>("getLong", colSize) : 0;
                        string bucket = colBucket >= 0 ? cursor.Call<string>("getString", colBucket) : "";

                        string pathOrUri = "";
                        if (!string.IsNullOrEmpty(dataPath) && File.Exists(dataPath))
                        {
                            pathOrUri = dataPath;
                        }
                        else if (id >= 0)
                        {
                            using var itemUri = contentUris.CallStatic<AndroidJavaObject>("withAppendedId", externalUri, id);
                            if (itemUri != null)
                                pathOrUri = itemUri.Call<string>("toString") ?? "";
                        }

                        if (string.IsNullOrEmpty(pathOrUri))
                            continue;

                        // Deduplicate by file path or URI
                        if (!seenKeys.Add(pathOrUri))
                            continue;

                        string baseName = !string.IsNullOrEmpty(dispName)
                            ? Path.GetFileNameWithoutExtension(dispName)
                            : Path.GetFileNameWithoutExtension(pathOrUri);

                        results.Add(new LocalMediaItem
                        {
                            PathOrUri = pathOrUri,
                            DisplayName = CleanDisplayName(baseName),
                            FolderName = NormalizeFolderLabel(string.IsNullOrEmpty(bucket) ? "Videos" : bucket),
                            SizeBytes = size,
                            DurationMs = duration
                        });
                    }
                }
                finally
                {
                    cursor.Call("close");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LocalMediaLibrary] MediaStore query skipped: {ex.Message}");
            }
        }
#endif

        private static string CleanDisplayName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Untitled Video";
            return raw.Replace('_', ' ').Trim();
        }

        private static string NormalizeFolderLabel(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Videos";
            if (raw.Equals("VideoShots", StringComparison.OrdinalIgnoreCase))
                return "Recordings";
            if (raw.Equals("Download", StringComparison.OrdinalIgnoreCase))
                return "Downloads";
            return raw;
        }
    }

    /// <summary>
    /// Asynchronous, zero-stutter video thumbnail loader & LRU cache for the VR Media Picker grid.
    ///   - Meta Quest (Android): uses native Android ThumbnailUtils / ContentResolver.loadThumbnail /
    ///     MediaMetadataRetriever on a background thread (JPEG bytes decoded to Texture2D on main thread).
    ///   - Windows / Unity Editor: uses a lightweight hidden VideoPlayer coroutine to grab a single 256x144 frame.
    /// </summary>
    public sealed class MediaThumbnailLoader : MonoBehaviour
    {
        private const int ThumbWidth = 256;
        private const int ThumbHeight = 144;
        private const int MaxCachedThumbnails = 48;

        private readonly Dictionary<string, Texture2D> _cache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> _lruOrder = new LinkedList<string>();
        private readonly HashSet<string> _failedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<Action<Texture2D>>> _pendingCallbacks = new Dictionary<string, List<Action<Texture2D>>>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _requestQueue = new Queue<string>();

        private bool _isProcessing;

#if UNITY_ANDROID && !UNITY_EDITOR
        private readonly Queue<(string path, byte[] jpegBytes)> _completedAndroidThumbs = new Queue<(string, byte[])>();
        private readonly object _androidLock = new object();
        private int _androidInFlight;
        private const int MaxAndroidConcurrent = 2;
#else
        private VideoPlayer _probePlayer;
        private RenderTexture _probeRT;
#endif

        public bool TryGetCached(string pathOrUri, out Texture2D tex)
        {
            if (string.IsNullOrEmpty(pathOrUri))
            {
                tex = null;
                return false;
            }
            return _cache.TryGetValue(pathOrUri, out tex) && tex != null;
        }

        public void RequestThumbnail(string pathOrUri, Action<Texture2D> onReady)
        {
            if (string.IsNullOrEmpty(pathOrUri) || onReady == null)
                return;

            if (_cache.TryGetValue(pathOrUri, out Texture2D cached) && cached != null)
            {
                onReady(cached);
                return;
            }

            if (_failedPaths.Contains(pathOrUri))
                return;

            if (_pendingCallbacks.TryGetValue(pathOrUri, out var list))
            {
                list.Add(onReady);
                return;
            }

            _pendingCallbacks[pathOrUri] = new List<Action<Texture2D>> { onReady };
            _requestQueue.Enqueue(pathOrUri);

#if UNITY_ANDROID && !UNITY_EDITOR
            PumpAndroidQueue();
#else
            if (!_isProcessing)
                StartCoroutine(ProcessEditorQueueCoroutine());
#endif
        }

        private void Update()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            while (true)
            {
                (string path, byte[] jpegBytes) item;
                lock (_androidLock)
                {
                    if (_completedAndroidThumbs.Count == 0)
                        break;
                    item = _completedAndroidThumbs.Dequeue();
                }

                Texture2D tex = null;
                if (item.jpegBytes != null && item.jpegBytes.Length > 16)
                {
                    tex = new Texture2D(2, 2, TextureFormat.RGB24, false)
                    {
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear
                    };
                    if (!tex.LoadImage(item.jpegBytes, markNonReadable: true))
                    {
                        Destroy(tex);
                        tex = null;
                    }
                }

                CompleteRequest(item.path, tex);
            }

            PumpAndroidQueue();
#endif
        }

        private void CompleteRequest(string pathOrUri, Texture2D tex)
        {
            if (tex != null)
            {
                StoreInCache(pathOrUri, tex);
            }
            else
            {
                _failedPaths.Add(pathOrUri);
            }

            if (_pendingCallbacks.TryGetValue(pathOrUri, out var callbacks))
            {
                _pendingCallbacks.Remove(pathOrUri);
                if (tex != null)
                {
                    for (int i = 0; i < callbacks.Count; i++)
                    {
                        try { callbacks[i]?.Invoke(tex); } catch { }
                    }
                }
            }
        }

        private void StoreInCache(string key, Texture2D tex)
        {
            if (_cache.ContainsKey(key))
            {
                _cache[key] = tex;
                return;
            }

            _cache[key] = tex;
            _lruOrder.AddLast(key);

            while (_lruOrder.Count > MaxCachedThumbnails)
            {
                string oldest = _lruOrder.First.Value;
                _lruOrder.RemoveFirst();
                if (_cache.TryGetValue(oldest, out var oldTex))
                {
                    _cache.Remove(oldest);
                    if (oldTex != null)
                        Destroy(oldTex);
                }
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void PumpAndroidQueue()
        {
            while (_androidInFlight < MaxAndroidConcurrent && _requestQueue.Count > 0)
            {
                string nextPath = _requestQueue.Dequeue();
                if (_cache.ContainsKey(nextPath) || _failedPaths.Contains(nextPath))
                    continue;

                _androidInFlight++;
                Task.Run(() =>
                {
                    byte[] bytes = null;
                    AndroidJNI.AttachCurrentThread();
                    try
                    {
                        bytes = ExtractAndroidThumbnailJpeg(nextPath);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[MediaThumbnailLoader] Thumbnail failed for {nextPath}: {ex.Message}");
                    }
                    finally
                    {
                        AndroidJNI.DetachCurrentThread();
                        lock (_androidLock)
                        {
                            _completedAndroidThumbs.Enqueue((nextPath, bytes));
                            _androidInFlight = Mathf.Max(0, _androidInFlight - 1);
                        }
                    }
                });
            }
        }

        private static byte[] ExtractAndroidThumbnailJpeg(string pathOrUri)
        {
            AndroidJavaObject bitmap = null;
            try
            {
                using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                if (activity == null) return null;

                using var sizeObj = new AndroidJavaObject("android.util.Size", ThumbWidth, ThumbHeight);

                if (pathOrUri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                {
                    using var resolver = activity.Call<AndroidJavaObject>("getContentResolver");
                    using var uriCls = new AndroidJavaClass("android.net.Uri");
                    using var uriObj = uriCls.CallStatic<AndroidJavaObject>("parse", pathOrUri);
                    if (resolver != null && uriObj != null)
                    {
                        try { bitmap = resolver.Call<AndroidJavaObject>("loadThumbnail", uriObj, sizeObj, null); }
                        catch { bitmap = null; }
                    }
                }
                else if (File.Exists(pathOrUri))
                {
                    using var fileObj = new AndroidJavaObject("java.io.File", pathOrUri);
                    using var thumbUtils = new AndroidJavaClass("android.media.ThumbnailUtils");
                    try { bitmap = thumbUtils.CallStatic<AndroidJavaObject>("createVideoThumbnail", fileObj, sizeObj, null); }
                    catch { bitmap = null; }
                }

                // Fallback: MediaMetadataRetriever frame at 1.5s
                if (bitmap == null)
                {
                    using var retriever = new AndroidJavaObject("android.media.MediaMetadataRetriever");
                    try
                    {
                        if (pathOrUri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                        {
                            using var uriCls = new AndroidJavaClass("android.net.Uri");
                            using var uriObj = uriCls.CallStatic<AndroidJavaObject>("parse", pathOrUri);
                            retriever.Call("setDataSource", activity, uriObj);
                        }
                        else
                        {
                            retriever.Call("setDataSource", pathOrUri);
                        }
                        bitmap = retriever.Call<AndroidJavaObject>("getFrameAtTime", 1500000L, 2); // OPTION_CLOSEST_SYNC
                    }
                    catch { bitmap = null; }
                    finally
                    {
                        try { retriever.Call("release"); } catch { }
                    }
                }

                if (bitmap == null)
                    return null;

                // Scale down cleanly to 256x144 if larger
                int bw = bitmap.Call<int>("getWidth");
                int bh = bitmap.Call<int>("getHeight");
                AndroidJavaObject scaled = bitmap;
                if (bw > ThumbWidth || bh > ThumbHeight)
                {
                    using var bmpCls = new AndroidJavaClass("android.graphics.Bitmap");
                    scaled = bmpCls.CallStatic<AndroidJavaObject>("createScaledBitmap", bitmap, ThumbWidth, ThumbHeight, true);
                    if (scaled != bitmap)
                    {
                        bitmap.Call("recycle");
                        bitmap.Dispose();
                        bitmap = scaled;
                    }
                }

                using var stream = new AndroidJavaObject("java.io.ByteArrayOutputStream");
                using var compressFormatCls = new AndroidJavaClass("android.graphics.Bitmap$CompressFormat");
                using var jpegFormat = compressFormatCls.GetStatic<AndroidJavaObject>("JPEG");
                bitmap.Call<bool>("compress", jpegFormat, 82, stream);
                return stream.Call<byte[]>("toByteArray");
            }
            finally
            {
                if (bitmap != null)
                {
                    try { bitmap.Call("recycle"); } catch { }
                    bitmap.Dispose();
                }
            }
        }
#else
        private IEnumerator ProcessEditorQueueCoroutine()
        {
            _isProcessing = true;
            EnsureProbePlayer();

            while (_requestQueue.Count > 0)
            {
                string path = _requestQueue.Dequeue();
                if (_cache.ContainsKey(path) || _failedPaths.Contains(path) || !File.Exists(path))
                {
                    CompleteRequest(path, null);
                    continue;
                }

                bool frameCaptured = false;
                bool errored = false;

                void OnFrameReady(VideoPlayer vp, long frameIdx) => frameCaptured = true;
                void OnError(VideoPlayer vp, string msg) => errored = true;

                _probePlayer.Stop();
                _probePlayer.url = path;
                _probePlayer.sendFrameReadyEvents = true;
                _probePlayer.frameReady += OnFrameReady;
                _probePlayer.errorReceived += OnError;
                _probePlayer.Prepare();

                float timeout = 2.5f;
                while (!_probePlayer.isPrepared && !errored && timeout > 0f)
                {
                    timeout -= Time.unscaledDeltaTime;
                    yield return null;
                }

                if (_probePlayer.isPrepared && !errored)
                {
                    if (_probePlayer.length > 2.0)
                        _probePlayer.time = Math.Min(_probePlayer.length * 0.12, 3.0);
                    _probePlayer.Play();

                    float frameTimeout = 1.5f;
                    while (!frameCaptured && !errored && frameTimeout > 0f)
                    {
                        frameTimeout -= Time.unscaledDeltaTime;
                        yield return null;
                    }
                }

                _probePlayer.frameReady -= OnFrameReady;
                _probePlayer.errorReceived -= OnError;
                _probePlayer.Stop();

                Texture2D capturedTex = null;
                if (frameCaptured && !errored && _probeRT != null)
                {
                    RenderTexture prev = RenderTexture.active;
                    RenderTexture.active = _probeRT;
                    capturedTex = new Texture2D(ThumbWidth, ThumbHeight, TextureFormat.RGB24, false)
                    {
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear
                    };
                    capturedTex.ReadPixels(new Rect(0, 0, ThumbWidth, ThumbHeight), 0, 0);
                    capturedTex.Apply(false, makeNoLongerReadable: true);
                    RenderTexture.active = prev;
                }

                CompleteRequest(path, capturedTex);
                yield return null;
            }

            _isProcessing = false;
        }

        private void EnsureProbePlayer()
        {
            if (_probeRT == null)
            {
                _probeRT = new RenderTexture(ThumbWidth, ThumbHeight, 0, RenderTextureFormat.ARGB32);
                _probeRT.Create();
            }

            if (_probePlayer == null)
            {
                var go = new GameObject("MediaThumbnailProbePlayer");
                go.transform.SetParent(transform, false);
                _probePlayer = go.AddComponent<VideoPlayer>();
                _probePlayer.playOnAwake = false;
                _probePlayer.isLooping = false;
                _probePlayer.audioOutputMode = VideoAudioOutputMode.None;
                _probePlayer.renderMode = VideoRenderMode.RenderTexture;
                _probePlayer.targetTexture = _probeRT;
                _probePlayer.aspectRatio = VideoAspectRatio.FitOutside;
            }
        }
#endif

        private void OnDestroy()
        {
            foreach (var kv in _cache)
            {
                if (kv.Value != null)
                    Destroy(kv.Value);
            }
            _cache.Clear();
            _lruOrder.Clear();

#if !UNITY_ANDROID || UNITY_EDITOR
            if (_probeRT != null)
            {
                _probeRT.Release();
                Destroy(_probeRT);
                _probeRT = null;
            }
#endif
        }
    }
}
