import os
import re
import sys
import threading
import glob
from pathlib import Path
from watchdog.observers import Observer
from watchdog.events import FileSystemEventHandler
from .vector_store import ObsidianVectorStore, classify_source
from .embedder import GeminiEmbedder, EmbeddingUnavailable

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

DEFAULT_VAULT_PATH = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", "knowledge-vault"))
VECTOR_BLOCK_START = "<!-- VECTOR_LINKS_START -->"
VECTOR_BLOCK_END = "<!-- VECTOR_LINKS_END -->"


class ObsidianVaultSync:
    def __init__(self, vault_path: str = DEFAULT_VAULT_PATH, store: ObsidianVectorStore = None):
        self.vault_path = os.path.abspath(vault_path)
        self.store = store if store is not None else ObsidianVectorStore()
        self._is_updating_links = False

    def source_for_path(self, file_path: str) -> str:
        """Reject paths/symlinks outside the configured vault, including deleted paths."""
        root = Path(self.vault_path).resolve()
        relative = Path(file_path).resolve().relative_to(root)
        if any(part.startswith(".") for part in relative.parts):
            raise ValueError("Hidden vault paths are not indexed")
        return relative.as_posix()

    @staticmethod
    def strip_vector_block(content: str) -> str:
        """Remove auto-generated vector similarity block before chunking/embedding."""
        pattern = re.compile(
            rf"\n*{re.escape(VECTOR_BLOCK_START)}.*?{re.escape(VECTOR_BLOCK_END)}\n*",
            flags=re.DOTALL
        )
        return pattern.sub("\n", content).strip()

    @staticmethod
    def extract_title(content: str, fallback_name: str) -> str:
        """Extract first H1 heading from markdown or fallback to filename."""
        for line in content.splitlines():
            line_s = line.strip()
            if line_s.startswith("# "):
                return line_s[2:].strip()
        return fallback_name

    def chunk_markdown(self, content: str, min_length: int = 40) -> list[str]:
        """Split markdown content by sections or double newlines."""
        clean_content = self.strip_vector_block(content)
        paragraphs = clean_content.split("\n\n")
        chunks = []
        current_chunk = ""

        for p in paragraphs:
            p_strip = p.strip()
            if not p_strip:
                continue
            if len(current_chunk) + len(p_strip) < 500:
                current_chunk += "\n\n" + p_strip if current_chunk else p_strip
            else:
                if len(current_chunk) >= min_length:
                    chunks.append(current_chunk)
                current_chunk = p_strip

        if len(current_chunk) >= min_length:
            chunks.append(current_chunk)

        return chunks

    def sync_file(self, file_path: str, *, stop_event: threading.Event = None) -> bool:
        """Index a single markdown file into ChromaDB."""
        if not file_path.lower().endswith(".md"):
            return True
        try:
            rel_path = self.source_for_path(file_path)
            with self.store.source_sync_lock:
                with open(file_path, "r", encoding="utf-8") as f:
                    content = f.read()
                chunks = self.chunk_markdown(content)
                if classify_source(rel_path) == "policy":
                    chunks = ["[Cấu hình DEMO của dự án; chưa được trường phê duyệt.]\n" + chunk for chunk in chunks]
                metadata = {"file_name": os.path.basename(file_path),
                            "title": self.extract_title(content, Path(file_path).stem),
                            "approval_status": "draft_not_teacher_reviewed"}
                if not self.store.replace_source(rel_path, chunks, metadata, stop_event=stop_event):
                    return False
            print(f"[OK] Indexed {len(chunks)} chunks from: {rel_path}")
            return True
        except EmbeddingUnavailable as e:
            print(f"[WARN] Vault indexing paused: {e}")
            return False
        except Exception as e:
            print(f"[ERROR] Vault indexing failed ({type(e).__name__}).")
            return False

    def remove_file(self, file_path: str) -> bool:
        try:
            source = self.source_for_path(file_path)
            if not source.lower().endswith(".md"):
                return True
            with self.store.source_sync_lock:
                # A delayed delete event must not remove a file recreated meanwhile.
                if os.path.isfile(file_path):
                    return self.sync_file(file_path)
                self.store.delete_source(source)
            return True
        except Exception as exc:
            print(f"[ERROR] Vault removal failed ({type(exc).__name__}).")
            return False

    def move_file(self, old_path: str, new_path: str) -> bool:
        with self.store.source_sync_lock:
            if new_path.lower().endswith(".md"):
                try:
                    self.source_for_path(new_path)
                except ValueError:
                    return self.remove_file(old_path)
                if not self.sync_file(new_path):
                    return False  # retain previous document until new source is ready
            return self.remove_file(old_path)

    def prune_missing_sources(self) -> bool:
        if not os.path.isdir(self.vault_path):
            return False
        with self.store.source_sync_lock:
            for source in self.store.indexed_sources():
                candidate = os.path.join(self.vault_path, source)
                if not os.path.isfile(candidate) and not self.remove_file(candidate):
                    return False
        return True
    def update_vector_links_in_vault(self, files: list[str], top_k: int = 4, min_similarity: float = 0.18) -> int:
        """
        Compute ChromaDB/Embedding Cosine Similarity between all Markdown files in the vault
        and inject Obsidian [[wikilinks]] so Obsidian Graph View displays semantic vector edges.
        """
        self._is_updating_links = True
        doc_records = []
        try:
            for file_path in files:
                if not file_path.endswith(".md"):
                    continue
                with open(file_path, "r", encoding="utf-8") as f:
                    raw_content = f.read()

                base_content = self.strip_vector_block(raw_content)
                stem = os.path.splitext(os.path.basename(file_path))[0]
                rel_path = os.path.relpath(file_path, self.vault_path).replace("\\", "/")
                rel_no_ext = os.path.splitext(rel_path)[0]
                title = self.extract_title(base_content, stem)
                emb = self.store.embedder.get_embedding(base_content)

                doc_records.append({
                    "file_path": file_path,
                    "rel_path": rel_path,
                    "rel_no_ext": rel_no_ext,
                    "stem": stem,
                    "title": title,
                    "raw_content": raw_content,
                    "base_content": base_content,
                    "embedding": emb
                })

            updated_count = 0
            for i, doc_a in enumerate(doc_records):
                similarities = []
                for j, doc_b in enumerate(doc_records):
                    if i == j:
                        continue
                    sim = GeminiEmbedder.cosine_similarity(doc_a["embedding"], doc_b["embedding"])
                    if sim >= min_similarity:
                        similarities.append((sim, doc_b))

                similarities.sort(key=lambda x: x[0], reverse=True)
                top_matches = similarities[:top_k]

                if not top_matches:
                    continue

                lines = [
                    VECTOR_BLOCK_START,
                    "---",
                    "## 🔗 Liên kết Ngữ nghĩa Vector (ChromaDB Semantic Links)",
                    "> *Tự động tính toán bởi `ObsidianVaultSync` & `ChromaDB` (768-dim Vector Cosine Similarity) giúp hiển thị mạng lưới liên kết ngữ nghĩa trực tiếp trên **Obsidian Graph View**.*",
                    ""
                ]
                for sim, match_doc in top_matches:
                    sim_pct = round(sim * 100, 1)
                    strength = "Rất mạnh" if sim >= 0.65 else ("Mạnh" if sim >= 0.45 else "Liên quan")
                    lines.append(
                        f"- [[{match_doc['rel_no_ext']}|{match_doc['title']}]] — **Cosine Similarity: `{sim_pct}%`** *(Mức độ: {strength})*"
                    )
                lines.append(VECTOR_BLOCK_END)

                new_content = doc_a["base_content"] + "\n\n" + "\n".join(lines) + "\n"
                if new_content != doc_a["raw_content"]:
                    with open(doc_a["file_path"], "w", encoding="utf-8") as f:
                        f.write(new_content)
                    updated_count += 1

            print(f"[VECTOR-GRAPH] Updated Obsidian [[wikilinks]] vector graph in {updated_count}/{len(doc_records)} files.")
            return updated_count
        finally:
            self._is_updating_links = False

    def sync_all(self, *, update_links: bool = False, stop_event: threading.Event = None):
        """Scan, index all markdown files in the vault, and build Obsidian Vector Graph links."""
        pattern = os.path.join(self.vault_path, "**", "*.md")
        files = []
        for file in sorted(glob.glob(pattern, recursive=True)):
            try:
                self.source_for_path(file)
                files.append(file)
            except ValueError:
                continue
        print(f"[INFO] Scanning vault at: {self.vault_path} (Found {len(files)} markdown files)")
        complete = self.store.embedder.configured
        if complete:
            for file in files:
                if (stop_event is not None and stop_event.is_set()) or not self.sync_file(file, stop_event=stop_event):
                    # Stop on the first failure; the next sync resumes completed chunks.
                    complete = False
                    break
        updated_links = 0
        if complete:
            # Prune only after a complete successful scan. A missing/unmounted vault
            # is not evidence that every document should be deleted.
            complete = self.prune_missing_sources()
        if complete:
            self.store.mark_initial_sync_complete()
            if update_links:
                try:
                    updated_links = self.update_vector_links_in_vault(files)
                except EmbeddingUnavailable as exc:
                    print(f"[WARN] Vector links skipped: {exc}")
        stats = self.store.get_stats()
        stats["total_files"] = len(files)
        stats["vector_links_updated"] = updated_links
        stats["sync_complete"] = complete
        print(f"[SYNC] Vault sync {'complete' if complete else 'incomplete'}. Total chunks: {stats['total_chunks']}")
        return stats


