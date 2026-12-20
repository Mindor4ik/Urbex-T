#!/usr/bin/env python3
"""Stage 2 ONNX trainer for Urbex-T satellite candidate verification.

Reads labeled crops saved by ReconDatasetStore in:
  %LOCALAPPDATA%/UrbexT/recon-dataset/{positive,negative}/*.png (+ optional *.json sidecars)

Evaluation & training protocol:
  1. Freeze a spatially grouped 15% holdout test set (never used for training, epoch selection, T, or threshold).
  2. On the remaining 85%, run StratifiedGroupKFold(n_splits=5) grouped by ~150-170 m cells
     (round(lat/0.0015), round(lon/0.0025)); tiles without coordinates form singleton groups.
  3. Resize ONCE and FIRST with torch.nn.functional.interpolate(mode="bilinear", align_corners=False,
     antialias=False) to match C# ReconOnnxTensorHelper exactly, then apply augmentations (including
     RandomAffine translate up to 10%).
  4. Warm up head only for 3 epochs (lr=1e-3), then unfreeze backbone (backbone lr=1e-4, head lr=1e-3,
     AdamW + cosine). Keep all BatchNorm layers in eval() throughout training.
  5. Select best epoch per fold by val_loss (not AUC).
  6. Compute temperature T and threshold (max recall @ precision >= 0.85) strictly on out-of-fold
     8-way D4 TTA predictions matching OnnxReconScorer.cs.
  7. Report frozen 15% test metrics from the 5-fold ensemble, then train the exported model on all data
     for median(best_epochs) (pass --no-refit-all to export the 85% dev-only model instead).
  8. Re-save ONNX as a single file (save_as_external_data=False), clean .tmp/.tmp.data safely, write
     recon-model.json beside the model, and never delete an existing 2-file model before converting/replacing it.
"""

from __future__ import annotations

import argparse
import datetime as dt
import importlib.util
import inspect
import json
import math
import os
import random
import statistics
from pathlib import Path
from typing import Dict, List, Optional, Sequence, Tuple

import numpy as np
import onnx
import onnxruntime as ort
import timm
import torch
import torch.nn as nn
import torch.nn.functional as F
from PIL import Image
from sklearn.metrics import precision_recall_fscore_support, roc_auc_score
from sklearn.model_selection import StratifiedGroupKFold
from torch.utils.data import DataLoader, Dataset
from torchvision import transforms


IMAGENET_MEAN = (0.485, 0.456, 0.406)
IMAGENET_STD = (0.229, 0.224, 0.225)
TARGET_DATASET_SIZE = 1000
CELL_LAT_DEG = 0.0015  # ~167 m
CELL_LON_DEG = 0.0025  # ~150-170 m at mid-latitudes


def default_dataset_dir() -> Path:
    local_app_data = os.environ.get("LOCALAPPDATA")
    if local_app_data:
        return Path(local_app_data) / "UrbexT" / "recon-dataset"
    return Path.home() / ".local" / "share" / "UrbexT" / "recon-dataset"


def default_model_out() -> Path:
    local_app_data = os.environ.get("LOCALAPPDATA")
    if local_app_data:
        return Path(local_app_data) / "UrbexT" / "models" / "recon-model.onnx"
    return Path.home() / ".local" / "share" / "UrbexT" / "models" / "recon-model.onnx"


def seed_everything(seed: int) -> None:
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)
    if torch.cuda.is_available():
        torch.cuda.manual_seed_all(seed)


def make_spatial_group(lat: Optional[float], lon: Optional[float], unique_idx: int) -> str:
    if lat is None or lon is None or not math.isfinite(lat) or not math.isfinite(lon):
        return f"nogeo_{unique_idx}"
    if abs(lat) <= 0.001 and abs(lon) <= 0.001:
        return f"nogeo_{unique_idx}"
    return f"cell_{round(lat / CELL_LAT_DEG)}_{round(lon / CELL_LON_DEG)}"


def collect_samples(dataset_dir: Path) -> Tuple[List[Path], List[int], List[str]]:
    paths: List[Path] = []
    labels: List[int] = []
    groups: List[str] = []
    idx = 0

    for sub, lbl in (("positive", 1), ("negative", 0)):
        folder = dataset_dir / sub
        if not folder.exists():
            continue
        for p in sorted(folder.glob("*.png")):
            lat: Optional[float] = None
            lon: Optional[float] = None
            sidecar = p.with_suffix(".json")
            if sidecar.exists():
                try:
                    meta = json.loads(sidecar.read_text(encoding="utf-8"))
                    lat = float(meta.get("Lat", meta.get("lat"))) if meta.get("Lat", meta.get("lat")) is not None else None
                    lon = float(meta.get("Lon", meta.get("lon"))) if meta.get("Lon", meta.get("lon")) is not None else None
                except Exception:
                    lat, lon = None, None
            paths.append(p)
            labels.append(lbl)
            groups.append(make_spatial_group(lat, lon, idx))
            idx += 1

    return paths, labels, groups


def resize_matching_csharp(img_tensor: torch.Tensor, img_size: int) -> torch.Tensor:
    """Matches C# ReconOnnxTensorHelper.PreprocessBgraToNchw bilinear math without antialiasing."""
    if img_tensor.shape[-2] == img_size and img_tensor.shape[-1] == img_size:
        return img_tensor
    return F.interpolate(
        img_tensor.unsqueeze(0),
        size=(img_size, img_size),
        mode="bilinear",
        align_corners=False,
        antialias=False,
    ).squeeze(0)


