"""Execute the original teaching examples and validate the draft review bank."""
import json
import re
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]


def example_namespace(name):
    text = (ROOT / "knowledge-vault" / "mon-hoc" / name).read_text(encoding="utf-8")
    namespace = {}
    for code in re.findall(r"```python\n(.*?)```", text, re.DOTALL):
        exec(compile(code, name, "exec"), namespace)
    return namespace


def test_factorial_example_results_and_invalid_inputs():
    factorial = example_namespace("concept_con_tro_de_quy.md")["factorial"]
    assert [factorial(n) for n in (0, 1, 3, 4)] == [1, 1, 6, 24]
    for bad in (-1, 1.5, True):
        with pytest.raises(ValueError):
            factorial(bad)


def test_bfs_example_handles_cycles_and_isolated_vertices():
    bfs = example_namespace("concept_cay_va_do_thi.md")["bfs"]
    graph = {"A": ["B", "C"], "B": ["A", "D"], "C": ["A", "D"], "D": ["B", "C"], "E": []}
    assert bfs(graph, "A") == ["A", "B", "C", "D"]
    assert bfs(graph, "E") == ["E"]


def test_question_bank_has_independent_ids_sources_and_honest_approval_status():
    bank = json.loads((ROOT / "ai-service/evaluations/academic_question_bank.json").read_text(encoding="utf-8"))
    cases = bank["cases"]
    assert len(cases) == len({c["id"] for c in cases}) == len({c["question"] for c in cases}) == 100
    assert sum(c["split"] == "holdout_draft" for c in cases) == 20
    assert all(c["approval_status"] == "draft_not_teacher_reviewed" for c in cases)
    assert all(c["expected_criteria"] and all(c["expected_criteria"]) for c in cases)
    assert all((ROOT / source).is_file() for c in cases for source in c["sources"])
