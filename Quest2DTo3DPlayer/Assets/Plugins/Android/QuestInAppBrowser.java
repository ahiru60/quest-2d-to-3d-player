package com.quest2dto3d.browser;

import android.app.Activity;
import android.app.Application;
import android.app.Presentation;
import android.content.Context;
import android.content.res.Configuration;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.SurfaceTexture;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.net.Uri;
import android.opengl.EGL14;
import android.opengl.EGLConfig;
import android.opengl.EGLContext;
import android.opengl.EGLDisplay;
import android.opengl.EGLSurface;
import android.opengl.GLES11Ext;
import android.opengl.GLES20;
import android.opengl.GLES30;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.Looper;
import android.os.Process;
import android.os.SystemClock;
import android.util.Base64;
import android.util.DisplayMetrics;
import android.util.Log;
import android.view.Display;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.Surface;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowManager;
import android.webkit.ConsoleMessage;
import android.webkit.CookieManager;
import android.webkit.JavascriptInterface;
import android.webkit.PermissionRequest;
import android.webkit.RenderProcessGoneDetail;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.FrameLayout;

import org.json.JSONObject;

import java.lang.reflect.Method;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import com.quest2dto3d.depth.QuestLiteRTDepthEngine;

/**
 * Hardware-accelerated offscreen Android WebView for Meta Quest (Vulkan / OpenGL ES).
 *
 * Renders a live Chromium WebView (including hardware-accelerated HTML5 <video>,
 * YouTube/Vimeo/Twitch playback, WebGL, and fullscreen custom views) onto a private
 * Android VirtualDisplay + Presentation backed by an offscreen EGL SurfaceTexture.
 *
 * Captures composited RGBA8888 frames into triple-buffered direct ByteBuffers so Unity
 * can upload them zero-copy via AndroidJNI.GetDirectBufferAddress into the 2D-to-3D
 * video player's RenderTexture with zero main-thread stalls and full Vulkan compatibility.
 */
public class QuestInAppBrowser {
    private static final String TAG = "QuestInAppBrowser";

    private static final String FALLBACK_CHROME_VERSION = "136.0.0.0";
    private static final String DESKTOP_USER_AGENT =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/" + FALLBACK_CHROME_VERSION + " Safari/537.36";
    private static final Pattern CHROME_VERSION_PATTERN = Pattern.compile("Chrome/([0-9]+(?:\\.[0-9]+)*)");

    private static final String VERTEX_SHADER =
            "attribute vec2 aPos;\n" +
            "attribute vec2 aTex;\n" +
            "uniform mat4 uStMatrix;\n" +
            "varying vec2 vTex;\n" +
            "void main() {\n" +
            "    gl_Position = vec4(aPos, 0.0, 1.0);\n" +
            "    vec4 uv = uStMatrix * vec4(aTex, 0.0, 1.0);\n" +
            "    vTex = uv.xy;\n" +
            "}\n";

    private static final String FRAGMENT_SHADER =
            "#extension GL_OES_EGL_image_external : require\n" +
            "precision mediump float;\n" +
            "uniform samplerExternalOES uTex;\n" +
            "varying vec2 vTex;\n" +
            "void main() {\n" +
            "    gl_FragColor = texture2D(uTex, vTex);\n" +
            "}\n";

    // Fullscreen video: 60 FPS capture (8ms min interval prevents timer quantization jitter).
    // Normal 2D web browsing: 30 FPS capture (33ms min interval halves PBO/CPU/Vulkan upload bandwidth).
    private static final long MIN_CAPTURE_INTERVAL_FULLSCREEN_MS = 8L;
    private static final long MIN_CAPTURE_INTERVAL_BROWSE_MS = 33L;
    private static final int TWIN_WIDTH = 320;
    private static final int TWIN_HEIGHT = 180;

    // Document-Start MSE Tee + Twin Lookahead <video> Engine:
    // Hardened for multi-hour Quest playback:
    //   - Strictly bounded RAM (max 2 tees, 4 MB ring cap, automatic cleanup on URL.revokeObjectURL)
    //   - Zero MediaCodec exhaustion (no restart storms, 6s restart cooldown, max 3 retries/video,
    //     safe 1.25x-1.75x decode rate so Qualcomm MediaCodec pixel-rate budget is never exceeded)
    private static final String DOCUMENT_START_MSE_TEE_JS =
            "(function(){\n" +
            "  if(window.__q2d3dMseInstalled) return;\n" +
            "  window.__q2d3dMseInstalled = true;\n" +
            "  var MAX_RING_BYTES = 4 * 1024 * 1024;\n" +
            "  var MAX_QUEUE_BYTES = 4 * 1024 * 1024;\n" +
            "  var MAX_TEES = 2;\n" +
            "  var blobToTee = window.__q2d3dBlobToTee = new Map();\n" +
            "  window.__q2d3dLastVideoTee = null;\n" +
            "  window.__q2d3dLastRestartMs = 0;\n" +
            "  window.__q2d3dRestartCount = 0;\n" +
            "  var origCreateObjectURL = URL.createObjectURL.bind(URL);\n" +
            "  var origRevokeObjectURL = URL.revokeObjectURL.bind(URL);\n" +
            "  window.__q2d3dOrigCreateObjectURL = origCreateObjectURL;\n" +
            "\n" +
            "  function isInitSeg(u8){\n" +
            "    if(!u8 || u8.length < 8) return false;\n" +
            "    if(u8[0]===0x1A && u8[1]===0x45 && u8[2]===0xDF && u8[3]===0xA3) return true;\n" +
            "    var lim = Math.min(u8.length - 4, 64);\n" +
            "    for(var i=4;i<=lim;i++){\n" +
            "      if((u8[i]===0x66&&u8[i+1]===0x74&&u8[i+2]===0x79&&u8[i+3]===0x70) ||\n" +
            "         (u8[i]===0x6D&&u8[i+1]===0x6F&&u8[i+2]===0x6F&&u8[i+3]===0x76)) return true;\n" +
            "    }\n" +
            "    return false;\n" +
            "  }\n" +
            "\n" +
            "  function releaseTeeData(t){\n" +
            "    if(!t) return;\n" +
            "    t.chunks = [];\n" +
            "    t.totalBytes = 0;\n" +
            "    t.initSeg = null;\n" +
            "    t.activeTwin = null;\n" +
            "  }\n" +
            "\n" +
            "  function getOrCreateTee(ms){\n" +
            "    if(!ms.__q2d3dTee){\n" +
            "      ms.__q2d3dTee = { mimeType:'', initSeg:null, chunks:[], totalBytes:0, activeTwin:null, version:1 };\n" +
            "    }\n" +
            "    return ms.__q2d3dTee;\n" +
            "  }\n" +
            "\n" +
            "  URL.createObjectURL = function(obj){\n" +
            "    var url = origCreateObjectURL(obj);\n" +
            "    try{\n" +
            "      if(obj && (typeof MediaSource !== 'undefined' && obj instanceof MediaSource)){\n" +
            "        if(!obj.__q2d3dInternalTwin){\n" +
            "          // Evict oldest tees so Map never leaks RAM across long browsing sessions\n" +
            "          while(blobToTee.size >= MAX_TEES){\n" +
            "            var oldestKey = blobToTee.keys().next().value;\n" +
            "            var oldestTee = blobToTee.get(oldestKey);\n" +
            "            blobToTee.delete(oldestKey);\n" +
            "            if(oldestTee && (!window.__q2d3dTwinState || window.__q2d3dTwinState.tee !== oldestTee)){\n" +
            "              releaseTeeData(oldestTee);\n" +
            "            }\n" +
            "          }\n" +
            "          blobToTee.set(url, getOrCreateTee(obj));\n" +
            "        }\n" +
            "      }\n" +
            "    }catch(e){}\n" +
            "    return url;\n" +
            "  };\n" +
            "\n" +
            "  URL.revokeObjectURL = function(url){\n" +
            "    try{\n" +
            "      if(blobToTee.has(url)){\n" +
            "        var t = blobToTee.get(url);\n" +
            "        blobToTee.delete(url);\n" +
            "        if(t && (!window.__q2d3dTwinState || window.__q2d3dTwinState.tee !== t)){\n" +
            "          releaseTeeData(t);\n" +
            "        }\n" +
            "      }\n" +
            "    }catch(e){}\n" +
            "    return origRevokeObjectURL(url);\n" +
            "  };\n" +
            "\n" +
            "  if(typeof SourceBuffer !== 'undefined' && SourceBuffer.prototype && SourceBuffer.prototype.changeType){\n" +
            "    var origSbChangeType = SourceBuffer.prototype.changeType;\n" +
            "    SourceBuffer.prototype.changeType = function(newMime){\n" +
            "      var tee = this.__q2d3dTee;\n" +
            "      if(tee && typeof newMime === 'string' && newMime.toLowerCase().indexOf('video/') === 0 && newMime !== tee.mimeType){\n" +
            "        try{\n" +
            "          tee.mimeType = newMime;\n" +
            "          tee.initSeg = null;\n" +
            "          tee.chunks = [];\n" +
            "          tee.totalBytes = 0;\n" +
            "          tee.version = (tee.version || 1) + 1;\n" +
            "        }catch(e){}\n" +
            "      }\n" +
            "      return origSbChangeType.call(this, newMime);\n" +
            "    };\n" +
            "  }\n" +
            "\n" +
            "  if(typeof SourceBuffer !== 'undefined' && SourceBuffer.prototype && SourceBuffer.prototype.appendBuffer){\n" +
            "    var origSbAppend = SourceBuffer.prototype.appendBuffer;\n" +
            "    SourceBuffer.prototype.appendBuffer = function(data){\n" +
            "      var tee = this.__q2d3dTee;\n" +
            "      if(tee){\n" +
            "        try{\n" +
            "          var copy;\n" +
            "          if(data instanceof ArrayBuffer){\n" +
            "            copy = data.slice(0);\n" +
            "          }else if(data && data.buffer){\n" +
            "            copy = data.buffer.slice(data.byteOffset, data.byteOffset + data.byteLength);\n" +
            "          }\n" +
            "          if(copy && copy.byteLength > 0){\n" +
            "            var u8 = new Uint8Array(copy);\n" +
            "            var tsOff = 0;\n" +
            "            try{ tsOff = this.timestampOffset || 0; }catch(e){}\n" +
            "            var item = { buf: copy, off: tsOff, init: isInitSeg(u8) };\n" +
            "            if(item.init){\n" +
            "              tee.initSeg = item;\n" +
            "            }else if(!tee.activeTwin){\n" +
            "              // Only hold rolling ring in JS while twin is NOT attached; once twin is active stream directly!\n" +
            "              tee.chunks.push(item);\n" +
            "              tee.totalBytes += copy.byteLength;\n" +
            "              while(tee.totalBytes > MAX_RING_BYTES && tee.chunks.length > 2){\n" +
            "                var old = tee.chunks.shift();\n" +
            "                tee.totalBytes -= old.buf.byteLength;\n" +
            "              }\n" +
            "            }\n" +
            "            window.__q2d3dLastVideoTee = tee;\n" +
            "            if(tee.activeTwin){\n" +
            "              tee.activeTwin.push(item);\n" +
            "            }\n" +
            "          }\n" +
            "        }catch(e){}\n" +
            "      }\n" +
            "      return origSbAppend.call(this, data);\n" +
            "    };\n" +
            "  }\n" +
            "\n" +
            "  if(typeof MediaSource !== 'undefined' && MediaSource.prototype && MediaSource.prototype.addSourceBuffer){\n" +
            "    var origAddSB = MediaSource.prototype.addSourceBuffer;\n" +
            "    window.__q2d3dOrigAddSB = origAddSB;\n" +
            "    MediaSource.prototype.addSourceBuffer = function(mime){\n" +
            "      var sb = origAddSB.call(this, mime);\n" +
            "      try{\n" +
            "        if(!this.__q2d3dInternalTwin && typeof mime === 'string' && mime.toLowerCase().indexOf('video/') === 0){\n" +
            "          var tee = getOrCreateTee(this);\n" +
            "          tee.mimeType = mime;\n" +
            "          sb.__q2d3dTee = tee;\n" +
            "          window.__q2d3dLastVideoTee = tee;\n" +
            "        }\n" +
            "      }catch(e){}\n" +
            "      return sb;\n" +
            "    };\n" +
            "  }\n" +
            "\n" +
            "  function findMainVideo(){\n" +
            "    var vids = Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(v){ return v.id !== '__q2d3d_twin_video'; });\n" +
            "    if(vids.length === 0) return null;\n" +
            "    vids.sort(function(a,b){\n" +
            "      var sa = (a.readyState>=2?1e9:0) + (a.videoWidth*a.videoHeight) + (a.clientWidth*a.clientHeight);\n" +
            "      var sb = (b.readyState>=2?1e9:0) + (b.videoWidth*b.videoHeight) + (b.clientWidth*b.clientHeight);\n" +
            "      return sb - sa;\n" +
            "    });\n" +
            "    return vids[0];\n" +
            "  }\n" +
            "  window.__q2d3dFindMainVideo = findMainVideo;\n" +
            "\n" +
            "  window.__q2d3dStopTwinLookahead = function(){\n" +
            "    var st = window.__q2d3dTwinState;\n" +
            "    window.__q2d3dTwinState = null;\n" +
            "    if(!st) return;\n" +
            "    try{ if(st.timer) clearInterval(st.timer); }catch(e){}\n" +
            "    try{ if(st.retryTimer) clearTimeout(st.retryTimer); }catch(e){}\n" +
            "    try{ if(st.tee && st.tee.activeTwin === st.pusher) st.tee.activeTwin = null; }catch(e){}\n" +
            "    try{ if(st.queue) st.queue.length = 0; }catch(e){}\n" +
            "    try{ if(st.twinMs && st.twinMs.readyState === 'open') st.twinMs.endOfStream(); }catch(e){}\n" +
            "    try{\n" +
            "      if(st.vid){\n" +
            "        st.vid.pause();\n" +
            "        st.vid.srcObject = null;\n" +
            "        st.vid.removeAttribute('src');\n" +
            "        st.vid.load();\n" +
            "        if(st.vid.parentNode) st.vid.parentNode.removeChild(st.vid);\n" +
            "      }\n" +
            "    }catch(e){}\n" +
            "    try{ if(st.objUrl) origRevokeObjectURL(st.objUrl); }catch(e){}\n" +
            "  };\n" +
            "\n" +
            "  window.__q2d3dSeekTwinToMain = function(){\n" +
            "    var st = window.__q2d3dTwinState;\n" +
            "    if(!st || !st.vid){ window.__q2d3dStartTwinLookahead(false); return; }\n" +
            "    var mv = findMainVideo() || st.main;\n" +
            "    if(!mv) return;\n" +
            "    if(st.vid.error || (mv.currentSrc && mv.currentSrc !== st.boundSrc) || (st.tee && st.tee.version !== st.boundVersion)){\n" +
            "      window.__q2d3dStartTwinLookahead(true);\n" +
            "      return;\n" +
            "    }\n" +
            "    var mainT = mv.currentTime || 0;\n" +
            "    st.lastSentSec = -999;\n" +
            "    try{\n" +
            "      var buf = st.vid.buffered;\n" +
            "      var target = mainT;\n" +
            "      if(buf && buf.length > 0){\n" +
            "        for(var i=0;i<buf.length;i++){\n" +
            "          if(buf.end(i) > mainT + 0.1){\n" +
            "            target = Math.max(buf.start(i), mainT);\n" +
            "            break;\n" +
            "          }\n" +
            "        }\n" +
            "      }\n" +
            "      st.vid.currentTime = target;\n" +
            "      st.initializedPos = true;\n" +
            "      st.appliedRate = 1.75;\n" +
            "      st.vid.playbackRate = 1.75;\n" +
            "      st.vid.play().catch(function(){});\n" +
            "    }catch(e){\n" +
            "      window.__q2d3dStartTwinLookahead(true);\n" +
            "    }\n" +
            "  };\n" +
            "\n" +
            "  window.__q2d3dStartTwinLookahead = function(isAutoRestart){\n" +
            "    var now = Date.now();\n" +
            "    if(isAutoRestart){\n" +
            "      // Strict rate limit: NEVER thrash hardware MediaCodecs!\n" +
            "      if(now - window.__q2d3dLastRestartMs < 6000) return;\n" +
            "      if(window.__q2d3dRestartCount >= 3){\n" +
            "        window.__q2d3dStopTwinLookahead();\n" +
            "        if(window.QuestPrebakeBridge) window.QuestPrebakeBridge.onLookaheadError('Max twin restarts reached');\n" +
            "        return;\n" +
            "      }\n" +
            "      window.__q2d3dRestartCount++;\n" +
            "    }else{\n" +
            "      window.__q2d3dRestartCount = 0;\n" +
            "    }\n" +
            "    window.__q2d3dLastRestartMs = now;\n" +
            "\n" +
            "    window.__q2d3dStopTwinLookahead();\n" +
            "    var mainVid = findMainVideo();\n" +
            "    if(!mainVid){\n" +
            "      if(window.QuestPrebakeBridge) window.QuestPrebakeBridge.onLookaheadError('No main video');\n" +
            "      return;\n" +
            "    }\n" +
            "    var src = mainVid.currentSrc || mainVid.src || '';\n" +
            "    var tee = blobToTee.get(src) || (src.indexOf('blob:')===0 ? window.__q2d3dLastVideoTee : null);\n" +
            "    var isMse = !!(tee && tee.mimeType && tee.initSeg);\n" +
            "    if(!isMse && !(src.indexOf('http://')===0 || src.indexOf('https://')===0)){\n" +
            "      if(src.indexOf('blob:')===0 && window.__q2d3dRestartCount < 3){\n" +
            "        window.__q2d3dRestartCount++;\n" +
            "        setTimeout(function(){ if(window.QuestPrebakeBridge && window.QuestPrebakeBridge.isTwinWanted()) window.__q2d3dStartTwinLookahead(false); }, 400);\n" +
            "        return;\n" +
            "      }\n" +
            "      if(window.QuestPrebakeBridge) window.QuestPrebakeBridge.onLookaheadError('No MSE tee or direct src');\n" +
            "      return;\n" +
            "    }\n" +
            "\n" +
            "    var twinVid = document.createElement('video');\n" +
            "    twinVid.id = '__q2d3d_twin_video';\n" +
            "    twinVid.muted = true;\n" +
            "    twinVid.playsInline = true;\n" +
            "    twinVid.preload = 'auto';\n" +
            "    twinVid.style.cssText = 'position:fixed;right:0;bottom:0;width:16px;height:9px;opacity:0.002;pointer-events:none;z-index:2147483647;';\n" +
            "    (document.body || document.documentElement).appendChild(twinVid);\n" +
            "\n" +
            "    var canvas = document.createElement('canvas');\n" +
            "    canvas.width = " + TWIN_WIDTH + ";\n" +
            "    canvas.height = " + TWIN_HEIGHT + ";\n" +
            "    var ctx = canvas.getContext('2d', { alpha: false });\n" +
            "\n" +
            "    var queue = [];\n" +
            "    var queueBytes = 0;\n" +
            "    var st = {\n" +
            "      vid: twinVid, main: mainVid, tee: tee, twinMs: null, objUrl: null, timer: null, retryTimer: null,\n" +
            "      pusher: null, queue: queue, initializedPos: false, lastSentSec: -999, appliedRate: 1.0,\n" +
            "      lastTrimMs: 0, failCount: 0, boundSrc: src, boundVersion: tee ? (tee.version || 1) : 0\n" +
            "    };\n" +
            "    window.__q2d3dTwinState = st;\n" +
            "\n" +
            "    if(isMse){\n" +
            "      var twinMs = new MediaSource();\n" +
            "      twinMs.__q2d3dInternalTwin = true;\n" +
            "      st.twinMs = twinMs;\n" +
            "      var twinSb = null;\n" +
            "      var pendingTrimTo = -1;\n" +
            "\n" +
            "      function pump(){\n" +
            "        if(window.__q2d3dTwinState !== st || !twinSb || twinSb.updating || twinMs.readyState !== 'open') return;\n" +
            "        if(pendingTrimTo > 0){\n" +
            "          var cut = pendingTrimTo; pendingTrimTo = -1;\n" +
            "          try{\n" +
            "            if(twinSb.buffered.length > 0 && twinSb.buffered.start(0) < cut - 0.5){\n" +
            "              twinSb.remove(0, cut);\n" +
            "              return;\n" +
            "            }\n" +
            "          }catch(e){}\n" +
            "        }\n" +
            "        if(queue.length === 0) return;\n" +
            "        var item = queue.shift();\n" +
            "        queueBytes = Math.max(0, queueBytes - (item.buf ? item.buf.byteLength : 0));\n" +
            "        try{\n" +
            "          if(typeof item.off === 'number' && Math.abs((twinSb.timestampOffset||0) - item.off) > 0.001){\n" +
            "            twinSb.timestampOffset = item.off;\n" +
            "          }\n" +
            "          twinSb.appendBuffer(item.buf);\n" +
            "        }catch(err){\n" +
            "          if(err && err.name === 'QuotaExceededError'){\n" +
            "            // Aggressively evict old segments so twinSb never deadlocks on quota\n" +
            "            var mv = findMainVideo() || mainVid;\n" +
            "            var mt = mv ? (mv.currentTime || 0) : 0;\n" +
            "            var bStart = (twinSb.buffered && twinSb.buffered.length > 0) ? twinSb.buffered.start(0) : 0;\n" +
            "            var cutTo = Math.max(bStart + 4.0, mt - 1.0);\n" +
            "            queue.unshift(item);\n" +
            "            queueBytes += (item.buf ? item.buf.byteLength : 0);\n" +
            "            pendingTrimTo = cutTo;\n" +
            "            pump();\n" +
            "          }\n" +
            "        }\n" +
            "      }\n" +
            "\n" +
            "      st.pusher = { push: function(it){\n" +
            "        if(window.__q2d3dTwinState !== st) return;\n" +
            "        queue.push(it);\n" +
            "        queueBytes += (it.buf ? it.buf.byteLength : 0);\n" +
            "        while((queueBytes > MAX_QUEUE_BYTES || queue.length > 24) && queue.length > 2){\n" +
            "          var dropIdx = queue[0].init ? 1 : 0;\n" +
            "          var dropped = queue.splice(dropIdx, 1)[0];\n" +
            "          queueBytes = Math.max(0, queueBytes - (dropped && dropped.buf ? dropped.buf.byteLength : 0));\n" +
            "        }\n" +
            "        pump();\n" +
            "      }};\n" +
            "\n" +
            "      twinMs.addEventListener('sourceopen', function(){\n" +
            "        if(window.__q2d3dTwinState !== st) return;\n" +
            "        try{\n" +
            "          twinSb = window.__q2d3dOrigAddSB.call(twinMs, tee.mimeType);\n" +
            "          twinSb.addEventListener('updateend', pump);\n" +
            "          if(tee.initSeg) queue.push(tee.initSeg);\n" +
            "          for(var i=0;i<tee.chunks.length;i++){\n" +
            "            queue.push(tee.chunks[i]);\n" +
            "            queueBytes += tee.chunks[i].buf.byteLength;\n" +
            "          }\n" +
            "          // Free duplicate JS ring once handed to twinSb\n" +
            "          tee.chunks = [];\n" +
            "          tee.totalBytes = 0;\n" +
            "          tee.activeTwin = st.pusher;\n" +
            "          pump();\n" +
            "        }catch(e){\n" +
            "          if(window.QuestPrebakeBridge) window.QuestPrebakeBridge.onLookaheadError('TwinSB: ' + e);\n" +
            "        }\n" +
            "      });\n" +
            "\n" +
            "      st.objUrl = origCreateObjectURL(twinMs);\n" +
            "      twinVid.src = st.objUrl;\n" +
            "    }else{\n" +
            "      twinVid.src = src;\n" +
            "    }\n" +
            "\n" +
            "    st.timer = setInterval(function(){\n" +
            "      if(window.__q2d3dTwinState !== st) return;\n" +
            "      var mv = findMainVideo() || mainVid;\n" +
            "      if(!mv) return;\n" +
            "\n" +
            "      // Only hot-restart on REAL stream/codec/error events (rate-limited, zero MediaCodec thrashing!)\n" +
            "      var curSrc = mv.currentSrc || mv.src || '';\n" +
            "      var curVer = st.tee ? (st.tee.version || 1) : 0;\n" +
            "      var srcChanged = curSrc && st.boundSrc && curSrc !== st.boundSrc;\n" +
            "      var verChanged = st.tee && curVer !== st.boundVersion;\n" +
            "      var hasErr = !!twinVid.error;\n" +
            "      if(srcChanged || verChanged || hasErr){\n" +
            "        if(srcChanged) window.__q2d3dRestartCount = 0;\n" +
            "        if(window.QuestPrebakeBridge) window.QuestPrebakeBridge.onLookaheadReset();\n" +
            "        window.__q2d3dStartTwinLookahead(true);\n" +
            "        return;\n" +
            "      }\n" +
            "\n" +
            "      var mainT = mv.currentTime || 0;\n" +
            "      var dur = (isFinite(mv.duration) && mv.duration > 0) ? mv.duration : 0;\n" +
            "\n" +
            "      var buf = twinVid.buffered;\n" +
            "      var twinT = twinVid.currentTime || 0;\n" +
            "      var rangeStart = -1, rangeEnd = -1;\n" +
            "      if(buf && buf.length > 0){\n" +
            "        for(var i=0;i<buf.length;i++){\n" +
            "          var bs = buf.start(i), be = buf.end(i);\n" +
            "          if(be > mainT + 0.15){\n" +
            "            if(bs <= twinT + 0.5 && be >= twinT - 0.5){ rangeStart = bs; rangeEnd = be; break; }\n" +
            "            if(rangeEnd < 0 || bs <= mainT + 1.0){ rangeStart = bs; rangeEnd = be; }\n" +
            "          }\n" +
            "        }\n" +
            "      }\n" +
            "      if(rangeEnd < 0) return;\n" +
            "\n" +
            "      // Trim MSE buffer behind main playhead every 2.5s so Chromium never exhausts MSE memory\n" +
            "      var nowMs = Date.now();\n" +
            "      if(isMse && nowMs - st.lastTrimMs > 2500 && mainT > 5){\n" +
            "        st.lastTrimMs = nowMs;\n" +
            "        pendingTrimTo = mainT - 3.0;\n" +
            "        pump();\n" +
            "      }\n" +
            "\n" +
            "      if(!st.initializedPos){\n" +
            "        var initTarget = Math.max(rangeStart, mainT);\n" +
            "        if(initTarget < rangeEnd - 0.1){\n" +
            "          try{ twinVid.currentTime = initTarget; }catch(e){}\n" +
            "          st.initializedPos = true;\n" +
            "          st.lastSentSec = -999;\n" +
            "          twinVid.playbackRate = 1.75;\n" +
            "          st.appliedRate = 1.75;\n" +
            "          twinVid.play().catch(function(){});\n" +
            "        }\n" +
            "        return;\n" +
            "      }\n" +
            "\n" +
            "      if(twinT < mainT + 0.15 || twinT > mainT + 50.0 || twinT < rangeStart - 0.2){\n" +
            "        var snap = Math.max(rangeStart, mainT + 0.35);\n" +
            "        if(snap < rangeEnd - 0.15){\n" +
            "          try{ twinVid.currentTime = snap; }catch(e){}\n" +
            "          twinT = snap;\n" +
            "          st.lastSentSec = -999;\n" +
            "        }\n" +
            "      }\n" +
            "\n" +
            "      var aheadSec = twinT - mainT;\n" +
            "      var reachedDownloadEnd = (twinT >= rangeEnd - 0.35) || (dur > 0 && twinT >= dur - 0.35);\n" +
            "      var pauseWhileMainPaused = mv.paused && aheadSec >= 5.0;\n" +
            "      if(reachedDownloadEnd || aheadSec >= 40.0 || pauseWhileMainPaused){\n" +
            "        if(!twinVid.paused) twinVid.pause();\n" +
            "      }else{\n" +
            "        // Safe Qualcomm MediaCodec-friendly speed ramp (1.75x -> 1.50x -> 1.25x): grows Buf fast without overloading HW decoder!\n" +
            "        var wantRate = aheadSec < 5.0 ? 1.75 : (aheadSec < 18.0 ? 1.50 : 1.25);\n" +
            "        if(Math.abs(wantRate - st.appliedRate) > 0.05){\n" +
            "          st.appliedRate = wantRate;\n" +
            "          try{ twinVid.playbackRate = wantRate; }catch(e){}\n" +
            "        }\n" +
            "        if(twinVid.paused) twinVid.play().catch(function(){});\n" +
            "      }\n" +
            "\n" +
            "      if(twinVid.readyState >= 2 && twinT >= mainT - 0.05 && Math.abs(twinT - st.lastSentSec) >= 0.14){\n" +
            "        if(window.QuestPrebakeBridge && !window.QuestPrebakeBridge.isLookaheadBusy()){\n" +
            "          try{\n" +
            "            ctx.drawImage(twinVid, 0, 0, canvas.width, canvas.height);\n" +
            "            var dataUrl = canvas.toDataURL('image/jpeg', 0.68);\n" +
            "            var comma = dataUrl.indexOf(',');\n" +
            "            if(comma > 0){\n" +
            "              st.lastSentSec = twinT;\n" +
            "              st.failCount = 0;\n" +
            "              var availAheadMs = Math.round(Math.max(0, rangeEnd - mainT) * 1000);\n" +
            "              window.QuestPrebakeBridge.onLookaheadFrame(Math.round(twinT * 1000), dataUrl.substring(comma + 1), availAheadMs);\n" +
            "            }\n" +
            "          }catch(err){\n" +
            "            st.failCount++;\n" +
            "            if(st.failCount >= 3 && window.QuestPrebakeBridge){\n" +
            "              window.QuestPrebakeBridge.onLookaheadError('Canvas: ' + err);\n" +
            "              window.__q2d3dStopTwinLookahead();\n" +
            "            }\n" +
            "          }\n" +
            "        }\n" +
            "      }\n" +
            "    }, 75);\n" +
            "  };\n" +
            "})();";

