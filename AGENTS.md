# Repository Guidelines

## Project Overview

Aetherin is a **local-first LLM desktop app**: a WinUI 3 / C# shell wrapping
`llama.cpp` router mode (see `docs/ARCHITECTURE.md` and `docs/STATE.md`).
The native app lives in `app/` (single repo since 2026-12-24, moved from the
`app-shell` sibling fork and renamed `LlamaApp.*` → `Aetherin.*`). License: MIT.

Three runnable surfaces today:

- `app/` — native WinUI 3 app: `Aetherin.csproj` shell + `Aetherin.Common`,
  `Aetherin.Engine` (server lifecycle, `Router`, `CloudCatalog`),
  `Aetherin.HuggingFace`, `Aetherin.Catalog`, `Aetherin.Fleet`,
  `Aetherin.Routing`, `Aetherin.Profiles`. 1,920 tests passing (656 + 1,214
  + 26 + 9 + 9, verified 2026-12-24; `dotnet build -p:Platform=x64`).
  Rebranded: tray icon, data folder `%LOCALAPPDATA%\Aetherin`, titles.
-   `prototype/index.html` — single-file vanilla HTML/CSS/JS prototype of the
  app: main window, tray flyout, and `Alt+Space` overlay (simulated in-page;
  no real OS tray). Tray/desktop-only baseline `d6d02dc` as of 2026-12-24;
  cloud/PWA/SQLite prototype work was rolled back and lives only in git
  history (cherry-pick to restore).
  `prototype/backend/serve.py` — stdlib-only bridge that serves the prototype
  and proxies `/api/*` to a `llama-server` router (same origin, no CORS/API key).
- `tools/build_docs.py` — Markdown → static site (`site/`, git-ignored).

The prototype is **not** the production app: its state is `localStorage`, no OS
tray, no service integration. Keep prototype changes honest: demo behaviour is
labelled as such (see Demo/Live split below).

## Architecture & Data Flow

### Frontend (`prototype/index.html`)

- One `<script>` block (`:304+`) owns everything. `window.state` is the single
  source of truth (`:343`); `const state = window.state` aliases it locally.
- Boot sequence (`:820`): `await refreshModels()` → `renderHome()`,
  `renderModels()`, `renderHub()`, `syncSurfaces()`, `switchView("chat")`.
- `refreshModels()` (`:355`) tries `GET /api/models`; on success it maps
  server models into `state.models` (with `serverStatus`), on failure it
  falls back to `state.demoModels` and sets `state.live = false`.
- Every state change flows through `syncSurfaces()` (`:406`), which re-renders
  flyout, topbar, overlay, and tray indicators, then calls `renderFlyModels()`
  / `renderFlyFamilies()`. Views re-render via `renderHome()`,
  `renderModels()`, `renderHub()`. Prefer mutating `state` + calling
  `syncSurfaces()` over touching DOM directly.
- Chat: `routeFor()` (`:600`) picks big vs router model by keyword, then
  `streamChat()` (`:614`) reads the SSE stream from
  `/api/v1/chat/completions`, appending deltas and extracting the final
  `timings` chunk for `tok/s` display. Demo mode instead types a canned
  `REPLIES` entry via `streamInto()` (`:652`).
- Load/unload: `loadModel()` / `unloadModel()` (`:374`, `:393`) poll
  `GET /api/models` until `serverStatus === "loaded"`; demo mode animates
  progress locally. Hub downloads: `startRealDownload()` (`:474`) POSTs
  `/api/download` and polls `?id=…`; demo mode uses the fake `startDownload()`.
- Event handling is delegated: one `document.addEventListener("click")` per
  concern, dispatching on `data-*` attributes (`data-load`, `data-stop`,
  `data-hdl`, `data-fdl`, `data-tier`, `.nav button`). Do not attach per-row
  listeners; render rows with `data-*` and handle them in the delegates.

### Backend (`prototype/backend/serve.py`, 221 lines)

- `Handler` (subclass of `BaseHTTPRequestHandler`) on `ThreadingHTTPServer`,
  `daemon_threads = True`. `API_MAP` (`:25`) maps `/api/<key>` → llama-server
  path; `_proxy()` streams responses chunk-by-chunk (SSE-safe, 300 s timeout).
