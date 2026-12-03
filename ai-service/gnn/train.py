import os
import json
import torch
import numpy as np
from sklearn.metrics import f1_score, roc_auc_score, recall_score, precision_score
from sklearn.utils.class_weight import compute_class_weight

from gnn.build_graph import build_heterogeneous_graph
from gnn.baseline import run_baselines, FEATURE_COLS, FEATURE_LABELS_VI
from gnn.calibration import fit_temperature_scaling
from gnn.models.hgt_model import StudentRiskHGT, FocalLoss

PROCESSED_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "data", "processed"))
MODELS_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "models"))


def compute_gnn_feature_importance(
    model: StudentRiskHGT = None,
    data=None,
    temperature: float = None,
    processed_dir: str = PROCESSED_DIR,
    models_dir: str = MODELS_DIR,
    n_repeats: int = 20,
    ig_steps: int = 20,
    random_state: int = 42,
) -> dict:
    """
    Computes global feature importance directly on the calibrated StudentRiskHGT + Peer Graph model:
      1. Integrated Gradients (IG) attribution share across validation nodes (multi-step path integral from train baseline).
      2. Node-feature Permutation Importance (ROC-AUC drop & mean probability shift on validation split).
    """
    device = torch.device("cpu")
    if data is None:
        data = torch.load(os.path.join(processed_dir, "graph.pt"), map_location=device, weights_only=False)
    else:
        data = data.to(device)

    if model is None or temperature is None:
        ckpt = torch.load(os.path.join(models_dir, "best_hgt_model.pt"), map_location=device, weights_only=False)
        if temperature is None:
            temperature = float(ckpt.get("temperature", 1.0))
        if model is None:
            model = StudentRiskHGT(
                in_dims=ckpt["in_dims"],
                metadata=data.metadata(),
                hidden_channels=ckpt["hidden_channels"],
                num_heads=ckpt["num_heads"],
                num_layers=2,
                dropout=0.0,
            ).to(device)
            model.load_state_dict(ckpt["model_state_dict"])
    else:
        eval_model = StudentRiskHGT(
            in_dims={nt: data[nt].x.size(-1) for nt in data.node_types},
            metadata=data.metadata(),
            hidden_channels=model.hidden_channels,
            num_heads=model.convs[0].heads,
            num_layers=len(model.convs),
            dropout=0.0,
        ).to(device)
        eval_model.load_state_dict({k: v.detach().cpu() for k, v in model.state_dict().items()})
        model = eval_model

    model.eval()
    temp = max(0.05, float(temperature))
    val_mask = data["student"].val_mask
    val_idx = torch.where(val_mask)[0]
    y_val = data["student"].y[val_mask].cpu().numpy()

    with torch.no_grad():
        base_logits = model(data.x_dict, data.edge_index_dict) / temp
        base_probs = torch.softmax(base_logits[val_mask], dim=-1)[:, 1].cpu().numpy()
    base_auc = float(roc_auc_score(y_val, base_probs))

    # 1. Integrated Gradients along straight-line path from train mean baseline to validation nodes
    x_orig = data["student"].x.detach()
    x_base = x_orig[data["student"].train_mask].mean(dim=0, keepdim=True)
    total_grad = torch.zeros_like(x_orig[val_mask])
    for alpha in np.linspace(1.0 / ig_steps, 1.0, ig_steps):
        xd = {nt: data[nt].x.clone().detach() for nt in data.node_types}
        interp = x_orig.clone()
        interp[val_mask] = x_base + float(alpha) * (x_orig[val_mask] - x_base)
        interp.requires_grad_(True)
        xd["student"] = interp
        model.zero_grad()
        lg = model(xd, data.edge_index_dict) / temp
        probs_step = torch.softmax(lg[val_mask], dim=-1)[:, 1]
        probs_step.sum().backward()
        total_grad += interp.grad[val_mask].detach()

    ig_raw = ((total_grad / float(ig_steps)) * (x_orig[val_mask] - x_base)).abs().mean(dim=0).cpu().numpy()
    ig_share = ig_raw / (float(ig_raw.sum()) + 1e-12)

    # 2. Node-feature Permutation Importance on the heterogeneous graph
    rng = np.random.RandomState(random_state)
    num_feats = min(len(FEATURE_COLS), int(x_orig.size(1)))
    features_out = []
    for i, col in enumerate(FEATURE_COLS[:num_feats]):
        auc_drops = []
        prob_shifts = []
        with torch.no_grad():
            for _ in range(n_repeats):
                xd = {nt: data[nt].x.clone() for nt in data.node_types}
                perm_idx = val_idx[torch.from_numpy(rng.permutation(len(val_idx)))]
                xd["student"][val_idx, i] = x_orig[perm_idx, i]
                pr = torch.softmax(model(xd, data.edge_index_dict)[val_mask] / temp, dim=-1)[:, 1].cpu().numpy()
                auc_drops.append(base_auc - float(roc_auc_score(y_val, pr)))
                prob_shifts.append(float(np.mean(np.abs(base_probs - pr))))

        perm_mean = max(0.0, round(float(np.mean(auc_drops)), 4))
        features_out.append({
            "feature_key": col,
            "feature_name": FEATURE_LABELS_VI.get(col, col),
            "gnn_ig_importance": round(float(ig_share[i]), 4),
            "gnn_permutation_shift": round(float(np.mean(prob_shifts)), 4),
            "permutation_importance": perm_mean,
            "permutation_std": round(float(np.std(auc_drops)), 4),
        })

    features_out.sort(key=lambda x: (x["permutation_importance"], x["gnn_ig_importance"]), reverse=True)
    num_students = int(data["student"].num_nodes)
    num_fmt = f"{num_students:,}".replace(",", ".")
    payload = {
        "model": f"GNN HGT + Peer Graph ({num_fmt} SV OULAD, Calibrated)",
        "method": (
            "Phân bổ độ quan trọng đặc trưng toàn cục trên mô hình GNN HGT + Peer Graph: "
            "Integrated Gradients XAI trên đồ thị dị thể và mức biến thiên dự báo khi xáo trộn đặc trưng nút (Node Permutation) trên tập kiểm định."
        ),
        "features": features_out,
    }

    fi_path = os.path.join(processed_dir, "feature_importance.json")
    with open(fi_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, indent=2, ensure_ascii=False)

    print("\n=== GLOBAL FEATURE IMPORTANCE (Calibrated GNN HGT + Peer Graph, VAL split) ===")
    for it in features_out:
        print(
            f"  {it['feature_key']:<22} ig={it['gnn_ig_importance']:.4f}  "
            f"perm_shift={it['gnn_permutation_shift']:.4f}  auc_drop={it['permutation_importance']:+.4f}"
        )
    print(f"[OK] Saved GNN global feature importance to: {fi_path}")
    return payload