    private final Activity _activity;
    private final Application _application;
    private Application.ActivityLifecycleCallbacks _lifecycleCallbacks;
    private final Handler _uiHandler;
    private final int _width;
    private final int _height;
    private final int _dpi;

    private HandlerThread _eglThread;
    private Handler _eglHandler;

    // EGL / GLES offscreen pipeline (accessed only on _eglThread)
    private EGLDisplay _eglDisplay = EGL14.EGL_NO_DISPLAY;
    private EGLContext _eglContext = EGL14.EGL_NO_CONTEXT;
    private EGLSurface _eglSurface = EGL14.EGL_NO_SURFACE;
    private int _glProgram = 0;
    private int _oesTexId = 0;
    private int _fboId = 0;
    private int _fboTexId = 0;
    private boolean _useGles3Pbo = false;
    private final int[] _pboIds = new int[2];
    private int _pboWriteIdx = 0;
    private boolean _pboPrimed = false;
    private boolean _pboHasUnflushedFrame = false;
    private long _pboPendingVideoPosMs = -1L;
    private long _pboPendingDepthFrameId = -1L;
    private int _depthFboId = 0;
    private int _depthFboTexId = 0;
    private int _depthFboWidth = 0;
    private int _depthFboHeight = 0;
    private final int[] _depthPboIds = new int[2];
    private int _depthPboWriteIdx = 0;
    private boolean _depthPboPrimed = false;
    private boolean _depthPboHasUnflushedFrame = false;
    private ByteBuffer _depthInputRgba;
    private final Runnable _pboFlushRunnable = this::flushPendingPboFrame;
    private int _aPosLoc = -1;
    private int _aTexLoc = -1;
    private int _uStMatrixLoc = -1;
    private int _uTexLoc = -1;
    private FloatBuffer _quadBuffer;
    private final float[] _stMatrix = new float[16];
    private SurfaceTexture _surfaceTexture;
    private Surface _surface;

    // VirtualDisplay + Presentation + WebView (accessed only on UI thread)
    private VirtualDisplay _virtualDisplay;
    private BrowserPresentation _presentation;
    private FrameLayout _rootContainer;
    private FrameLayout _fullscreenContainer;
    private WebView _webView;
    private View _customFullscreenView;
    private WebChromeClient.CustomViewCallback _customViewCallback;
    private String _defaultUserAgent;
    private boolean _usingSoftwareFallback = false;
    private Bitmap _fallbackBitmap;
    private Canvas _fallbackCanvas;
    private final Runnable _softwareCaptureTicker = new Runnable() {
        @Override
        public void run() {
            if (_released || !_usingSoftwareFallback) return;
            if (!_isPaused && _rootContainer != null) {
                captureSoftwareFallbackFrame();
            }
            _uiHandler.postDelayed(this, 16);
        }
    };

    // Triple-buffered direct ByteBuffers for lock-free Unity GPU upload (paired 1:1 with zero-lag LiteRT depth)
    private final Object _frameLock = new Object();
    private final ByteBuffer[] _buffers = new ByteBuffer[3];
    private final ByteBuffer[] _depthBuffers = new ByteBuffer[3];
    private final boolean[] _bufferHasDepth = new boolean[3];
    private final long[] _bufferDepthSeqs = new long[3];
    private final long[] _bufferVideoPosMs = new long[3];
    private int _depthBufferWidth = 0;
    private int _depthBufferHeight = 0;
    private boolean _lockedFrameHasDepth = false;
    private ByteBuffer _lockedDepthBuffer = null;
    private int _lockedDepthWidth = 0;
    private int _lockedDepthHeight = 0;
    private long _lastCopiedDepthSeq = 0L;
    private volatile long _lastDeliveredDepthSeq = 0L;
    private int _asyncDepthWidth = 0;
    private int _asyncDepthHeight = 0;
    private volatile boolean _pairedDepthEnabled = true;
    private int _writeIndex = 0;
    private int _readyIndex = -1;
    private int _readIndex = -1;
    private boolean _hasNewFrame = false;
    private long _lockedFrameVideoPosMs = -1L;
    private long _frameCounter = 0;

    // Coalescing flag so rapid WebView repaints never flood _eglHandler
    private final AtomicBoolean _framePending = new AtomicBoolean(false);
    private long _lastCaptureMs = 0L;

    // Touch gesture tracking (UI thread)
    private long _touchDownTime = 0L;
    private boolean _isTouchDown = false;

    // Volatile browser state for non-blocking Unity queries
    private volatile boolean _released = false;
    private volatile boolean _hostActivityPaused = false;
    private volatile boolean _isReady = false;
    private volatile boolean _isPaused = false;
    private Runnable _pendingWebViewPauseRunnable = null;
    private volatile boolean _isLoading = false;
    private volatile boolean _canGoBack = false;
    private volatile boolean _canGoForward = false;
    private volatile boolean _isFullscreenVideo = false;
    private volatile boolean _desktopMode = true;
    private volatile int _loadProgress = 0;
    private volatile String _currentUrl = "";
    private volatile String _pageTitle = "Browser";
    private volatile String _lastError = "";
    private volatile String _pendingInitialUrl = "https://m.youtube.com";

    // Fullscreen HTML5 <video> telemetry & sniffed stream state for lookahead depth caching
    private volatile long _videoPosMs = 0L;
    private volatile long _videoPosSampleUptimeMs = 0L;
    private volatile long _videoDurationMs = 0L;
    private volatile long _videoBufferedEndMs = 0L;
    private volatile boolean _videoPaused = true;
    private volatile boolean _videoIsLive = false;
    private volatile float _videoPlaybackRate = 1.0f;
    private volatile int _videoWidth = 0;
    private volatile int _videoHeight = 0;
    private volatile String _videoDirectSrc = "";
    private volatile String _jsExtractedStreamUrl = "";
    private volatile String _sniffedStreamUrl = "";
    private volatile String _sniffedStreamReferer = "";
    private volatile int _sniffedStreamPriority = 0;
    private volatile long _sniffedStreamTimestampMs = 0L;
    private volatile String _lastNavUrl = "";
    private volatile String _activeUserAgent = DESKTOP_USER_AGENT;

    // Triple-buffered direct ByteBuffers + background JPEG decoder for MSE Twin Lookahead frames
    private HandlerThread _twinDecodeThread;
    private Handler _twinDecodeHandler;
    private final Object _twinFrameLock = new Object();
    private final ByteBuffer[] _twinBuffers = new ByteBuffer[3];
    private final long[] _twinTimestampsMs = new long[3];
    private int _twinWriteIndex = 0;
    private int _twinReadyIndex = -1;
    private int _twinReadIndex = -1;
    private boolean _twinHasNewFrame = false;
    private long _twinLockedTimestampMs = -1L;
    private int[] _twinPixelScratch;
    private byte[] _twinRgbaScratch;
    private final AtomicBoolean _twinDecodeInFlight = new AtomicBoolean(false);
    private volatile boolean _twinLookaheadActive = false;
    private volatile boolean _twinLookaheadFailed = false;
    private volatile String _twinLastError = "";
    private volatile long _twinAvailAheadMs = 0L;
    private volatile long _twinFrameCount = 0L;
    private volatile int _twinResetVersion = 0;

    private volatile boolean _streamSniffingEnabled = false;
    private Bitmap _defaultVideoPoster;

    // Lightweight YouTube mid-playback health watchdog (recovers cleanly if YouTube throws "Something went wrong")
    private int _ytErrorConsecutiveHits = 0;
    private int _ytRecoveryCountForUrl = 0;
    private long _ytLastRecoveryUptimeMs = 0L;
    private double _ytLastHealthyPosSec = 0.0;
    private String _ytTrackedUrl = "";

    private final Runnable _videoTelemetryTicker = new Runnable() {
        @Override
        public void run() {
            if (_released || !_isFullscreenVideo || _isPaused) return;
            pollActiveVideoTelemetry();
            // 2 Hz lightweight telemetry poll (avoids 15 Hz evaluateJavascript IPC jitter during YouTube playback)
            _uiHandler.postDelayed(this, 500);
        }
    };

    private final Runnable _youtubeWatchdogTicker = new Runnable() {
        @Override
        public void run() {
            if (_released || _isPaused) return;
            pollYouTubePlaybackHealth();
            _uiHandler.postDelayed(this, 2000);
        }
    };

