# Workflow

How work lands in this repo. Read `AGENTS.md` first for conventions;
this file is the loop, not the spec.

## First-time setup

```powershell
python tools/setup_mcp.py        # filesystem + sqlite MCP into OMP/OpenCode
python tools/install_skills.py    # .omp/skills/* -> OMP + OpenCode skill dirs
```

Both scripts are idempotent and only touch their own entries — safe to
re-run after a restart. Global servers (github, context7, huggingface,
semgrep, playwright, …) are already configured in `~/.omp/agent/mcp.json`
and `~/.config/opencode/opencode.json`; `tools/setup_mcp.py` adds the two
project-scoped ones that were missing (`filesystem`, `sqlite`).

## The loop

1. **Read.** `AGENTS.md` → `docs/STATE.md` → `memory/memory.py search <term>`.
2. **Edit.** `prototype/index.html` and `prototype/backend/serve.py` are the
   only runtime code. Keep the demo/live split (`state.live` branches).
3. **Verify.** `py_compile` (Python), `node --check` on extracted `<script>`
   (JS), then browser smoke in both modes: static server (demo) and bridge
   `:8903` (live). No test suite exists.
4. **Record.** Durable decisions/gotchas go to `memory/memory.py add …`,
   not into chat.
5. **Commit + push.** Explicit paths only (`git add <file>`), never
   `git add .`. Verify: `git status` clean, `git log --oneline -3`.
6. **Review.** Re-read `git show HEAD` for demo/live regressions and stale
   `docs/PROTOTYPE.md` claims. Only then report "solid — safe to restart".

## MCP servers in use

| Server | Why |
|---|---|
| filesystem | Repo-scoped file access (project install) |
| sqlite | Query `memory/memory.db` directly (project install) |
| github, git | PRs/issues/commits |
| huggingface | Model Hub search/downloads |
| context7, deepwiki, microsoft-learn | Up-to-date docs |
| semgrep, eslint | Security + lint |
| browse, chrome-devtools, playwright | Prototype browser verification |
| figma, mermaidchart, sentry, time, fetch, sequential-thinking | Design, diagrams, errors, utilities |

## Skills

- `aetherin-prototype` — prototype/bridge facts, verified endpoints, run
  commands. Source: `.omp/skills/aetherin-prototype/SKILL.md`.
- `aetherin-workflow` — the loop above as a reusable skill.
- Plus existing `hf-cli` and the global skill library (`~/.agents/skills/`).

## Restart safety

Everything durable lives in git (`main`) or in `~/.omp-sync` (OMP↔OpenCode
sync, 15-min task). After a restart: `git pull`, re-run
`python tools/setup_mcp.py` and `python tools/install_skills.py` if the
global configs were wiped, then `python memory/memory.py list` to confirm
project memory survived.
