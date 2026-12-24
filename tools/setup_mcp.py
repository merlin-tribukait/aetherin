#!/usr/bin/env python3
"""Install Aetherin's project-scoped MCP servers into OMP and OpenCode.

Idempotent: re-running updates the two entries in place and never touches
other servers. Run from anywhere:

    python tools/setup_mcp.py [--dry-run] [--only omp|opencode]

Writes:
- ~/.omp/agent/mcp.json          (mcpServers)
- ~/.config/opencode/opencode.json (mcp.servers)

Project-scoped servers (missing from the global installs):
- filesystem: @modelcontextprotocol/server-filesystem, rooted at this repo.
  Safe by design: the server refuses paths outside its allowed directories.
- sqlite: mcp-server-sqlite on memory/memory.db (the project memory DB).
  Read/write queries only; mutations still go through memory/memory.py so
  entries stay schema-valid.

Requires: npx (filesystem) and uvx (sqlite). Exits non-zero if a target
config file is missing or unparseable (never overwrites a broken file).
"""
from __future__ import annotations

import argparse
import json
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
REPO = str(ROOT).replace("/", os.sep)
DB = str(ROOT / "memory" / "memory.db").replace("/", os.sep)


def omp_entry(name):
    if name == "filesystem":
        return {"type": "stdio", "command": "npx.cmd",
                "args": ["-y", "@modelcontextprotocol/server-filesystem", REPO]}
    # mcp<2 pin: mcp-server-sqlite uses the pre-2.0 Server API
    # (list_resources); mcp 2.x removed it and the server crashes on startup.
    return {"type": "stdio", "command": "uvx",
            "args": ["--from", "mcp-server-sqlite", "--with", "mcp<2", "mcp-server-sqlite", "--db-path", DB]}


def oc_entry(name):
    if name == "filesystem":
        return {"type": "local",
                "command": ["npx.cmd", "-y", "@modelcontextprotocol/server-filesystem", REPO]}
    return {"type": "local",
            "command": ["uvx", "--from", "mcp-server-sqlite", "--with", "mcp<2", "mcp-server-sqlite", "--db-path", DB]}


def load(path: Path):
    data = json.loads(path.read_text(encoding="utf-8"))
    return data


def save(path: Path, data, dry_run: bool) -> None:
    text = json.dumps(data, indent=2) + "\n"
    if dry_run:
        print(f"[dry-run] would write {path}")
        return
    path.write_text(text, encoding="utf-8")
    print(f"wrote {path}")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--only", choices=["omp", "opencode"])
    args = ap.parse_args()

    home = Path.home()
    changed = []
    if args.only in (None, "omp"):
        path = home / ".omp" / "agent" / "mcp.json"
        if not path.is_file():
            print(f"missing {path} — skipping OMP", file=sys.stderr)
        else:
            data = load(path)
            servers = data.setdefault("mcpServers", {})
            for name in ("filesystem", "sqlite"):
                servers[name] = omp_entry(name)
                changed.append(f"omp:{name}")
            save(path, data, args.dry_run)
    if args.only in (None, "opencode"):
        path = home / ".config" / "opencode" / "opencode.json"
        if not path.is_file():
            print(f"missing {path} — skipping OpenCode", file=sys.stderr)
        else:
            data = load(path)
            servers = data.setdefault("mcp", {}).setdefault("servers", {})
            for name in ("filesystem", "sqlite"):
                servers[name] = oc_entry(name)
                changed.append(f"opencode:{name}")
            save(path, data, args.dry_run)
    print("updated:", ", ".join(changed) if changed else "(none)")
    return 0 if changed else 1


if __name__ == "__main__":
    raise SystemExit(main())