- `do_GET`/`do_POST` handle: mapped llama endpoints, `GET /api/download?id=…`
  (poll), `POST /api/download` (start, `threading.Thread` running
  `_run_hf_download`), and static files from `prototype/` + `assets/` only.
- `start_llama()` spawns `llama-server` in **router mode**
  (`--models-dir ~/.llama/models --models-max 2 --models-memory-margin 1024
  --ctx-size 8192 --jinja --no-ui`) unless `--no-start-llama` is given or the
  server is already healthy. `llama_up()` polls `/health`.
- Downloads use `huggingface_hub.hf_hub_download`, imported **lazily** inside
  `_run_hf_download` (`:43`) so the bridge starts without the package.
  `DOWNLOADS` dict + `DOWNLOAD_LOCK` guard status; files land in
  `~/.llama/models/<repo_id with /→_>`.
- No API key, no auth, local-only by design. Never expose the bridge publicly.

### Docs site (`tools/build_docs.py`)

- Discovers every `docs/**/*.md` (`discover()`, `:197`), renders with
  `markdown` (`import markdown`, `:18`) into `site/` with the Aetherin design
  (tokens/fonts from `assets/`). `site/` is derived — **never edit it by hand**.
  Mermaid fences render via vendored `assets/js/mermaid.min.js`.

## Key Directories

| Path | Purpose |
|---|---|
| `app/` | Native WinUI 3 app — `Aetherin.csproj`, `Aetherin.Common`, `Aetherin.Engine`, `Aetherin.HuggingFace`, `Aetherin.Catalog`, tests. Build: `dotnet build app/Aetherin.csproj -p:Platform=x64` |
| `prototype/` | Runnable prototype — `index.html` + `backend/serve.py` |
| `prototype/backend/` | Bridge + runtime logs (`*.log`, git-ignored) |
| `docs/` | Source docs: `STATE.md` (current truth), `PLAN.md`, `ARCHITECTURE.md`, `SYSTEM-TIERS.md`, `UI.md`, `DESIGN.md`, `PROTOTYPE.md` |
| `tools/` | `build_docs.py` — docs site generator |
| `assets/` | Shared fonts, `css/aetherin.css`, brand art, `js/mermaid.min.js` |
| `memory/` | Project memory DB — `memory.db` (SQLite) + `memory.py` CLI (see below) |
| `site/` | Generated docs site — **git-ignored, do not edit** |

## Development Commands

```powershell
# Docs site (needs `pip install markdown`)
python tools/build_docs.py          # → site/index.html

# Demo mode: any static server (no backend needed)
python -m http.server 8000          # from repo root
# → http://127.0.0.1:8000/prototype/

# Live mode: llama-server router + bridge
llama-server --models-dir "$HOME/.llama/models" --models-max 2 --models-memory-margin 1024 --host 127.0.0.1 --port 9931 --ctx-size 8192 --jinja --no-ui --log-file prototype/backend/server.log
python3 prototype/backend/serve.py --no-start-llama --port 8903
# → http://127.0.0.1:8903/   (bridge also auto-starts llama-server if --no-start-llama is omitted)

# Smoke checks
curl -s http://127.0.0.1:8903/api/health
curl -s http://127.0.0.1:8903/api/models
python3 -m py_compile prototype/backend/serve.py
```

## Code Conventions & Common Patterns

- **No frameworks, no build step.** Vanilla JS + Python stdlib only. Do not
  introduce React, npm, or a bundler into `prototype/`.
- **Frontend state:** mutate `state` (exposed as `window.state`) then call
  `syncSurfaces()` / the relevant `render*()`. Views are built with template
  literals; escape all interpolated text with `esc()` (`:403`).
- **Async/error handling:** `api()` (`:313`) wraps `fetch` with an
  `AbortController` timeout and throws on non-OK; catch and degrade — never
  crash the page. Live chat failure shows an inline error mentioning the
  bridge/llama-server, not a silent blank.
- **Demo/Live split is sacred:** every live path (`state.live`) must have a
  demo fallback. `loadModel`/`unloadModel`/`startRealDownload`/`streamChat`
  all branch on it. When adding a backend feature, add the demo twin in the
  same change.
- **Naming:** camelCase JS (`renderFlyModels`, `loadModel`, `routeFor`),
  snake_case Python (`_run_hf_download`, `start_llama`), `data-*` attributes
  for delegated clicks. Model ids are server filename stems; roles (`big`,
  `router`) are derived from the id, not stored on the server.