@torch.no_grad()
def evaluate_split(model, data, mask, threshold: float = None, temperature: float = 1.0) -> dict:
    model.eval()
    logits = model(data.x_dict, data.edge_index_dict) / max(0.05, float(temperature))
    probs = torch.softmax(logits[mask], dim=-1)[:, 1].cpu().numpy()
    y_true = data["student"].y[mask].cpu().numpy()

    if threshold is None:
        best_t = 0.50
        best_f1 = -1.0
        for t in np.linspace(0.30, 0.70, 41):
            p = (probs >= t).astype(int)
            rec = float(recall_score(y_true, p, pos_label=1, zero_division=0))
            f1_m = float(f1_score(y_true, p, average="macro", zero_division=0))
            score = f1_m + (0.15 if rec >= 0.80 else 0.0)
            if score > best_f1:
                best_f1 = score
                best_t = float(t)
        threshold = best_t

    preds = (probs >= threshold).astype(int)
    f1_macro = float(f1_score(y_true, preds, average="macro", zero_division=0))
    f1_risk = float(f1_score(y_true, preds, pos_label=1, zero_division=0))
    recall_risk = float(recall_score(y_true, preds, pos_label=1, zero_division=0))
    precision_risk = float(precision_score(y_true, preds, pos_label=1, zero_division=0))
    auc = float(roc_auc_score(y_true, probs))

    return {
        "f1_macro": round(f1_macro, 4),
        "f1_risk": round(f1_risk, 4),
        "recall_risk": round(recall_risk, 4),
        "precision_risk": round(precision_risk, 4),
        "auc_roc": round(auc, 4),
        "threshold": round(threshold, 2),
    }


