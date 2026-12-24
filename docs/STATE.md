# Current state

As of 2026-12-24. This file records what exists **now**, so the plan can be
improved from a truthful baseline instead of memory.

## What exists

### Repository
- `merlin-tribukait/aetherin` - this repo, MIT (`LICENSE`). Layout:
  - `app/` - native WinUI 3 app (moved in 2026-12-24 from the `app-shell`
    sibling fork; single repo from here). `Aetherin.csproj` (shell),
    `Aetherin.Common`, `Aetherin.Engine` (server lifecycle + `Router` +
    `CloudCatalog`, ported from the bridge), `Aetherin.HuggingFace`,
    `Aetherin.Catalog`, `Aetherin.Tests`, `Aetherin.Engine.Tests`,
    `Aetherin.Fleet`, `Aetherin.Routing`, `Aetherin.Profiles` (+tests).
    1,920 tests passing (656 + 1,214 + 26 + 9 + 9; verified 2026-12-24);
    `dotnet build -p:Platform=x64`. Brand tiles/splash rendered from the
    crest. Rebranded: tray icon, `%LOCALAPPDATA%\Aetherin`, titles, Settings
    page. Real OS tray: `H.NotifyIcon` + `TrayIconManager`, tray-only main
    window, Alt+Space hotkey.
  - `docs/` with the state, plan, system tiers, UI, design and architecture
    documents.
  - `prototype/` - runnable web shell (tray/desktop-only baseline `d6d02dc`)
    + Python bridge (`serve.py`), live against a real llama-server router
    or demo mode. The prototype *simulates* the tray flyout / taskbar /
    Alt+Space overlay in the browser — no real OS tray. Cloud, PWA and
    SQLite persistence were prototyped and rolled back (recoverable from
    history); decisions stand in `docs/CROSS-PLATFORM.md` §6.
  - **Control plane prototype (2026-12-24, `docs/CONTROL-PLANE.md`)**:
    `prototype/backend/control_plane.py` ports the tested C# Fleet/Planner/
    Router contracts to Python stdlib (26 unit tests), plus the missing
    PocketFleet worker protocol (register/heartbeat/lease/complete) and
    SQLite `state.db` (settings/secrets/audit). `serve.py` is now the
    single local decision point: `/api/fleet` (backends, health, policies,
    audit, decide, chat), `/api/workers`, `/api/tasks`, `/api/settings`,
    `/api/keys` (presence only). Console Fleet/Tasks/Routing sections read
    live data when the bridge is up, static demo rows otherwise. Live
    smoke proven: decide + fleet/chat (real SSE tokens, audited), worker
    lease/complete cycle. `fleet.toml` example at
    `prototype/backend/fleet.example.toml`; state DB is git-ignored.
  - `tools/build_docs.py` - Markdown to static HTML using the Aetherin design.
  - `assets/` - fonts (`archivo`, `darkerGrotesque`, `berkeleyMono`), CSS,
    `mermaid.min.js` (offline diagram rendering), brand art.
  - `site/` - generated documentation site (git-ignored).
  - `gh-pages` branch - the generated site is published there and served by
    GitHub Pages.

### Design system
- `aetherin-hq/design` (canonical design repository) - cloned locally as a
  sibling checkout.
- It contains `DESIGN-Collection/` (brand assets, tokens, component overviews,
  the Aetheris web/desktop/mobile/CLI mockups) and `DESIGNs/` (a living
  design-system portal generator with per-project docs and tokens).
- The Aetherin docs site uses its tokens: dark surface `#04060C` (Design Guide
`brand_tokens.css`),
  `archivo` body / `darkerGrotesque` headings / `berkeleyMono` code, 4px
  spacing grid, no blur, no zebra striping. Accent color: the crest's cyan
  `#38E8FF` with violet `#8B6BFF` (the design system's `#FF6901` orange is
  shared with the Merlin brand and is not used here; Games Reborn is ruby red).
- **Brand/logo:** the canonical dimensional crest, taken from the Aetherin VPS
  (`/var/www/coming-soon/aetherin/logo.svg`, also served as
  `aetherin.org/assets/aetherin-full.png`), stored in `assets/brand/`
  (`aetherin-crest.svg`, `favicon.svg`, `aetherin-full.png`). Its palette is
  cyan `#38E8FF` to violet `#8B6BFF`, which is the accent used across the docs
  site. Note: aetherin.org currently shows a "CANCELED" project portal (the
  old account/access product), so the crest is the only thing taken from it.
  The portal is not yet updated for this local-AI project — see the open
  task to relink it to the GitHub Pages docs/prototype.

