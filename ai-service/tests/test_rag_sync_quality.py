"""RAG source integrity and retrieval scopes; fake embeddings, temporary databases only."""
import threading
from concurrent.futures import ThreadPoolExecutor
from types import SimpleNamespace

import pytest

from rag.embedder import EMBEDDING_DIM, EmbeddingUnavailable
from rag.obsidian_watcher import ObsidianVaultSync, VaultFileChangeHandler
from rag.vector_store import ObsidianVectorStore


class FakeEmbedder:
    model = "offline-sync-quality-test"
    configured = True

    def __init__(self):
        self.calls = []
        self.fail_text = None

    def get_embedding(self, text, *, task_type=None):
        self.calls.append(text)
        if self.fail_text and self.fail_text in text:
            raise EmbeddingUnavailable("controlled failure")
        return [1.0] + [0.0] * (EMBEDDING_DIM - 1)

    def close(self):
        pass


@pytest.fixture
def setup(tmp_path):
    vault = tmp_path / "vault"
    vault.mkdir()
    embedder = FakeEmbedder()
    store = ObsidianVectorStore(str(tmp_path / "db"), embedder=embedder)
    sync = ObsidianVaultSync(str(vault), store=store)
    yield vault, store, sync, embedder
    store.close()


def documents(store, source):
    return store.collection.get(where={"source": source}, include=["documents"])["documents"]


def test_shrinking_source_prunes_trailing_chunks_without_touching_other_sources(setup):
    vault, store, sync, embedder = setup
    path = vault / "one.md"
    path.write_text("First paragraph. " * 40 + "\n\n" + "Second paragraph. " * 40, encoding="utf-8")
    assert sync.sync_file(str(path))
    assert len(documents(store, "one.md")) == 2
    store.replace_source("other.md", ["Keep this source."], {})
    path.write_text("Only one remaining paragraph. " * 3, encoding="utf-8")
    assert sync.sync_file(str(path))
    assert len(documents(store, "one.md")) == 1
    assert documents(store, "other.md") == ["Keep this source."]


def test_embedding_failure_keeps_entire_previous_source_and_reuses_vectors(setup):
    vault, store, sync, embedder = setup
    store.replace_source("one.md", ["previous first", "previous second"], {})
    embedder.fail_text = "FAIL"
    with pytest.raises(EmbeddingUnavailable):
        store.replace_source("one.md", ["new first", "FAIL second"], {})
    assert documents(store, "one.md") == ["previous first", "previous second"]
    calls = len(embedder.calls)
    store.replace_source("one.md", ["previous first", "previous second"], {"title": "new title"})
    assert len(embedder.calls) == calls


def test_empty_file_delete_move_and_delayed_delete_event(setup):
    vault, store, sync, _ = setup
    old = vault / "old.md"
    new = vault / "new.md"
    old.write_text("Original learning content. " * 3, encoding="utf-8")
    assert sync.sync_file(str(old))
    handler = VaultFileChangeHandler(sync)
    old.rename(new)
    handler.on_moved(SimpleNamespace(src_path=str(old), dest_path=str(new), is_directory=False))
    assert not documents(store, "old.md") and documents(store, "new.md")
    new.write_text("", encoding="utf-8")
    assert sync.sync_file(str(new))
    assert not documents(store, "new.md")
    new.write_text("Recreated teaching content. " * 3, encoding="utf-8")
    assert sync.sync_file(str(new))
    handler.on_deleted(SimpleNamespace(src_path=str(new), is_directory=False))
    assert documents(store, "new.md")  # stale event cannot remove a recreated file
    new.unlink()
    handler.on_deleted(SimpleNamespace(src_path=str(new), is_directory=False))
    assert not documents(store, "new.md")


def test_failed_move_preserves_old_index_until_destination_ready(setup):
    vault, store, sync, embedder = setup
    old, new = vault / "old.md", vault / "new.md"
    old.write_text("Safe previous text. " * 4, encoding="utf-8")
    assert sync.sync_file(str(old))
    old.rename(new)
    new.write_text("FAIL replacement content. " * 4, encoding="utf-8")
    embedder.fail_text = "FAIL"
    assert not sync.move_file(str(old), str(new))
    assert documents(store, "old.md") and not documents(store, "new.md")