    public QuestInAppBrowser(Activity activity, int width, int height, String initialUrl) {
        _activity = activity;
        _application = (activity != null) ? activity.getApplication() : null;
        _uiHandler = new Handler(Looper.getMainLooper());
        _width = Math.max(320, (width / 2) * 2);
        _height = Math.max(180, (height / 2) * 2);
        // 220 DPI (1.375x HiDPI) at 1080p, or crisp 160 DPI (1:1 native pixels) at 720p for sharp VR legibility.
        _dpi = (_width >= 1600) ? 220 : 160;
        if (initialUrl != null && !initialUrl.trim().isEmpty()) {
            _pendingInitialUrl = normalizeUrl(initialUrl);
        }
        if (isYouTubeUrl(_pendingInitialUrl)) {
            _desktopMode = false;
        }

        // Pre-allocate triple direct ByteBuffers once
        int byteSize = _width * _height * 4;
        synchronized (_frameLock) {
            for (int i = 0; i < 3; i++) {
                _buffers[i] = ByteBuffer.allocateDirect(byteSize).order(ByteOrder.nativeOrder());
            }
        }

        int twinByteSize = TWIN_WIDTH * TWIN_HEIGHT * 4;
        synchronized (_twinFrameLock) {
            for (int i = 0; i < 3; i++) {
                _twinBuffers[i] = ByteBuffer.allocateDirect(twinByteSize).order(ByteOrder.nativeOrder());
            }
        }
        _twinPixelScratch = new int[TWIN_WIDTH * TWIN_HEIGHT];
        _twinRgbaScratch = new byte[twinByteSize];

        _twinDecodeThread = new HandlerThread("QuestPrebakeDecode");
        _twinDecodeThread.start();
        _twinDecodeHandler = new Handler(_twinDecodeThread.getLooper());

        _eglThread = new HandlerThread("QuestBrowserEGL", Process.THREAD_PRIORITY_DISPLAY);
        _eglThread.start();
        _eglHandler = new Handler(_eglThread.getLooper());
        registerActivityLifecycleGuard();
        _eglHandler.post(this::initEglAndSurface);
    }

    private void registerActivityLifecycleGuard() {
        if (_application == null || _activity == null) return;
        _lifecycleCallbacks = new Application.ActivityLifecycleCallbacks() {
            @Override
            public void onActivityCreated(Activity activity, Bundle savedInstanceState) {}

            @Override
            public void onActivityStarted(Activity activity) {}

            @Override
            public void onActivityResumed(Activity activity) {
                if (activity == _activity) {
                    _hostActivityPaused = false;
                }
            }

            @Override
            public void onActivityPaused(Activity activity) {
                if (activity == _activity && !_released) {
                    _hostActivityPaused = true;
                    if (activity.isFinishing()) {
                        release();
                    } else {
                        setPaused(true);
                    }
                }
            }

            @Override
            public void onActivityStopped(Activity activity) {
                if (activity == _activity && !_released) {
                    _hostActivityPaused = true;
                    if (activity.isFinishing()) {
                        release();
                    } else {
                        setPaused(true);
                    }
                }
            }

            @Override
            public void onActivitySaveInstanceState(Activity activity, Bundle outState) {}

            @Override
            public void onActivityDestroyed(Activity activity) {
                if (activity == _activity) {
                    _hostActivityPaused = true;
                    release();
                }
            }
        };
        try {
            _application.registerActivityLifecycleCallbacks(_lifecycleCallbacks);
        } catch (Throwable t) {
            Log.w(TAG, "Failed to register ActivityLifecycleCallbacks", t);
            _lifecycleCallbacks = null;
        }
    }

