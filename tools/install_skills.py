#!/usr/bin/env python3
"""Install project skills into OMP and OpenCode (idempotent, copy).

Source of truth: .omp/skills/<name>/SKILL.md in this repo.
Targets:
- OMP:      ~/.omp/agent/skills/<name>/SKILL.md
- OpenCode: ~/.config/opencode/skills/<name>/SKILL.md

Re-run after editing a project skill. Never edits user-authored skills
outside this repo's .omp/skills tree.
"""
from __future__ import annotations

import argparse
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / ".omp" / "skills"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", choices=["omp", "opencode"])
    args = ap.parse_args()
    if not SRC.is_dir():
        print(f"no skills at {SRC}", file=sys.stderr)
        return 1
    home = Path.home()
    targets = []
    if args.only in (None, "omp"):
        targets.append(("omp", home / ".omp" / "agent" / "skills"))
    if args.only in (None, "opencode"):
        targets.append(("opencode", home / ".config" / "opencode" / "skills"))
    done = []
    for name, dst_root in targets:
        for skill in sorted(SRC.iterdir()):
            src_file = skill / "SKILL.md"
            if not src_file.is_file():
                continue
            dst = dst_root / skill.name / "SKILL.md"
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src_file, dst)
            done.append(f"{name}:{skill.name}")
    print("installed:", ", ".join(done) if done else "(none)")
    return 0 if done else 1


if __name__ == "__main__":
    raise SystemExit(main())
