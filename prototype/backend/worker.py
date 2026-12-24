#!/usr/bin/env python3
"""Aetherin worker — register, heartbeat, lease, complete.

Stdlib-only prototype of the PocketFleet worker protocol. The worker does
no inference: it runs a local ``kind`` (echo / hash) so the lease lifecycle
can be proven end-to-end against a running bridge.

Usage:
    python prototype/backend/worker.py --bridge http://127.0.0.1:8903 \
        --name phone-1 --capabilities hash,echo
"""
from __future__ import annotations

import argparse
import hashlib
import json
import time
import urllib.request


def _call(base: str, method: str, path: str, body: dict | None = None) -> dict:
    data = json.dumps(body or {}).encode() if body is not None else None
    req = urllib.request.Request(base + path, data=data, method=method,
                                headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=10) as r:
        return json.loads(r.read())


def run_kind(kind: str, payload: dict):
    if kind == "hash":
        return hashlib.sha256(
            str(payload.get("text", "")).encode()).hexdigest()[:16]
    if kind == "echo":
        return payload.get("text", "")
    raise ValueError(f"unknown task kind: {kind}")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--bridge", default="http://127.0.0.1:8903")
    ap.add_argument("--name", default="worker-1")
    ap.add_argument("--capabilities", default="echo,hash")
    ap.add_argument("--poll", type=float, default=2.0)
    args = ap.parse_args()
    caps = [c.strip() for c in args.capabilities.split(",") if c.strip()]
    reg = _call(args.bridge, "POST", "/api/workers",
                {"name": args.name, "capabilities": caps})
    wid = reg["id"]
    print(f"registered {wid} ({args.name}) caps={caps}", flush=True)
    last_hb = 0.0
    try:
        while True:
            now = time.time()
            if now - last_hb >= 10:  # heartbeat well inside the 30s TTL
                _call(args.bridge, "POST", f"/api/workers/{wid}/heartbeat", {})
                last_hb = now
            try:
                task = _call(args.bridge, "POST", "/api/tasks/lease",
                             {"worker": wid, "kind": caps[0] if caps else None})
            except urllib.error.HTTPError as e:
                if e.code != 404:
                    raise
                task = None
            if task:
                try:
                    result = run_kind(task["kind"], task.get("payload", {}))
                    _call(args.bridge, "POST", f"/api/tasks/{task['id']}/complete",
                          {"worker": wid, "result": result})
                    print(f"done {task['id']} -> {result}", flush=True)
                except Exception as exc:  # noqa: BLE001
                    _call(args.bridge, "POST", f"/api/tasks/{task['id']}/fail",
                          {"worker": wid, "error": str(exc)})
                    print(f"failed {task['id']}: {exc}", flush=True)
            time.sleep(args.poll)
    except KeyboardInterrupt:
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
