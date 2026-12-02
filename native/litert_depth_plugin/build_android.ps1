param(
    [string]$NdkPath = $env:ANDROID_NDK_HOME,
    [string]$LiteRtSdkDir = "$PSScriptRoot\third_party\litert"
)

$ErrorActionPreference = "Stop"

if (-not $NdkPath -or -not (Test-Path $NdkPath)) {
    # Auto-detect Unity 6 bundled Android NDK if ANDROID_NDK_HOME is unset
    $unityNdk = "C:\Program Files\Unity\6000.4.4f1\Editor\Data\PlaybackEngines\AndroidPlayer\NDK"
    if (Test-Path $unityNdk) {
        $NdkPath = $unityNdk
    } else {
        throw "Android NDK not found. Set ANDROID_NDK_HOME or pass -NdkPath."
    }
}

if (-not (Test-Path "$LiteRtSdkDir\include\tensorflow\lite\c\c_api.h")) {
    throw "LiteRT headers not found at $LiteRtSdkDir. See native/litert_depth_plugin/README.md."
}

$buildDir = "$PSScriptRoot\build_arm64"
$toolchain = "$NdkPath\build\cmake\android.toolchain.cmake"

Write-Host "Building libdepth_litert.so (arm64-v8a) using NDK: $NdkPath"
cmake -S $PSScriptRoot -B $buildDir `
    -DCMAKE_TOOLCHAIN_FILE="$toolchain" `
    -DANDROID_ABI=arm64-v8a `
    -DANDROID_PLATFORM=android-29 `
    -DCMAKE_BUILD_TYPE=Release `
    -DLITERT_SDK_DIR="$LiteRtSdkDir"

cmake --build $buildDir --config Release --parallel

$unityPluginsDir = Resolve-Path "$PSScriptRoot\..\..\Quest2DTo3DPlayer\Assets" | ForEach-Object {
    Join-Path $_.Path "Plugins\Android\libs\arm64-v8a"
}
New-Item -ItemType Directory -Force -Path $unityPluginsDir | Out-Null

Copy-Item "$buildDir\libdepth_litert.so" "$unityPluginsDir\libdepth_litert.so" -Force
Get-ChildItem "$LiteRtSdkDir\jni\arm64-v8a\*.so" | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $unityPluginsDir $_.Name) -Force
}

Write-Host "Done! Copied libdepth_litert.so and LiteRT runtime libs to: $unityPluginsDir"