class VaultFileChangeHandler(FileSystemEventHandler):
    def __init__(self, syncer: ObsidianVaultSync):
        self.syncer = syncer

    def on_modified(self, event):
        if self.syncer._is_updating_links:
            return
        if not event.is_directory and event.src_path.lower().endswith(".md"):
            print(f"[CHANGE] Detected file change: {event.src_path}")
            self.syncer.sync_file(event.src_path)

    def on_created(self, event):
        if self.syncer._is_updating_links:
            return
        if not event.is_directory and event.src_path.lower().endswith(".md"):
            print(f"[NEW] Detected new file: {event.src_path}")
            self.syncer.sync_file(event.src_path)

    def on_deleted(self, event):
        if self.syncer._is_updating_links:
            return
        if event.is_directory:
            self.syncer.prune_missing_sources()
        else:
            self.syncer.remove_file(event.src_path)

    def on_moved(self, event):
        if self.syncer._is_updating_links:
            return
        if event.is_directory:
            try:
                self.syncer.source_for_path(event.dest_path)
            except ValueError:
                self.syncer.prune_missing_sources()
                return
            if all(self.syncer.sync_file(str(path)) for path in Path(event.dest_path).rglob("*.md")):
                self.syncer.prune_missing_sources()
        else:
            self.syncer.move_file(event.src_path, event.dest_path)


