"""
Post-hoc Probability Calibration via Temperature Scaling (Guo et al., ICML 2017)
for Heterogeneous GNN Student Risk Prediction.

Fits scalar temperature T > 0 strictly on the VALIDATION split (`val_mask`) by minimizing
Negative Log-Likelihood (Cross-Entropy), then evaluates Expected Calibration Error (ECE),
Brier Score, and 10-bin Reliability Diagram statistics on the held-out TEST split (`test_mask`).
"""
from typing import Dict, Any, List
import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F


class TemperatureScaler(nn.Module):
    def __init__(self, init_temp: float = 1.0):
        super().__init__()
        self.log_temp = nn.Parameter(torch.tensor([np.log(max(0.05, init_temp))], dtype=torch.float32))

    @property
    def temperature(self) -> torch.Tensor:
        return torch.clamp(torch.exp(self.log_temp), min=0.05, max=10.0)

    def forward(self, logits: torch.Tensor) -> torch.Tensor:
        return logits / self.temperature


def compute_ece_and_bins(probs: np.ndarray, y_true: np.ndarray, n_bins: int = 10) -> tuple[float, List[Dict[str, Any]]]:
    bin_edges = np.linspace(0.0, 1.0, n_bins + 1)
    n = max(1, len(y_true))
    ece = 0.0
    bins_report: List[Dict[str, Any]] = []

    # Confidence of predicted class for standard multiclass/binary ECE + positive-class reliability curve
    pred_labels = (probs >= 0.5).astype(int)
    confidences = np.where(pred_labels == 1, probs, 1.0 - probs)
    correct = (pred_labels == y_true).astype(float)

    for b in range(n_bins):
        lo, hi = float(bin_edges[b]), float(bin_edges[b + 1])
        if b == n_bins - 1:
            mask = (confidences >= lo) & (confidences <= hi)
            pos_mask = (probs >= lo) & (probs <= hi)
        else:
            mask = (confidences >= lo) & (confidences < hi)
            pos_mask = (probs >= lo) & (probs < hi)

        cnt = int(mask.sum())
        if cnt > 0:
            avg_conf = float(confidences[mask].mean())
            acc = float(correct[mask].mean())
            ece += (cnt / n) * abs(acc - avg_conf)

        pos_cnt = int(pos_mask.sum())
        bins_report.append({
            "bin": f"{lo:.1f}-{hi:.1f}",
            "bin_lower": round(lo, 2),
            "bin_upper": round(hi, 2),
            "count": pos_cnt,
            "mean_predicted_risk": round(float(probs[pos_mask].mean()), 4) if pos_cnt > 0 else round((lo + hi) / 2.0, 4),
            "empirical_risk_rate": round(float(y_true[pos_mask].mean()), 4) if pos_cnt > 0 else None,
        })

    return round(float(ece), 4), bins_report


def compute_brier(probs: np.ndarray, y_true: np.ndarray) -> float:
    return round(float(np.mean((probs - y_true.astype(float)) ** 2)), 4)


def fit_temperature_scaling(
    logits_val: torch.Tensor,
    y_val: torch.Tensor,
    logits_test: torch.Tensor,
    y_test: torch.Tensor,
    num_students: int = 3000,
) -> Dict[str, Any]:
    val_l = logits_val.detach().cpu().float()
    val_y = y_val.detach().cpu().long()
    test_l = logits_test.detach().cpu().float()
    test_y = y_test.detach().cpu().long()
    test_y_np = test_y.numpy()

    with torch.no_grad():
        probs_before = torch.softmax(test_l, dim=-1)[:, 1].numpy()
        nll_before = float(F.cross_entropy(test_l, test_y).item())
        val_nll_before = float(F.cross_entropy(val_l, val_y).item())

    ece_before, bins_before = compute_ece_and_bins(probs_before, test_y_np)
    brier_before = compute_brier(probs_before, test_y_np)

    scaler = TemperatureScaler(init_temp=1.0)
    optimizer = torch.optim.LBFGS([scaler.log_temp], lr=0.05, max_iter=60)

    def closure():
        optimizer.zero_grad()
        loss = F.cross_entropy(scaler(val_l), val_y)
        loss.backward()
        return loss

    optimizer.step(closure)

    with torch.no_grad():
        val_nll_after = float(F.cross_entropy(scaler(val_l), val_y).item())
        if val_nll_after > val_nll_before:
            opt_temp = 1.0
            probs_after = probs_before
            nll_after = nll_before
        else:
            opt_temp = float(scaler.temperature.item())
            scaled_test = test_l / opt_temp
            probs_after = torch.softmax(scaled_test, dim=-1)[:, 1].numpy()
            nll_after = float(F.cross_entropy(scaled_test, test_y).item())

    ece_after, bins_after = compute_ece_and_bins(probs_after, test_y_np)
    brier_after = compute_brier(probs_after, test_y_np)

    return {
        "method": "Temperature Scaling (Fitted on Validation Split Only)",
        "dataset_students": int(num_students),
        "optimal_temperature": round(opt_temp, 4),
        "ece_before": ece_before,
        "ece_after": ece_after,
        "brier_before": brier_before,
        "brier_after": brier_after,
        "nll_before": round(nll_before, 4),
        "nll_after": round(nll_after, 4),
        "reliability_bins_before": bins_before,
        "reliability_bins_after": bins_after,
    }
