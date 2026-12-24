#!/usr/bin/env python3
"""Project memory DB for Aetherin (SQLite, stdlib only).

Durable, queryable memory for agents: facts, decisions, gotchas, tasks.
Survives restarts; committed with the repo.

Usage:
    python memory/memory.py seed
    python memory/memory.py add fact <key> "<content>" [--source file:line]
    python memory/memory.py get <kind> <key>
    python memory/memory.py list [--kind <kind>]
    python memory/memory.py search <term>
    python memory/memory.py forget <kind> <key>
"""
from __future__ import annotations

import argparse
import sqlite3
import sys
from datetime import datetime, timezone
from pathlib import Path

DB = Path(__file__).resolve().parent / "memory.db"
KINDS = ("fact", "decision", "gotcha", "task")

SEED = [
    ("fact", "runtime.ports", "Bridge on 127.0.0.1:8903 proxies /api/* to llama-server on 127.0.0.1:9931. Demo mode uses any static server.", "prototype/backend/serve.py:200"),
    ("fact", "llama.router-mode", "llama-server runs with --models-dir ~/.llama/models --models-max 2 --models-memory-margin 1024 --ctx-size 8192 --jinja --no-ui. Model ids are GGUF filename stems.", "docs/PROTOTYPE.md:38"),
    ("fact", "llama.unload-endpoint", "Unload is POST /models/unload with body {\"model\": id}; GET /models/{id}/unload is 404. Load is POST /models/load.", "prototype/backend/serve.py:28"),
    ("fact", "frontend.state", "Single source of truth: window.state in prototype/index.html. Mutate state then call syncSurfaces()/render*(). Boot: refreshModels() -> render*() -> switchView('chat').", "prototype/index.html:343"),
    ("fact", "docs.build", "python tools/build_docs.py generates site/ from docs/*.md (needs pip package 'markdown'). site/ is git-ignored, never hand-edit. gh-pages branch publishes site/ + prototype/.", "tools/build_docs.py:1"),
    ("decision", "demo-live-split", "Every live path (state.live) must have a demo twin. loadModel/unloadModel/startRealDownload/streamChat all branch on state.live; GitHub Pages must work without any backend.", "prototype/index.html:374"),
    ("decision", "bridge-lazy-import", "huggingface_hub is imported lazily inside _run_hf_download so the bridge starts without the package; missing package surfaces as a download error, not a crash.", "prototype/backend/serve.py:43"),
    ("decision", "wrap-not-rewrite", "Target app wraps existing engines (llama.cpp router mode, Strata, OpenVINO) and forks the Llama-Windows WinUI shell instead of rewriting kernels/UI.", "docs/STATE.md:63"),
    ("gotcha", "hf-download-slow", "Large GGUF downloads (multi-GB) stay at progress 50 in the UI while hf_hub_download runs; there is no real progress callback. Verify via the file appearing under ~/.llama/models/<repo_id>/, not the UI bar.", "prototype/backend/serve.py:41"),
    ("gotcha", "flyout-stop-button", "Flyout Stop button selector is [data-stop=\"<id>\"] and Load is [data-load=\"<id>\"] (delegated click handler). State checks must read window.state.loaded, not DOM text.", "prototype/index.html:505"),
    ("gotcha", "gitignore-dotnet", ".gitignore is a .NET template (Debug/, Bin/, *.nupkg) — harmless residue. It does ignore site/, *.log, __pycache__/.", ".gitignore:60"),
    ("task", "next.hf-downloads-live", "PROTOTYPE.md next steps: (1) real HF downloads already wired, (2) hardware detection + measured profiles, (3) SQLite persistence, (4) OS tray/service. Do not claim these are done.", "docs/PROTOTYPE.md:107"),
]


def connect() -> sqlite3.Connection:
    conn = sqlite3.connect(DB)
    conn.execute("""
        CREATE TABLE IF NOT EXISTS memory (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            kind TEXT NOT NULL,
            key TEXT NOT NULL,
            content TEXT NOT NULL,
            source TEXT DEFAULT '',
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            UNIQUE(kind, key)
        )""")
    conn.execute("CREATE INDEX IF NOT EXISTS idx_memory_kind ON memory(kind)")
    return conn