def random_d4_tensor(x: torch.Tensor) -> torch.Tensor:
    k = random.randint(0, 3)
    if k:
        x = torch.rot90(x, k, dims=(1, 2))
    if random.random() < 0.5:
        x = torch.flip(x, dims=(2,))
    return x


def apply_d4_batch(x: torch.Tensor, d4_idx: int) -> torch.Tensor:
    """Applies one of the 8 D4 dihedral orientations matching C# MapD4Source 1-to-1."""
    t = d4_idx & 7
    if t == 0:
        return x
    out = torch.flip(x, dims=(3,)) if t >= 4 else x
    rot_k = -(t & 3) % 4
    if rot_k:
        out = torch.rot90(out, rot_k, dims=(2, 3))
    return out


class ReconCropDataset(Dataset):
    def __init__(
        self,
        paths: Sequence[Path],
        labels: Sequence[int],
        img_size: int,
        is_train: bool,
    ):
        self.paths = list(paths)
        self.labels = list(labels)
        self.img_size = img_size
        self.is_train = is_train
        self.normalize = transforms.Normalize(mean=IMAGENET_MEAN, std=IMAGENET_STD)
        self.color_jitter = transforms.ColorJitter(brightness=0.28, contrast=0.28, saturation=0.25, hue=0.05)
        self.affine = transforms.RandomAffine(degrees=0, translate=(0.10, 0.10), fill=0.0)

    def __len__(self) -> int:
        return len(self.paths)

    def __getitem__(self, idx: int) -> Tuple[torch.Tensor, torch.Tensor]:
        img = Image.open(self.paths[idx]).convert("RGB")
        arr = np.asarray(img, dtype=np.float32) / 255.0
        tensor = torch.from_numpy(arr).permute(2, 0, 1).contiguous()

        # Resize once and FIRST with bilinear/align_corners=False/antialias=False (exact C# parity)
        tensor = resize_matching_csharp(tensor, self.img_size)

        if self.is_train:
            tensor = random_d4_tensor(tensor)
            tensor = self.color_jitter(tensor).clamp(0.0, 1.0)
            tensor = self.normalize(tensor)
            # Affine shift after normalization so fill=0.0 maps to ImageNet mean
            tensor = self.affine(tensor)
        else:
            tensor = self.normalize(tensor)

        label = torch.tensor([float(self.labels[idx])], dtype=torch.float32)
        return tensor, label


def freeze_batchnorm_eval(model: nn.Module) -> None:
    """Keeps every BatchNorm layer in eval() mode throughout training."""
    for m in model.modules():
        if isinstance(m, (nn.BatchNorm1d, nn.BatchNorm2d, nn.BatchNorm3d, nn.SyncBatchNorm)):
            m.eval()


def split_backbone_and_head_params(model: nn.Module) -> Tuple[List[nn.Parameter], List[nn.Parameter]]:
    head_ids = set()
    classifier = getattr(model, "get_classifier", None)
    head_module = classifier() if callable(classifier) else None
    head_params: List[nn.Parameter] = []

    if isinstance(head_module, nn.Module):
        for p in head_module.parameters():
            head_ids.add(id(p))
            head_params.append(p)
    elif isinstance(head_module, nn.Parameter):
        head_ids.add(id(head_module))
        head_params.append(head_module)

    backbone_params = [p for p in model.parameters() if id(p) not in head_ids]
    if not head_params:
        # Safe fallback if a custom timm arch exposes classifier differently
        return [], list(model.parameters())
    return backbone_params, head_params


def create_model(arch: str, device: torch.device) -> nn.Module:
    return timm.create_model(arch, pretrained=True, num_classes=1).to(device)


class TemperatureScaledClassifier(nn.Module):
    def __init__(self, backbone: nn.Module, temperature: float):
        super().__init__()
        self.backbone = backbone
        self.register_buffer("temperature", torch.tensor([float(temperature)], dtype=torch.float32))

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return self.backbone(x) / self.temperature


def sigmoid_np(x: np.ndarray) -> np.ndarray:
    return 1.0 / (1.0 + np.exp(-np.clip(x, -40.0, 40.0)))


@torch.no_grad()
def predict_logits_d4(model: nn.Module, loader: DataLoader, device: torch.device) -> Tuple[np.ndarray, np.ndarray]:
    """Returns raw logits matrix [N, 8] across all 8 D4 orientations and binary targets [N]."""
    model.eval()
    all_logits: List[np.ndarray] = []
    all_targets: List[np.ndarray] = []
    for x, y in loader:
        x = x.to(device)
        batch_logits = []
        for k in range(8):
            xk = apply_d4_batch(x, k)
            out = model(xk).squeeze(1).detach().cpu().numpy()
            batch_logits.append(out)
        # [B, 8]
        all_logits.append(np.stack(batch_logits, axis=1))
        all_targets.append(y.squeeze(1).cpu().numpy().astype(np.float64))
    return np.concatenate(all_logits, axis=0), np.concatenate(all_targets, axis=0)


