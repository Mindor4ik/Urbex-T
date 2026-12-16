#!/usr/bin/env python3
"""Stage 2 ONNX trainer for Urbex-T satellite candidate verification.

Reads labeled crops saved by ReconDatasetStore in:
  %LOCALAPPDATA%/UrbexT/recon-dataset/{positive,negative}/*.png

Trains a lightweight vision backbone (EfficientNet-B0 or ConvNeXt-Tiny) with
seasonal/radiometric augmentations and exports an opset-17 ONNX classifier
that OnnxReconScorer.cs loads automatically on Windows (DirectML / CPU).
"""

from __future__ import annotations

import argparse
import os
import random
from pathlib import Path
from typing import List, Tuple

import numpy as np
import onnx
import onnxruntime as ort
import timm
import torch
import torch.nn as nn
from PIL import Image
from sklearn.metrics import f1_score, roc_auc_score
from sklearn.model_selection import StratifiedShuffleSplit
from torch.utils.data import DataLoader, Dataset
from torchvision import transforms


IMAGENET_MEAN = (0.485, 0.456, 0.406)
IMAGENET_STD = (0.229, 0.224, 0.225)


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


def collect_samples(dataset_dir: Path) -> Tuple[List[Path], List[int]]:
    pos_dir = dataset_dir / "positive"
    neg_dir = dataset_dir / "negative"
    paths: List[Path] = []
    labels: List[int] = []

    if pos_dir.exists():
        for p in sorted(pos_dir.glob("*.png")):
            paths.append(p)
            labels.append(1)

    if neg_dir.exists():
        for p in sorted(neg_dir.glob("*.png")):
            paths.append(p)
            labels.append(0)

    return paths, labels


class ReconCropDataset(Dataset):
    def __init__(self, paths: List[Path], labels: List[int], transform: transforms.Compose):
        self.paths = paths
        self.labels = labels
        self.transform = transform

    def __len__(self) -> int:
        return len(self.paths)

    def __getitem__(self, idx: int) -> Tuple[torch.Tensor, torch.Tensor]:
        img = Image.open(self.paths[idx]).convert("RGB")
        tensor = self.transform(img)
        label = torch.tensor([float(self.labels[idx])], dtype=torch.float32)
        return tensor, label


def build_transforms(img_size: int) -> Tuple[transforms.Compose, transforms.Compose]:
    resize_dim = int(round(img_size * 1.12))
    train_tf = transforms.Compose([
        transforms.Resize((resize_dim, resize_dim)),
        transforms.RandomResizedCrop(img_size, scale=(0.75, 1.0), ratio=(0.85, 1.18)),
        transforms.RandomHorizontalFlip(p=0.5),
        transforms.RandomVerticalFlip(p=0.5),
        transforms.RandomChoice([
            transforms.RandomRotation((0, 0)),
            transforms.RandomRotation((90, 90)),
            transforms.RandomRotation((180, 180)),
            transforms.RandomRotation((270, 270)),
        ]),
        transforms.ColorJitter(brightness=0.28, contrast=0.28, saturation=0.25, hue=0.05),
        transforms.ToTensor(),
        transforms.Normalize(mean=IMAGENET_MEAN, std=IMAGENET_STD),
    ])

    val_tf = transforms.Compose([
        transforms.Resize((img_size, img_size)),
        transforms.ToTensor(),
        transforms.Normalize(mean=IMAGENET_MEAN, std=IMAGENET_STD),
    ])
    return train_tf, val_tf


class TemperatureScaledClassifier(nn.Module):
    def __init__(self, backbone: nn.Module, temperature: float):
        super().__init__()
        self.backbone = backbone
        self.register_buffer("temperature", torch.tensor([float(temperature)], dtype=torch.float32))

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return self.backbone(x) / self.temperature


def fit_temperature(logits: np.ndarray, y_true: np.ndarray) -> float:
    best_t = 1.0
    best_nll = float("inf")
    for t in np.arange(0.5, 3.01, 0.05):
        probs = 1.0 / (1.0 + np.exp(-np.clip(logits / float(t), -40.0, 40.0)))
        nll = -float(np.mean(y_true * np.log(probs + 1e-9) + (1.0 - y_true) * np.log(1.0 - probs + 1e-9)))
        if nll < best_nll:
            best_nll = nll
            best_t = float(t)
    return best_t


def find_best_threshold(y_true: np.ndarray, probs: np.ndarray) -> Tuple[float, float]:
    best_th = 0.5
    best_f1 = -1.0
    for th in np.linspace(0.25, 0.80, 56):
        preds = (probs >= th).astype(int)
        score = f1_score(y_true, preds, zero_division=0)
        if score > best_f1:
            best_f1 = float(score)
            best_th = float(th)
    return best_th, best_f1


