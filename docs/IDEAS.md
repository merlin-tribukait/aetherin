# Ideas — the whole picture in one place

Summary of every idea, decision, and current state for Aetherin, as of
2026-12-24. This is the index; the detail lives in the linked docs. If a
doc disagrees with this file, this file is the tiebreaker until the doc is
fixed — and `docs/STATE.md` is the source of truth for what exists.

## What Aetherin is

Local-first LLM app: one simple tool that chats with models on the
machine you own — GPU, iGPU, NPU, CPU, LAN peers, phones, and (opt-in)
cloud — through one OpenAI-compatible endpoint, with smart routing
between a small fast model and a big instruction model. No telemetry, no
account, no API key in the browser.

## The three surfaces

| Surface | What it is | State |
|---|---|---|
| **Prototype** (`prototype/index.html` + `prototype/backend/`) | Web shell: main window, tray flyout, Quick chat overlay, 13-section console. Live against a real llama-server router, or demo mode with no backend. | ✅ Built, live-proven 2026-12-24 |
| **Native app** (`app/`) | WinUI 3 / C# fork of Llama-Windows: real OS tray, Alt+Space hotkey, engine, Fleet/Routing/Profiles libraries (1,920 tests). | ✅ Built; libraries not yet wired into the shell UI |
| **Docs site** (`gh-pages`) | Generated from `docs/*.md`, plus the prototype. | ✅ Published |

## The core idea: one local control plane

> **One process owns the pool — on the machine. Never the public website.**

The bridge (`prototype/backend/serve.py`) is promoted from dumb proxy to
the single local decision point. Clients (console, WinUI shell, future
PWA) are thin: they ask where a prompt goes. Every backend speaks
OpenAI HTTP, so local llama-server, a LAN peer, a cloud provider, and a
phone worker are interchangeable cells of one pool. See
`docs/CONTROL-PLANE.md`.

- **Decisions are ported, not re-invented.** `control_plane.py` (Python
  stdlib) ports the tested C# `Fleet` / `Planner` / `Router` contracts:
  policies (`auto`, `balanced`, `fast`, `quality`, `green`, `private`,
  `spread`), utility scoring, fit plans (`--fit`, `-ngl 99`, dual-GPU
  `-ts`, MoE expert-in-RAM, `mmap` streaming, remote, cloud), forced
  keywords → LLM classifier → heuristic, audit ring. 26 unit tests.
- **Workers are real now.** Register / heartbeat / lease / complete,
  first implementation anywhere in the repo (`worker.py` proves it
  end-to-end against the bridge).
- **Strata is a reference, not a system.** The planner + llama.cpp
  overflow flags do the job; no Strata binary, no custom memory engine.
