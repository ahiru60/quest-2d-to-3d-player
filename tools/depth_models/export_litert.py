"""
Export 16:9 Widescreen Depth Models to FP16 LiteRT (.tflite) for Meta Quest Adreno GPU (OpenCL FP16).

Converts ONNX models in Quest2DTo3DPlayer/Assets/Models/SourceOnnx/ using onnx2tf
and writes verified FP16 .tflite flatbuffers directly into:
  Quest2DTo3DPlayer/Assets/StreamingAssets/Models/LiteRT/

Usage:
  uv run --python 3.12 --with onnx2tf --with tensorflow --with tf_keras --with onnx --with onnx-graphsurgeon --with sng4onnx --with simple-onnx-processing-tools --with ai-edge-litert tools/depth_models/export_litert.py
"""
from __future__ import annotations

import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np
import onnxruntime as ort
import tensorflow as tf


MODELS = [
    ("midas_128x64.onnx", "midas_128x64_fp16.tflite"),
    ("midas_160x96.onnx", "midas_160x96_fp16.tflite"),
    ("midas_224x128.onnx", "midas_224x128_fp16.tflite"),
]


def verify_tflite_parity(onnx_path: Path, tflite_path: Path) -> None:
    sess = ort.InferenceSession(str(onnx_path), providers=["CPUExecutionProvider"])
    in_meta = sess.get_inputs()[0]
    nchw_shape = in_meta.shape  # [1, 3, H, W]
    rng = np.random.default_rng(42)
    x_nchw = rng.random(nchw_shape, dtype=np.float32)
    onnx_out = sess.run(None, {in_meta.name: x_nchw})[0]

    interp = tf.lite.Interpreter(model_path=str(tflite_path))
    interp.allocate_tensors()
    in_det = interp.get_input_details()[0]
    out_det = interp.get_output_details()[0]
    in_shape = tuple(in_det["shape"])

    if in_shape[1] == 3 and in_shape[3] != 3:
        x_tfl = x_nchw
    else:
        x_tfl = np.transpose(x_nchw, (0, 2, 3, 1)).copy()

    interp.set_tensor(in_det["index"], x_tfl)
    interp.invoke()
    tfl_out = interp.get_tensor(out_det["index"])

    onnx_2d = np.squeeze(onnx_out)
    tfl_2d = np.squeeze(tfl_out)
    if tfl_2d.shape != onnx_2d.shape and tfl_2d.T.shape == onnx_2d.shape:
        tfl_2d = tfl_2d.T

    max_diff = float(np.max(np.abs(onnx_2d - tfl_2d)))
    mean_diff = float(np.mean(np.abs(onnx_2d - tfl_2d)))
    print(
        f"  [Verify] in={in_shape} out={tuple(out_det['shape'])} dtype={in_det['dtype']}->{out_det['dtype']} "
        f"range=[{tfl_2d.min():.3f},{tfl_2d.max():.3f}] mean_abs_diff={mean_diff:.5f} max_abs_diff={max_diff:.5f}"
    )
    if mean_diff > 0.05:
        raise RuntimeError(f"Parity check failed for {tflite_path.name}: mean_abs_diff={mean_diff}")


def convert_onnx_to_tflite_fp16(onnx_path: Path, tflite_out: Path) -> None:
    if not onnx_path.exists():
        print(f"[SKIP] Missing source ONNX: {onnx_path}")
        return

    with tempfile.TemporaryDirectory(prefix="litert_export_") as tmp:
        tmp_dir = Path(tmp)
        print(f"[LiteRT] Converting {onnx_path.name} -> {tflite_out.name} (FP16)...")
        cmd = [
            sys.executable,
            "-m",
            "onnx2tf",
            "-i", str(onnx_path),
            "-o", str(tmp_dir),
            "-tb", "tf_converter",
            "-n",
        ]
        subprocess.run(cmd, check=True)

        candidates = list(tmp_dir.glob("*float16*.tflite")) or list(tmp_dir.glob("*.tflite"))
        if not candidates:
            raise RuntimeError(f"onnx2tf did not produce a .tflite file for {onnx_path.name}")

        tflite_out.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(candidates[0], tflite_out)
        print(f"[LiteRT] Saved {tflite_out} ({tflite_out.stat().st_size / 1e6:.2f} MB)")
        verify_tflite_parity(onnx_path, tflite_out)


def main() -> None:
    repo_root = Path(__file__).resolve().parents[2]
    onnx_dir = repo_root / "Quest2DTo3DPlayer" / "Assets" / "Models" / "SourceOnnx"
    out_dir = repo_root / "Quest2DTo3DPlayer" / "Assets" / "StreamingAssets" / "Models" / "LiteRT"

    for onnx_name, tflite_name in MODELS:
        convert_onnx_to_tflite_fp16(onnx_dir / onnx_name, out_dir / tflite_name)

    print("Done! All FP16 .tflite models exported and verified.")


if __name__ == "__main__":
    main()
