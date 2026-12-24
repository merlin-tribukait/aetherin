#!/usr/bin/env python3
"""Install / uninstall the Aetherin bridge as a Windows Scheduled Task.

Creates a logon task that runs tools/service.py (the supervisor), which in
turn starts the bridge and the llama-server router. Interactive-only, same
pattern as the OMP-OpenCode-Sync task.

    python tools/install_service.py            # install (logon, user only)
    python tools/install_service.py --uninstall
    python tools/install_service.py --status
"""
from __future__ import annotations

import argparse, os, subprocess, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TASK = "Aetherin-Bridge"
RUNNER = ROOT / "tools" / "run-service.cmd"


def write_runner() -> None:
    RUNNER.write_text(
        "@echo off\r\n"
        f'python "{ROOT / "tools" / "service.py"}" >> "{ROOT / "prototype" / "backend" / "service.log"}" 2>&1\r\n'
        "exit /b %ERRORLEVEL%\r\n", encoding="utf-8")


def schtasks(*args: str) -> subprocess.CompletedProcess:
    return subprocess.run(["schtasks", "/Create", *args], capture_output=True, text=True)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--uninstall", action="store_true")
    ap.add_argument("--status", action="store_true")
    args = ap.parse_args()

    if args.uninstall:
        r = subprocess.run(["schtasks", "/Delete", "/TN", TASK, "/F"], capture_output=True, text=True)
        print(r.stdout.strip() or r.stderr.strip())
        return 0 if r.returncode == 0 else 1

    if args.status:
        r = subprocess.run(["schtasks", "/Query", "/TN", TASK, "/FO", "LIST"], capture_output=True, text=True)
        print(r.stdout or r.stderr)
        return 0 if r.returncode == 0 else 1

    write_runner()
    r = schtasks(
        "/TN", TASK, "/TR", f'"{RUNNER}"', "/SC", "ONLOGON", "/RL", "LIMITED",
        "/F", "/DELAY", "0000:30",
    )
    print(r.stdout.strip() or r.stderr.strip())
    if r.returncode == 0:
        print(f"installed {TASK} -> {RUNNER} (logon, 30s delay)")
    else:
        print("FAILED: schtasks needs an elevated shell. Re-run from an "
              "administrator PowerShell / cmd, or run tools/run-service.cmd "
              "manually to start the supervisor now.")
    return r.returncode


if __name__ == "__main__":
    raise SystemExit(main())