def export_onnx(model: nn.Module, out_path: Path, img_size: int, device: torch.device) -> None:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    model.eval()
    dummy = torch.randn(1, 3, img_size, img_size, device=device)

    tmp_path = out_path.with_suffix(".onnx.tmp")
    torch.onnx.export(
        model,
        dummy,
        str(tmp_path),
        export_params=True,
        opset_version=17,
        do_constant_folding=True,
        input_names=["input"],
        output_names=["logits"],
        dynamic_axes={"input": {0: "batch"}, "logits": {0: "batch"}},
    )

    onnx_model = onnx.load(str(tmp_path))
    onnx.checker.check_model(onnx_model)

    sess = ort.InferenceSession(str(tmp_path), providers=["CPUExecutionProvider"])
    for bs in (1, 8):
        test_in = np.random.randn(bs, 3, img_size, img_size).astype(np.float32)
        test_out = sess.run(["logits"], {"input": test_in})[0]
        if test_out.shape != (bs, 1):
            raise RuntimeError(f"Unexpected ONNX output shape for batch={bs}: {test_out.shape}, expected ({bs}, 1)")

    tmp_path.replace(out_path)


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
    parser.add_argument("--batch-size", type=int, default=16)
    parser.add_argument("--lr", type=float, default=3e-4)
    parser.add_argument("--img-size", type=int, default=224)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    seed_everything(args.seed)
    paths, labels = collect_samples(args.dataset_dir)
    pos_count = sum(labels)
    neg_count = len(labels) - pos_count
    print(f"Dataset: {args.dataset_dir} | total={len(paths)} (pos={pos_count}, neg={neg_count})")

    if len(paths) < 16 or pos_count < 4 or neg_count < 4:
        raise SystemExit(
            "Need at least 16 total crops (with >=4 positive and >=4 negative) before training. "
            "Keep confirming/dismissing scan candidates in Urbex-T first."
        )

    splitter = StratifiedShuffleSplit(n_splits=1, test_size=0.2, random_state=args.seed)
    train_idx, val_idx = next(splitter.split(paths, labels))

    train_paths = [paths[i] for i in train_idx]
    train_labels = [labels[i] for i in train_idx]
    val_paths = [paths[i] for i in val_idx]
    val_labels = [labels[i] for i in val_idx]

    train_tf, val_tf = build_transforms(args.img_size)
    train_ds = ReconCropDataset(train_paths, train_labels, train_tf)
    val_ds = ReconCropDataset(val_paths, val_labels, val_tf)

    train_loader = DataLoader(train_ds, batch_size=args.batch_size, shuffle=True, num_workers=0)
    val_loader = DataLoader(val_ds, batch_size=args.batch_size, shuffle=False, num_workers=0)

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    print(f"Training {args.arch} on {device}...")

    model = timm.create_model(args.arch, pretrained=True, num_classes=1).to(device)

    pos_weight = torch.tensor([max(0.25, neg_count / max(1, pos_count))], dtype=torch.float32, device=device)
    criterion = nn.BCEWithLogitsLoss(pos_weight=pos_weight)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.lr, weight_decay=1e-2)
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, T_max=max(1, args.epochs))

    best_auc = -1.0
    best_state = None

    for epoch in range(1, args.epochs + 1):
        model.train()
        running_loss = 0.0
        for x, y in train_loader:
            x, y = x.to(device), y.to(device)
            optimizer.zero_grad()
            logits = model(x)
            loss = criterion(logits, y)
            loss.backward()
            optimizer.step()
            running_loss += float(loss.item()) * x.size(0)
        scheduler.step()

        model.eval()
        val_probs: List[float] = []
        val_targets: List[int] = []
        with torch.no_grad():
            for x, y in val_loader:
                x = x.to(device)
                logits = model(x)
                probs = torch.sigmoid(logits).squeeze(1).cpu().numpy()
                val_probs.extend(probs.tolist())
                val_targets.extend(y.squeeze(1).cpu().numpy().astype(int).tolist())

        y_np = np.array(val_targets)
        p_np = np.array(val_probs)
        try:
            auc = float(roc_auc_score(y_np, p_np))
        except ValueError:
            auc = 0.5
        best_th, f1 = find_best_threshold(y_np, p_np)
        train_loss = running_loss / max(1, len(train_ds))
        print(
            f"Epoch {epoch:02d}/{args.epochs} | loss={train_loss:.4f} | "
            f"val_auc={auc:.4f} | val_f1={f1:.4f} @ th={best_th:.2f}"
        )

        if auc >= best_auc:
            best_auc = auc
            best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}

    if best_state is not None:
        model.load_state_dict(best_state)

    model.eval()
    val_logits: List[float] = []
    val_targets: List[int] = []
    with torch.no_grad():
        for x, y in val_loader:
            logits = model(x.to(device)).squeeze(1).cpu().numpy()
            val_logits.extend(logits.tolist())
            val_targets.extend(y.squeeze(1).cpu().numpy().astype(int).tolist())

    logits_np = np.array(val_logits, dtype=np.float64)
    targets_np = np.array(val_targets, dtype=np.float64)
    best_t = fit_temperature(logits_np, targets_np)
    cal_probs = 1.0 / (1.0 + np.exp(-np.clip(logits_np / best_t, -40.0, 40.0)))
    cal_th, cal_f1 = find_best_threshold(targets_np.astype(int), cal_probs)
    print(f"Temperature scaling: T={best_t:.2f} | calibrated val_f1={cal_f1:.4f} @ th={cal_th:.2f}")

    model_cpu = TemperatureScaledClassifier(model.to(torch.device("cpu")), best_t)
    export_onnx(model_cpu, args.out, args.img_size, torch.device("cpu"))
    print(f"Exported verified dynamic-batch ONNX model -> {args.out} (best val_auc={best_auc:.4f}, T={best_t:.2f})")


if __name__ == "__main__":
    main()