def probs_from_logits_d4(logits_d4: np.ndarray, temperature: float) -> np.ndarray:
    """Matches C# OnnxReconScorer.cs: apply sigmoid(logit / T) per orientation, then average 8 probs."""
    return np.mean(sigmoid_np(logits_d4 / float(temperature)), axis=1)


def fit_temperature_d4(logits_d4: np.ndarray, y_true: np.ndarray) -> float:
    best_t = 1.0
    best_nll = float("inf")
    for t in np.arange(0.5, 3.51, 0.05):
        probs = probs_from_logits_d4(logits_d4, float(t))
        nll = -float(np.mean(y_true * np.log(probs + 1e-9) + (1.0 - y_true) * np.log(1.0 - probs + 1e-9)))
        if nll < best_nll:
            best_nll = nll
            best_t = float(t)
    return round(best_t, 3)


def compute_metrics(y_true: np.ndarray, probs: np.ndarray, threshold: float) -> Dict[str, float]:
    y_int = y_true.astype(int)
    preds = (probs >= threshold).astype(int)
    prec, rec, f1, _ = precision_recall_fscore_support(y_int, preds, average="binary", zero_division=0)
    nll = -float(np.mean(y_true * np.log(probs + 1e-9) + (1.0 - y_true) * np.log(1.0 - probs + 1e-9)))
    try:
        auc = float(roc_auc_score(y_int, probs))
    except ValueError:
        auc = 0.5
    return {
        "auc": round(auc, 4),
        "log_loss": round(nll, 4),
        "precision": round(float(prec), 4),
        "recall": round(float(rec), 4),
        "f1": round(float(f1), 4),
        "threshold": round(float(threshold), 3),
    }


def find_threshold_max_recall_at_precision(
    y_true: np.ndarray,
    probs: np.ndarray,
    min_precision: float = 0.85,
) -> Tuple[float, Dict[str, float], bool]:
    """Selects threshold maximizing recall subject to precision >= min_precision.

    Falls back to highest precision (ties broken by recall) when no threshold reaches min_precision.
    """
    y_int = y_true.astype(int)
    grid = np.linspace(0.05, 0.95, 181)

    best_th = 0.5
    best_recall = -1.0
    best_prec = -1.0
    met_target = False

    for th in grid:
        preds = (probs >= th).astype(int)
        if int(preds.sum()) == 0:
            continue
        prec, rec, _, _ = precision_recall_fscore_support(y_int, preds, average="binary", zero_division=0)
        if prec >= min_precision:
            if (not met_target) or (rec > best_recall) or (abs(rec - best_recall) < 1e-9 and prec > best_prec):
                met_target = True
                best_recall = float(rec)
                best_prec = float(prec)
                best_th = float(th)

    if not met_target:
        for th in grid:
            preds = (probs >= th).astype(int)
            if int(preds.sum()) == 0:
                continue
            prec, rec, _, _ = precision_recall_fscore_support(y_int, preds, average="binary", zero_division=0)
            if (prec > best_prec) or (abs(prec - best_prec) < 1e-9 and rec > best_recall):
                best_prec = float(prec)
                best_recall = float(rec)
                best_th = float(th)

    return round(best_th, 3), compute_metrics(y_true, probs, best_th), met_target


def compute_pos_weight(labels: Sequence[int], device: torch.device) -> torch.Tensor:
    pos = sum(labels)
    neg = len(labels) - pos
    return torch.tensor([max(0.25, neg / max(1, pos))], dtype=torch.float32, device=device)


def choose_holdout_split(
    labels: Sequence[int],
    groups: Sequence[str],
    seed: int,
    target_test_frac: float = 0.15,
) -> Tuple[np.ndarray, np.ndarray]:
    """Selects a ~15% group-disjoint stratified holdout test set using StratifiedGroupKFold."""
    n = len(labels)
    y = np.array(labels)
    g = np.array(groups)
    n_splits = max(2, min(7, int(round(1.0 / max(0.05, target_test_frac)))))
    pos_groups = len(set(g[y == 1]))
    neg_groups = len(set(g[y == 0]))
    n_splits = min(n_splits, pos_groups, neg_groups)
    if n_splits < 2:
        raise SystemExit(
            f"Need at least 2 distinct spatial groups in each class to freeze a holdout test set "
            f"(got pos_groups={pos_groups}, neg_groups={neg_groups})."
        )

    sgkf = StratifiedGroupKFold(n_splits=n_splits, shuffle=True, random_state=seed)
    best_split = None
    best_gap = float("inf")
    for tr_idx, te_idx in sgkf.split(np.zeros(n), y, g):
        frac = len(te_idx) / max(1, n)
        gap = abs(frac - target_test_frac)
        if gap < best_gap:
            best_gap = gap
            best_split = (tr_idx, te_idx)
    assert best_split is not None
    return best_split


