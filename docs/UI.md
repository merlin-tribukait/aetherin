# UI design

How every screen should look. Companion to `docs/DESIGN.md` (tokens,
components, layout). This document specifies each screen's purpose,
structure, and states — no implementation detail, no status.

## Surfaces at a glance

| Surface | Entry | Shape |
|---|---|---|
| Main window | Taskbar **AETHERIN** / tray Open | Resizable, 1180×720 max |
| Tray flyout | Tray icon | 420px, anchored bottom-right |
| Quick chat overlay | Taskbar **Quick chat** | `min(720px, 92vw)` centered |
| Console | Taskbar **Console** | Full-screen, taskbar visible |
| Settings | Flyout gear / tray | 960×560 dialog |

One state object drives all of them: load, stop, download, and tier
changes in one surface appear in the others immediately.

## Main window

Topbar: status dot · brand · routing pill (`Auto ▾`) · pinned-model pill
(`big ▾`) · GPU usage + net state (`● Local`).

### Home / Status

Orientation and first run. Six hardware cards (CPU, RAM, GPU, Context,
Server, Privacy) with measured values when available, tier estimate
labelled as such when not. Below: recommended starter (big model,
context, expected tok/s range) with **Load recommended**, **Start all**,
**Stop all**, **Re-detect hardware**. Tier segmented control
(Low / Medium / High) recomputes the recommendation.

### Chat

The primary surface. Thread bar (new, switcher, clear), message list,
composer with tools (📎, 🛠, 💭), Send / ■ Stop.

- **Auto routing is the default.** The pill reads `Auto ▾`; pinning a
  model overrides the router.
- Every assistant turn shows the route line
  (`routed to: <b>…</b> · via · why: …`) and a timings line
  (`92 tok/s · 5.4 s · CUDA · local`) from measured data.
- Streaming with ■ Stop; partial replies survive a stop.
- History persists across restarts; the empty state invites the first
  prompt or offers **Start all models**.

### Models

Installed list first (role tags `big` / `router`, quant, size, VRAM
estimate, status chip, Load/Stop). Catalog search below for Hugging
Face families. Downloads show progress, cancel mid-flight, and refuse
multi-shard GGUFs with an explanation rather than a half-file.

### Fleet & Devices

The compute pool. Cards per device (dGPU, iGPU, NPU, CPU, LAN peer,
cloud) with health, inflight, watts. Backend add/edit form, policy
selector (`auto` / `balanced` / `fast` / `quality` / `green` /
`private` / `spread`), `allow_cloud` toggle (admin-only), audit table
of recent decisions. `private` never selects cloud — the UI shows
`blocked: cloud excluded under private policy` when it would.

### Routing

Mode (Single / Orchestration / Policy), big + router model pickers,
classifier toggle, forced-keywords toggle, live route test: type a
prompt, see `→ <model> · <backend> · <via> · why: …` and whether it
was blocked. Decision log below.

### Tasks & Workers

Worker registry (name, kind, capabilities, online/stale), task list
(id, kind, state, worker, progress), submit (hash/echo kinds),
register worker, refresh. Lease state is explicit: `queued` →
`leased` → `done` / `failed`, attempts counted.

### Profiles & Benchmarks

Measured per device — never guessed from a tier. Table of profile,
tier, model, tok/s, watts, fit verdict. **Run benchmark** measures a
real short prompt against the loaded big model and reports the
timings chunk; in demo mode it says so instead of inventing numbers.
**Fit report** gives the plan for a GGUF (GPU / dual-GPU / expert
split / mmap stream / remote / cloud).

### Settings

Privacy (`allow_cloud`), Generation (temperature, history cap),
Behaviour (classifier, forced keywords, autostart), Environment
(server address, quick chat, theme). Global changes need the admin
role. Advanced INI / TOML editors live behind an explicit action.

## Tray flyout

Brand header → installed models (tile, name, meta, run dot) →
**Browse more** → catalog families → Hub search → version footer.
Start/Stop all, Open chat, Quick chat. Banners (e.g. update) dismiss
with one click.

## Quick chat overlay

Spotlight: one question, one streaming answer, provenance under it.
Hides on `Esc` or deactivation — never closes the conversation.
Header chip shows the loaded model or amber "No model".

## Console (management)

Docs-site shell: 264px sidebar (brand, filter, grouped nav), sticky
breadcrumb topbar, 1024px centered content, off-canvas ≤900px. Taskbar
stays visible. Sections, in order: Overview, Home / Status, Chat,
Models, Hub & Downloads, Service, Fleet & Devices, Routing, Tasks &
Workers, Profiles & Benchmarks, Users & Roles, Settings, Audit log.

Fleet / Tasks / Routing show live control-plane data when the bridge
is up, static demo rows otherwise. Roles (admin / operator / viewer)
are a local demo gate: viewer is read-only, admin-only for
`allow_cloud`, temperature, and audit purge. The audit log is
exportable and capped at 200 entries.

## First run

1. Detect hardware (measured, not guessed).
2. Recommend a starter set — a big model that fits + a tiny router.
3. Download with progress.
4. Start servers, run a smoke prompt.
5. Tray, overlay, and chat are ready.

## Interaction rules

- One primary action per screen; advanced settings behind "Advanced".
- Every answer shows provenance (backend, model, local/cloud).
- Errors always say what to do next (a port conflict offers to stop
  the conflicting service or change the port).
- Keyboard-first: every main flow works without a mouse.
- Demo mode is labelled everywhere it would invent data.
