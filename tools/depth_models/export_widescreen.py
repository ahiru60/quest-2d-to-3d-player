"""
Export 16:9 Widescreen Depth Estimation Models (MiDaS Small 160x96, MiDaS Small 224x128, Depth Anything V2 Small 224x126)
for 30-60 Hz Meta Quest Standalone inference with zero aspect-ratio distortion.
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
        d_min = depth.amin(dim=(2, 3), keepdim=True)
        d_max = depth.amax(dim=(2, 3), keepdim=True)
        return (depth - d_min) / (d_max - d_min + 1e-6)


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
    # 160x96 = 15,360 px (4.3x fewer FLOPs than 256x256, 1.67:1 widescreen)
    # 224x128 = 28,672 px (2.3x fewer FLOPs than 256x256, exact 16:9 widescreen)
    export_onnx(midas_wrapped, 160, 96, out_dir / "midas_160x96.onnx")
    export_onnx(midas_wrapped, 224, 128, out_dir / "midas_224x128.onnx")

    from transformers import AutoModelForDepthEstimation
    da2 = AutoModelForDepthEstimation.from_pretrained("depth-anything/Depth-Anything-V2-Small-hf").eval()
    da2_wrapped = NormalizedDepthWrapper(da2, is_hf_da2=True).eval()
    # Depth Anything V2 requires dims divisible by 14:
    # 224x126 = 16x9 patches of 14 (EXACT 16:9 widescreen, 2.8x fewer FLOPs than 280x280!)
    export_onnx(da2_wrapped, 224, 126, out_dir / "dav2_224x126.onnx")


if __name__ == "__main__":
    main()