def train_hgt_model(epochs: int = 120, lr: float = 0.003, hidden_channels: int = 64, num_heads: int = 4,
                    raw_dir: str | None = None, processed_dir: str = PROCESSED_DIR, models_dir: str = MODELS_DIR,
                    split_strategy: str = "stratified", run_baseline_models: bool = True, feature_importance: bool = True):
    torch.manual_seed(42)
    np.random.seed(42)
    os.makedirs(models_dir, exist_ok=True)

    # 1. Build/Load Graph & Run Baselines
    graph_args = {"output_dir": processed_dir, "force_regen": True, "split_strategy": split_strategy}
    if raw_dir is not None:
        graph_args["raw_dir"] = raw_dir
    data = build_heterogeneous_graph(**graph_args)
    baseline_results = run_baselines(processed_dir) if run_baseline_models else {}

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    print(f"\n[TRAIN] Training StudentRiskHGT ({data['student'].num_nodes} students) on device: {device}")
    data = data.to(device)

    in_dims = {nt: data[nt].x.size(-1) for nt in data.node_types}
    model = StudentRiskHGT(
        in_dims=in_dims,
        metadata=data.metadata(),
        hidden_channels=hidden_channels,
        num_heads=num_heads,
        num_layers=2,
        dropout=0.25,
    ).to(device)

    # 2. Compute class weights for FocalLoss
    y_train_np = data["student"].y[data["student"].train_mask].cpu().numpy()
    weights = compute_class_weight("balanced", classes=np.array([0, 1]), y=y_train_np)
    weights[1] *= 1.15
    class_weights = torch.tensor(weights, dtype=torch.float, device=device)

    criterion = FocalLoss(weight=class_weights, alpha=0.65, gamma=2.0)
    optimizer = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=1e-4)
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, T_max=epochs)

    best_score = -1.0
    best_epoch = 0
    ckpt_path = os.path.join(models_dir, "best_hgt_model.pt")

    for epoch in range(1, epochs + 1):
        model.train()
        optimizer.zero_grad()
        out = model(data.x_dict, data.edge_index_dict)
        train_mask = data["student"].train_mask
        loss = criterion(out[train_mask], data["student"].y[train_mask])
        loss.backward()
        optimizer.step()
        scheduler.step()

        if epoch % 10 == 0 or epoch == epochs:
            val_metrics = evaluate_split(model, data, data["student"].val_mask)
            composite = 0.40 * val_metrics["recall_risk"] + 0.35 * val_metrics["f1_macro"] + 0.25 * val_metrics["auc_roc"]
            if composite > best_score:
                best_score = composite
                best_epoch = epoch
                torch.save({
                    "epoch": epoch,
                    "model_state_dict": model.state_dict(),
                    "in_dims": in_dims,
                    "hidden_channels": hidden_channels,
                    "num_heads": num_heads,
                    "temperature": 1.0,
                    "val_metrics": val_metrics,
                }, ckpt_path)

            if epoch % 20 == 0 or epoch == epochs:
                print(
                    f"Epoch {epoch:03d}/{epochs:03d} | Loss: {loss.item():.4f} | "
                    f"Val F1: {val_metrics['f1_macro']:.4f} | Val Recall(Risk): {val_metrics['recall_risk']:.4f} | "
                    f"Val AUC: {val_metrics['auc_roc']:.4f}"
                )

    # 3. Post-hoc Temperature Scaling Calibration (fitted strictly on val_mask)
    best_ckpt = torch.load(ckpt_path, map_location=device, weights_only=False)
    model.load_state_dict(best_ckpt["model_state_dict"])
    model.eval()
    with torch.no_grad():
        all_logits = model(data.x_dict, data.edge_index_dict)

    cal_report = fit_temperature_scaling(
        logits_val=all_logits[data["student"].val_mask],
        y_val=data["student"].y[data["student"].val_mask],
        logits_test=all_logits[data["student"].test_mask],
        y_test=data["student"].y[data["student"].test_mask],
        num_students=int(data["student"].num_nodes),
    )
    opt_temp = float(cal_report["optimal_temperature"])

    cal_val_metrics = evaluate_split(model, data, data["student"].val_mask, temperature=opt_temp)
    best_test_metrics = evaluate_split(
        model,
        data,
        data["student"].test_mask,
        threshold=cal_val_metrics["threshold"],
        temperature=opt_temp,
    )
    best_test_metrics["temperature"] = opt_temp
    best_test_metrics["ece"] = cal_report["ece_after"]
    best_test_metrics["brier"] = cal_report["brier_after"]

    best_ckpt["causal_pipeline_version"] = 2
    best_ckpt["split_strategy"] = split_strategy
    best_ckpt["temperature"] = opt_temp
    best_ckpt["val_metrics"] = cal_val_metrics
    torch.save(best_ckpt, ckpt_path)

    cal_path = os.path.join(processed_dir, "calibration_metrics.json")
    with open(cal_path, "w", encoding="utf-8") as f:
        json.dump(cal_report, f, indent=2, ensure_ascii=False)
    print(
        f"[CALIBRATION] T*={opt_temp:.4f} | ECE: {cal_report['ece_before']:.4f} -> {cal_report['ece_after']:.4f} | "
        f"Brier: {cal_report['brier_before']:.4f} -> {cal_report['brier_after']:.4f}"
    )

    print(f"\n[OK] Best Calibrated HGT checkpoint saved at epoch {best_epoch} -> {ckpt_path}")
    if feature_importance:
        compute_gnn_feature_importance(model=model, data=data, temperature=opt_temp, processed_dir=processed_dir, models_dir=models_dir)
    print("\n=== FINAL BENCHMARK SUMMARY (TEST SET) ===")
    all_benchmarks = dict(baseline_results)
    all_benchmarks["HGT (HeteroGNN)"] = best_test_metrics

    print(f"{'Model':<22} | {'F1 (Macro)':<10} | {'F1 (Risk)':<10} | {'Recall (Risk)':<13} | {'AUC-ROC':<10}")
    print("-" * 78)
    for name, m in all_benchmarks.items():
        print(f"{name:<22} | {m['f1_macro']:<10.4f} | {m['f1_risk']:<10.4f} | {m['recall_risk']:<13.4f} | {m['auc_roc']:<10.4f}")

    summary_path = os.path.join(processed_dir, "benchmark_summary.json")
    with open(summary_path, "w", encoding="utf-8") as f:
        json.dump(all_benchmarks, f, indent=2, ensure_ascii=False)
    print(f"[OK] Saved full benchmark comparison to: {summary_path}")
    return all_benchmarks


if __name__ == "__main__":
    train_hgt_model()