def train_one_run(
    arch: str,
    train_ds: ReconCropDataset,
    val_ds: Optional[ReconCropDataset],
    pos_weight: torch.Tensor,
    epochs: int,
    head_warmup_epochs: int,
    batch_size: int,
    backbone_lr: float,
    head_lr: float,
    device: torch.device,
    tag: str,
) -> Tuple[nn.Module, int, float]:
    train_loader = DataLoader(train_ds, batch_size=batch_size, shuffle=True, num_workers=0)
    val_loader = DataLoader(val_ds, batch_size=batch_size, shuffle=False, num_workers=0) if val_ds is not None else None

    model = create_model(arch, device)
    criterion = nn.BCEWithLogitsLoss(pos_weight=pos_weight)
    backbone_params, head_params = split_backbone_and_head_params(model)

    warmup_epochs = max(0, min(head_warmup_epochs, epochs))
    ft_epochs = max(0, epochs - warmup_epochs)

    # Phase 1: head only warmup
    for p in backbone_params:
        p.requires_grad = False
    for p in head_params:
        p.requires_grad = True
    warmup_opt = torch.optim.AdamW(head_params, lr=head_lr, weight_decay=1e-2) if warmup_epochs > 0 else None

    # Phase 2: full fine-tune with differential LR + cosine schedule
    ft_opt: Optional[torch.optim.AdamW] = None
    ft_sched: Optional[torch.optim.lr_scheduler.CosineAnnealingLR] = None

    best_val_loss = float("inf")
    best_epoch = epochs
    best_state: Optional[Dict[str, torch.Tensor]] = None

    for epoch in range(1, epochs + 1):
        if epoch == warmup_epochs + 1 and ft_epochs > 0:
            for p in backbone_params:
                p.requires_grad = True
            for p in head_params:
                p.requires_grad = True
            param_groups = []
            if backbone_params:
                param_groups.append({"params": backbone_params, "lr": backbone_lr})
            param_groups.append({"params": head_params, "lr": head_lr})
            ft_opt = torch.optim.AdamW(param_groups, weight_decay=1e-2)
            ft_sched = torch.optim.lr_scheduler.CosineAnnealingLR(ft_opt, T_max=max(1, ft_epochs))

        active_opt = warmup_opt if epoch <= warmup_epochs else ft_opt
        assert active_opt is not None

        model.train()
        freeze_batchnorm_eval(model)
        running_loss = 0.0
        for x, y in train_loader:
            x, y = x.to(device), y.to(device)
            active_opt.zero_grad()
            logits = model(x)
            loss = criterion(logits, y)
            loss.backward()
            active_opt.step()
            running_loss += float(loss.item()) * x.size(0)

        if epoch > warmup_epochs and ft_sched is not None:
            ft_sched.step()

        train_loss = running_loss / max(1, len(train_ds))
        if val_loader is not None:
            model.eval()
            val_loss_sum = 0.0
            val_count = 0
            with torch.no_grad():
                for x, y in val_loader:
                    x, y = x.to(device), y.to(device)
                    logits = model(x)
                    v_loss = criterion(logits, y)
                    val_loss_sum += float(v_loss.item()) * x.size(0)
                    val_count += x.size(0)
            val_loss = val_loss_sum / max(1, val_count)
            phase = "head" if epoch <= warmup_epochs else "ft"
            print(f"[{tag}] Epoch {epoch:02d}/{epochs} ({phase}) | train_loss={train_loss:.4f} | val_loss={val_loss:.4f}")
            if val_loss < best_val_loss:
                best_val_loss = val_loss
                best_epoch = epoch
                best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}
        else:
            phase = "head" if epoch <= warmup_epochs else "ft"
            print(f"[{tag}] Epoch {epoch:02d}/{epochs} ({phase}) | train_loss={train_loss:.4f}")

    if best_state is not None:
        model.load_state_dict(best_state)
    return model, best_epoch, best_val_loss


def verify_onnx_runtime(onnx_path: Path, img_size: int) -> None:
    sess = ort.InferenceSession(str(onnx_path), providers=["CPUExecutionProvider"])
    for bs in (1, 8):
        test_in = np.random.randn(bs, 3, img_size, img_size).astype(np.float32)
        test_out = sess.run(["logits"], {"input": test_in})[0]
        if test_out.shape != (bs, 1):
            raise RuntimeError(f"Unexpected ONNX output shape for batch={bs}: {test_out.shape}, expected ({bs}, 1)")


def cleanup_tmp_files(paths: Sequence[Path]) -> None:
    for p in paths:
        try:
            if p.exists():
                p.unlink()
        except OSError:
            pass


def resave_single_file_onnx(src_path: Path, dst_path: Path) -> None:
    """Loads an ONNX model (including optional external .data) and saves it strictly as one file."""
    onnx_model = onnx.load(str(src_path), load_external_data=True)
    onnx.save_model(onnx_model, str(dst_path), save_as_external_data=False)
    checked = onnx.load(str(dst_path), load_external_data=False)
    onnx.checker.check_model(checked)


def convert_existing_two_file_model(model_path: Path, img_size: int) -> bool:
    """Safely migrates a legacy 2-file model (.onnx + .onnx.data) into a single .onnx file.

    Never deletes the old files until the converted single-file model passes ONNX checker + ORT dry-run
    and is atomically moved into place.
    """
    ext_data = Path(f"{model_path}.data")
    if not model_path.exists() or not ext_data.exists():
        return False

    tmp_single = model_path.with_suffix(".onnx.migrate.tmp")
    tmp_single_data = Path(f"{tmp_single}.data")
    try:
        print(f"Detected legacy 2-file ONNX model: {model_path.name} + {ext_data.name}. Converting...")
        resave_single_file_onnx(model_path, tmp_single)
        verify_onnx_runtime(tmp_single, img_size)
        tmp_single.replace(model_path)
        if ext_data.exists():
            ext_data.unlink()
        print(f"Converted legacy model to single-file ONNX -> {model_path}")
        return True
    except Exception as ex:
        print(f"Warning: legacy 2-file conversion failed (keeping existing files intact): {ex}")
        return False
    finally:
        cleanup_tmp_files([tmp_single, tmp_single_data])


