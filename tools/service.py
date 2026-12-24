#!/usr/bin/env python3
"""Aetherin bridge supervisor.

Starts the bridge (prototype/backend/serve.py, which auto-starts the
llama-server router) and restarts it if it exits. Writes a PID marker
(prototype/backend/.service.pid) so GET /api/service can report that a
supervisor owns the bridge.

Run directly (foreground, Ctrl-C stops both):
    python tools/service.py [--port 8903] [--llama http://127.0.0.1:9931]

Or via the scheduled task (tools/install_service.py) at logon.
The supervisor itself is the service; the bridge is its child.
"""
from __future__ import annotations

import argparse, os, signal, subprocess, sys, time, urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
BRIDGE = ROOT / "prototype" / "backend" / "serve.py"
MARKER = ROOT / "prototype" / "backend" / ".service.pid"
LOG = ROOT / "prototype" / "backend" / "service.log"


def healthy(port: int) -> bool:
    try:
        with urllib.request.urlopen(f"http://127.0.0.1:{port}/api/health", timeout=3) as r:
            return r.status == 200
    except Exception:
        return False


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=8903)
    ap.add_argument("--llama", default="http://127.0.0.1:9931")
    ap.add_argument("--restart-delay", type=float, default=3.0)
    args = ap.parse_args()

    if healthy(args.port):
        print(f"bridge already healthy on :{args.port} — exiting", flush=True)
        return 0

    log = open(LOG, "ab", buffering=0)
    MARKER.parent.mkdir(parents=True, exist_ok=True)
    MARKER.write_text(str(os.getpid()), encoding="utf-8")
    print(f"supervising bridge on :{args.port} (pid {os.getpid()})", flush=True)
    stopping = False

    def stop(signum, frame):
        nonlocal stopping
        stopping = True

    signal.signal(signal.SIGINT, stop)
    if hasattr(signal, "SIGTERM"):
        signal.signal(signal.SIGTERM, stop)

    while not stopping:
        proc = subprocess.Popen(
            [sys.executable, str(BRIDGE), "--port", str(args.port), "--llama", args.llama],
            stdout=log, stderr=subprocess.STDOUT)
        print(f"bridge pid {proc.pid}", flush=True)
        try:
            proc.wait()
        except KeyboardInterrupt:
            stopping = True
        if stopping:
            if proc.poll() is None:
                proc.terminate()
            break
        print(f"bridge exited rc={proc.returncode}; restarting in {args.restart_delay}s", flush=True)
        time.sleep(args.restart_delay)

    try:
        MARKER.unlink()
    except FileNotFoundError:
        pass
    print("supervisor stopped", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