- **Python:** `from __future__ import annotations`; one import line per module
  (imports are comma-joined at `:16`); lazy imports only for heavy/optional
  deps (`huggingface_hub`); `_`-prefixed private helpers. Stdlib only besides
  `huggingface_hub` (downloads) and `markdown` (docs).
- **Design tokens:** dark surface `#0B0D0E`, cyan `#38E8FF` → violet `#8B6BFF`,
  `archivo` body / `darkerGrotesque` headings / `berkeleyMono` code
  (`docs/DESIGN.md`, `assets/css/aetherin.css`). No blur, no zebra striping.

## Important Files

| File | Role |
|---|---|
| `prototype/index.html` | Prototype UI — state, views, chat, routing, flyout, overlay |
| `prototype/backend/serve.py` | Bridge: static serving, `/api/*` proxy, HF downloads, llama auto-start |
| `tools/build_docs.py` | Docs-site generator (entry point for publishing) |
| `docs/STATE.md` | Truth about what exists now — read before planning anything |
| `docs/PROTOTYPE.md` | Prototype behaviour spec (demo vs live) |
| `docs/ARCHITECTURE.md` | Target native app structure (planned C#/WinUI, not code yet) |
| `docs/SYSTEM-TIERS.md` | Low/Medium/High hardware tiers — source for `TIERS` in JS |
| `memory/memory.py` | Project memory DB CLI (SQLite, `memory.db`) |
| `README.md` | Project entry point; layout is the map |

## Runtime/Tooling Preferences

- **Python 3.11+** (`python3` / `py` on Windows). No venv requirement in-repo;
  install `markdown` and `huggingface_hub` with `pip`/`pip3` as needed.
- **Node only for ad-hoc checks** (`node --check` on an extracted `<script>`),
  not a runtime dependency. No `package.json` — don't add one.
- **llama-server** on PATH for live mode (winget `ggml.llamacpp`); models in
  `~/.llama/models`. Ports: **8903** bridge, **9931** llama-server.
- Git Bash on Windows; prefer POSIX commands. `.gitignore` is a `.NET`
  template (harmless residue) plus `site/`, `*.log`, `__pycache__/`.
  `gh-pages` branch holds the generated site + `prototype/` for GitHub Pages.
- Keep secrets out of the repo: `hf` auth via CLI login / env token only.

## Testing & QA

- **No test suite or CI exists.** Do not claim coverage. Linters: `python -m ruff`
  (safe rules I001/UP017/F401 are clean), `npx eslint`, `semgrep`. Verification
  is manual and cheap:
  1. `python3 -m py_compile prototype/backend/serve.py` after backend edits.
  2. Extract the inline `<script>` and run `node --check` after JS edits.
  3. Browser smoke in **both** modes — static server (demo) and bridge `:8903`
     (live): load/stop, chat, Stop generation, history restore, Markdown
     rendering, Hub download. Check `curl -s :8903/api/health` and `/api/models`.
  4. `python tools/build_docs.py` and open `site/index.html` after doc edits.
  5. After every change: `git show HEAD` diff review, then republish `gh-pages`
     (prototype + `site/`) so the live Pages build matches `main`.
- New tests, if ever added, should exercise the demo/live split and the
  `/api/download` state machine — not re-pin incidental markup.

## Project Memory DB

`memory/memory.py` + `memory/memory.db` (SQLite, stdlib `sqlite3`) give
agents a durable, queryable project memory — decisions, facts, and gotchas
that survive restarts. Schema: `memory(id, kind, key, content, source, created_at, updated_at)`
with `kind ∈ {fact, decision, gotcha, task}` and unique `(kind, key)`.

```powershell
python memory/memory.py list                 # everything, newest first
python memory/memory.py search <term>        # substring match on key/content
python memory/memory.py add fact <key> "<content>" [--source <file:line>]
python memory/memory.py get <kind> <key>     # print one entry
python memory/memory.py forget <kind> <key>  # delete one entry
python memory/memory.py seed                # (re)seed starter facts
```

Rules: record durable facts/decisions/gotchas here, not in chat prose;
update an entry when the codebase changes it (use `add` again — it upserts).
The DB is committed; `seed` is idempotent. If the DB is deleted, rerun
`python memory/memory.py seed`.