    private void initEglAndSurface() {
        if (_released) return;
        try {
            _eglDisplay = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY);
            int[] version = new int[2];
            if (!EGL14.eglInitialize(_eglDisplay, version, 0, version, 1)) {
                reportError("Browser EGL initialize failed");
                _uiHandler.post(this::initSoftwareFallback);
                return;
            }

            int[] configAttribs = {
                    EGL14.EGL_RENDERABLE_TYPE, EGL14.EGL_OPENGL_ES2_BIT,
                    EGL14.EGL_SURFACE_TYPE, EGL14.EGL_PBUFFER_BIT,
                    EGL14.EGL_RED_SIZE, 8,
                    EGL14.EGL_GREEN_SIZE, 8,
                    EGL14.EGL_BLUE_SIZE, 8,
                    EGL14.EGL_ALPHA_SIZE, 8,
                    EGL14.EGL_NONE
            };
            EGLConfig[] configs = new EGLConfig[1];
            int[] numConfigs = new int[1];
            EGL14.eglChooseConfig(_eglDisplay, configAttribs, 0, configs, 0, 1, numConfigs, 0);
            if (numConfigs[0] <= 0) {
                reportError("Browser EGL chooseConfig failed");
                _uiHandler.post(this::initSoftwareFallback);
                return;
            }

            // Prefer GLES 3.0 for non-blocking double-buffered PBO readback (zero GPU stall / smooth 60 FPS video!)
            int[] ctx3Attribs = { EGL14.EGL_CONTEXT_CLIENT_VERSION, 3, EGL14.EGL_NONE };
            _eglContext = EGL14.eglCreateContext(_eglDisplay, configs[0], EGL14.EGL_NO_CONTEXT, ctx3Attribs, 0);
            if (_eglContext != null && _eglContext != EGL14.EGL_NO_CONTEXT) {
                _useGles3Pbo = true;
            } else {
                _useGles3Pbo = false;
                int[] ctx2Attribs = { EGL14.EGL_CONTEXT_CLIENT_VERSION, 2, EGL14.EGL_NONE };
                _eglContext = EGL14.eglCreateContext(_eglDisplay, configs[0], EGL14.EGL_NO_CONTEXT, ctx2Attribs, 0);
            }
            int[] pbufferAttribs = { EGL14.EGL_WIDTH, 1, EGL14.EGL_HEIGHT, 1, EGL14.EGL_NONE };
            _eglSurface = EGL14.eglCreatePbufferSurface(_eglDisplay, configs[0], pbufferAttribs, 0);

            if (!EGL14.eglMakeCurrent(_eglDisplay, _eglSurface, _eglSurface, _eglContext)) {
                reportError("Browser EGL makeCurrent failed");
                _uiHandler.post(this::initSoftwareFallback);
                return;
            }

            _glProgram = buildProgram(VERTEX_SHADER, FRAGMENT_SHADER);
            _aPosLoc = GLES20.glGetAttribLocation(_glProgram, "aPos");
            _aTexLoc = GLES20.glGetAttribLocation(_glProgram, "aTex");
            _uStMatrixLoc = GLES20.glGetUniformLocation(_glProgram, "uStMatrix");
            _uTexLoc = GLES20.glGetUniformLocation(_glProgram, "uTex");

            float[] quad = {
                    -1f, -1f, 0f, 0f,
                     1f, -1f, 1f, 0f,
                    -1f,  1f, 0f, 1f,
                     1f,  1f, 1f, 1f
            };
            _quadBuffer = ByteBuffer.allocateDirect(quad.length * 4)
                    .order(ByteOrder.nativeOrder())
                    .asFloatBuffer();
            _quadBuffer.put(quad).position(0);

            // External OES texture backed by SurfaceTexture for VirtualDisplay
            int[] tex = new int[1];
            GLES20.glGenTextures(1, tex, 0);
            _oesTexId = tex[0];
            GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, _oesTexId);
            GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR);
            GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR);
            GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE);
            GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE);

            // Offscreen RGBA FBO for glReadPixels into direct ByteBuffer
            int[] fboTex = new int[1];
            GLES20.glGenTextures(1, fboTex, 0);
            _fboTexId = fboTex[0];
            GLES20.glBindTexture(GLES20.GL_TEXTURE_2D, _fboTexId);
            GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR);
            GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR);
            GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE);
            GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE);
            GLES20.glTexImage2D(GLES20.GL_TEXTURE_2D, 0, GLES20.GL_RGBA, _width, _height, 0,
                    GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, null);

            int[] fbo = new int[1];
            GLES20.glGenFramebuffers(1, fbo, 0);
            _fboId = fbo[0];
            GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, _fboId);
            GLES20.glFramebufferTexture2D(GLES20.GL_FRAMEBUFFER, GLES20.GL_COLOR_ATTACHMENT0,
                    GLES20.GL_TEXTURE_2D, _fboTexId, 0);
            GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);

            if (_useGles3Pbo) {
                int byteSize = _width * _height * 4;
                GLES30.glGenBuffers(2, _pboIds, 0);
                for (int i = 0; i < 2; i++) {
                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _pboIds[i]);
                    GLES30.glBufferData(GLES30.GL_PIXEL_PACK_BUFFER, byteSize, null, GLES30.GL_STREAM_READ);
                }
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                _pboWriteIdx = 0;
                _pboPrimed = false;
                _pboHasUnflushedFrame = false;
                _pboPendingVideoPosMs = -1L;
                _pboPendingDepthFrameId = -1L;
            }

            _surfaceTexture = new SurfaceTexture(_oesTexId);
            _surfaceTexture.setDefaultBufferSize(_width, _height);
            _surfaceTexture.setOnFrameAvailableListener(st -> {
                if (_released || _eglHandler == null) return;
                if (_framePending.compareAndSet(false, true)) {
                    long now = SystemClock.uptimeMillis();
                    long minInterval = _isFullscreenVideo ? MIN_CAPTURE_INTERVAL_FULLSCREEN_MS : MIN_CAPTURE_INTERVAL_BROWSE_MS;
                    long delay = Math.max(0L, minInterval - (now - _lastCaptureMs));
                    if (delay == 0L) {
                        _eglHandler.post(this::renderLatestFrame);
                    } else {
                        _eglHandler.postDelayed(this::renderLatestFrame, delay);
                    }
                }
            }, _eglHandler);

            _surface = new Surface(_surfaceTexture);
            Log.i(TAG, "Initialized Browser EGL SurfaceTexture " + _width + "x" + _height);

            // Now create VirtualDisplay + Presentation + WebView on Android UI thread
            _uiHandler.post(this::initVirtualDisplayWebView);
        } catch (Throwable t) {
            Log.e(TAG, "Browser EGL init failed, trying software fallback", t);
            reportError("EGL init error: " + t.getMessage());
            _uiHandler.post(this::initSoftwareFallback);
        }
    }

    private void initVirtualDisplayWebView() {
        if (_released) return;
        try {
            DisplayManager dm = (DisplayManager) _activity.getSystemService(Context.DISPLAY_SERVICE);
            if (dm == null || _surface == null) {
                initSoftwareFallback();
                return;
            }

            int flags = DisplayManager.VIRTUAL_DISPLAY_FLAG_OWN_CONTENT_ONLY
                    | DisplayManager.VIRTUAL_DISPLAY_FLAG_PRESENTATION;

            _virtualDisplay = dm.createVirtualDisplay(
                    "QuestInAppBrowserDisplay",
                    _width,
                    _height,
                    _dpi,
                    _surface,
                    flags);

            if (_virtualDisplay == null || _virtualDisplay.getDisplay() == null) {
                Log.w(TAG, "createVirtualDisplay returned null; falling back to software capture.");
                initSoftwareFallback();
                return;
            }

            _presentation = new BrowserPresentation(_activity, _virtualDisplay.getDisplay());
            _presentation.show();
            _isReady = true;
            Log.i(TAG, "Hardware VirtualDisplay + Presentation WebView active (" + _width + "x" + _height + ")");
        } catch (Throwable t) {
            Log.e(TAG, "VirtualDisplay Presentation failed; falling back to software capture", t);
            reportError("VD fallback: " + t.getMessage());
            initSoftwareFallback();
        }
    }

    private void initSoftwareFallback() {
        if (_released || _usingSoftwareFallback) return;
        try {
            _usingSoftwareFallback = true;
            _fallbackBitmap = Bitmap.createBitmap(_width, _height, Bitmap.Config.ARGB_8888);
            _fallbackCanvas = new Canvas(_fallbackBitmap);

            _rootContainer = createBrowserHierarchy(createDarkContext(_activity));
            int wSpec = View.MeasureSpec.makeMeasureSpec(_width, View.MeasureSpec.EXACTLY);
            int hSpec = View.MeasureSpec.makeMeasureSpec(_height, View.MeasureSpec.EXACTLY);
            _rootContainer.measure(wSpec, hSpec);
            _rootContainer.layout(0, 0, _width, _height);

            // Attach offscreen in activity decor so WebView timers & JS run reliably
            ViewGroup decor = (ViewGroup) _activity.getWindow().getDecorView();
            FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(_width, _height);
            _rootContainer.setTranslationX(-_width * 2f);
            _rootContainer.setAlpha(0.01f);
            decor.addView(_rootContainer, lp);

            _isReady = true;
            _uiHandler.post(_softwareCaptureTicker);
            Log.i(TAG, "Software fallback WebView active (" + _width + "x" + _height + ")");
        } catch (Throwable t) {
            Log.e(TAG, "Software fallback WebView failed", t);
            reportError("WebView init error: " + t.getMessage());
        }
    }

    private final class BrowserPresentation extends Presentation {
        BrowserPresentation(Context outerContext, Display display) {
            super(outerContext, display);
        }

        @Override
        protected void onCreate(Bundle savedInstanceState) {
            super.onCreate(savedInstanceState);
            Window w = getWindow();
            if (w != null) {
                w.addFlags(WindowManager.LayoutParams.FLAG_HARDWARE_ACCELERATED);
                w.addFlags(WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE);
                w.addFlags(WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL);
                w.setLayout(_width, _height);
                w.setBackgroundDrawableResource(android.R.color.black);
            }

            _rootContainer = createBrowserHierarchy(createDarkContext(getContext()));
            setContentView(_rootContainer, new ViewGroup.LayoutParams(_width, _height));
        }
    }

    /**
     * Wraps the WebView context with UI_MODE_NIGHT_YES so Chromium reports
     * prefers-color-scheme: dark natively (YouTube/Google/Wikipedia render in dark mode,
     * eliminating bright white VR lens glare and eye fatigue).
     */
    private static Context createDarkContext(Context base) {
        if (base == null) return null;
        try {
            Configuration cfg = new Configuration(base.getResources().getConfiguration());
            cfg.uiMode = (cfg.uiMode & ~Configuration.UI_MODE_NIGHT_MASK) | Configuration.UI_MODE_NIGHT_YES;
            return base.createConfigurationContext(cfg);
        } catch (Throwable ignored) {
            return base;
        }
    }

    /**
     * WebView subclass that keeps Chromium's window visibility active while the offscreen
     * VirtualDisplay browser is unpaused, preventing background-tab JS timer throttling
     * and YouTube SABR/MSE stalls during long playback and fullscreen custom views.
     */
    private final class ForegroundWebView extends WebView {
        ForegroundWebView(Context context) {
            super(context);
        }

        @Override
        protected void onWindowVisibilityChanged(int visibility) {
            if (!_released && !_isPaused && visibility != View.VISIBLE) {
                super.onWindowVisibilityChanged(View.VISIBLE);
                return;
            }
            super.onWindowVisibilityChanged(visibility);
        }
    }

    private String extractRealChromeVersion(String defaultUa) {
        if (defaultUa != null && !defaultUa.isEmpty()) {
            Matcher m = CHROME_VERSION_PATTERN.matcher(defaultUa);
            if (m.find()) {
                String ver = m.group(1);
                if (ver != null && !ver.isEmpty()) {
                    return ver;
                }
            }
        }
        return FALLBACK_CHROME_VERSION;
    }

    private String buildCleanUserAgent(boolean desktop) {
        String chromeVer = extractRealChromeVersion(_defaultUserAgent);
        if (desktop) {
            return "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/" + chromeVer + " Safari/537.36";
        }
        // Strip "; wv" from Android WebView UA so YouTube treats it as standard Chrome instead of restricted WebView
        if (_defaultUserAgent != null && !_defaultUserAgent.isEmpty()) {
            return _defaultUserAgent
                    .replace("; wv)", ")")
                    .replace(" wv)", ")");
        }
        return "Mozilla/5.0 (Linux; Android " + Build.VERSION.RELEASE + "; " + Build.MODEL
                + ") AppleWebKit/537.36 (KHTML, like Gecko) Chrome/" + chromeVer + " Mobile Safari/537.36";
    }

    private void stripRequestedWithHeader(WebSettings settings) {
        if (settings == null) return;
        // Strip Android WebView's "X-Requested-With: com.quest2dto3d.player" header so YouTube SABR/BotGuard
        // does not reject playback as an unauthorized embedded WebView ("Something went wrong").
        try {
            Class<?> featCls = Class.forName("androidx.webkit.WebViewFeature");
            Method isSupported = featCls.getMethod("isFeatureSupported", String.class);
            Boolean supported = (Boolean) isSupported.invoke(null, "REQUESTED_WITH_HEADER_ALLOW_LIST");
            if (Boolean.TRUE.equals(supported)) {
                Class<?> compatCls = Class.forName("androidx.webkit.WebSettingsCompat");
                compatCls.getMethod("setRequestedWithHeaderOriginAllowList", WebSettings.class, Set.class)
                        .invoke(null, settings, Collections.emptySet());
                Log.i(TAG, "Stripped WebView X-Requested-With header via WebSettingsCompat.");
            }
        } catch (Throwable t) {
            Log.w(TAG, "stripRequestedWithHeader skipped: " + t.getMessage());
        }
    }

    private void applyUserAgentAndClientHints(WebSettings settings, boolean desktop) {
        if (settings == null) return;
        _activeUserAgent = buildCleanUserAgent(desktop);
        settings.setUserAgentString(_activeUserAgent);
        stripRequestedWithHeader(settings);

        // Synchronize Chromium Client Hints (Sec-CH-UA / navigator.userAgentData) with User-Agent
        // so YouTube SABR/BotGuard never detects a Desktop-UA vs Android-Client-Hints mismatch!
        try {
            Class<?> featCls = Class.forName("androidx.webkit.WebViewFeature");
            Method isSupported = featCls.getMethod("isFeatureSupported", String.class);
            Boolean supported = (Boolean) isSupported.invoke(null, "USER_AGENT_METADATA");
            if (!Boolean.TRUE.equals(supported)) {
                return;
            }

            String fullVer = extractRealChromeVersion(_defaultUserAgent);
            String majorVer = fullVer.contains(".") ? fullVer.substring(0, fullVer.indexOf('.')) : fullVer;

            Class<?> metaCls = Class.forName("androidx.webkit.UserAgentMetadata");
            Class<?> metaBuilderCls = Class.forName("androidx.webkit.UserAgentMetadata$Builder");
            Class<?> brandBuilderCls = Class.forName("androidx.webkit.UserAgentMetadata$BrandVersion$Builder");

            Object b1 = brandBuilderCls.getConstructor().newInstance();
            brandBuilderCls.getMethod("setBrand", String.class).invoke(b1, "Chromium");
            brandBuilderCls.getMethod("setMajorVersion", String.class).invoke(b1, majorVer);
            brandBuilderCls.getMethod("setFullVersion", String.class).invoke(b1, fullVer);
            Object bv1 = brandBuilderCls.getMethod("build").invoke(b1);

            Object b2 = brandBuilderCls.getConstructor().newInstance();
            brandBuilderCls.getMethod("setBrand", String.class).invoke(b2, "Google Chrome");
            brandBuilderCls.getMethod("setMajorVersion", String.class).invoke(b2, majorVer);
            brandBuilderCls.getMethod("setFullVersion", String.class).invoke(b2, fullVer);
            Object bv2 = brandBuilderCls.getMethod("build").invoke(b2);

            Object b3 = brandBuilderCls.getConstructor().newInstance();
            brandBuilderCls.getMethod("setBrand", String.class).invoke(b3, "Not/A)Brand");
            brandBuilderCls.getMethod("setMajorVersion", String.class).invoke(b3, "24");
            brandBuilderCls.getMethod("setFullVersion", String.class).invoke(b3, "24.0.0.0");
            Object bv3 = brandBuilderCls.getMethod("build").invoke(b3);

            List<Object> brands = new ArrayList<>(3);
            brands.add(bv1);
            brands.add(bv2);
            brands.add(bv3);

            Object mb = metaBuilderCls.getConstructor().newInstance();
            metaBuilderCls.getMethod("setBrandVersionList", List.class).invoke(mb, brands);
            metaBuilderCls.getMethod("setFullVersion", String.class).invoke(mb, fullVer);
            metaBuilderCls.getMethod("setPlatform", String.class).invoke(mb, desktop ? "Windows" : "Android");
            metaBuilderCls.getMethod("setPlatformVersion", String.class).invoke(mb, desktop ? "15.0.0" : Build.VERSION.RELEASE);
            metaBuilderCls.getMethod("setArchitecture", String.class).invoke(mb, desktop ? "x86" : "arm");
            metaBuilderCls.getMethod("setModel", String.class).invoke(mb, desktop ? "" : Build.MODEL);
            metaBuilderCls.getMethod("setMobile", boolean.class).invoke(mb, !desktop);
            try {
                metaBuilderCls.getMethod("setBitness", int.class).invoke(mb, 64);
            } catch (NoSuchMethodException ignored) {
                try {
                    metaBuilderCls.getMethod("setBitness", String.class).invoke(mb, "64");
                } catch (Throwable ignored2) {}
            }
            Object metadata = metaBuilderCls.getMethod("build").invoke(mb);

            Class<?> compatCls = Class.forName("androidx.webkit.WebSettingsCompat");
            compatCls.getMethod("setUserAgentMetadata", WebSettings.class, metaCls).invoke(null, settings, metadata);
            Log.i(TAG, "Synchronized WebView UA + Client Hints (desktop=" + desktop + ", Chrome/" + fullVer + ")");
        } catch (Throwable t) {
            Log.w(TAG, "Client Hints UserAgentMetadata sync skipped: " + t.getMessage());
        }
    }

    private FrameLayout createBrowserHierarchy(Context ctx) {
        FrameLayout root = new FrameLayout(ctx);
        root.setBackgroundColor(Color.rgb(15, 18, 26));
        root.setLayoutParams(new FrameLayout.LayoutParams(_width, _height));

        _webView = new ForegroundWebView(ctx);
        _webView.setBackgroundColor(Color.rgb(15, 18, 26));
        _webView.setLayoutParams(new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT));
        if (!_usingSoftwareFallback) {
            _webView.setLayerType(View.LAYER_TYPE_HARDWARE, null);
        }
        // CRITICAL for Quest VirtualDisplay + Fullscreen YouTube: keep Chromium renderer at full foreground
        // priority even when overlaid by _fullscreenContainer so Android never throttles/kills MSE or SABR!
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            try {
                _webView.setRendererPriorityPolicy(WebView.RENDERER_PRIORITY_IMPORTANT, false);
            } catch (Throwable ignored) {}
        }

        WebSettings settings = _webView.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setDatabaseEnabled(true);
        settings.setCacheMode(WebSettings.LOAD_DEFAULT);
        settings.setLoadsImagesAutomatically(true);
        settings.setMediaPlaybackRequiresUserGesture(false);
        settings.setLoadWithOverviewMode(true);
        settings.setUseWideViewPort(true);
        settings.setTextZoom(110);
        settings.setBuiltInZoomControls(false);
        settings.setDisplayZoomControls(false);
        settings.setSupportZoom(false);
        settings.setSupportMultipleWindows(false);
        settings.setJavaScriptCanOpenWindowsAutomatically(false);
        settings.setAllowFileAccess(true);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
            settings.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        }
        // Enable Chromium algorithmic darkening on Android 13+ (respects native dark themes without inverting videos)
        if (Build.VERSION.SDK_INT >= 33) {
            try {
                Method setAlgDark = WebSettings.class.getMethod("setAlgorithmicDarkeningAllowed", boolean.class);
                setAlgDark.invoke(settings, true);
            } catch (Throwable ignored) {}
        }

        _defaultUserAgent = settings.getUserAgentString();
        applyUserAgentAndClientHints(settings, _desktopMode);

        CookieManager cookies = CookieManager.getInstance();
        cookies.setAcceptCookie(true);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
            cookies.setAcceptThirdPartyCookies(_webView, true);
        }

        // Do NOT monkey-patch YouTube/browser MediaSource/SourceBuffer.appendBuffer or expose unnecessary
        // JavascriptInterface objects on window (real-time LiteRT GPU depth needs zero MSE hooking, and
        // injected JS bridges / appendBuffer hooks trigger YouTube BotGuard "Something went wrong").

        _fullscreenContainer = new FrameLayout(ctx);
        _fullscreenContainer.setBackgroundColor(Color.BLACK);
        _fullscreenContainer.setClickable(true);
        _fullscreenContainer.setFocusable(true);
        _fullscreenContainer.setVisibility(View.GONE);
        if (!_usingSoftwareFallback) {
            _fullscreenContainer.setLayerType(View.LAYER_TYPE_HARDWARE, null);
        }
        _fullscreenContainer.setLayoutParams(new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT));

        _webView.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                Uri uri = request != null ? request.getUrl() : null;
                if (uri == null) return false;
                String scheme = uri.getScheme();
                if (scheme == null) return false;
                if ("http".equalsIgnoreCase(scheme) || "https".equalsIgnoreCase(scheme)
                        || "about".equalsIgnoreCase(scheme) || "data".equalsIgnoreCase(scheme)) {
                    String rawUrl = uri.toString();
                    String targetUrl = "http".equalsIgnoreCase(scheme)
                            ? uri.buildUpon().scheme("https").build().toString()
                            : rawUrl;
                    if (isYouTubeUrl(targetUrl)) {
                        String mobileUrl = enforceMobileYouTubeUrl(targetUrl);
                        boolean needMobileUa = _desktopMode;
                        if (needMobileUa) {
                            _desktopMode = false;
                            applyUserAgentAndClientHints(view.getSettings(), false);
                        }
                        if (!mobileUrl.equals(rawUrl) || needMobileUa) {
                            _currentUrl = mobileUrl;
                            view.loadUrl(mobileUrl);
                            return true;
                        }
                    } else if (!targetUrl.equals(rawUrl)) {
                        _currentUrl = targetUrl;
                        view.loadUrl(targetUrl);
                        return true;
                    }
                    return false; // Handle inside our in-app WebView!
                }
                // Block external intent:// / market:// / vnd.youtube:// launches so Quest stays in VR!
                Log.i(TAG, "Blocked external scheme launch: " + uri);
                return true;
            }

            @Override
            public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
                if (!_streamSniffingEnabled) {
                    return null;
                }
                try {
                    if (request != null && "GET".equalsIgnoreCase(request.getMethod())) {
                        Uri uri = request.getUrl();
                        if (uri != null) {
                            inspectCandidateStreamUrl(uri.toString(), request.getRequestHeaders());
                        }
                    }
                } catch (Throwable ignored) {}
                return null; // Never alter WebView network loading
            }

            @Override
            public void onPageStarted(WebView view, String url, Bitmap favicon) {
                _isLoading = true;
                if (url != null) {
                    _currentUrl = url;
                    _lastNavUrl = url;
                }
                // Reset sniffed stream URL when navigating to a new page & free any previous twin codec
                stopTwinLookahead();
                clearSniffedStreams();
                resetVideoTelemetry();
                syncNavState(view);
            }

            @Override
            public void onPageFinished(WebView view, String url) {
                _isLoading = false;
                _loadProgress = 100;
                if (url != null) _currentUrl = url;
                String title = view.getTitle();
                if (title != null && !title.isEmpty()) _pageTitle = title;
                syncNavState(view);
                try { CookieManager.getInstance().flush(); } catch (Throwable ignored) {}
            }

            @Override
            public void doUpdateVisitedHistory(WebView view, String url, boolean isReload) {
                if (url != null) {
                    boolean urlChanged = !url.equals(_lastNavUrl);
                    _currentUrl = url;
                    if (urlChanged) {
                        _lastNavUrl = url;
                        // Release old twin MediaCodec before new SPA video allocates its decoder!
                        if (!_isFullscreenVideo) {
                            stopTwinLookahead();
                        }
                        clearSniffedStreams();
                        resetVideoTelemetry();
                    }
                }
                syncNavState(view);
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                if (request != null && request.isForMainFrame() && error != null) {
                    Log.w(TAG, "MainFrame error (" + error.getErrorCode() + "): " + error.getDescription());
                }
            }

            @Override
            public boolean onRenderProcessGone(WebView view, RenderProcessGoneDetail detail) {
                boolean crashed = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && detail != null && detail.didCrash();
                Log.e(TAG, "WebView renderer process gone (didCrash=" + crashed + "); recovering browser cleanly!");
                _uiHandler.post(() -> recoverWebViewAfterRendererCrash());
                return true; // Prevent Android from terminating the VR host app
            }
        });

        _webView.setWebChromeClient(new WebChromeClient() {
            @Override
            public Bitmap getDefaultVideoPoster() {
                if (_defaultVideoPoster == null || _defaultVideoPoster.isRecycled()) {
                    _defaultVideoPoster = Bitmap.createBitmap(2, 2, Bitmap.Config.ARGB_8888);
                    _defaultVideoPoster.eraseColor(Color.BLACK);
                }
                return _defaultVideoPoster;
            }

            @Override
            public boolean onConsoleMessage(ConsoleMessage consoleMessage) {
                if (consoleMessage != null && consoleMessage.messageLevel() == ConsoleMessage.MessageLevel.ERROR) {
                    Log.w(TAG, "JS Error: " + consoleMessage.message() + " (" + consoleMessage.sourceId() + ":" + consoleMessage.lineNumber() + ")");
                }
                return false;
            }

            @Override
            public void onProgressChanged(WebView view, int newProgress) {
                _loadProgress = newProgress;
                _isLoading = newProgress < 100;
                syncNavState(view);
            }

            @Override
            public void onReceivedTitle(WebView view, String title) {
                if (title != null && !title.isEmpty()) {
                    _pageTitle = title;
                }
            }

            @Override
            public void onShowCustomView(View view, CustomViewCallback callback) {
                if (_customFullscreenView != null) {
                    hideCustomFullscreenViewInternal();
                }
                _customFullscreenView = view;
                _customViewCallback = callback;
                _fullscreenContainer.removeAllViews();
                _fullscreenContainer.addView(view, new FrameLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.MATCH_PARENT));
                _fullscreenContainer.setVisibility(View.VISIBLE);
                _fullscreenContainer.bringToFront();
                // CRITICAL FIX: Keep _webView VISIBLE underneath the opaque black _fullscreenContainer!
                // Setting _webView to View.INVISIBLE triggers Chromium background-tab JS timer throttling,
                // which starves YouTube's SABR/MSE buffer & heartbeat and causes "Something went wrong" mid-video!
                _webView.setVisibility(View.VISIBLE);
                _isFullscreenVideo = true;
                resetVideoTelemetry();
                _uiHandler.removeCallbacks(_videoTelemetryTicker);
                _uiHandler.post(_videoTelemetryTicker);
                Log.i(TAG, "Entered HTML5 fullscreen custom view (WebView kept VISIBLE for unthrottled MSE/SABR)");
            }

            @Override
            public void onHideCustomView() {
                hideCustomFullscreenViewInternal();
            }

            @Override
            public void onPermissionRequest(PermissionRequest request) {
                // Allow protected media ID (EME/DRM playback in browser) while denying camera/mic automatically
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP && request != null) {
                    String[] requested = request.getResources();
                    for (String res : requested) {
                        if (PermissionRequest.RESOURCE_PROTECTED_MEDIA_ID.equals(res)) {
                            request.grant(new String[]{ PermissionRequest.RESOURCE_PROTECTED_MEDIA_ID });
                            return;
                        }
                    }
                    request.deny();
                }
            }
        });

        root.addView(_webView);
        root.addView(_fullscreenContainer);

        if (_pendingInitialUrl != null && !_pendingInitialUrl.isEmpty()) {
            _currentUrl = _pendingInitialUrl;
            _webView.loadUrl(_pendingInitialUrl);
        }

        if (_isPaused) {
            _webView.onPause();
        } else {
            _uiHandler.removeCallbacks(_youtubeWatchdogTicker);
            _uiHandler.postDelayed(_youtubeWatchdogTicker, 2500);
        }

        return root;
    }

    private void recoverWebViewAfterRendererCrash() {
        if (_released || _rootContainer == null) return;
        String restoreUrl = (_currentUrl != null && !_currentUrl.isEmpty()) ? _currentUrl : _pendingInitialUrl;
        if (restoreUrl != null && restoreUrl.contains("youtube.com/watch") && _ytLastHealthyPosSec > 3.0) {
            restoreUrl = appendOrReplaceYouTubeTimestamp(restoreUrl, (long) Math.floor(_ytLastHealthyPosSec));
        }
        try {
            hideCustomFullscreenViewInternal();
            if (_webView != null) {
                ViewGroup parent = (ViewGroup) _webView.getParent();
                if (parent != null) parent.removeView(_webView);
                _webView.destroy();
                _webView = null;
            }
            Context ctx = _rootContainer.getContext();
            if (restoreUrl != null && !restoreUrl.isEmpty()) {
                _pendingInitialUrl = restoreUrl;
            }
            _rootContainer.removeAllViews();
            FrameLayout rebuilt = createBrowserHierarchy(ctx);
            while (rebuilt.getChildCount() > 0) {
                View child = rebuilt.getChildAt(0);
                rebuilt.removeViewAt(0);
                _rootContainer.addView(child);
            }
        } catch (Throwable t) {
            Log.e(TAG, "Failed to recover WebView after renderer crash", t);
        }
    }

    private void pollYouTubePlaybackHealth() {
        if (_released || _isPaused || _webView == null) return;
        String url = _currentUrl != null ? _currentUrl : "";
        if (!url.contains("youtube.com/watch") && !url.contains("youtube.com/shorts") && !url.contains("youtu.be/")) {
            _ytErrorConsecutiveHits = 0;
            return;
        }

        String baseTrackUrl = stripQueryParams(url, "t");
        if (!baseTrackUrl.equals(_ytTrackedUrl)) {
            _ytTrackedUrl = baseTrackUrl;
            _ytErrorConsecutiveHits = 0;
            _ytRecoveryCountForUrl = 0;
            _ytLastHealthyPosSec = 0.0;
        }

        String js = "(function(){" +
                "var errEl=document.querySelector('.ytp-error,.ytp-error-content-wrap,.ytp-error-content-wrap-subreason');" +
                "var errVisible=false,errText='';" +
                "if(errEl){var cs=window.getComputedStyle(errEl);if(cs&&cs.display!=='none'&&cs.visibility!=='hidden'&&errEl.offsetWidth>10&&errEl.offsetHeight>10){errVisible=true;errText=(errEl.innerText||'').trim().slice(0,120);}}" +
                "var vids=Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(x){return x.id!=='__q2d3d_twin_video';});" +
                "var v=vids.length>0?vids[0]:null;" +
                "var vErr=(v&&v.error)?(v.error.code||1):0;" +
                "var t=(v&&isFinite(v.currentTime))?v.currentTime:0;" +
                "var p=v?!!v.paused:true;" +
                "var rs=v?(v.readyState||0):0;" +
                "return JSON.stringify({ev:errVisible,et:errText,ve:vErr,t:t,p:p,rs:rs});" +
                "})();";

        _webView.evaluateJavascript(js, value -> {
            if (_released || _isPaused || value == null || value.length() < 4 || "null".equals(value)) return;
            try {
                String rawJson = new JSONObject("{\"v\":" + value + "}").optString("v", "");
                if (rawJson.isEmpty()) return;
                JSONObject obj = new JSONObject(rawJson);
                boolean errVisible = obj.optBoolean("ev", false);
                String errText = obj.optString("et", "");
                int vErr = obj.optInt("ve", 0);
                double tSec = obj.optDouble("t", 0.0);
                boolean paused = obj.optBoolean("p", true);
                int readyState = obj.optInt("rs", 0);

                if (!errVisible && vErr == 0) {
                    _ytErrorConsecutiveHits = 0;
                    if (tSec > 0.5 && (!paused || readyState >= 2)) {
                        _ytLastHealthyPosSec = tSec;
                    }
                    return;
                }

                _ytErrorConsecutiveHits++;
                Log.w(TAG, "YouTube playback error detected (hit=" + _ytErrorConsecutiveHits
                        + ", vErr=" + vErr + ", errText=" + errText + ", lastPos=" + String.format("%.1fs", _ytLastHealthyPosSec) + ")");

                long now = SystemClock.uptimeMillis();
                if (_ytErrorConsecutiveHits >= 2 && _ytRecoveryCountForUrl < 2 && (now - _ytLastRecoveryUptimeMs) >= 15000L) {
                    _ytErrorConsecutiveHits = 0;
                    _ytRecoveryCountForUrl++;
                    _ytLastRecoveryUptimeMs = now;
                    long resumeSec = (long) Math.max(0.0, Math.floor(_ytLastHealthyPosSec));
                    String targetUrl = appendOrReplaceYouTubeTimestamp(_currentUrl, resumeSec);
                    // On 2nd recovery attempt, if Desktop UA was rejected by YouTube SABR/BotGuard,
                    // switch cleanly to native non-wv Android Chrome UA so playback succeeds reliably!
                    if (_ytRecoveryCountForUrl >= 2 && _desktopMode && _webView != null) {
                        _desktopMode = false;
                        applyUserAgentAndClientHints(_webView.getSettings(), false);
                        if (targetUrl != null && targetUrl.contains("www.youtube.com")) {
                            targetUrl = targetUrl.replace("www.youtube.com", "m.youtube.com");
                        }
                        Log.i(TAG, "YouTube desktop rejected; falling back to clean Android Chrome UA at t=" + resumeSec + "s");
                    } else {
                        Log.i(TAG, "Auto-recovering YouTube playback at t=" + resumeSec + "s (attempt " + _ytRecoveryCountForUrl + "/2)");
                    }
                    if (_isFullscreenVideo) {
                        hideCustomFullscreenViewInternal();
                    }
                    if (_webView != null && targetUrl != null && !targetUrl.isEmpty()) {
                        _webView.loadUrl(targetUrl);
                    }
                }
            } catch (Throwable ignored) {}
        });
    }

    private static String appendOrReplaceYouTubeTimestamp(String url, long seconds) {
        if (url == null || url.isEmpty() || seconds <= 2L) return url;
        try {
            String stripped = stripQueryParams(url, "t");
            Uri uri = Uri.parse(stripped);
            return uri.buildUpon().appendQueryParameter("t", seconds + "s").build().toString();
        } catch (Throwable t) {
            return url;
        }
    }

    private void hideCustomFullscreenViewInternal() {
        if (_customFullscreenView != null) {
            if (_fullscreenContainer != null) {
                _fullscreenContainer.removeAllViews();
                _fullscreenContainer.setVisibility(View.GONE);
            }
            if (_webView != null) {
                _webView.setVisibility(View.VISIBLE);
            }
            _customFullscreenView = null;
        }
        if (_customViewCallback != null) {
            try {
                _customViewCallback.onCustomViewHidden();
            } catch (Throwable ignored) {}
            _customViewCallback = null;
        }
        _isFullscreenVideo = false;
        _uiHandler.removeCallbacks(_videoTelemetryTicker);
        stopTwinLookahead();
        resetVideoTelemetry();
        Log.i(TAG, "Exited HTML5 fullscreen custom view");
    }

    private void syncNavState(WebView view) {
        if (view == null) return;
        _canGoBack = view.canGoBack();
        _canGoForward = view.canGoForward();
    }

    private void ensureDepthFboAndBuffers(int width, int height) {
        if (width <= 0 || height <= 0) return;
        final boolean depthPboOk = !_useGles3Pbo || (_depthPboIds[0] != 0 && _depthPboIds[1] != 0);
        if (_depthFboWidth == width && _depthFboHeight == height && _depthFboId != 0 && _depthInputRgba != null && depthPboOk) return;

        if (_depthFboTexId != 0) {
            GLES20.glDeleteTextures(1, new int[]{ _depthFboTexId }, 0);
            _depthFboTexId = 0;
        }
        if (_depthFboId != 0) {
            GLES20.glDeleteFramebuffers(1, new int[]{ _depthFboId }, 0);
            _depthFboId = 0;
        }
        if (_useGles3Pbo && (_depthPboIds[0] != 0 || _depthPboIds[1] != 0)) {
            GLES30.glDeleteBuffers(2, _depthPboIds, 0);
            _depthPboIds[0] = 0;
            _depthPboIds[1] = 0;
        }

        int[] tex = new int[1];
        GLES20.glGenTextures(1, tex, 0);
        _depthFboTexId = tex[0];
        GLES20.glBindTexture(GLES20.GL_TEXTURE_2D, _depthFboTexId);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexImage2D(GLES20.GL_TEXTURE_2D, 0, GLES20.GL_RGBA, width, height, 0,
                GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, null);

        int[] fbo = new int[1];
        GLES20.glGenFramebuffers(1, fbo, 0);
        _depthFboId = fbo[0];
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, _depthFboId);
        GLES20.glFramebufferTexture2D(GLES20.GL_FRAMEBUFFER, GLES20.GL_COLOR_ATTACHMENT0,
                GLES20.GL_TEXTURE_2D, _depthFboTexId, 0);
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);

        _depthFboWidth = width;
        _depthFboHeight = height;
        int depthInputByteSize = width * height * 4;
        _depthInputRgba = ByteBuffer.allocateDirect(depthInputByteSize).order(ByteOrder.nativeOrder());

        if (_useGles3Pbo) {
            GLES30.glGenBuffers(2, _depthPboIds, 0);
            for (int i = 0; i < 2; i++) {
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _depthPboIds[i]);
                GLES30.glBufferData(GLES30.GL_PIXEL_PACK_BUFFER, depthInputByteSize, null, GLES30.GL_STREAM_READ);
            }
            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
            _depthPboWriteIdx = 0;
            _depthPboPrimed = false;
            _depthPboHasUnflushedFrame = false;
        }

        int depthByteSize = width * height * 4;
        synchronized (_frameLock) {
            for (int i = 0; i < 3; i++) {
                _depthBuffers[i] = ByteBuffer.allocateDirect(depthByteSize).order(ByteOrder.nativeOrder());
                _bufferHasDepth[i] = false;
            }
            _depthBufferWidth = width;
            _depthBufferHeight = height;
        }
        Log.i(TAG, "Allocated zero-lag browser paired depth FBO + async PBOs + triple RFloat buffers: " + width + "x" + height);
    }

    private void drawExternalOesQuad(int fboId, int vpW, int vpH) {
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, fboId);
        GLES20.glViewport(0, 0, vpW, vpH);
        GLES20.glUseProgram(_glProgram);

        GLES20.glActiveTexture(GLES20.GL_TEXTURE0);
        GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, _oesTexId);
        GLES20.glUniform1i(_uTexLoc, 0);
        GLES20.glUniformMatrix4fv(_uStMatrixLoc, 1, false, _stMatrix, 0);

        _quadBuffer.position(0);
        GLES20.glEnableVertexAttribArray(_aPosLoc);
        GLES20.glVertexAttribPointer(_aPosLoc, 2, GLES20.GL_FLOAT, false, 16, _quadBuffer);

        _quadBuffer.position(2);
        GLES20.glEnableVertexAttribArray(_aTexLoc);
        GLES20.glVertexAttribPointer(_aTexLoc, 2, GLES20.GL_FLOAT, false, 16, _quadBuffer);

        GLES20.glDrawArrays(GLES20.GL_TRIANGLE_STRIP, 0, 4);

        GLES20.glDisableVertexAttribArray(_aPosLoc);
        GLES20.glDisableVertexAttribArray(_aTexLoc);
    }

    private void renderLatestFrame() {
        _framePending.set(false);
        if (_released || _surfaceTexture == null || _fboId == 0) return;

        try {
            if (_eglHandler != null) {
                _eglHandler.removeCallbacks(_pboFlushRunnable);
            }

            _surfaceTexture.updateTexImage();
            if (_isPaused) return;

            _lastCaptureMs = SystemClock.uptimeMillis();
            _surfaceTexture.getTransformMatrix(_stMatrix);

            ByteBuffer targetBuf;
            int currentWriteIdx;
            synchronized (_frameLock) {
                currentWriteIdx = pickWriteIndexLocked();
                targetBuf = _buffers[currentWriteIdx];
            }
            if (targetBuf == null) return;

            // Prepare depth FBO + double-buffered depth PBOs BEFORE Step 1 so we can drain both PBOs together!
            long submittedDepthFrameId = -1L;
            ByteBuffer targetDepthBuf = null;
            int depthW = 0;
            int depthH = 0;
            QuestLiteRTDepthEngine depthEngine = _pairedDepthEnabled
                    ? QuestLiteRTDepthEngine.getInstance()
                    : null;
            final boolean depthActive = depthEngine != null && depthEngine.isInitialized();
            if (depthActive) {
                depthW = depthEngine.getWidth();
                depthH = depthEngine.getHeight();
                if (depthW > 0 && depthH > 0) {
                    ensureDepthFboAndBuffers(depthW, depthH);
                    synchronized (_frameLock) {
                        targetDepthBuf = _depthBuffers[currentWriteIdx];
                    }
                }
            }

            final boolean gles3PboReady = _useGles3Pbo && _pboIds[0] != 0 && _pboIds[1] != 0;
            final int writePbo = _pboWriteIdx;
            final int readPbo = 1 - _pboWriteIdx;
            final int frameByteSize = _width * _height * 4;

            final boolean gles3DepthPboReady = gles3PboReady && depthActive
                    && depthW > 0 && depthH > 0
                    && _depthFboId != 0 && _depthFboWidth == depthW && _depthFboHeight == depthH
                    && _depthPboIds[0] != 0 && _depthPboIds[1] != 0 && _depthInputRgba != null;
            final int depthWritePbo = _depthPboWriteIdx;
            final int depthReadPbo = 1 - _depthPboWriteIdx;
            final int depthByteSize = depthW * depthH * 4;

            long curVideoPosMs = _isFullscreenVideo ? getEstimatedVideoPositionMs() : -1L;
            long publishVideoPosMs = curVideoPosMs;
            long publishDepthFrameId = -1L;
            boolean publishedVideoBytes = false;

            // Step 1 (ZERO-STALL): Drain previous frame (K-1) from readPbo + depthReadPbo BEFORE issuing any new GL draws!
            // Frame K-1 finished packing 16–33ms ago AND its LiteRT depth was submitted 16–33ms ago,
            // so both RGB(K-1) and Depth(K-1) are 100% ready for atomic frame-locked delivery!
            if (gles3PboReady && _pboPrimed && _pboHasUnflushedFrame) {
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _pboIds[readPbo]);
                java.nio.Buffer mapped = GLES30.glMapBufferRange(
                        GLES30.GL_PIXEL_PACK_BUFFER, 0, frameByteSize, GLES30.GL_MAP_READ_BIT);
                if (mapped instanceof ByteBuffer) {
                    ByteBuffer src = (ByteBuffer) mapped;
                    src.position(0);
                    src.limit(frameByteSize);
                    targetBuf.clear();
                    targetBuf.put(src);
                    targetBuf.flip();
                    publishedVideoBytes = true;
                    publishVideoPosMs = _pboPendingVideoPosMs;
                    publishDepthFrameId = _pboPendingDepthFrameId;
                }
                GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                _pboHasUnflushedFrame = false;
            }

            // Step 1b (ZERO-STALL GPU-DOWNSAMPLED DEPTH): Drain tiny GPU-downsampled depth PBO (~61-114 KB)
            // via bulk copy straight into QuestLiteRTDepthEngine (eliminates 86k-iteration Java byte loop!).
            if (gles3DepthPboReady && _depthPboPrimed && _depthPboHasUnflushedFrame) {
                boolean drainedDepth = false;
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _depthPboIds[depthReadPbo]);
                java.nio.Buffer depthMapped = GLES30.glMapBufferRange(
                        GLES30.GL_PIXEL_PACK_BUFFER, 0, depthByteSize, GLES30.GL_MAP_READ_BIT);
                if (depthMapped instanceof ByteBuffer) {
                    ByteBuffer dSrc = (ByteBuffer) depthMapped;
                    dSrc.position(0);
                    dSrc.limit(depthByteSize);
                    _depthInputRgba.clear();
                    _depthInputRgba.put(dSrc);
                    _depthInputRgba.flip();
                    drainedDepth = true;
                }
                GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                _depthPboHasUnflushedFrame = false;
                if (drainedDepth) {
                    submittedDepthFrameId = depthEngine.submitPairedRgbaPipelined(_depthInputRgba, depthW, depthH);
                }
            } else if (!gles3DepthPboReady) {
                _depthPboPrimed = false;
                _depthPboHasUnflushedFrame = false;
            }

            // Step 3: Draw full-res CURRENT frame (K) + tiny GPU depth FBO and start async GLES 3.0 PBO readbacks + glFlush!
            drawExternalOesQuad(_fboId, _width, _height);
            if (gles3PboReady) {
                GLES20.glPixelStorei(GLES20.GL_PACK_ALIGNMENT, 4);
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _pboIds[writePbo]);
                GLES30.glReadPixels(0, 0, _width, _height, GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, 0);

                if (!_pboPrimed) {
                    // Prime frame 0 immediately so static web pages never stay blank waiting for a second repaint
                    java.nio.Buffer mapped = GLES30.glMapBufferRange(
                            GLES30.GL_PIXEL_PACK_BUFFER, 0, frameByteSize, GLES30.GL_MAP_READ_BIT);
                    if (mapped instanceof ByteBuffer) {
                        ByteBuffer src = (ByteBuffer) mapped;
                        src.position(0);
                        src.limit(frameByteSize);
                        targetBuf.clear();
                        targetBuf.put(src);
                        targetBuf.flip();
                        publishedVideoBytes = true;
                        publishVideoPosMs = curVideoPosMs;
                        publishDepthFrameId = submittedDepthFrameId;
                    }
                    GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                    _pboHasUnflushedFrame = false;
                } else {
                    _pboHasUnflushedFrame = true;
                }
                GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);

                if (gles3DepthPboReady) {
                    drawExternalOesQuad(_depthFboId, depthW, depthH);
                    GLES20.glPixelStorei(GLES20.GL_PACK_ALIGNMENT, 4);
                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _depthPboIds[depthWritePbo]);
                    GLES30.glReadPixels(0, 0, depthW, depthH, GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, 0);

                    if (!_depthPboPrimed) {
                        java.nio.Buffer depthMapped = GLES30.glMapBufferRange(
                                GLES30.GL_PIXEL_PACK_BUFFER, 0, depthByteSize, GLES30.GL_MAP_READ_BIT);
                        if (depthMapped instanceof ByteBuffer) {
                            ByteBuffer dSrc = (ByteBuffer) depthMapped;
                            dSrc.position(0);
                            dSrc.limit(depthByteSize);
                            _depthInputRgba.clear();
                            _depthInputRgba.put(dSrc);
                            _depthInputRgba.flip();
                            long primeDepthId = depthEngine.submitPairedRgbaPipelined(_depthInputRgba, depthW, depthH);
                            if (primeDepthId > 0L) {
                                submittedDepthFrameId = primeDepthId;
                                if (!_pboPrimed) {
                                    publishDepthFrameId = primeDepthId;
                                }
                            }
                        }
                        GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                        _depthPboHasUnflushedFrame = false;
                    } else {
                        _depthPboHasUnflushedFrame = true;
                    }

                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                    _depthPboWriteIdx = depthReadPbo;
                    _depthPboPrimed = true;
                }

                GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);
                GLES20.glFlush();

                _pboPendingVideoPosMs = curVideoPosMs;
                _pboPendingDepthFrameId = submittedDepthFrameId;
                _pboWriteIdx = readPbo;
                _pboPrimed = true;

                // Schedule coalesced flush so final static UI/hover/pause frames never linger 1 frame behind in PBO
                if (_pboHasUnflushedFrame && _eglHandler != null) {
                    _eglHandler.postDelayed(_pboFlushRunnable, 34L);
                }
            } else {
                targetBuf.clear();
                GLES20.glPixelStorei(GLES20.GL_PACK_ALIGNMENT, 4);
                GLES20.glReadPixels(0, 0, _width, _height, GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, targetBuf);
                GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);
                publishedVideoBytes = true;
                publishVideoPosMs = curVideoPosMs;
                publishDepthFrameId = submittedDepthFrameId;
            }

            if (!publishedVideoBytes) {
                return;
            }

            // Step 3b (GLES 2.0 fallback only): CPU-downsample when GLES 3.0 depth PBOs are unavailable
            if (!gles3DepthPboReady && depthActive && depthW > 0 && depthH > 0) {
                submittedDepthFrameId = depthEngine.submitPairedFullResRgbaPipelined(targetBuf, _width, _height);
                if (submittedDepthFrameId > 0L) {
                    _pboPendingDepthFrameId = submittedDepthFrameId;
                }
            }

            // Step 4: Collect latest completed LiteRT depth with ZERO wait!
            boolean hasPairedDepth = false;
            long minNewSeq = Math.max(_lastCopiedDepthSeq, _lastDeliveredDepthSeq);
            long copiedSeq = minNewSeq;
            if (depthEngine != null && depthEngine.isInitialized() && targetDepthBuf != null && depthW > 0 && depthH > 0) {
                long newSeq = depthEngine.copyMatchedPairedDepth(
                        targetDepthBuf, depthW, depthH, publishDepthFrameId, minNewSeq);
                if (newSeq > minNewSeq) {
                    _lastCopiedDepthSeq = newSeq;
                    copiedSeq = newSeq;
                    hasPairedDepth = true;
                }
            }

            synchronized (_frameLock) {
                _bufferVideoPosMs[currentWriteIdx] = publishVideoPosMs;
                _bufferHasDepth[currentWriteIdx] = hasPairedDepth && _depthBufferWidth == depthW && _depthBufferHeight == depthH;
                _bufferDepthSeqs[currentWriteIdx] = hasPairedDepth ? copiedSeq : 0L;
                _readyIndex = currentWriteIdx;
                _hasNewFrame = true;
                _frameCounter++;
            }
        } catch (Throwable t) {
            Log.e(TAG, "renderLatestFrame error", t);
        }
    }

    /**
     * Flushes the final primed PBO frame when WebView repaints pause (e.g. after scrolling/clicking
     * on a static page or pausing a video) so the displayed image is always 100% up to date.
     */
    private void flushPendingPboFrame() {
        if (_released || _isPaused || !_useGles3Pbo || !_pboPrimed || !_pboHasUnflushedFrame) return;
        if (_pboIds[0] == 0 || _pboIds[1] == 0) return;

        try {
            ByteBuffer targetBuf;
            int currentWriteIdx;
            synchronized (_frameLock) {
                currentWriteIdx = pickWriteIndexLocked();
                targetBuf = _buffers[currentWriteIdx];
            }
            if (targetBuf == null) return;

            int readPbo = 1 - _pboWriteIdx;
            int frameByteSize = _width * _height * 4;
            boolean published = false;
            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _pboIds[readPbo]);
            java.nio.Buffer mapped = GLES30.glMapBufferRange(
                    GLES30.GL_PIXEL_PACK_BUFFER, 0, frameByteSize, GLES30.GL_MAP_READ_BIT);
            if (mapped instanceof ByteBuffer) {
                ByteBuffer src = (ByteBuffer) mapped;
                src.position(0);
                src.limit(frameByteSize);
                targetBuf.clear();
                targetBuf.put(src);
                targetBuf.flip();
                published = true;
            }
            GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
            _pboHasUnflushedFrame = false;

            if (_depthPboPrimed && _depthPboHasUnflushedFrame && _depthPboIds[0] != 0 && _depthPboIds[1] != 0) {
                int depthReadPbo = 1 - _depthPboWriteIdx;
                int depthByteSize = _depthFboWidth * _depthFboHeight * 4;
                QuestLiteRTDepthEngine flushDepthEngine = _pairedDepthEnabled ? QuestLiteRTDepthEngine.getInstance() : null;
                if (flushDepthEngine != null && flushDepthEngine.isInitialized()
                        && depthByteSize > 0 && _depthInputRgba != null && _depthInputRgba.capacity() >= depthByteSize) {
                    boolean drainedDepth = false;
                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, _depthPboIds[depthReadPbo]);
                    java.nio.Buffer depthMapped = GLES30.glMapBufferRange(
                            GLES30.GL_PIXEL_PACK_BUFFER, 0, depthByteSize, GLES30.GL_MAP_READ_BIT);
                    if (depthMapped instanceof ByteBuffer) {
                        ByteBuffer dSrc = (ByteBuffer) depthMapped;
                        dSrc.position(0);
                        dSrc.limit(depthByteSize);
                        _depthInputRgba.clear();
                        _depthInputRgba.put(dSrc);
                        _depthInputRgba.flip();
                        drainedDepth = true;
                    }
                    GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                    if (drainedDepth) {
                        long flushDepthId = flushDepthEngine.submitPairedRgbaPipelined(_depthInputRgba, _depthFboWidth, _depthFboHeight);
                        if (flushDepthId > 0L) {
                            _pboPendingDepthFrameId = flushDepthId;
                        }
                    }
                }
                _depthPboHasUnflushedFrame = false;
            }

            if (!published) return;

            boolean hasPairedDepth = false;
            long minNewSeq = Math.max(_lastCopiedDepthSeq, _lastDeliveredDepthSeq);
            long copiedSeq = minNewSeq;
            int depthW = 0;
            int depthH = 0;
            QuestLiteRTDepthEngine depthEngine = _pairedDepthEnabled ? QuestLiteRTDepthEngine.getInstance() : null;
            if (depthEngine != null && depthEngine.isInitialized()) {
                depthW = depthEngine.getWidth();
                depthH = depthEngine.getHeight();
                ByteBuffer targetDepthBuf;
                synchronized (_frameLock) {
                    targetDepthBuf = _depthBuffers[currentWriteIdx];
                }
                if (targetDepthBuf != null && depthW > 0 && depthH > 0) {
                    long newSeq = depthEngine.copyMatchedPairedDepth(
                            targetDepthBuf, depthW, depthH, _pboPendingDepthFrameId, minNewSeq);
                    if (newSeq > minNewSeq) {
                        _lastCopiedDepthSeq = newSeq;
                        copiedSeq = newSeq;
                        hasPairedDepth = true;
                    }
                }
            }

            synchronized (_frameLock) {
                _bufferVideoPosMs[currentWriteIdx] = _pboPendingVideoPosMs;
                _bufferHasDepth[currentWriteIdx] = hasPairedDepth && _depthBufferWidth == depthW && _depthBufferHeight == depthH;
                _bufferDepthSeqs[currentWriteIdx] = hasPairedDepth ? copiedSeq : 0L;
                _readyIndex = currentWriteIdx;
                _hasNewFrame = true;
                _frameCounter++;
            }
        } catch (Throwable t) {
            Log.w(TAG, "flushPendingPboFrame error: " + t.getMessage());
        }
    }

    private void captureSoftwareFallbackFrame() {
        if (_fallbackBitmap == null || _fallbackCanvas == null || _rootContainer == null) return;
        try {
            // Flip vertically when drawing into software bitmap so row 0 = bottom for Unity Texture2D
            _fallbackCanvas.save();
            _fallbackCanvas.scale(1f, -1f, _width * 0.5f, _height * 0.5f);
            _rootContainer.draw(_fallbackCanvas);
            _fallbackCanvas.restore();

            ByteBuffer targetBuf;
            int currentWriteIdx;
            synchronized (_frameLock) {
                currentWriteIdx = pickWriteIndexLocked();
                targetBuf = _buffers[currentWriteIdx];
            }
            if (targetBuf == null) return;

            targetBuf.clear();
            _fallbackBitmap.copyPixelsToBuffer(targetBuf);
            synchronized (_frameLock) {
                _bufferVideoPosMs[currentWriteIdx] = _isFullscreenVideo ? getEstimatedVideoPositionMs() : -1L;
                _readyIndex = currentWriteIdx;
                _hasNewFrame = true;
                _frameCounter++;
            }
        } catch (Throwable t) {
            Log.e(TAG, "captureSoftwareFallbackFrame error", t);
        }
    }

    private int pickWriteIndexLocked() {
        for (int i = 0; i < 3; i++) {
            if (i != _readIndex && i != _readyIndex) {
                _writeIndex = i;
                return i;
            }
        }
        return _writeIndex;
    }

    private void reportError(String msg) {
        _lastError = msg != null ? msg : "Unknown browser error";
    }

    // ==================== Public Navigation & Control API (called from Unity) ====================

    public void loadUrl(String urlOrQuery) {
        if (_released || urlOrQuery == null) return;
        final String normalized = normalizeUrl(urlOrQuery);
        _pendingInitialUrl = normalized;
        _currentUrl = normalized;
        final boolean forceMobileYouTube = isYouTubeUrl(normalized);
        if (forceMobileYouTube) {
            _desktopMode = false;
        }
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            if (forceMobileYouTube) {
                applyUserAgentAndClientHints(_webView.getSettings(), false);
            }
            if (_isFullscreenVideo) {
                hideCustomFullscreenViewInternal();
            }
            _webView.loadUrl(normalized);
        });
    }

    public void goBack() {
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            if (_isFullscreenVideo) {
                hideCustomFullscreenViewInternal();
                return;
            }
            if (_webView.canGoBack()) {
                _webView.goBack();
                syncNavState(_webView);
            }
        });
    }

    public void goForward() {
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            if (_webView.canGoForward()) {
                _webView.goForward();
                syncNavState(_webView);
            }
        });
    }

    public void reload() {
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            _webView.reload();
        });
    }

    private void cancelPendingWebViewPause() {
        if (_pendingWebViewPauseRunnable != null) {
            _uiHandler.removeCallbacks(_pendingWebViewPauseRunnable);
            _pendingWebViewPauseRunnable = null;
        }
    }

    private void finalizeWebViewPauseOnUiThread() {
        cancelPendingWebViewPause();
        if (_released || !_isPaused || _webView == null) return;
        try {
            _webView.onPause();
            _webView.pauseTimers();
        } catch (Throwable ignored) {}
    }

    public void setPaused(boolean paused) {
        if (_released) return;
        if (!paused && _hostActivityPaused) return;
        _isPaused = paused;
        Runnable action = () -> {
            if (_released || _webView == null) return;
            if (paused) {
                if (!_isPaused) return;
                cancelPendingWebViewPause();
                _uiHandler.removeCallbacks(_videoTelemetryTicker);
                _uiHandler.removeCallbacks(_youtubeWatchdogTicker);
                stopTwinLookahead();
                // Pause & mute all HTML5 video/audio (including shadow DOM & same-origin iframes) and suspend WebAudio
                // BEFORE calling WebView.onPause()/pauseTimers() so Chromium actually executes the JS immediately!
                String pauseJs =
                        "(function(){" +
                        "function p(r){try{" +
                        "  var m=r.querySelectorAll('video,audio');" +
                        "  for(var i=0;i<m.length;i++){try{" +
                        "    if(m[i].__q2d3dPrevMuted===undefined){m[i].__q2d3dPrevMuted=!!m[i].muted;}" +
                        "    m[i].muted=true;m[i].pause();" +
                        "  }catch(e){}}" +
                        "  var all=r.querySelectorAll('*');" +
                        "  for(var k=0;k<all.length;k++){try{if(all[k].shadowRoot)p(all[k].shadowRoot);}catch(e){}}" +
                        "  var f=r.querySelectorAll('iframe');" +
                        "  for(var j=0;j<f.length;j++){try{if(f[j].contentDocument)p(f[j].contentDocument);}catch(e){}}" +
                        "}catch(e){}}" +
                        "p(document);" +
                        "try{if(window.__q2d3dAudioCtx&&window.__q2d3dAudioCtx.state==='running'){window.__q2d3dAudioCtx.suspend();}}catch(e){}" +
                        "})();";
                final Runnable finalize = this::finalizeWebViewPauseOnUiThread;
                _pendingWebViewPauseRunnable = finalize;
                _uiHandler.postDelayed(finalize, 120L);
                try {
                    _webView.evaluateJavascript(pauseJs, value -> finalizeWebViewPauseOnUiThread());
                } catch (Throwable t) {
                    finalizeWebViewPauseOnUiThread();
                }
            } else {
                if (_isPaused || _hostActivityPaused) return;
                cancelPendingWebViewPause();
                _webView.resumeTimers();
                _webView.onResume();
                _webView.invalidate();
                String resumeAudioJs =
                        "(function(){" +
                        "function r(d){try{" +
                        "  var m=d.querySelectorAll('video,audio');" +
                        "  for(var i=0;i<m.length;i++){try{" +
                        "    if(m[i].__q2d3dPrevMuted!==undefined){m[i].muted=!!m[i].__q2d3dPrevMuted;m[i].__q2d3dPrevMuted=undefined;}" +
                        "  }catch(e){}}" +
                        "  var all=d.querySelectorAll('*');" +
                        "  for(var k=0;k<all.length;k++){try{if(all[k].shadowRoot)r(all[k].shadowRoot);}catch(e){}}" +
                        "  var f=d.querySelectorAll('iframe');" +
                        "  for(var j=0;j<f.length;j++){try{if(f[j].contentDocument)r(f[j].contentDocument);}catch(e){}}" +
                        "}catch(e){}}" +
                        "r(document);" +
                        "try{if(window.__q2d3dAudioCtx&&window.__q2d3dAudioCtx.state==='suspended'){window.__q2d3dAudioCtx.resume();}}catch(e){}" +
                        "})();";
                try {
                    _webView.evaluateJavascript(resumeAudioJs, null);
                } catch (Throwable ignored) {}
                _uiHandler.removeCallbacks(_youtubeWatchdogTicker);
                _uiHandler.postDelayed(_youtubeWatchdogTicker, 2000);
                if (_isFullscreenVideo) {
                    _uiHandler.removeCallbacks(_videoTelemetryTicker);
                    _uiHandler.post(_videoTelemetryTicker);
                }
            }
        };
        if (Looper.myLooper() == Looper.getMainLooper()) {
            action.run();
        } else if (paused) {
            _uiHandler.postAtFrontOfQueue(action);
        } else {
            _uiHandler.post(action);
        }
    }

    public void setDesktopMode(boolean desktop) {
        _desktopMode = desktop;
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            WebSettings settings = _webView.getSettings();
            applyUserAgentAndClientHints(settings, desktop);
            _webView.reload();
        });
    }

    private long _lastSpatialJsUptimeMs = 0L;

    public void setSpatialStereo(boolean enabled, float ll, float lr, float rl, float rr) {
        if (_released || _isPaused) return;
        long now = SystemClock.uptimeMillis();
        if (now - _lastSpatialJsUptimeMs < 55L) return;
        _lastSpatialJsUptimeMs = now;

        final float fLL = enabled ? ll : 1.0f;
        final float fLR = enabled ? lr : 0.0f;
        final float fRL = enabled ? rl : 0.0f;
        final float fRR = enabled ? rr : 1.0f;
        final boolean en = enabled;

        _uiHandler.post(() -> {
            if (_released || _isPaused || _webView == null) return;
            String js = String.format(java.util.Locale.US,
                    "(function(){" +
                    "var vids=Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(x){return x.id!=='__q2d3d_twin_video'&&!x.muted&&x.readyState>=1;});" +
                    "if(vids.length===0)return;" +
                    "vids.sort(function(a,b){return (b.clientWidth*b.clientHeight)-(a.clientWidth*a.clientHeight);});" +
                    "var v=vids[0];" +
                    "if(v.mediaKeys)return;" +
                    "var src=v.currentSrc||v.src||'';" +
                    "var sameOrigin=(src.indexOf('blob:')===0)||(location.origin&&src.indexOf(location.origin)===0);" +
                    "if(!sameOrigin&&!v.__q2d3dSpat)return;" +
                    "try{" +
                    "  if(!v.__q2d3dSpat){" +
                    "    if(!%s)return;" +
                    "    var AC=window.AudioContext||window.webkitAudioContext;if(!AC)return;" +
                    "    var ctx=window.__q2d3dAudioCtx||(window.__q2d3dAudioCtx=new AC());" +
                    "    var s=ctx.createMediaElementSource(v);" +
                    "    var sp=ctx.createChannelSplitter(2);" +
                    "    var mg=ctx.createChannelMerger(2);" +
                    "    var gLL=ctx.createGain(),gLR=ctx.createGain(),gRL=ctx.createGain(),gRR=ctx.createGain();" +
                    "    s.connect(sp);sp.connect(gLL,0);sp.connect(gLR,0);sp.connect(gRL,1);sp.connect(gRR,1);" +
                    "    gLL.connect(mg,0,0);gRL.connect(mg,0,0);gLR.connect(mg,0,1);gRR.connect(mg,0,1);" +
                    "    mg.connect(ctx.destination);" +
                    "    v.__q2d3dSpat={ctx:ctx,gLL:gLL,gLR:gLR,gRL:gRL,gRR:gRR};" +
                    "  }" +
                    "  var p=v.__q2d3dSpat;" +
                    "  if(p.ctx.state==='suspended')p.ctx.resume().catch(function(){});" +
                    "  var t=p.ctx.currentTime;" +
                    "  p.gLL.gain.setTargetAtTime(%.4f,t,0.022);" +
                    "  p.gLR.gain.setTargetAtTime(%.4f,t,0.022);" +
                    "  p.gRL.gain.setTargetAtTime(%.4f,t,0.022);" +
                    "  p.gRR.gain.setTargetAtTime(%.4f,t,0.022);" +
                    "}catch(e){}" +
                    "})();",
                    en ? "true" : "false", fLL, fLR, fRL, fRR);
            _webView.evaluateJavascript(js, null);
        });
    }

    public void toggleActiveVideoPlayPause() {
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            String js = "(function(){" +
                    "var vids=Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(x){return x.id!=='__q2d3d_twin_video';});" +
                    "if(vids.length===0)return;" +
                    "vids.sort(function(a,b){return (b.clientWidth*b.clientHeight)-(a.clientWidth*a.clientHeight);});" +
                    "var v=vids[0];" +
                    "if(v.paused){v.play().catch(function(){});}else{v.pause();}" +
                    "})();";
            _webView.evaluateJavascript(js, null);
        });
    }

    public void toggleFullscreenVideo() {
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            if (_isFullscreenVideo) {
                hideCustomFullscreenViewInternal();
                _webView.evaluateJavascript(
                        "(function(){if(document.fullscreenElement){document.exitFullscreen().catch(function(){});}else if(document.webkitFullscreenElement){document.webkitExitFullscreen();}})();",
                        null);
                return;
            }
            // Request HTML5 fullscreen on the largest visible video (or YouTube player container)
            String js = "(function(){" +
                    "var vids=Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(x){return x.id!=='__q2d3d_twin_video';});" +
                    "if(vids.length===0)return;" +
                    "vids.sort(function(a,b){return (b.clientWidth*b.clientHeight)-(a.clientWidth*a.clientHeight);});" +
                    "var v=vids[0];" +
                    "if(v.requestFullscreen){v.requestFullscreen().catch(function(){});}" +
                    "else if(v.webkitRequestFullscreen){v.webkitRequestFullscreen();}" +
                    "else if(v.webkitEnterFullscreen){v.webkitEnterFullscreen();}" +
                    "})();";
            _webView.evaluateJavascript(js, null);
        });
    }

    /**
     * Dispatches a touch event to the browser using normalized screen UVs:
     * normX: 0 (left) -> 1 (right), normY: 0 (bottom) -> 1 (top) in Unity UV convention.
     * action: 0=DOWN, 1=UP, 2=MOVE, 3=CANCEL.
     */
    public void sendTouchEvent(int action, float normX, float normY) {
        if (_released) return;
        final float px = Math.max(0f, Math.min(_width - 1f, normX * _width));
        final float py = Math.max(0f, Math.min(_height - 1f, (1.0f - normY) * _height));
        final int maskedAction;
        switch (action) {
            case 0: maskedAction = MotionEvent.ACTION_DOWN; break;
            case 1: maskedAction = MotionEvent.ACTION_UP; break;
            case 2: maskedAction = MotionEvent.ACTION_MOVE; break;
            default: maskedAction = MotionEvent.ACTION_CANCEL; break;
        }

        _uiHandler.post(() -> {
            if (_released || _rootContainer == null) return;
            long now = SystemClock.uptimeMillis();
            if (maskedAction == MotionEvent.ACTION_DOWN) {
                _touchDownTime = now;
                _isTouchDown = true;
            } else if (!_isTouchDown && maskedAction == MotionEvent.ACTION_MOVE) {
                return;
            } else if (maskedAction == MotionEvent.ACTION_UP || maskedAction == MotionEvent.ACTION_CANCEL) {
                _isTouchDown = false;
            }

            MotionEvent ev = MotionEvent.obtain(_touchDownTime, now, maskedAction, px, py, 0);
            ev.setSource(InputDevice.SOURCE_TOUCHSCREEN);
            _rootContainer.dispatchTouchEvent(ev);
            ev.recycle();

            if (maskedAction == MotionEvent.ACTION_UP) {
                scheduleTextFocusCheck();
            }
        });
    }

    private volatile boolean _isTextInputFocused = false;

    public boolean isTextInputFocused() {
        return _isTextInputFocused;
    }

    public void clearTextInputFocus() {
        _isTextInputFocused = false;
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            _webView.evaluateJavascript(
                    "(function(){try{if(document.activeElement&&document.activeElement.blur){document.activeElement.blur();}}catch(e){}})();",
                    null);
        });
    }

    private void scheduleTextFocusCheck() {
        _uiHandler.postDelayed(() -> {
            if (_released || _webView == null || _isFullscreenVideo) {
                _isTextInputFocused = false;
                return;
            }
            String js = "(function(){" +
                    "var el=document.activeElement;" +
                    "if(!el)return '0';" +
                    "if(el.isContentEditable)return '1';" +
                    "var tag=(el.tagName||'').toUpperCase();" +
                    "if(tag==='TEXTAREA')return '1';" +
                    "if(tag==='INPUT'){" +
                    "  var t=(el.type||'text').toLowerCase();" +
                    "  if(t==='text'||t==='search'||t==='url'||t==='email'||t==='password'||t==='tel'||t==='number')return '1';" +
                    "}" +
                    "return '0';" +
                    "})();";
            _webView.evaluateJavascript(js, val -> {
                _isTextInputFocused = val != null && val.contains("1");
            });
        }, 140L);
    }

    /**
     * Dispatches smooth vertical/horizontal wheel scrolling at the pointer UV.
     */
    public void sendScroll(float normX, float normY, float deltaX, float deltaY) {
        if (_released) return;
        final float px = Math.max(0f, Math.min(_width - 1f, normX * _width));
        final float py = Math.max(0f, Math.min(_height - 1f, (1.0f - normY) * _height));

        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            long now = SystemClock.uptimeMillis();
            MotionEvent.PointerProperties[] props = new MotionEvent.PointerProperties[1];
            props[0] = new MotionEvent.PointerProperties();
            props[0].id = 0;
            props[0].toolType = MotionEvent.TOOL_TYPE_MOUSE;

            MotionEvent.PointerCoords[] coords = new MotionEvent.PointerCoords[1];
            coords[0] = new MotionEvent.PointerCoords();
            coords[0].x = px;
            coords[0].y = py;
            coords[0].setAxisValue(MotionEvent.AXIS_HSCROLL, deltaX);
            coords[0].setAxisValue(MotionEvent.AXIS_VSCROLL, deltaY);

            MotionEvent ev = MotionEvent.obtain(
                    now, now, MotionEvent.ACTION_SCROLL,
                    1, props, coords,
                    0, 0, 1f, 1f, 0, 0,
                    InputDevice.SOURCE_CLASS_POINTER, 0);
            boolean handled = _rootContainer != null && _rootContainer.dispatchGenericMotionEvent(ev);
            ev.recycle();

            if (!handled && !_isFullscreenVideo) {
                int scrollPxY = Math.round(-deltaY * 120f);
                int scrollPxX = Math.round(deltaX * 120f);
                _webView.scrollBy(scrollPxX, scrollPxY);
            }
        });
    }

    /**
     * Inserts text into the currently focused input/textarea/contenteditable element in the webpage,
     * firing proper input events so modern SPAs (YouTube, Google, Twitch, React) recognize the change.
     */
    public void injectText(String text) {
        if (_released || text == null || text.isEmpty()) return;
        final String escaped = escapeJsString(text);
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            String js = "(function(t){" +
                    "var el=document.activeElement;" +
                    "if(!el||el===document.body){" +
                    "  el=document.querySelector('input[type=\"search\"],input[type=\"text\"],input:not([type]),textarea');" +
                    "  if(el)el.focus();" +
                    "}" +
                    "if(!el)return;" +
                    "if(el.tagName==='INPUT'||el.tagName==='TEXTAREA'){" +
                    "  var proto=el.tagName==='TEXTAREA'?HTMLTextAreaElement.prototype:HTMLInputElement.prototype;" +
                    "  var setter=Object.getOwnPropertyDescriptor(proto,'value');" +
                    "  var start=el.selectionStart!=null?el.selectionStart:el.value.length;" +
                    "  var end=el.selectionEnd!=null?el.selectionEnd:el.value.length;" +
                    "  var next=el.value.slice(0,start)+t+el.value.slice(end);" +
                    "  if(setter&&setter.set){setter.set.call(el,next);}else{el.value=next;}" +
                    "  try{el.setSelectionRange(start+t.length,start+t.length);}catch(e){}" +
                    "  el.dispatchEvent(new Event('input',{bubbles:true}));" +
                    "  el.dispatchEvent(new Event('change',{bubbles:true}));" +
                    "}else if(el.isContentEditable){" +
                    "  document.execCommand('insertText',false,t);" +
                    "}" +
                    "})('" + escaped + "');";
            _webView.evaluateJavascript(js, null);
        });
    }

    public void sendBackspace() {
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            String js = "(function(){" +
                    "var el=document.activeElement;" +
                    "if(!el)return;" +
                    "if(el.tagName==='INPUT'||el.tagName==='TEXTAREA'){" +
                    "  var proto=el.tagName==='TEXTAREA'?HTMLTextAreaElement.prototype:HTMLInputElement.prototype;" +
                    "  var setter=Object.getOwnPropertyDescriptor(proto,'value');" +
                    "  var start=el.selectionStart!=null?el.selectionStart:el.value.length;" +
                    "  var end=el.selectionEnd!=null?el.selectionEnd:el.value.length;" +
                    "  var next=start!==end?(el.value.slice(0,start)+el.value.slice(end)):(start>0?el.value.slice(0,start-1)+el.value.slice(end):el.value);" +
                    "  var pos=start!==end?start:Math.max(0,start-1);" +
                    "  if(setter&&setter.set){setter.set.call(el,next);}else{el.value=next;}" +
                    "  try{el.setSelectionRange(pos,pos);}catch(e){}" +
                    "  el.dispatchEvent(new Event('input',{bubbles:true}));" +
                    "}else if(el.isContentEditable){" +
                    "  document.execCommand('delete',false,null);" +
                    "}" +
                    "})();";
            _webView.evaluateJavascript(js, null);
        });
    }

    public void sendEnterKey() {
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            // Dispatch native Enter KeyEvent + JS Enter/form submit for maximum compatibility
            long now = SystemClock.uptimeMillis();
            _webView.dispatchKeyEvent(new KeyEvent(now, now, KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_ENTER, 0));
            _webView.dispatchKeyEvent(new KeyEvent(now, now, KeyEvent.ACTION_UP, KeyEvent.KEYCODE_ENTER, 0));

            String js = "(function(){" +
                    "var el=document.activeElement;" +
                    "if(!el)return;" +
                    "el.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',code:'Enter',keyCode:13,which:13,bubbles:true}));" +
                    "el.dispatchEvent(new KeyboardEvent('keypress',{key:'Enter',code:'Enter',keyCode:13,which:13,bubbles:true}));" +
                    "el.dispatchEvent(new KeyboardEvent('keyup',{key:'Enter',code:'Enter',keyCode:13,which:13,bubbles:true}));" +
                    "if(el.form){if(el.form.requestSubmit){el.form.requestSubmit();}else{el.form.submit();}}" +
                    "})();";
            _webView.evaluateJavascript(js, null);
        });
    }

    // ==================== Fullscreen Video Telemetry, Stream Sniffing & Lookahead Control ====================

    private void clearSniffedStreams() {
        _jsExtractedStreamUrl = "";
        _sniffedStreamUrl = "";
        _sniffedStreamReferer = "";
        _sniffedStreamPriority = 0;
        _sniffedStreamTimestampMs = 0L;
    }

    private void resetVideoTelemetry() {
        _videoPosMs = 0L;
        _videoPosSampleUptimeMs = 0L;
        _videoDurationMs = 0L;
        _videoBufferedEndMs = 0L;
        _videoPaused = true;
        _videoIsLive = false;
        _videoPlaybackRate = 1.0f;
        _videoWidth = 0;
        _videoHeight = 0;
        _videoDirectSrc = "";
    }

    private void inspectCandidateStreamUrl(String url, Map<String, String> headers) {
        if (url == null || url.isEmpty()) return;
        String lower = url.toLowerCase();
        if (!lower.startsWith("http://") && !lower.startsWith("https://")) return;

        // Skip thumbnails, subtitles, ads, analytics, audio-only tracks, and binary UMP/SABR envelopes
        if (lower.contains("mime=audio") || lower.contains(".vtt") || lower.contains(".srt")
                || lower.contains("ump=1") || lower.contains("doubleclick") || lower.contains("googlesyndication")
                || lower.contains("sabr=1")) {
            return;
        }

        int priority = 0;
        String candidate = url;

        if (lower.contains(".m3u8")) {
            priority = 4; // HLS manifest (ideal for Media3 lookahead)
        } else if (lower.contains(".mpd")) {
            priority = 3; // DASH manifest
        } else if (lower.contains(".mp4") || lower.contains(".webm") || lower.contains(".m4v") || lower.contains(".mov")) {
            priority = lower.contains("range=") ? 2 : 3;
        } else if (lower.contains("googlevideo.com/videoplayback") && lower.contains("mime=video")) {
            // Strip MSE byte-range query params so Media3 can seek cleanly across the video stream
            candidate = stripQueryParams(url, "range", "rn", "rbuf", "alr", "cpn");
            priority = 2;
        }

        long now = SystemClock.uptimeMillis();
        boolean stale = (now - _sniffedStreamTimestampMs) > 4000L;
        if (priority > 0 && (priority >= _sniffedStreamPriority || stale)) {
            _sniffedStreamPriority = priority;
            _sniffedStreamTimestampMs = now;
            _sniffedStreamUrl = candidate;
            String ref = headers != null ? headers.get("Referer") : null;
            if (ref == null && headers != null) ref = headers.get("referer");
            _sniffedStreamReferer = (ref != null && !ref.isEmpty()) ? ref : _currentUrl;
        }
    }

    private static String stripQueryParams(String url, String... keysToRemove) {
        try {
            Uri uri = Uri.parse(url);
            Uri.Builder builder = uri.buildUpon().clearQuery();
            for (String key : uri.getQueryParameterNames()) {
                boolean remove = false;
                for (String k : keysToRemove) {
                    if (k.equalsIgnoreCase(key)) {
                        remove = true;
                        break;
                    }
                }
                if (!remove) {
                    for (String val : uri.getQueryParameters(key)) {
                        builder.appendQueryParameter(key, val);
                    }
                }
            }
            return builder.build().toString();
        } catch (Throwable t) {
            return url;
        }
    }

    private void pollActiveVideoTelemetry() {
        if (_released || _webView == null) return;
        String js = "(function(){" +
                "var vids=Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(x){return x.id!=='__q2d3d_twin_video';});" +
                "if(vids.length===0)return '';" +
                "vids.sort(function(a,b){" +
                "  var sa=(a.readyState>=2?1e9:0)+(a.videoWidth*a.videoHeight)+(a.clientWidth*a.clientHeight);" +
                "  var sb=(b.readyState>=2?1e9:0)+(b.videoWidth*b.videoHeight)+(b.clientWidth*b.clientHeight);" +
                "  return sb-sa;" +
                "});" +
                "var v=vids[0];" +
                "var dur=(isFinite(v.duration)&&v.duration>0)?v.duration:-1;" +
                "var bufEnd=0;" +
                "try{if(v.buffered&&v.buffered.length>0){for(var i=0;i<v.buffered.length;i++){if(v.buffered.start(i)<=v.currentTime+1&&v.buffered.end(i)>bufEnd)bufEnd=v.buffered.end(i);}}}catch(e){}" +
                "var src=v.currentSrc||v.src||'';" +
                "if(!src||src.indexOf('blob:')===0){" +
                "  var se=v.querySelector('source[src]');if(se&&se.src&&se.src.indexOf('http')===0)src=se.src;" +
                "}" +
                "return JSON.stringify({t:v.currentTime||0,d:dur,b:bufEnd,p:!!v.paused,r:v.playbackRate||1,w:v.videoWidth||0,h:v.videoHeight||0,s:src});" +
                "})();";

        _webView.evaluateJavascript(js, value -> {
            if (_released || value == null || value.length() < 4 || "null".equals(value) || "\"\"".equals(value)) {
                return;
            }
            try {
                String rawJson = new JSONObject("{\"v\":" + value + "}").optString("v", "");
                if (rawJson.isEmpty()) return;
                JSONObject obj = new JSONObject(rawJson);
                double tSec = obj.optDouble("t", 0.0);
                double dSec = obj.optDouble("d", -1.0);
                double bSec = obj.optDouble("b", 0.0);
                boolean paused = obj.optBoolean("p", true);
                float rate = (float) obj.optDouble("r", 1.0);
                int vw = obj.optInt("w", 0);
                int vh = obj.optInt("h", 0);
                String src = obj.optString("s", "");

                _videoPosMs = Math.max(0L, Math.round(tSec * 1000.0));
                _videoPosSampleUptimeMs = SystemClock.uptimeMillis();
                _videoIsLive = dSec < 0.0;
                _videoDurationMs = dSec > 0.0 ? Math.round(dSec * 1000.0) : 0L;
                _videoBufferedEndMs = Math.max(0L, Math.round(bSec * 1000.0));
                _videoPaused = paused;
                _videoPlaybackRate = rate > 0.05f ? rate : 1.0f;
                if (vw > 0 && vh > 0) {
                    _videoWidth = vw;
                    _videoHeight = vh;
                }
                if (src.startsWith("http://") || src.startsWith("https://")) {
                    _videoDirectSrc = src;
                }
            } catch (Throwable ignored) {}
        });
    }

    public void setActiveVideoPaused(boolean paused) {
        if (_released) return;
        if (!paused && (_isPaused || _hostActivityPaused)) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            if (!paused && (_isPaused || _hostActivityPaused)) return;
            String js = "(function(){" +
                    "var vids=Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(x){return x.id!=='__q2d3d_twin_video';});" +
                    "if(vids.length===0)return;" +
                    "vids.sort(function(a,b){return (b.videoWidth*b.videoHeight+b.clientWidth*b.clientHeight)-(a.videoWidth*a.videoHeight+a.clientWidth*a.clientHeight);});" +
                    "var v=vids[0];" +
                    (paused ? "v.pause();" : "v.play().catch(function(){});") +
                    "})();";
            _webView.evaluateJavascript(js, null);
            _videoPaused = paused;
            pollActiveVideoTelemetry();
        });
    }

    public void seekActiveVideoMs(long positionMs) {
        if (_released) return;
        final double sec = Math.max(0.0, positionMs / 1000.0);
        _videoPosMs = Math.max(0L, positionMs);
        _videoPosSampleUptimeMs = SystemClock.uptimeMillis();
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            String js = "(function(){" +
                    "var vids=Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(x){return x.id!=='__q2d3d_twin_video';});" +
                    "if(vids.length===0)return;" +
                    "vids.sort(function(a,b){return (b.videoWidth*b.videoHeight+b.clientWidth*b.clientHeight)-(a.videoWidth*a.videoHeight+a.clientWidth*a.clientHeight);});" +
                    "try{vids[0].currentTime=" + sec + ";}catch(e){}" +
                    "})();";
            _webView.evaluateJavascript(js, null);
            pollActiveVideoTelemetry();
        });
    }

    /**
     * Temporarily mutes and speeds up the fullscreen HTML5 <video> so Unity can burst-cache
     * future depth frames into DepthFrameCache while holding the previous frame cleanly frozen.
     */
    public void beginBurstPreScan(float speed) {
        if (_released) return;
        final float clampedSpeed = Math.max(1.25f, Math.min(3.0f, speed));
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            String js = "(function(){" +
                    "var vids=Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(x){return x.id!=='__q2d3d_twin_video';});" +
                    "if(vids.length===0)return;" +
                    "vids.sort(function(a,b){return (b.videoWidth*b.videoHeight+b.clientWidth*b.clientHeight)-(a.videoWidth*a.videoHeight+a.clientWidth*a.clientHeight);});" +
                    "var v=vids[0];" +
                    "if(window.__q2d3dBurstSaved===undefined){window.__q2d3dBurstSaved={muted:!!v.muted,rate:v.playbackRate||1};}" +
                    "v.muted=true;" +
                    "try{v.playbackRate=" + clampedSpeed + ";}catch(e){}" +
                    "v.play().catch(function(){});" +
                    "})();";
            _webView.evaluateJavascript(js, null);
            pollActiveVideoTelemetry();
        });
    }

    /**
     * Restores the fullscreen HTML5 <video> back to the exact pre-scan timestamp, speed, and mute state.
     */
    public void endBurstPreScan(long restorePosMs, boolean resumePlay) {
        if (_released) return;
        final boolean effectiveResume = resumePlay && !_isPaused && !_hostActivityPaused;
        final double sec = Math.max(0.0, restorePosMs / 1000.0);
        _videoPosMs = Math.max(0L, restorePosMs);
        _videoPosSampleUptimeMs = SystemClock.uptimeMillis();
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            boolean playNow = effectiveResume && !_isPaused && !_hostActivityPaused;
            String js = "(function(){" +
                    "var vids=Array.prototype.slice.call(document.querySelectorAll('video')).filter(function(x){return x.id!=='__q2d3d_twin_video';});" +
                    "if(vids.length===0)return;" +
                    "vids.sort(function(a,b){return (b.videoWidth*b.videoHeight+b.clientWidth*b.clientHeight)-(a.videoWidth*a.videoHeight+a.clientWidth*a.clientHeight);});" +
                    "var v=vids[0];" +
                    "var saved=window.__q2d3dBurstSaved;" +
                    "window.__q2d3dBurstSaved=undefined;" +
                    "try{v.playbackRate=(saved&&saved.rate)?saved.rate:1.0;}catch(e){}" +
                    "try{v.currentTime=" + sec + ";}catch(e){}" +
                    "v.muted=saved?!!saved.muted:false;" +
                    (playNow ? "v.play().catch(function(){});" : "v.pause();") +
                    "})();";
            _webView.evaluateJavascript(js, null);
            pollActiveVideoTelemetry();
        });
    }

    public String getBestPrebakeStreamUrl() {
        if (_videoDirectSrc != null && !_videoDirectSrc.isEmpty()) {
            return _videoDirectSrc;
        }
        if (_jsExtractedStreamUrl != null && !_jsExtractedStreamUrl.isEmpty()) {
            return _jsExtractedStreamUrl;
        }
        return _sniffedStreamUrl != null ? _sniffedStreamUrl : "";
    }

    public String getBestStreamCookie() {
        try {
            String target = getBestPrebakeStreamUrl();
            if (target == null || target.isEmpty()) target = _currentUrl;
            String c = CookieManager.getInstance().getCookie(target);
            if ((c == null || c.isEmpty()) && _currentUrl != null && !_currentUrl.isEmpty()) {
                c = CookieManager.getInstance().getCookie(_currentUrl);
            }
            return c != null ? c : "";
        } catch (Throwable t) {
            return "";
        }
    }

    public String getActiveUserAgent() {
        return _activeUserAgent != null ? _activeUserAgent : DESKTOP_USER_AGENT;
    }

    public String getBestStreamReferer() {
        if (_sniffedStreamReferer != null && !_sniffedStreamReferer.isEmpty()) {
            return _sniffedStreamReferer;
        }
        return _currentUrl != null ? _currentUrl : "";
    }

    /**
     * Returns smoothly extrapolated current playback position of the active fullscreen <video> in ms.
     */
    public long getEstimatedVideoPositionMs() {
        long basePos = _videoPosMs;
        long sampleAt = _videoPosSampleUptimeMs;
        if (sampleAt <= 0L || _videoPaused) {
            return basePos;
        }
        long elapsed = Math.max(0L, SystemClock.uptimeMillis() - sampleAt);
        // Clamp extrapolation window so stale polls never drift far
        elapsed = Math.min(elapsed, 400L);
        long est = basePos + Math.round(elapsed * _videoPlaybackRate);
        if (_videoDurationMs > 0L && est > _videoDurationMs) {
            est = _videoDurationMs;
        }
        return est;
    }

    public long getVideoDurationMs() { return _videoDurationMs; }
    public long getVideoBufferedEndMs() { return _videoBufferedEndMs; }
    public boolean isVideoPaused() { return _videoPaused; }
    public boolean isVideoLive() { return _videoIsLive; }
    public float getVideoPlaybackRate() { return _videoPlaybackRate; }
    public int getActiveVideoWidth() { return _videoWidth; }
    public int getActiveVideoHeight() { return _videoHeight; }

    // ==================== MSE Tee + Twin Lookahead Bridge & Zero-Copy Frame Lock ====================

    private void installDocumentStartMseTee(WebView webView) {
        try {
            Class<?> featCls = Class.forName("androidx.webkit.WebViewFeature");
            Method isSupported = featCls.getMethod("isFeatureSupported", String.class);
            Boolean supported = (Boolean) isSupported.invoke(null, "DOCUMENT_START_SCRIPT");
            if (Boolean.TRUE.equals(supported)) {
                Class<?> compatCls = Class.forName("androidx.webkit.WebViewCompat");
                Method addJs = compatCls.getMethod("addDocumentStartJavaScript", WebView.class, String.class, Set.class);
                addJs.invoke(null, webView, DOCUMENT_START_MSE_TEE_JS, Collections.singleton("*"));
                Log.i(TAG, "Installed Document-Start MSE Tee via androidx.webkit.WebViewCompat!");
                return;
            }
        } catch (Throwable t) {
            Log.w(TAG, "WebViewCompat.addDocumentStartJavaScript unavailable (will inject onPageStarted): " + t.getMessage());
        }
    }

    public void startTwinLookahead() {
        if (_released) return;
        _twinLookaheadFailed = false;
        _twinLastError = "";
        _twinAvailAheadMs = 0L;
        _twinFrameCount = 0L;
        _twinLookaheadActive = true;
        synchronized (_twinFrameLock) {
            _twinHasNewFrame = false;
            _twinReadyIndex = -1;
            _twinLockedTimestampMs = -1L;
        }
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            _webView.evaluateJavascript(
                    "if(!window.__q2d3dMseInstalled){" + DOCUMENT_START_MSE_TEE_JS + "} if(window.__q2d3dStartTwinLookahead){window.__q2d3dStartTwinLookahead();}",
                    null);
        });
    }

    public void seekTwinLookaheadToMain() {
        if (_released) return;
        _twinLookaheadFailed = false;
        _twinLastError = "";
        _twinLookaheadActive = true;
        synchronized (_twinFrameLock) {
            _twinHasNewFrame = false;
            _twinReadyIndex = -1;
            _twinLockedTimestampMs = -1L;
        }
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            _webView.evaluateJavascript(
                    "if(window.__q2d3dSeekTwinToMain){window.__q2d3dSeekTwinToMain();}else if(window.__q2d3dStartTwinLookahead){window.__q2d3dStartTwinLookahead();}",
                    null);
        });
    }

    public void stopTwinLookahead() {
        _twinLookaheadActive = false;
        _twinDecodeInFlight.set(false);
        if (_twinDecodeHandler != null) {
            _twinDecodeHandler.removeCallbacksAndMessages(null);
        }
        synchronized (_twinFrameLock) {
            _twinHasNewFrame = false;
            _twinReadyIndex = -1;
        }
        if (_released) return;
        _uiHandler.post(() -> {
            if (_released || _webView == null) return;
            try {
                _webView.evaluateJavascript("if(window.__q2d3dStopTwinLookahead){window.__q2d3dStopTwinLookahead();}", null);
            } catch (Throwable ignored) {}
        });
    }

    private int pickTwinWriteIndexLocked() {
        for (int i = 0; i < 3; i++) {
            if (i != _twinReadIndex && i != _twinReadyIndex) {
                _twinWriteIndex = i;
                return i;
            }
        }
        return _twinWriteIndex;
    }

    private final class QuestPrebakeBridge {
        @JavascriptInterface
        public boolean isTwinWanted() {
            return !_released && _twinLookaheadActive;
        }

        @JavascriptInterface
        public void onLookaheadReset() {
            _twinResetVersion++;
            _twinLookaheadFailed = false;
            synchronized (_twinFrameLock) {
                _twinHasNewFrame = false;
                _twinReadyIndex = -1;
                _twinLockedTimestampMs = -1L;
            }
            Log.i(TAG, "Twin lookahead self-healed / reset (version=" + _twinResetVersion + ")");
        }

        @JavascriptInterface
        public boolean isLookaheadBusy() {
            if (_released || !_twinLookaheadActive || _twinDecodeInFlight.get()) {
                return true;
            }
            synchronized (_twinFrameLock) {
                return _twinHasNewFrame;
            }
        }

        @JavascriptInterface
        public void onLookaheadFrame(final long timestampMs, final String base64Jpeg, final long availAheadMs) {
            if (_released || !_twinLookaheadActive || base64Jpeg == null || base64Jpeg.isEmpty()) {
                return;
            }
            _twinAvailAheadMs = Math.max(0L, availAheadMs);
            if (!_twinDecodeInFlight.compareAndSet(false, true)) {
                return;
            }
            if (_twinDecodeHandler == null) {
                _twinDecodeInFlight.set(false);
                return;
            }
            _twinDecodeHandler.post(() -> {
                try {
                    if (_released || !_twinLookaheadActive) return;
                    byte[] jpeg = Base64.decode(base64Jpeg, Base64.DEFAULT);
                    Bitmap bmp = BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length);
                    if (bmp == null) return;

                    Bitmap scaled = bmp;
                    if (bmp.getWidth() != TWIN_WIDTH || bmp.getHeight() != TWIN_HEIGHT) {
                        scaled = Bitmap.createScaledBitmap(bmp, TWIN_WIDTH, TWIN_HEIGHT, true);
                        bmp.recycle();
                    }

                    scaled.getPixels(_twinPixelScratch, 0, TWIN_WIDTH, 0, 0, TWIN_WIDTH, TWIN_HEIGHT);
                    scaled.recycle();

                    // Convert ARGB ints to upright bottom-up RGBA8888 bytes for Unity Texture2D.LoadRawTextureData
                    int dstOffset = 0;
                    for (int dstY = 0; dstY < TWIN_HEIGHT; dstY++) {
                        int srcRow = (TWIN_HEIGHT - 1 - dstY) * TWIN_WIDTH;
                        for (int x = 0; x < TWIN_WIDTH; x++) {
                            int argb = _twinPixelScratch[srcRow + x];
                            _twinRgbaScratch[dstOffset++] = (byte) ((argb >> 16) & 0xFF);
                            _twinRgbaScratch[dstOffset++] = (byte) ((argb >> 8) & 0xFF);
                            _twinRgbaScratch[dstOffset++] = (byte) (argb & 0xFF);
                            _twinRgbaScratch[dstOffset++] = (byte) 0xFF;
                        }
                    }

                    ByteBuffer targetBuf;
                    int writeIdx;
                    synchronized (_twinFrameLock) {
                        writeIdx = pickTwinWriteIndexLocked();
                        targetBuf = _twinBuffers[writeIdx];
                    }
                    if (targetBuf != null) {
                        targetBuf.clear();
                        targetBuf.put(_twinRgbaScratch);
                        synchronized (_twinFrameLock) {
                            _twinTimestampsMs[writeIdx] = timestampMs;
                            _twinReadyIndex = writeIdx;
                            _twinHasNewFrame = true;
                            _twinFrameCount++;
                        }
                    }
                } catch (Throwable t) {
                    Log.w(TAG, "Twin lookahead decode error: " + t.getMessage());
                } finally {
                    _twinDecodeInFlight.set(false);
                }
            });
        }

        @JavascriptInterface
        public void onLookaheadError(final String message) {
            _twinLastError = message != null ? message : "Twin lookahead error";
            _twinLookaheadFailed = true;
            _twinLookaheadActive = false;
            Log.w(TAG, "Twin lookahead reported error: " + _twinLastError);
        }
    }

    public ByteBuffer lockLatestLookaheadFrame() {
        synchronized (_twinFrameLock) {
            if (!_twinHasNewFrame || _twinReadyIndex < 0 || _twinBuffers[_twinReadyIndex] == null) {
                return null;
            }
            _twinReadIndex = _twinReadyIndex;
            _twinLockedTimestampMs = _twinTimestampsMs[_twinReadIndex];
            _twinHasNewFrame = false;
            return _twinBuffers[_twinReadIndex];
        }
    }

    public void unlockLatestLookaheadFrame() {
        synchronized (_twinFrameLock) {
            _twinReadIndex = -1;
        }
    }

    public long getLockedLookaheadTimestampMs() {
        synchronized (_twinFrameLock) {
            return _twinLockedTimestampMs;
        }
    }

    public int getTwinWidth() { return TWIN_WIDTH; }
    public int getTwinHeight() { return TWIN_HEIGHT; }
    public boolean isTwinLookaheadActive() { return _twinLookaheadActive; }
    public boolean hasTwinLookaheadFailed() { return _twinLookaheadFailed; }
    public String getTwinLastError() { return _twinLastError; }
    public long getTwinAvailAheadMs() { return _twinAvailAheadMs; }
    public long getTwinFrameCount() { return _twinFrameCount; }
    public int getTwinResetVersion() { return _twinResetVersion; }

    // ==================== Zero-Copy Frame Lock API (called from Unity Update) ====================

    public void setPairedDepthEnabled(boolean enabled) {
        boolean wasEnabled = _pairedDepthEnabled;
        _pairedDepthEnabled = enabled;
        if (enabled && !wasEnabled) {
            _pboPendingDepthFrameId = -1L;
        }
    }

    public boolean isPairedDepthSupported() {
        return !_usingSoftwareFallback && _fboId != 0;
    }

    public ByteBuffer lockLatestFrame() {
        synchronized (_frameLock) {
            if (!_hasNewFrame || _readyIndex < 0 || _buffers[_readyIndex] == null) {
                return null;
            }
            _readIndex = _readyIndex;
            _lockedFrameVideoPosMs = _bufferVideoPosMs[_readIndex];
            boolean bufHasNewerDepth = _bufferHasDepth[_readIndex]
                    && _depthBuffers[_readIndex] != null
                    && _bufferDepthSeqs[_readIndex] > _lastDeliveredDepthSeq;
            _lockedDepthBuffer = bufHasNewerDepth ? _depthBuffers[_readIndex] : null;
            _lockedFrameHasDepth = _lockedDepthBuffer != null;
            if (_lockedFrameHasDepth) {
                _lastDeliveredDepthSeq = _bufferDepthSeqs[_readIndex];
            }
            _lockedDepthWidth = _lockedFrameHasDepth ? _depthBufferWidth : 0;
            _lockedDepthHeight = _lockedFrameHasDepth ? _depthBufferHeight : 0;
            _hasNewFrame = false;
            return _buffers[_readIndex];
        }
    }

    /**
     * Non-blocking zero-copy acquisition of any LiteRT paired depth map that finished asynchronously
     * after renderLatestFrame() published the browser RGB frame. Guarantees 100% delivery up to 60+ FPS!
     */
    public ByteBuffer lockAsyncPairedDepth() {
        if (!_pairedDepthEnabled || _released || _usingSoftwareFallback) {
            return null;
        }
        QuestLiteRTDepthEngine depthEngine = QuestLiteRTDepthEngine.getInstance();
        if (depthEngine == null || !depthEngine.isInitialized()) {
            return null;
        }
        long afterSeq;
        synchronized (_frameLock) {
            afterSeq = _lastDeliveredDepthSeq;
        }
        ByteBuffer buf = depthEngine.lockNewPairedDepth(afterSeq);
        if (buf == null) {
            return null;
        }
        long seq = depthEngine.getLockedPairedDepthSeq();
        int dw = depthEngine.getLockedPairedDepthWidth();
        int dh = depthEngine.getLockedPairedDepthHeight();
        synchronized (_frameLock) {
            if (seq > _lastDeliveredDepthSeq) {
                _lastDeliveredDepthSeq = seq;
            }
            _asyncDepthWidth = dw;
            _asyncDepthHeight = dh;
        }
        return buf;
    }

    public int getAsyncDepthWidth() {
        synchronized (_frameLock) {
            return _asyncDepthWidth;
        }
    }

    public int getAsyncDepthHeight() {
        synchronized (_frameLock) {
            return _asyncDepthHeight;
        }
    }

    public void unlockAsyncPairedDepth() {
        QuestLiteRTDepthEngine depthEngine = QuestLiteRTDepthEngine.getInstance();
        if (depthEngine != null) {
            depthEngine.unlockPairedDepth();
        }
    }

    public ByteBuffer getLockedDepthBuffer() {
        synchronized (_frameLock) {
            if (_readIndex < 0 || !_lockedFrameHasDepth) {
                return null;
            }
            return _lockedDepthBuffer;
        }
    }

    public int getLockedDepthWidth() {
        synchronized (_frameLock) {
            return _lockedDepthWidth;
        }
    }

    public int getLockedDepthHeight() {
        synchronized (_frameLock) {
            return _lockedDepthHeight;
        }
    }

    public long getLockedFrameVideoPosMs() {
        synchronized (_frameLock) {
            return _lockedFrameVideoPosMs;
        }
    }

    public void unlockLatestFrame() {
        synchronized (_frameLock) {
            _readIndex = -1;
            _lockedFrameHasDepth = false;
            _lockedDepthBuffer = null;
        }
    }

    public int getWidth() { return _width; }
    public int getHeight() { return _height; }
    public boolean isReady() { return _isReady; }
    public boolean isLoading() { return _isLoading; }
    public int getLoadProgress() { return _loadProgress; }
    public boolean canGoBack() { return _canGoBack; }
    public boolean canGoForward() { return _canGoForward; }
    public boolean isFullscreenVideo() { return _isFullscreenVideo; }
    public boolean isDesktopMode() { return _desktopMode; }
    public String getCurrentUrl() { return _currentUrl; }
    public String getPageTitle() { return _pageTitle; }
    public String getLastError() { return _lastError; }
    public long getFrameCounter() {
        synchronized (_frameLock) {
            return _frameCounter;
        }
    }

    private void releaseOnUiThread() {
        cancelPendingWebViewPause();
        _uiHandler.removeCallbacks(_softwareCaptureTicker);
        _uiHandler.removeCallbacks(_videoTelemetryTicker);
        _uiHandler.removeCallbacks(_youtubeWatchdogTicker);
        try {
            stopTwinLookahead();
            hideCustomFullscreenViewInternal();
            if (_webView != null) {
                // Immediately silence & tear down active HTML5 media + WebAudio BEFORE pausing/destroying WebView
                try {
                    _webView.evaluateJavascript(
                            "(function(){" +
                            "function k(r){try{" +
                            "  var m=r.querySelectorAll('video,audio');" +
                            "  for(var i=0;i<m.length;i++){try{m[i].muted=true;m[i].pause();m[i].srcObject=null;m[i].removeAttribute('src');m[i].load();}catch(e){}}" +
                            "  var all=r.querySelectorAll('*');" +
                            "  for(var x=0;x<all.length;x++){try{if(all[x].shadowRoot)k(all[x].shadowRoot);}catch(e){}}" +
                            "  var f=r.querySelectorAll('iframe');" +
                            "  for(var j=0;j<f.length;j++){try{if(f[j].contentDocument)k(f[j].contentDocument);}catch(e){}}" +
                            "}catch(e){}}" +
                            "k(document);" +
                            "try{if(window.__q2d3dAudioCtx){window.__q2d3dAudioCtx.close();window.__q2d3dAudioCtx=null;}}catch(e){}" +
                            "})();",
                            null);
                } catch (Throwable ignored) {}
                _webView.stopLoading();
                // Navigate to about:blank BEFORE onPause/pauseTimers so Chromium immediately drops active media pipelines
                _webView.loadUrl("about:blank");
                _webView.onPause();
                _webView.pauseTimers();
                ViewGroup parent = (ViewGroup) _webView.getParent();
                if (parent != null) parent.removeView(_webView);
                _webView.destroy();
                _webView = null;
            }
            if (_defaultVideoPoster != null && !_defaultVideoPoster.isRecycled()) {
                _defaultVideoPoster.recycle();
                _defaultVideoPoster = null;
            }
            if (_usingSoftwareFallback && _rootContainer != null && _rootContainer.getParent() instanceof ViewGroup) {
                ((ViewGroup) _rootContainer.getParent()).removeView(_rootContainer);
            }
            _rootContainer = null;
            _fullscreenContainer = null;
            if (_presentation != null) {
                _presentation.dismiss();
                _presentation = null;
            }
            if (_virtualDisplay != null) {
                _virtualDisplay.release();
                _virtualDisplay = null;
            }
            if (_fallbackBitmap != null) {
                _fallbackBitmap.recycle();
                _fallbackBitmap = null;
            }
            _fallbackCanvas = null;
        } catch (Throwable ignored) {}
    }

    public void release() {
        if (_released) return;
        _released = true;
        _isPaused = true;

        if (_application != null && _lifecycleCallbacks != null) {
            try {
                _application.unregisterActivityLifecycleCallbacks(_lifecycleCallbacks);
            } catch (Throwable ignored) {}
            _lifecycleCallbacks = null;
        }

        if (Looper.myLooper() == Looper.getMainLooper()) {
            releaseOnUiThread();
        } else {
            final CountDownLatch uiLatch = new CountDownLatch(1);
            boolean posted = _uiHandler.postAtFrontOfQueue(() -> {
                try {
                    releaseOnUiThread();
                } finally {
                    uiLatch.countDown();
                }
            });
            if (posted) {
                try {
                    uiLatch.await(1000, TimeUnit.MILLISECONDS);
                } catch (InterruptedException ignored) {
                    Thread.currentThread().interrupt();
                }
            }
        }

        if (_twinDecodeThread != null) {
            _twinDecodeThread.quitSafely();
        }

        if (_eglHandler != null) {
            _eglHandler.removeCallbacks(_pboFlushRunnable);
            _eglHandler.post(() -> {
                try {
                    if (_surface != null) {
                        _surface.release();
                        _surface = null;
                    }
                    if (_surfaceTexture != null) {
                        _surfaceTexture.release();
                        _surfaceTexture = null;
                    }
                    if (_pboIds[0] != 0 || _pboIds[1] != 0) GLES30.glDeleteBuffers(2, _pboIds, 0);
                    if (_depthPboIds[0] != 0 || _depthPboIds[1] != 0) GLES30.glDeleteBuffers(2, _depthPboIds, 0);
                    if (_depthFboTexId != 0) GLES20.glDeleteTextures(1, new int[]{ _depthFboTexId }, 0);
                    if (_depthFboId != 0) GLES20.glDeleteFramebuffers(1, new int[]{ _depthFboId }, 0);
                    if (_fboTexId != 0) GLES20.glDeleteTextures(1, new int[]{ _fboTexId }, 0);
                    if (_fboId != 0) GLES20.glDeleteFramebuffers(1, new int[]{ _fboId }, 0);
                    if (_oesTexId != 0) GLES20.glDeleteTextures(1, new int[]{ _oesTexId }, 0);
                    if (_glProgram != 0) GLES20.glDeleteProgram(_glProgram);
                    if (_eglDisplay != EGL14.EGL_NO_DISPLAY) {
                        EGL14.eglMakeCurrent(_eglDisplay, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_CONTEXT);
                        if (_eglSurface != EGL14.EGL_NO_SURFACE) EGL14.eglDestroySurface(_eglDisplay, _eglSurface);
                        if (_eglContext != EGL14.EGL_NO_CONTEXT) EGL14.eglDestroyContext(_eglDisplay, _eglContext);
                        EGL14.eglTerminate(_eglDisplay);
                    }
                } catch (Throwable ignored) {}
                if (_eglThread != null) {
                    _eglThread.quitSafely();
                }
            });
        }
    }

    private static boolean isYouTubeUrl(String url) {
        if (url == null || url.isEmpty()) return false;
        try {
            Uri uri = Uri.parse(url);
            String host = uri.getHost();
            if (host == null) return false;
            String lower = host.toLowerCase();
            return "m.youtube.com".equals(lower)
                    || "www.youtube.com".equals(lower)
                    || "youtube.com".equals(lower)
                    || "youtu.be".equals(lower);
        } catch (Throwable ignored) {
            return false;
        }
    }

    private static String enforceMobileYouTubeUrl(String url) {
        if (url == null || url.isEmpty()) return url;
        try {
            Uri uri = Uri.parse(url);
            String host = uri.getHost();
            if (host != null && ("youtube.com".equalsIgnoreCase(host) || "www.youtube.com".equalsIgnoreCase(host))) {
                return uri.buildUpon()
                        .scheme("https")
                        .authority("m.youtube.com")
                        .build()
                        .toString();
            }
        } catch (Throwable ignored) {}
        return url;
    }

    private static String normalizeUrl(String raw) {
        String trimmed = raw.trim();
        if (trimmed.isEmpty()) return "https://m.youtube.com";
        String lower = trimmed.toLowerCase();
        if (lower.startsWith("http://")) {
            return enforceMobileYouTubeUrl("https://" + trimmed.substring(7));
        }
        if (lower.startsWith("https://") || lower.startsWith("about:")) {
            return enforceMobileYouTubeUrl(trimmed);
        }
        // Looks like a domain or IP address (no spaces, has dot or localhost/port)
        if (!trimmed.contains(" ") && (trimmed.contains(".") || lower.startsWith("localhost"))) {
            return enforceMobileYouTubeUrl("https://" + trimmed);
        }
        return "https://www.google.com/search?q=" + Uri.encode(trimmed);
    }

    private static String escapeJsString(String s) {
        StringBuilder sb = new StringBuilder(s.length() + 16);
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            switch (c) {
                case '\\': sb.append("\\\\"); break;
                case '\'': sb.append("\\'"); break;
                case '"': sb.append("\\\""); break;
                case '\n': sb.append("\\n"); break;
                case '\r': sb.append("\\r"); break;
                default: sb.append(c); break;
            }
        }
        return sb.toString();
    }

    private static int buildProgram(String vsSrc, String fsSrc) {
        int vs = compileShader(GLES20.GL_VERTEX_SHADER, vsSrc);
        int fs = compileShader(GLES20.GL_FRAGMENT_SHADER, fsSrc);
        int prog = GLES20.glCreateProgram();
        GLES20.glAttachShader(prog, vs);
        GLES20.glAttachShader(prog, fs);
        GLES20.glLinkProgram(prog);
        GLES20.glDeleteShader(vs);
        GLES20.glDeleteShader(fs);
        return prog;
    }

    private static int compileShader(int type, String src) {
        int shader = GLES20.glCreateShader(type);
        GLES20.glShaderSource(shader, src);
        GLES20.glCompileShader(shader);
        return shader;
    }
}