- **Cloud stays gated.** `allow_cloud` defaults off; `private` never
  selects cloud (test-enforced in both C# and Python). Keys live
  server-side in SQLite `secrets`, presence-only over the API.

## Ideas by pillar

### A. App shell (done enough)
Fork of Llama-Windows (MIT): real tray, overlay, HF catalog, engine
detection, router mode with big + small model. MSIX builds locally
(`dotnet msbuild`, unsigned verified). The prototype simulates the same
surfaces in-page for instant trying.

### B. Fleet + orchestration (built in two stacks, one contract)
Backend pool, policies, privacy, audit, fit planner, worker lease board.
Python control plane is live-wired to the console; C# `Fleet`/`Routing`
are tested but unwired. Next: wire C# into the WinUI shell using the
same contracts — no new decisions needed.

### C. Big models (planner, not magic)
`Planner.candidates()` enumerates what can fit: GPU, dual-GPU, MoE
expert split, mmap streaming, LAN peer, cloud. `choose_plan()` scores
under the active policy. The UI shows measured numbers, never marketing
ones (live smoke: LFM 1.2B at 487 tok/s).

### D. Cloud + web shell (decided, not built)
models.dev: 330 providers, 10,776 models, 289 OpenAI-compatible — one
proxy covers them. Responsive PWA shell for phone/tablet chat. Sync
deferred; keys in SQLite `secrets`. Order: cloud proxy → PWA → (sync
only if reopened). Old code preserved in git history
(`021d11e`, `da654f8`).

### E. Phones (workers only)
A phone is a slow, flaky chat backend and a useful worker (hash, OCR,
classification). PocketFleet's register/lease/heartbeat protocol is now
implemented in the bridge; the phone script stays Python.

## Decisions (all 2026-12-24 unless noted)

| Decision | Where |
|---|---|
| Product name: **Aetherin** (Aetheris is the design-repo name only) | `docs/STATE.md` |
| License: MIT (matches llama.cpp / Llama-Windows / Strata / PocketFleet) | `LICENSE` |
| Wrap, don't rewrite: existing engines, no custom kernels | `docs/PLAN.md` |
| Fork Llama-Windows; new C# projects for fleet/routing/workers | `docs/PLAN.md` |
| Router mode (`--models-max 2`, `--models-memory-margin`) is the backbone | `docs/PLAN.md` |
| **Control plane is local, never the website** | `docs/CONTROL-PLANE.md` |
| Mobile surface: responsive PWA; no native iOS/Android | `docs/CROSS-PLATFORM.md` §6 |
| Account sync: deferred; local-only until reopened | `docs/CROSS-PLATFORM.md` §6 |
| Cloud keys: SQLite `secrets` on the bridge, server-side only | `docs/CROSS-PLATFORM.md` §6 |
| Overlay is button-only (no Alt+Space in the browser); native app keeps the hotkey | `docs/PROTOTYPE.md` |
| Roles (admin/operator/viewer) are a local demo gate, not authentication | `docs/PROTOTYPE.md` |
| No PWA/cloud/SQLite in the prototype baseline (rolled back, history preserved) — now superseded for SQLite by the control plane | `docs/STATE.md` |

## What is true right now

- Live path proven: llama-server router `:9931` + bridge `:8903`,
  real SSE chat, timings, fleet decide/chat, worker lease/complete.
- Console: 13 sections; Fleet/Tasks/Routing read live control-plane
  data when the bridge is up, static demo rows otherwise.
- 1,920 C# tests + 26 Python control-plane tests. No test suite for the
  JS (browser smoke only — demo + live).
- Native shell UI does not yet call Fleet/Routing/Profiles; those are
  libraries with tests, awaiting wiring.
- `gh-pages` publishes docs + prototype; `aetherin.org` portal still
  shows the old CANCELED product (open task: relink).

## What's next (in order)

1. **Harden the daily driver** — one supervised command
   (`tools/service.py`), graceful load-failure handling.
2. **Wire C# Fleet/Routing into the WinUI shell** (contracts already
   exist in both stacks).
3. **Cloud** — models.dev catalog + `/api/fleet` cloud backends behind
   `allow_cloud`, keys via `POST /api/keys`.
4. **PWA shell** — responsive, bottom nav, offline shell.
5. **Sync** — only if reopened (account service on the Linux server).

## What we deliberately will not do

- Website/cloud-hosted control plane (exposes LAN endpoints + keys;
  per-token latency).
- A Strata engine (months-long; planner + flags suffice).
- Native iOS/Android apps (phones are workers).
- A custom memory engine, multi-user LAN serving, Store submission
  (v1.0 cut list).
- Telemetry or API keys in logs (test-enforced).

## Doc map

| Doc | Answers |
|---|---|
| `docs/IDEAS.md` | **This file** — the whole idea set, current truth |
| `docs/STATE.md` | What exists now, decision log, open questions |
| `docs/PLAN.md` | Milestones, scope, definition of done |
| `docs/CONTROL-PLANE.md` | The local decision point: design + prototype |
| `docs/ARCHITECTURE.md` | Target native-app structure, request flow |
| `docs/PROTOTYPE.md` | What the prototype shows, demo vs live |
| `docs/CROSS-PLATFORM.md` | PWA / cloud / sync evaluation + decisions |
| `docs/SYSTEM-TIERS.md` | Low / Medium / High hardware classes |
| `docs/UI.md` | Screens, surfaces, interaction rules |
| `docs/DESIGN.md` | Tokens, typography, brand |
| `docs/PLAN.md` | (see above) |