def has_onnxscript() -> bool:
    return importlib.util.find_spec("onnxscript") is not None


def torch_onnx_supports_dynamo_arg() -> bool:
    try:
        return "dynamo" in inspect.signature(torch.onnx.export).parameters
    except (TypeError, ValueError):
        return False


def ensure_onnx_export_dependency(allow_legacy_onnx: bool) -> None:
    if has_onnxscript():
        return
    if allow_legacy_onnx and torch_onnx_supports_dynamo_arg():
        print("Warning: 'onnxscript' is missing; using legacy ONNX exporter (dynamo=False).")
        return
    raise SystemExit(
        "Missing required dependency 'onnxscript' for ONNX export.\n"
        "Install it before training: pip install onnxscript\n"
        "(or click «Зависимости» in Urbex-T, or pass --allow-legacy-onnx to use legacy dynamo=False export)."
    )


def resolve_device(requested: str) -> torch.device:
    choice = (requested or "auto").strip().lower()
    if choice == "cpu":
        return torch.device("cpu")
    if choice == "cuda":
        if not torch.cuda.is_available():
            raise SystemExit(
                "Requested device 'cuda', but torch.cuda.is_available() is False. "
                "Install CUDA-enabled PyTorch or switch device to 'cpu' / 'auto'."
            )
        return torch.device("cuda")
    return torch.device("cuda" if torch.cuda.is_available() else "cpu")


def describe_device(device: torch.device) -> str:
    if device.type == "cuda":
        try:
            name = torch.cuda.get_device_name(device.index or 0)
            return f"cuda ({name})"
        except Exception:
            return "cuda"
    return "cpu"


def _invoke_torch_onnx_export(
    model: nn.Module,
    dummy: torch.Tensor,
    tmp_raw: Path,
    force_legacy_dynamo_false: bool,
) -> None:
    kwargs: Dict[str, object] = {
        "export_params": True,
        "opset_version": 17,
        "do_constant_folding": True,
        "input_names": ["input"],
        "output_names": ["logits"],
        "dynamic_axes": {"input": {0: "batch"}, "logits": {0: "batch"}},
    }
    if force_legacy_dynamo_false and torch_onnx_supports_dynamo_arg():
        kwargs["dynamo"] = False
    torch.onnx.export(model, dummy, str(tmp_raw), **kwargs)


def export_onnx(
    model: nn.Module,
    out_path: Path,
    img_size: int,
    device: torch.device,
    prefer_legacy: bool = False,
) -> None:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    model.eval()
    dummy = torch.randn(1, 3, img_size, img_size, device=device)

    tmp_raw = out_path.with_suffix(".onnx.tmp")
    tmp_raw_data = Path(f"{tmp_raw}.data")
    tmp_single = out_path.with_suffix(".onnx.single.tmp")
    tmp_single_data = Path(f"{tmp_single}.data")
    legacy_data = Path(f"{out_path}.data")

    try:
        use_legacy = prefer_legacy or (not has_onnxscript() and torch_onnx_supports_dynamo_arg())
        try:
            if use_legacy:
                print("Exporting ONNX using legacy exporter (dynamo=False)...")
            _invoke_torch_onnx_export(model, dummy, tmp_raw, force_legacy_dynamo_false=use_legacy)
        except Exception as export_ex:
            if not use_legacy and torch_onnx_supports_dynamo_arg():
                print(f"Warning: default ONNX export failed ({export_ex}). Retrying with dynamo=False...")
                cleanup_tmp_files([tmp_raw, tmp_raw_data])
                _invoke_torch_onnx_export(model, dummy, tmp_raw, force_legacy_dynamo_false=True)
            else:
                raise

        # Explicitly re-save as one self-contained ONNX file (no external .data sidecar)
        resave_single_file_onnx(tmp_raw, tmp_single)
        verify_onnx_runtime(tmp_single, img_size)

        tmp_single.replace(out_path)
        # Only remove legacy .onnx.data AFTER the verified single-file replacement succeeds
        if legacy_data.exists():
            try:
                legacy_data.unlink()
            except OSError:
                pass
    finally:
        cleanup_tmp_files([tmp_raw, tmp_raw_data, tmp_single, tmp_single_data])


def save_checkpoint(
    ckpt_path: Path,
    backbone: nn.Module,
    metadata: Dict[str, object],
) -> Path:
    ckpt_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = ckpt_path.with_suffix(".pt.tmp")
    state_cpu = {k: v.detach().cpu() for k, v in backbone.state_dict().items()}
    payload = {
        "format": "urbext_recon_checkpoint_v1",
        "model_state_dict": state_cpu,
        "metadata": metadata,
    }
    torch.save(payload, str(tmp_path))
    tmp_path.replace(ckpt_path)
    return ckpt_path


