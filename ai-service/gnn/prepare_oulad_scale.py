"""
Stratified OULAD extraction with explicit observation-time and missing-data provenance.

Reads directly from `open+university+learning+analytics+dataset.zip`:
  1. Selects the canonical presentation (`2014J`) per OULAD module (`AAA..GGG`) so `code_module`
     is 1-to-1 with course presentation and free of cross-semester assessment ID collisions.
  2. Stratified-samples `target_students` (default 3,000) unique students preserving exact
     `(code_module, final_result)` proportions from real OULAD.
  3. Maps `id_student` to sequential IDs `1..target_students` (preserving API contracts while
     recording `oulad_original_id` for full academic traceability).
  4. Leaves unavailable GPA, classroom attendance and grading publication time missing
     with explicit unavailable-field provenance; no fabricated prior GPA or attendance.
"""
import os
import json
import zipfile
import numpy as np
import pandas as pd
from sklearn.model_selection import train_test_split

RAW_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "data", "raw"))
DEFAULT_OULAD_ZIP = r"C:\DulieuoD\DACN\open+university+learning+analytics+dataset.zip"

def extract_oulad_3000(
    zip_path: str = DEFAULT_OULAD_ZIP,
    out_dir: str = RAW_DIR,
    target_students: int = 3000,
    seed: int = 42,
) -> dict:
    if not os.path.isfile(zip_path):
        raise FileNotFoundError(f"OULAD archive not found at: {zip_path}")

    os.makedirs(out_dir, exist_ok=True)

    with zipfile.ZipFile(zip_path, "r") as zf:
        courses_raw = pd.read_csv(zf.open("courses.csv"), na_values=["?", ""])
        assessments_raw = pd.read_csv(zf.open("assessments.csv"), na_values=["?", ""])
        vle_raw = pd.read_csv(zf.open("vle.csv"), na_values=["?", ""])
        si_raw = pd.read_csv(zf.open("studentInfo.csv"), na_values=["?", ""])
        reg_raw = pd.read_csv(zf.open("studentRegistration.csv"), na_values=["?", ""])
        sa_raw = pd.read_csv(zf.open("studentAssessment.csv"), na_values=["?", ""])

        # 1. Pick canonical presentation per module (prefer 2014J, fallback to largest presentation)
        canonical_pairs = []
        for mod, grp in si_raw.groupby("code_module"):
            pres_counts = grp["code_presentation"].value_counts()
            chosen_pres = "2014J" if "2014J" in pres_counts.index else str(pres_counts.index[0])
            canonical_pairs.append((mod, chosen_pres))
        pair_df = pd.DataFrame(canonical_pairs, columns=["code_module", "code_presentation"])

        si_pool = si_raw.merge(pair_df, on=["code_module", "code_presentation"], how="inner")
        si_pool = si_pool.drop_duplicates(subset=["id_student"]).reset_index(drop=True)

        # 2. Stratified sample of 3,000 real OULAD students
        strat_key = si_pool["code_module"].astype(str) + "__" + si_pool["final_result"].astype(str)
        if len(si_pool) > target_students:
            sampled_si, _ = train_test_split(
                si_pool,
                train_size=target_students,
                stratify=strat_key,
                random_state=seed,
            )
        else:
            sampled_si = si_pool.copy()

        sampled_si = sampled_si.sort_values(["code_module", "id_student"]).reset_index(drop=True)
        orig_to_new = {int(orig): idx + 1 for idx, orig in enumerate(sampled_si["id_student"].tolist())}
        sampled_orig_ids = set(orig_to_new.keys())

        # 3. Filter courses, assessments & VLE to canonical module presentations
        courses_out = courses_raw.merge(pair_df, on=["code_module", "code_presentation"], how="inner").drop_duplicates(subset=["code_module"]).reset_index(drop=True)
        mod_lengths = dict(zip(courses_out["code_module"], courses_out["module_presentation_length"]))

        assessments_out = assessments_raw.merge(pair_df, on=["code_module", "code_presentation"], how="inner").copy()
        assessments_out["date"] = assessments_out.apply(
            lambda r: float(mod_lengths.get(r["code_module"], 240)) if pd.isna(r["date"]) else float(r["date"]),
            axis=1,
        )
        assessments_out["weight"] = assessments_out["weight"].fillna(20.0)
        assessments_out = assessments_out.sort_values(["code_module", "date", "id_assessment"]).reset_index(drop=True)
        assessments_out["concept_idx"] = [i % 4 for i in range(len(assessments_out))]
        valid_ass_ids = set(assessments_out["id_assessment"].tolist())

        # Stream-filter studentVle.csv in chunks from zip for the 3,000 sampled students
        vle_candidate = vle_raw.merge(pair_df, on=["code_module", "code_presentation"], how="inner").copy()
        valid_site_pool = set(vle_candidate["id_site"].tolist())

        svle_chunks = []
        with zf.open("studentVle.csv") as vf:
            for chunk in pd.read_csv(vf, chunksize=250_000, na_values=["?", ""]):
                sub = chunk[chunk["id_student"].isin(sampled_orig_ids) & chunk["id_site"].isin(valid_site_pool)]
                if len(sub) > 0:
                    svle_chunks.append(sub[["code_module", "code_presentation", "id_student", "id_site", "date", "sum_click"]])

        svle_all = pd.concat(svle_chunks, ignore_index=True) if svle_chunks else pd.DataFrame(
            columns=["code_module", "code_presentation", "id_student", "id_site", "date", "sum_click"]
        )

    # A student may appear in several modules; only retain the sampled enrollment.
    svle_all = svle_all.merge(sampled_si[["id_student", "code_module", "code_presentation"]],
                              on=["id_student", "code_module", "code_presentation"], how="inner")

    # Select by catalog ID, not full-term traffic (which reveals future behaviour).
    top_sites = set(vle_candidate.sort_values("id_site")["id_site"].head(420))

    vle_out = vle_candidate[vle_candidate["id_site"].isin(top_sites)].copy().reset_index(drop=True)
    vle_out["week_from"] = vle_out["week_from"].fillna(1.0).clip(lower=1.0, upper=16.0)
    vle_out["week_to"] = vle_out["week_to"].fillna(vle_out["week_from"] + 2.0).clip(lower=1.0, upper=16.0)
    vle_out["concept_idx"] = [i % 4 for i in range(len(vle_out))]

    svle_filtered = svle_all[svle_all["id_site"].isin(top_sites)].copy()
    svle_filtered["date"] = svle_filtered["date"].clip(lower=0)
    svle_filtered = (
        svle_filtered.groupby(["code_module", "code_presentation", "id_student", "id_site", "date"], as_index=False)["sum_click"]
        .sum()
    )
    # Retain the first event for each student/week. Selection within a completed
    # week never changes when later activity is appended; unlike whole-term stride sampling.
    svle_filtered = svle_filtered.sort_values(["id_student", "date", "id_site"])
    svle_filtered["_week"] = (svle_filtered["date"] // 7).astype(int)
    svle_out = svle_filtered.drop_duplicates(["id_student", "_week"], keep="first").drop(columns=["_week"]).copy()
    svle_out["id_student"] = svle_out["id_student"].map(orig_to_new)

    # 4. Filter studentRegistration & studentAssessment
    reg_out = reg_raw.merge(
        sampled_si[["id_student", "code_module", "code_presentation"]],
        on=["id_student", "code_module", "code_presentation"],
        how="inner",
    ).drop_duplicates(subset=["id_student"]).copy()
    reg_out["date_registration"] = reg_out["date_registration"].fillna(-14.0)
    reg_out["id_student"] = reg_out["id_student"].map(orig_to_new)

    sa_out = sa_raw[sa_raw["id_student"].isin(sampled_orig_ids) & sa_raw["id_assessment"].isin(valid_ass_ids)].copy()
    sa_out = sa_out.merge(assessments_out[["id_assessment", "code_module"]], on="id_assessment")
    sa_out = sa_out.merge(sampled_si[["id_student", "code_module"]], on=["id_student", "code_module"], how="inner").drop(columns=["code_module"])
    sa_out["score"] = sa_out["score"].fillna(0.0)
    sa_out["id_student"] = sa_out["id_student"].map(orig_to_new)

    # OULAD does not supply prior-semester GPA or physical classroom attendance.
    # Keep both unavailable rather than synthesizing them from current/future outcomes.
    sampled_si["oulad_original_id"] = sampled_si["id_student"]
    sampled_si["id_student"] = sampled_si["id_student"].map(orig_to_new)
    for name in ("gpa_hk1", "gpa_hk2", "gpa_hk3", "gpa_hk4", "gpa_cumulative", "gpa_latest"):
        sampled_si[name] = np.nan
    att_out = pd.DataFrame(columns=["id_student", "code_module", "session_no", "week", "concept_idx", "attended"])
    # There is no grading publication date in OULAD. Static evaluation can use
    # end-of-course scores, temporal evaluation must not assume their release time.
    sa_out["score_available_day"] = np.nan

    si_cols = [
        "id_student", "oulad_original_id", "code_module", "code_presentation",
        "gender", "region", "highest_education", "imd_band", "age_band",
        "num_of_prev_attempts", "studied_credits",
        "gpa_hk1", "gpa_hk2", "gpa_hk3", "gpa_hk4", "gpa_cumulative", "gpa_latest",
        "disability", "final_result",
    ]
    sampled_si = sampled_si[si_cols]

    courses_out.to_csv(os.path.join(out_dir, "courses.csv"), index=False)
    vle_out.to_csv(os.path.join(out_dir, "vle.csv"), index=False)
    assessments_out.to_csv(os.path.join(out_dir, "assessments.csv"), index=False)
    sampled_si.to_csv(os.path.join(out_dir, "studentInfo.csv"), index=False)
    reg_out.to_csv(os.path.join(out_dir, "studentRegistration.csv"), index=False)
    sa_out.to_csv(os.path.join(out_dir, "studentAssessment.csv"), index=False)
    svle_out.to_csv(os.path.join(out_dir, "studentVle.csv"), index=False)
    att_out.to_csv(os.path.join(out_dir, "studentAttendance.csv"), index=False)

    stats = {
        "students": len(sampled_si),
        "courses": len(courses_out),
        "assessments": len(assessments_out),
        "vle_sites": len(vle_out),
        "student_assessments": len(sa_out),
        "student_vle_rows": len(svle_out),
        "attendance_rows": len(att_out),
        "at_risk_rate": round(float(sampled_si["final_result"].isin(["Fail", "Withdrawn"]).mean()), 4),
    }
    provenance = {
        "source": "OULAD archive", "causal_pipeline_version": 2,
        "synthetic": False, "students": len(sampled_si), "sampling_seed": seed,
        "prior_gpa": "unavailable; missing sentinel 0 only inside model tensors",
        "classroom_attendance": "unavailable; no simulated attendance records",
        "score_publication_time": "unavailable; exclude grades from temporal snapshots",
        "vle_sampling": "catalog first420 sites; earliest event per observed student-week",
        "limitations": ["VLE click totals are sampled, not full engagement counts", "Canonical presentation per module; not a chronological holdout"],
    }
    with open(os.path.join(out_dir, "provenance.json"), "w", encoding="utf-8") as f:
        json.dump(provenance, f, ensure_ascii=False, indent=2)
    print(f"[OULAD-3000] Extracted stratified real OULAD dataset: {stats}")
    return stats


if __name__ == "__main__":
    extract_oulad_3000()