def test_complete_scan_prunes_deleted_sources_but_failed_scan_does_not(setup):
    vault, store, sync, embedder = setup
    store.replace_source("deleted.md", ["Previously indexed."], {})
    path = vault / "current.md"
    path.write_text("FAIL incoming teaching text. " * 3, encoding="utf-8")
    embedder.fail_text = "FAIL"
    assert not sync.sync_all()["sync_complete"]
    assert documents(store, "deleted.md")
    embedder.fail_text = None
    assert sync.sync_all()["sync_complete"]
    assert not documents(store, "deleted.md")


def test_outside_vault_path_cannot_index_or_remove_source(setup, tmp_path):
    _, store, sync, _ = setup
    outside = tmp_path / "outside.md"
    outside.write_text("Do not index outside vault. " * 3, encoding="utf-8")
    assert not sync.sync_file(str(outside))
    assert not sync.remove_file(str(outside))
    assert store.collection.count() == 0


def test_scoped_retrieval_excludes_dataset_and_experiment_documents(setup):
    _, store, _, _ = setup
    store.replace_source("mon-hoc/recursion.md", ["Recursion has a base case."], {})
    store.replace_source("quy-che/attendance.md", ["Demo attendance convention."], {})
    store.replace_source("tu-dien-truong/noise.md", ["Dataset field definition."], {})
    assert {r["metadata"]["source_type"] for r in store.search("question", 2)} == {"teaching", "policy"}
    assert [r["metadata"]["source_type"] for r in store.search("question", 2, category="teaching")] == ["teaching"]
    assert store.search("question", category="advising") == []
    with pytest.raises(ValueError):
        store.search("question", category="unknown")


def test_concurrent_source_replacements_never_leave_mixed_tail(setup):
    _, store, _, _ = setup
    first, second = ["A1", "A2", "A3"], ["B1"]
    barrier = threading.Barrier(2)
    def update(chunks):
        barrier.wait()
        store.replace_source("race.md", chunks, {})
    with ThreadPoolExecutor(max_workers=2) as pool:
        tasks = [pool.submit(update, chunks) for chunks in (first, second)]
        for task in tasks:
            task.result()
    assert documents(store, "race.md") in (first, second)


def test_directory_rename_and_delete_reconcile_child_sources(setup):
    vault, store, sync, _ = setup
    folder = vault / "mon-hoc"
    folder.mkdir()
    (folder / "lesson.md").write_text("Learning example content. " * 3, encoding="utf-8")
    assert sync.sync_all()["sync_complete"]
    moved = vault / "renamed"
    folder.rename(moved)
    handler = VaultFileChangeHandler(sync)
    handler.on_moved(SimpleNamespace(src_path=str(folder), dest_path=str(moved), is_directory=True))
    assert not documents(store, "mon-hoc/lesson.md")
    assert documents(store, "renamed/lesson.md")
    (moved / "lesson.md").unlink()
    moved.rmdir()
    handler.on_deleted(SimpleNamespace(src_path=str(moved), is_directory=True))
    assert store.collection.count() == 0


def test_missing_vault_does_not_wipe_index(setup):
    vault, store, sync, _ = setup
    store.replace_source("retained.md", ["Keep when mount missing."], {})
    vault.rmdir()
    assert not sync.sync_all()["sync_complete"]
    assert documents(store, "retained.md")


def test_every_policy_chunk_carries_demo_authority_label(setup):
    vault, store, sync, _ = setup
    folder = vault / "quy-che"
    folder.mkdir()
    path = folder / "demo.md"
    path.write_text("Attendance convention. " * 30 + "\n\n" + "Data scope convention. " * 30, encoding="utf-8")
    assert sync.sync_file(str(path))
    assert all(text.startswith("[Cấu hình DEMO") for text in documents(store, "quy-che/demo.md"))


def test_watcher_can_be_disabled_without_creating_store_or_observer(monkeypatch):
    import rag.obsidian_watcher as watcher
    monkeypatch.setenv("AI_VAULT_WATCH_ENABLED", "false")
    monkeypatch.setattr(watcher, "Observer", lambda: pytest.fail("Disabled watcher must not start threads"))
    assert watcher.start_live_watcher() is None