### Reference documentation (outside this repo)
- In the companion `llama-rebuild` docs set:
  - `Llama-Windows.md` (the Windows Llama app, 333 files inspected)
  - `llama.cpp.md` (inference engine, 5,328 files)
  - `strata.md` (inference engine + app, 10,409 files)
  - `pocketfleet.md` (heterogeneous scheduler/proxy, 59 files)
  - `PRODUCT-PLAN.md` (product plan for the unified app)
  - `diagrams.md`, `README.md`, inventories.

### Local hardware / software baseline
- Hardware classes are described in `SYSTEM-TIERS.md` (Low / Medium / High).
  The reference development machine is a **Medium**-tier system.
- Platform baseline: Windows 11, x64, a recent NVIDIA/Intel/AMD GPU or Apple
  Silicon for the cross-platform targets.
- Engines used during development: llama.cpp (CUDA/Vulkan/SYCL/CPU builds),
  OpenVINO for iGPU/NPU where available.
- Models used during development: a 9B-class instruction/coder model and a
  ~1B router model, plus small embedding/vision side models where supported.

## Decisions made so far

1. **Wrap, don't rewrite.** Use existing engines (llama.cpp, Strata, OpenVINO)
   instead of writing kernels.
2. **Fork the Llama-Windows shell** (C#, WinUI 3, MIT) rather than building a
   new UI, and add new C# projects for fleet, routing and workers.
3. **One app owns the backend pool**; the proxy logic from PocketFleet is
   ported into the app instead of running a Python server.
4. **Router mode** of `llama-server` (`--models-preset`, `--models-max`,
   `--models-memory-margin`) is the engine backbone for multi-model serving.
5. **Trimmed v1.0 scope** (three pillars): app shell + engine detection + HF;
   fleet/mobile orchestration; Strata-style "bigger than the system allows"
   via llama.cpp overflow flags and a planner.
6. **Docs first**: this repo holds the plan and design system until the code
   milestones start.
7. **One local control plane** (2026-12-24): the bridge owns fleet/routing/
   workers/audit; web + WinUI clients are thin. The public website never
   manages LAN devices. See `docs/CONTROL-PLANE.md`.
8. **Strata is a reference, not a system**: the planner + llama.cpp overflow
   flags (`--fit`, `-ngl`, `-lm mmap`, dual-GPU `-ts`) do the job.

## Open questions

- ~~Product name~~ Resolved 2026-12-24: **Aetherin**. Aetheris is the
  design-repo name only; Aetherin is the umbrella/product, not a separate app.
- ~~Aetherin/Aetheris relationship~~ Resolved with the name (above).
- Target for v0.1: internal only, or a public GitHub release?
- ~~GPL-3.0 for this repo combined with MIT components (llama.cpp,
  Llama-Windows, Strata, PocketFleet): the combined work stays GPL; is that
  intended for distribution?~~ Resolved 2026-12-24: repo switched to MIT,
  matching llama.cpp / Llama-Windows / Strata / PocketFleet — no copyleft
  entanglement.
- ~~Phone-worker Python scripts~~ Resolved 2026-12-24: here, as
  `prototype/backend/worker.py` (stdlib, register/heartbeat/lease/complete).
  PocketFleet remains the protocol reference only.
- Which tier is the minimum supported target for v1.0 (see `SYSTEM-TIERS.md`)?
- Resolved: the docs site is published on GitHub Pages (`gh-pages` branch).
- Resolved 2026-12-24: cross-platform calls — responsive PWA as the mobile
  surface, sync deferred, cloud keys in SQLite `secrets` (see
  `docs/CROSS-PLATFORM.md` §6). The prototype was rolled back to the
  tray/desktop-only baseline (`d6d02dc`) — cloud/PWA work removed, history
  preserved; SQLite persistence has since returned as the control-plane
  `state.db` (see above). The native app (`app/`) is built but its
  Fleet/Routing libraries are not yet wired into the shell UI.
- Resolved 2026-12-24: **control plane is local, never the website**
  (`docs/CONTROL-PLANE.md`). One bridge process owns the pool; clients are
  thin. Strata stays a reference, not a system.