def write_metadata(out_path: Path, meta: Dict[str, object]) -> Path:
    meta_path = out_path.with_suffix(".json")
    tmp_path = out_path.with_suffix(".json.tmp")
    tmp_path.write_text(json.dumps(meta, indent=2, ensure_ascii=False), encoding="utf-8")
    tmp_path.replace(meta_path)
    return meta_path


def export_from_checkpoint_file(
    ckpt_path: Path,
    out_path: Path,
    allow_legacy_onnx: bool = False,
) -> None:
    if not ckpt_path.exists():
        raise SystemExit(f"Checkpoint file not found: {ckpt_path}")

    ensure_onnx_export_dependency(allow_legacy_onnx=allow_legacy_onnx)
    print(f"Loading checkpoint: {ckpt_path}")
    payload = torch.load(str(ckpt_path), map_location="cpu", weights_only=False)
    if not isinstance(payload, dict) or "model_state_dict" not in payload:
        raise SystemExit(f"Invalid checkpoint format in {ckpt_path} (missing 'model_state_dict').")

    meta = dict(payload.get("metadata") or {})
    arch = str(meta.get("arch", "efficientnet_b0"))
    img_size = int(meta.get("img_size", 224))
    temperature = float(meta.get("temperature", 1.0))
    threshold = float(meta.get("threshold", 0.5))
    model_version = str(meta.get("model_version", arch))

    backbone = timm.create_model(arch, pretrained=False, num_classes=1)
    backbone.load_state_dict(payload["model_state_dict"])
    model_cpu = TemperatureScaledClassifier(backbone, temperature)

    export_onnx(
        model_cpu,
        out_path,
        img_size,
        torch.device("cpu"),
        prefer_legacy=(allow_legacy_onnx and not has_onnxscript()),
    )
    meta_path = write_metadata(out_path, meta)
    try:
        if ckpt_path.exists():
            ckpt_path.unlink()
            print(f"Removed checkpoint after successful build -> {ckpt_path}")
    except OSError as rm_ex:
        print(f"Warning: could not delete checkpoint {ckpt_path}: {rm_ex}")
    print(f"Exported single-file ONNX -> {out_path}")
    print(f"Wrote metadata -> {meta_path} (version={model_version}, th={threshold:.3f}, T={temperature:.3f})")


