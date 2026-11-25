"""
Export & Quantize Depth Estimation Models for Meta Quest Standalone (Unity Inference Engine / Sentis & ONNX Runtime).

Supports:
  1. Depth Anything V2 Small (depth-anything/Depth-Anything-V2-Small-hf)
     - Multiple-of-14 resolution (default: 280x280 for Quest 2/3, 336x336 for Quest 3 high-quality)
     - Outputs normalized inverse depth [1, 1, H, W] in [0, 1] directly inside the ONNX graph
       so the Quest shader needs zero min/max CPU readback!
  2. MiDaS v2.1 Small (Intel/MiDaS via torch.hub)
     - Default 256x256 CNN (EfficientNet-Lite3), ultra-fast on mobile chipsets
     - Outputs normalized inverse depth [1, 1, H, W] in [0, 1]

Usage:
  uv run export_models.py --models midas depth_anything_v2 --size-da2 280 --fp16 --out ../../Quest2DTo3DPlayer/Assets/Models
"""

from __future__ import annotations

import argparse
from pathlib import Path

import onnx
import torch
import torch.nn as nn


class NormalizedDepthWrapper(nn.Module):
    """
    Wraps a monocular depth model so that:
      - Input is NCHW float32 RGB in [0, 1] (directly matching Unity Sentis TextureConverter.ToTensor!)
      - ImageNet normalization happens inside the ONNX graph
      - Output is [1, 1, H, W] normalized to [0, 1] (near = 1.0, far = 0.0)
        using per-frame min/max + epsilon, avoiding any GPU->CPU readback on Quest.
    """

    def __init__(self, backbone: nn.Module, is_hf_depth_anything: bool = False):
        super().__init__()
        self.backbone = backbone
        self.is_hf_depth_anything = is_hf_depth_anything
        self.register_buffer("mean", torch.tensor([0.485, 0.456, 0.406]).view(1, 3, 1, 1))
        self.register_buffer("std", torch.tensor([0.229, 0.224, 0.225]).view(1, 3, 1, 1))

    def forward(self, rgb: torch.Tensor) -> torch.Tensor:
        x = (rgb - self.mean) / self.std
        if self.is_hf_depth_anything:
            depth = self.backbone(pixel_values=x).predicted_depth  # [1, H, W]
        else:
            depth = self.backbone(x)  # [1, H, W]

        if depth.dim() == 3:
            depth = depth.unsqueeze(1)  # [1, 1, H, W]

        # Normalize per-frame inverse depth to [0, 1]
        d_min = depth.amin(dim=(2, 3), keepdim=True)
        d_max = depth.amax(dim=(2, 3), keepdim=True)
        depth_norm = (depth - d_min) / (d_max - d_min + 1e-6)
        return depth_norm


def convert_to_fp16(input_path: Path, output_path: Path) -> None:
    from onnxconverter_common import float16

    model = onnx.load(str(input_path))
    model_fp16 = float16.convert_float_to_float16(
        model,
        keep_io_types=True,  # Keep float32 I/O for seamless Unity Sentis RenderTexture interop
    )
    onnx.save(model_fp16, str(output_path))
    print(f"[FP16] Saved: {output_path} ({output_path.stat().st_size / 1e6:.2f} MB)")


def export_depth_anything_v2(out_dir: Path, size: int, fp16: bool) -> None:
    if size % 14 != 0:
        raise ValueError(f"Depth Anything V2 input size must be a multiple of 14 (got {size}). Try 280 or 336.")

    from transformers import AutoModelForDepthEstimation

    model_id = "depth-anything/Depth-Anything-V2-Small-hf"
    print(f"[DAv2] Loading {model_id}...")
    hf_model = AutoModelForDepthEstimation.from_pretrained(model_id).eval()
    wrapped = NormalizedDepthWrapper(hf_model, is_hf_depth_anything=True).eval()

    dummy = torch.rand(1, 3, size, size, dtype=torch.float32)
    fp32_path = out_dir / f"depth_anything_v2_small_{size}.onnx"

    print(f"[DAv2] Exporting ONNX ({size}x{size}) -> {fp32_path}")
    torch.onnx.export(
        wrapped,
        (dummy,),
        str(fp32_path),
        export_params=True,
        opset_version=17,
        do_constant_folding=True,
        input_names=["rgb"],
        output_names=["depth"],
        dynamo=False,
    )
    print(f"[DAv2] Saved: {fp32_path} ({fp32_path.stat().st_size / 1e6:.2f} MB)")

    if fp16:
        fp16_path = out_dir / f"depth_anything_v2_small_{size}_fp16.onnx"
        convert_to_fp16(fp32_path, fp16_path)


def export_midas_small(out_dir: Path, size: int, fp16: bool) -> None:
    print("[MiDaS] Loading MiDaS_small via torch.hub...")
    midas = torch.hub.load("intel-isl/MiDaS", "MiDaS_small", trust_repo=True).eval()
    wrapped = NormalizedDepthWrapper(midas, is_hf_depth_anything=False).eval()

    dummy = torch.rand(1, 3, size, size, dtype=torch.float32)
    fp32_path = out_dir / f"midas_small_{size}.onnx"

    print(f"[MiDaS] Exporting ONNX ({size}x{size}) -> {fp32_path}")
    torch.onnx.export(
        wrapped,
        (dummy,),
        str(fp32_path),
        export_params=True,
        opset_version=17,
        do_constant_folding=True,
        input_names=["rgb"],
        output_names=["depth"],
        dynamo=False,
    )
    print(f"[MiDaS] Saved: {fp32_path} ({fp32_path.stat().st_size / 1e6:.2f} MB)")

    if fp16:
        fp16_path = out_dir / f"midas_small_{size}_fp16.onnx"
        convert_to_fp16(fp32_path, fp16_path)


def main() -> None:
    parser = argparse.ArgumentParser(description="Export depth models to ONNX for Meta Quest / Unity Sentis.")
    parser.add_argument(
        "--models",
        nargs="+",
        choices=["midas", "depth_anything_v2"],
        default=["midas", "depth_anything_v2"],
        help="Which models to export.",
    )
    parser.add_argument("--size-midas", type=int, default=256, help="Input resolution for MiDaS Small (default: 256).")
    parser.add_argument(
        "--size-da2",
        type=int,
        default=280,
        help="Input resolution for Depth Anything V2 Small (multiple of 14; default: 280 for Quest, 336 for Quest 3).",
    )
    parser.add_argument("--fp16", action="store_true", help="Also emit FP16-quantized ONNX models.")
    parser.add_argument(
        "--out",
        type=Path,
        default=Path("../../Quest2DTo3DPlayer/Assets/Models"),
        help="Output directory for exported ONNX models.",
    )
    args = parser.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)

    if "midas" in args.models:
        export_midas_small(args.out, args.size_midas, args.fp16)
    if "depth_anything_v2" in args.models:
        export_depth_anything_v2(args.out, args.size_da2, args.fp16)

    print("Done! Drag the .onnx files in Unity (Assets/Models) into the DepthEstimator component.")


if __name__ == "__main__":
    main()
