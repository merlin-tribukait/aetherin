---
name: aetherin-workflow
description: >-
  Use for the standard Aetherin change loop: edit, verify (demo + live),
  record memory, commit, push, then review before declaring done. Use
  whenever a change lands in this repo, or when asked to "ship", "commit
  and push", or "do a review".
---

# Aetherin change loop

1. **Read first.** `AGENTS.md` for conventions; `docs/STATE.md` for what
   exists now; `memory/memory.py list` (or `search <term>`) for prior
   decisions/gotchas. Do not re-derive facts already recorded.
2. **Edit narrowly.** `prototype/index.html` + `prototype/backend/serve.py`
   are the only runtime code. Keep the demo/live split: any new live path
   gets a demo twin in the same change.
3. **Verify, cheapest first.** `py_compile` for Python; `node --check` on
   the extracted `<script>` for JS; then browser smoke in *both* modes
   (static server for demo, `:8903` bridge for live). No test suite exists —
   say so rather than inventing coverage.
4. **Record.** `python memory/memory.py add <fact|decision|gotcha|task>
   <key> "<content>" --source <file:line>` for anything durable. Update the
   entry when the codebase changes it.
5. **Commit + push.** `git add <explicit paths>` (never `git add .` — stray
   `*.log` / `site/` artifacts), conventional-ish subject, `git push origin
   main`. Verify with `git status` + `git log --oneline -3`.
6. **Review before "done".** `git show --stat HEAD` and re-read the diff for
   demo/live regressions, stale `docs/PROTOTYPE.md` claims, and unrecorded
   decisions. Only then tell the user it's solid and safe to restart.
