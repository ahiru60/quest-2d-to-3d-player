"""
Export Ultra-Fast 60 Hz 16:9 Widescreen Depth Estimation Models for Meta Quest 3 Standalone:
  1. MiDaS Small 128x96  (12,288 px — 60-72 Hz Turbo CNN)
  2. MiDaS Small 160x96  (15,360 px — 50-60 Hz Balanced CNN)
  3. Depth Anything V2 Small 140x84 (10x6 = 60 ViT tokens — 5.8x faster attention than 224x126!)
  4. Depth Anything V2 Small 168x98 (12x7 = 84 ViT tokens — 2.9x faster attention, sharp 16:9 ViT-S)

Uses robust mean +/- 2.2*std normalization to prevent per-frame depth pumping.
"""
from __future__ import annotations

from pathlib import Path
import torch
import torch.nn as nn


class NormalizedDepthWrapper(nn.Module):
    def __init__(self, backbone: nn.Module, is_hf_da2: bool = False):
        super().__init__()
        self.backbone = backbone
        self.is_hf_da2 = is_hf_da2
        self.register_buffer("mean", torch.tensor([0.485, 0.456, 0.406]).view(1, 3, 1, 1))
        self.register_buffer("std", torch.tensor([0.229, 0.224, 0.225]).view(1, 3, 1, 1))

    def forward(self, rgb: torch.Tensor) -> torch.Tensor:
        x = (rgb - self.mean) / self.std
        depth = self.backbone(pixel_values=x).predicted_depth if self.is_hf_da2 else self.backbone(x)
        if depth.dim() == 3:
            depth = depth.unsqueeze(1)
        # FP16-safe scaling & L1 MAD normalization (immune to Adreno OpenCL FP16 overflow & 1e-6 underflow!).
        # MiDaS_small raw values are 0..2500; scaling by 1/4096 (exact power-of-2 in FP16) keeps even a
        # 28,672-pixel (224x128) sum well below FP16 max (65504) and avoids squaring completely.
        d = depth * (1.0 / 4096.0)
        d_mean = d.mean(dim=(2, 3), keepdim=True)
        d_mad = torch.abs(d - d_mean).mean(dim=(2, 3), keepdim=True)
        half_span = torch.clamp(2.55 * d_mad, min=0.004)
        return torch.clamp((d - (d_mean - half_span)) / (2.0 * half_span), 0.0, 1.0)


def export_onnx(wrapped: nn.Module, w: int, h: int, out_path: Path) -> None:
    dummy = torch.rand(1, 3, h, w, dtype=torch.float32)
    print(f"Exporting {out_path.name} ({w}x{h})...")
    torch.onnx.export(
        wrapped,
        (dummy,),
        str(out_path),
        export_params=True,
        opset_version=17,
        do_constant_folding=True,
        input_names=["rgb"],
        output_names=["depth"],
        dynamo=False,
    )
    print(f"Saved {out_path} ({out_path.stat().st_size / 1e6:.2f} MB)")


def main() -> None:
    out_dir = Path("d:/1. Study/Projects/2d to 3d player/Quest2DTo3DPlayer/Assets/Models/SourceOnnx")
    out_dir.mkdir(parents=True, exist_ok=True)

    midas = torch.hub.load("intel-isl/MiDaS", "MiDaS_small", trust_repo=True).eval()
    midas_wrapped = NormalizedDepthWrapper(midas, is_hf_da2=False).eval()
    # MiDaS Small requires dims divisible by 32:
    export_onnx(midas_wrapped, 128, 64, out_dir / "midas_128x64.onnx")
    export_onnx(midas_wrapped, 160, 96, out_dir / "midas_160x96.onnx")
    export_onnx(midas_wrapped, 224, 128, out_dir / "midas_224x128.onnx")

    from transformers import AutoModelForDepthEstimation
    da2 = AutoModelForDepthEstimation.from_pretrained("depth-anything/Depth-Anything-V2-Small-hf").eval()
    da2_wrapped = NormalizedDepthWrapper(da2, is_hf_da2=True).eval()
    # Depth Anything V2 requires dims divisible by 14:
    export_onnx(da2_wrapped, 224, 126, out_dir / "dav2_224x126.onnx")
    export_onnx(da2_wrapped, 392, 224, out_dir / "dav2_392x224.onnx")


if __name__ == "__main__":
    main()