def start_live_watcher(vault_path: str = DEFAULT_VAULT_PATH, sync_on_start: bool = True,
                       store: ObsidianVectorStore = None):
    if os.getenv("AI_VAULT_WATCH_ENABLED", "true").lower() == "false":
        print("[WATCHER] Disabled by AI_VAULT_WATCH_ENABLED.")
        return None
    syncer = ObsidianVaultSync(vault_path, store=store)
    event_handler = VaultFileChangeHandler(syncer)
    observer = Observer()
    observer.schedule(event_handler, vault_path, recursive=True)
    observer.start()
    observer.initial_sync_stop = threading.Event()
    observer.initial_sync_thread = None
    if syncer.store.embedder.configured and (sync_on_start or syncer.store.needs_initial_sync):
        def initialize_index():
            try:
                # Reconcile changes/deletions made while the process was offline.
                # Unchanged chunks reuse stored vectors, without paid embedding calls.
                syncer.sync_all(update_links=False, stop_event=observer.initial_sync_stop)
            except Exception as exc:
                print(f"[WARN] Initial Gemini index incomplete ({type(exc).__name__}). Retry vault sync.")

        observer.initial_sync_thread = threading.Thread(target=initialize_index, daemon=True)
        observer.initial_sync_thread.start()
    print(f"[WATCHER] Live Watcher is watching: {vault_path}")
    return observer


if __name__ == "__main__":
    from dotenv import load_dotenv
    load_dotenv(os.path.join(os.path.dirname(__file__), "..", "..", ".env"))
    syncer = ObsidianVaultSync()
    try:
        syncer.sync_all()
    finally:
        syncer.store.close()