def now() -> str:
    return datetime.now(timezone.utc).isoformat()


def upsert(conn: sqlite3.Connection, kind: str, key: str, content: str, source: str = "") -> None:
    conn.execute(
        "INSERT INTO memory(kind, key, content, source, created_at, updated_at) VALUES(?,?,?,?,?,?) "
        "ON CONFLICT(kind, key) DO UPDATE SET content=excluded.content, source=excluded.source, updated_at=excluded.updated_at",
        (kind, key, content, source, now(), now()))


def cmd_seed(_args) -> int:
    with connect() as conn:
        for kind, key, content, source in SEED:
            upsert(conn, kind, key, content, source)
    print(f"seeded {len(SEED)} entries into {DB}")
    return 0


def cmd_add(args) -> int:
    if args.kind not in KINDS:
        print(f"kind must be one of {', '.join(KINDS)}", file=sys.stderr)
        return 2
    with connect() as conn:
        upsert(conn, args.kind, args.key, args.content, args.source or "")
    print(f"saved {args.kind}/{args.key}")
    return 0


def cmd_get(args) -> int:
    with connect() as conn:
        row = conn.execute(
            "SELECT kind, key, content, source, updated_at FROM memory WHERE kind=? AND key=?",
            (args.kind, args.key)).fetchone()
    if not row:
        print(f"no entry {args.kind}/{args.key}", file=sys.stderr)
        return 1
    print(f"{row[0]}/{row[1]} (updated {row[4]})\n{row[2]}")
    if row[3]:
        print(f"[{row[3]}]")
    return 0


def cmd_list(args) -> int:
    q = "SELECT kind, key, content, source, updated_at FROM memory"
    params = ()
    if args.kind:
        q += " WHERE kind=?"
        params = (args.kind,)
    q += " ORDER BY updated_at DESC"
    with connect() as conn:
        rows = conn.execute(q, params).fetchall()
    if not rows:
        print("(empty)")
        return 0
    for kind, key, content, source, updated in rows:
        print(f"{kind}/{key}  [{updated}]")
        print(f"  {content}")
        if source:
            print(f"  source: {source}")
    return 0


def cmd_search(args) -> int:
    term = f"%{args.term}%"
    with connect() as conn:
        rows = conn.execute(
            "SELECT kind, key, content FROM memory WHERE key LIKE ? OR content LIKE ? ORDER BY updated_at DESC",
            (term, term)).fetchall()
    if not rows:
        print(f"no matches for {args.term!r}")
        return 1
    for kind, key, content in rows:
        print(f"{kind}/{key}\n  {content}")
    return 0


def cmd_forget(args) -> int:
    with connect() as conn:
        cur = conn.execute("DELETE FROM memory WHERE kind=? AND key=?", (args.kind, args.key))
    if cur.rowcount == 0:
        print(f"no entry {args.kind}/{args.key}", file=sys.stderr)
        return 1
    print(f"deleted {args.kind}/{args.key}")
    return 0


def main() -> int:
    ap = argparse.ArgumentParser(description="Aetherin project memory DB")
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("seed", help="seed starter entries").set_defaults(fn=cmd_seed)
    p = sub.add_parser("add")
    p.add_argument("kind"); p.add_argument("key"); p.add_argument("content")
    p.add_argument("--source", default="")
    p.set_defaults(fn=cmd_add)
    p = sub.add_parser("get"); p.add_argument("kind"); p.add_argument("key"); p.set_defaults(fn=cmd_get)
    p = sub.add_parser("list"); p.add_argument("--kind", default=""); p.set_defaults(fn=cmd_list)
    p = sub.add_parser("search"); p.add_argument("term"); p.set_defaults(fn=cmd_search)
    p = sub.add_parser("forget"); p.add_argument("kind"); p.add_argument("key"); p.set_defaults(fn=cmd_forget)
    args = ap.parse_args()
    return args.fn(args)


if __name__ == "__main__":
    raise SystemExit(main())