def main() -> None:
    parser = argparse.ArgumentParser(description="Train Stage 2 Urbex-T ONNX candidate classifier.")
    parser.add_argument("--dataset-dir", type=Path, default=default_dataset_dir())
    parser.add_argument("--out", type=Path, default=default_model_out())
    parser.add_argument(
        "--arch",
        type=str,
        default="efficientnet_b0",
        choices=["mobilenetv3_small_100", "efficientnet_b0", "convnext_tiny"],
    )
    parser.add_argument("--epochs", type=int, default=20)
    parser.add_argument("--head-warmup-epochs", type=int, default=3)
    parser.add_argument("--batch-size", type=int, default=16)
    parser.add_argument("--backbone-lr", type=float, default=1e-4)
    parser.add_argument("--head-lr", type=float, default=1e-3)
    parser.add_argument("--min-precision", type=float, default=0.85)
    parser.add_argument("--folds", type=int, default=5)
    parser.add_argument("--img-size", type=int, default=224)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument(
        "--device",
        type=str,
        default="auto",
        choices=["auto", "cuda", "cpu"],
        help="Training device: auto (CUDA if available else CPU), cuda, or cpu.",
    )
    parser.add_argument(
        "--checkpoint-out",
        type=Path,
        default=None,
        help="Path to save PyTorch .pt checkpoint BEFORE ONNX export (defaults to <out>.pt).",
    )
    parser.add_argument(
        "--export-from-checkpoint",
        type=Path,
        default=None,
        help="Skip training and export ONNX + metadata from an existing .pt checkpoint.",
    )
    parser.add_argument(
        "--allow-legacy-onnx",
        action="store_true",
        help="Allow legacy dynamo=False ONNX export if onnxscript is not installed.",
    )
    parser.add_argument("--no-refit-all", action="store_true", help="Export model trained only on the 85% dev split.")
    parser.add_argument(
        "--convert-existing-only",
        action="store_true",
        help="Convert an existing 2-file (.onnx + .onnx.data) model into a single .onnx file and exit.",
    )
    args = parser.parse_args()

    if args.convert_existing_only:
        ok = convert_existing_two_file_model(args.out, args.img_size)
        if not ok:
            raise SystemExit("No legacy 2-file model found or conversion failed (existing files preserved).")
        return

    if args.export_from_checkpoint is not None:
        export_from_checkpoint_file(args.export_from_checkpoint, args.out, allow_legacy_onnx=args.allow_legacy_onnx)
        return

    # Fail fast before spending time training if required ONNX export dependency is missing
    ensure_onnx_export_dependency(allow_legacy_onnx=args.allow_legacy_onnx)
    device = resolve_device(args.device)

    seed_everything(args.seed)
    paths, labels, groups = collect_samples(args.dataset_dir)
    pos_count = sum(labels)
    neg_count = len(labels) - pos_count
    unique_groups = len(set(groups))
    print(
        f"Dataset: {args.dataset_dir} | total={len(paths)} (pos={pos_count}, neg={neg_count}) "
        f"| spatial_groups={unique_groups}"
    )
    if len(paths) < TARGET_DATASET_SIZE:
        print(
            f"Note: target dataset size is {TARGET_DATASET_SIZE}+ labeled tiles. "
            f"With {len(paths)} tiles, differences of a few percent between versions are likely noise."
        )

    if len(paths) < 16 or pos_count < 4 or neg_count < 4:
        raise SystemExit(
            "Need at least 16 total crops (with >=4 positive and >=4 negative) before training. "
            "Keep confirming/dismissing scan candidates in Urbex-T first."
        )

    # 1. Freeze ~15% spatial holdout test set (never used for training, epochs, T, or threshold)
    dev_idx, test_idx = choose_holdout_split(labels, groups, args.seed, target_test_frac=0.15)
    dev_paths = [paths[i] for i in dev_idx]
    dev_labels = [labels[i] for i in dev_idx]
    dev_groups = [groups[i] for i in dev_idx]
    test_paths = [paths[i] for i in test_idx]
    test_labels = [labels[i] for i in test_idx]

    print(
        f"Holdout split: dev={len(dev_idx)} (pos={sum(dev_labels)}, neg={len(dev_labels)-sum(dev_labels)}) | "
        f"frozen_test={len(test_idx)} (pos={sum(test_labels)}, neg={len(test_labels)-sum(test_labels)})"
    )

    print(
        f"Training {args.arch} on {describe_device(device)} (requested={args.device}) "
        f"| resize=bilinear(align_corners=False, antialias=False) | BN=eval()"
    )

    dev_y_np = np.array(dev_labels)
    dev_g_np = np.array(dev_groups)
    max_folds = min(
        args.folds,
        len(set(dev_g_np[dev_y_np == 1])),
        len(set(dev_g_np[dev_y_np == 0])),
    )
    if max_folds < 2:
        raise SystemExit("Not enough distinct spatial groups in dev split for StratifiedGroupKFold.")
    if max_folds < args.folds:
        print(f"Warning: lowering folds from {args.folds} to {max_folds} due to limited minority-class groups.")

    sgkf = StratifiedGroupKFold(n_splits=max_folds, shuffle=True, random_state=args.seed)
    oof_logits_d4 = np.zeros((len(dev_idx), 8), dtype=np.float64)
    oof_seen = np.zeros(len(dev_idx), dtype=bool)
    test_ds = ReconCropDataset(test_paths, test_labels, args.img_size, is_train=False)
    test_loader = DataLoader(test_ds, batch_size=args.batch_size, shuffle=False, num_workers=0)
    test_logits_sum = np.zeros((len(test_idx), 8), dtype=np.float64)
    best_epochs: List[int] = []

    # 2. 5-fold StratifiedGroupKFold CV on dev set
    for fold_i, (tr_i, va_i) in enumerate(sgkf.split(np.zeros(len(dev_idx)), dev_y_np, dev_g_np), start=1):
        seed_everything(args.seed + fold_i * 101)
        tr_paths = [dev_paths[k] for k in tr_i]
        tr_labels = [dev_labels[k] for k in tr_i]
        va_paths = [dev_paths[k] for k in va_i]
        va_labels = [dev_labels[k] for k in va_i]

        tr_ds = ReconCropDataset(tr_paths, tr_labels, args.img_size, is_train=True)
        va_ds = ReconCropDataset(va_paths, va_labels, args.img_size, is_train=False)
        va_loader = DataLoader(va_ds, batch_size=args.batch_size, shuffle=False, num_workers=0)

        pos_w = compute_pos_weight(tr_labels, device)
        fold_model, best_ep, best_vl = train_one_run(
            arch=args.arch,
            train_ds=tr_ds,
            val_ds=va_ds,
            pos_weight=pos_w,
            epochs=args.epochs,
            head_warmup_epochs=args.head_warmup_epochs,
            batch_size=args.batch_size,
            backbone_lr=args.backbone_lr,
            head_lr=args.head_lr,
            device=device,
            tag=f"fold {fold_i}/{max_folds}",
        )
        best_epochs.append(best_ep)
        print(f"[fold {fold_i}/{max_folds}] best_epoch={best_ep} (val_loss={best_vl:.4f})")

        va_logits_d4, _ = predict_logits_d4(fold_model, va_loader, device)
        oof_logits_d4[va_i] = va_logits_d4
        oof_seen[va_i] = True

        t_logits_d4, _ = predict_logits_d4(fold_model, test_loader, device)
        test_logits_sum += t_logits_d4

    assert oof_seen.all(), "Every dev sample must have an out-of-fold prediction."

    # 3. Temperature & threshold strictly from out-of-fold 8-way D4 predictions
    best_t = fit_temperature_d4(oof_logits_d4, dev_y_np.astype(np.float64))
    oof_probs = probs_from_logits_d4(oof_logits_d4, best_t)
    best_th, oof_metrics, met_target = find_threshold_max_recall_at_precision(
        dev_y_np.astype(np.float64), oof_probs, min_precision=args.min_precision
    )
    if not met_target:
        print(
            f"Warning: no threshold reached precision >= {args.min_precision:.2f} on OOF; "
            f"picked highest-precision fallback th={best_th:.3f}."
        )
    print(
        f"OOF (8-D4 TTA) | T={best_t:.3f} | th={best_th:.3f} | "
        f"AUC={oof_metrics['auc']:.4f} | log_loss={oof_metrics['log_loss']:.4f} | "
        f"P={oof_metrics['precision']:.3f} | R={oof_metrics['recall']:.3f} | F1={oof_metrics['f1']:.3f}"
    )

    # 4. Evaluate untouched frozen 15% test set using the 5-fold ensemble + OOF T & threshold
    test_logits_d4 = test_logits_sum / float(max_folds)
    test_probs = probs_from_logits_d4(test_logits_d4, best_t)
    test_metrics = compute_metrics(np.array(test_labels, dtype=np.float64), test_probs, best_th)
    print(
        f"FROZEN TEST (15%, 8-D4 TTA) | "
        f"AUC={test_metrics['auc']:.4f} | log_loss={test_metrics['log_loss']:.4f} | "
        f"P={test_metrics['precision']:.3f} | R={test_metrics['recall']:.3f} | F1={test_metrics['f1']:.3f} @ th={best_th:.3f}"
    )

    # 5. Train final model for median(best_epochs)
    median_epochs = max(1, int(round(statistics.median(best_epochs))))
    refit_all = not args.no_refit_all
    final_paths = paths if refit_all else dev_paths
    final_labels = labels if refit_all else dev_labels
    print(
        f"Final training: epochs={median_epochs} (median of fold best_epochs={best_epochs}) "
        f"| samples={len(final_paths)} ({'all 100%' if refit_all else 'dev 85% only'})"
    )
    seed_everything(args.seed + 999)
    final_ds = ReconCropDataset(final_paths, final_labels, args.img_size, is_train=True)
    final_model, _, _ = train_one_run(
        arch=args.arch,
        train_ds=final_ds,
        val_ds=None,
        pos_weight=compute_pos_weight(final_labels, device),
        epochs=median_epochs,
        head_warmup_epochs=min(args.head_warmup_epochs, median_epochs),
        batch_size=args.batch_size,
        backbone_lr=args.backbone_lr,
        head_lr=args.head_lr,
        device=device,
        tag="final",
    )

    # 6. Prepare metadata & ALWAYS save PyTorch .pt checkpoint BEFORE attempting ONNX export
    now_utc = dt.datetime.now(dt.timezone.utc)
    model_version = f"{args.arch}-{now_utc.strftime('%Y%m%d-%H%M%S')}"
    metadata: Dict[str, object] = {
        "model_version": model_version,
        "trained_at_utc": now_utc.isoformat(),
        "arch": args.arch,
        "device_used": device.type,
        "img_size": args.img_size,
        "tta": "d4_8",
        "resize": "bilinear_align_corners_false_no_antialias",
        "temperature": best_t,
        "threshold": best_th,
        "threshold_percent": int(round(best_th * 100)),
        "min_precision_target": round(args.min_precision, 3),
        "threshold_met_precision_target": met_target,
        "folds": max_folds,
        "fold_best_epochs": best_epochs,
        "median_best_epochs": median_epochs,
        "trained_on_all_after_eval": refit_all,
        "target_dataset_size": TARGET_DATASET_SIZE,
        "sample_counts": {
            "total": len(paths),
            "positive": pos_count,
            "negative": neg_count,
            "spatial_groups": unique_groups,
            "dev": len(dev_idx),
            "test": len(test_idx),
        },
        "oof_metrics": oof_metrics,
        "test_metrics": test_metrics,
    }

    final_cpu = final_model.to(torch.device("cpu"))
    ckpt_path = args.checkpoint_out if args.checkpoint_out is not None else args.out.with_suffix(".pt")
    saved_ckpt = save_checkpoint(ckpt_path, final_cpu, metadata)
    print(f"Saved PyTorch checkpoint -> {saved_ckpt} (training weights are safe before ONNX export)")

    # 7. Export verified single-file ONNX & write recon-model.json sidecar
    # Keep existing 2-file model safe until the new verified file replaces it atomically
    model_cpu = TemperatureScaledClassifier(final_cpu, best_t)
    try:
        export_onnx(
            model_cpu,
            args.out,
            args.img_size,
            torch.device("cpu"),
            prefer_legacy=(args.allow_legacy_onnx and not has_onnxscript()),
        )
    except Exception as export_ex:
        script_path = Path(__file__).resolve()
        print(f"ERROR: ONNX export failed: {export_ex}")
        print(f"Your trained weights are preserved at: {saved_ckpt}")
        print(
            f'To retry ONNX export without retraining, click «Собрать модель» in Urbex-T or run:\n'
            f'  python -u "{script_path}" --export-from-checkpoint "{saved_ckpt}" --out "{args.out}"'
        )
        raise SystemExit(2)

    meta_path = write_metadata(args.out, metadata)
    try:
        if saved_ckpt.exists():
            saved_ckpt.unlink()
            print(f"Removed checkpoint after successful build -> {saved_ckpt}")
    except OSError as rm_ex:
        print(f"Warning: could not delete checkpoint {saved_ckpt}: {rm_ex}")
    print(f"Exported single-file ONNX -> {args.out}")
    print(f"Wrote metadata -> {meta_path} (version={model_version}, th={best_th:.3f}, T={best_t:.3f})")


if __name__ == "__main__":
    main()
