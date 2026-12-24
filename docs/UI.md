# UI structure

One app, four surfaces: the tray flyout, the Quick chat overlay (taskbar button), the main
window, and the full-screen management console (taskbar button). Everything is
reachable from the main window; the flyout and overlay are shortcuts; the
console is the control-plane view (live when the bridge is up, demo data
otherwise). See `docs/CONTROL-PLANE.md`.

```mermaid
flowchart TB
    Tray["Tray icon"]
    Flyout["Tray flyout (compact)"]
    Overlay["Quick chat overlay (taskbar button)"]
    Main["Main window"]
    Tray --> Flyout
    Tray --> Overlay
    Tray --> Main
    Main --> Home["Home / Status"]
    Main --> Chat["Chat"]
    Main --> Models["Models"]
    Main --> Fleet["Fleet & Devices"]
    Main --> Routing["Routing"]
    Main --> Tasks["Tasks & Workers"]
    Main --> Profiles["Profiles & Benchmarks"]
    Main --> Settings["Settings"]
    Tray --> Console["Console (13 sections)"]
```

## Main window

```
┌────────────────────────────────────────────────────────────────────────────┐
│  ● Aetherin      [Auto ▾]  [big ▾]        GPU · 6.1/12.2 GB · Local      │
├─────────────┬──────────────────────────────────────────────────────────────┤
│ Home        │  Chat                                                         │
│ Chat        │  ┌─────────────────────────────────────────────────────────┐ │
│ Models      │  │ you: reverse a linked list in python                     │ │
│ Fleet       │  │                                                         │ │
│ Routing     │  │ assistant: ...                                          │ │
│ Tasks       │  │  ┌ routed to: big · BIG · llm-router+keyword ┐           │ │
│ Profiles    │  │  └ 92 tok/s · 5.4 s · CUDA ──────────────────┘           │ │
│ Settings    │  └─────────────────────────────────────────────────────────┘ │
│             │  [ attach ] [ tools ] [ thinking ]                [ Send ]     │
└─────────────┴──────────────────────────────────────────────────────────────┘
```

## Screens

| Screen | Purpose | Key elements |
| --- | --- | --- |
| **Home / Status** | Orientation and first-run | Hardware cards (GPU/iGPU/NPU/CPU/RAM), loaded models, running servers, privacy state, "start everything" |
| **Chat** | Primary surface | Streaming, stop/regenerate, history, model picker (Auto / Smart / pin), tools, attachments, thinking toggle, routing badge + "why this model" |
| **Models** | Model lifecycle | Catalog search, downloads, installed list, role tags (`big`, `router`, `embedding`, `draft`, `vision`), quant details, context picker with VRAM estimate, override editor, API request builder |
| **Fleet & Devices** | Compute pool | Device cards (dGPU, iGPU, NPU, CPU, LAN, cloud) with health/inflight/watts; backend add/edit form; policies; `allow_cloud`; audit table |
| **Routing** | Smart routing | Mode (Single / Orchestration / Policy), big + router model, classifier toggle, max chars, forced keywords, router prompt, live route test, decision log |
| **Tasks & Workers** | Distributed work | Worker list and registration, task submit/list, lease state and attempts, batch jobs with checkpoint resume |
| **Profiles & Benchmarks** | Evidence | Device profiles (tok/s, watts, fit verdict), fit report for a GGUF, run benchmark, history |
| **Settings** | Everything else | Server host/port/token, autostart, theme, paths, storage, privacy defaults, updates, logs, advanced INI/TOML editors |

## Tray flyout

```
┌──────────────────────────────────────┐
│ Aetherin                 ● Local     │
│ big · 9B-class Q5 · 92 tok/s        │
│ router · LFM 1.2B · 8 W             │
│ ──────────────────────────────────── │
│ [ Open chat ]    [ Quick chat ]      │
│ [ Start all ]    [ Stop all ]        │
│ ──────────────────────────────────── │
│ Recently used models…               │
└──────────────────────────────────────┘
```

## Overlay (Quick chat button)

Borderless spotlight chat with a model badge and streaming answer. Hides
instead of closing and remembers the last conversation.

## Console (admin)

Docs-site shell (264px sidebar, breadcrumb topbar, 1024px content,
off-canvas ≤900px). Sections: Overview, Home / Status, Chat, Models,
Hub & Downloads, Service, Fleet & Devices, Routing, Tasks & Workers,
Profiles & Benchmarks, Users & Roles, Settings, Audit log. Fleet /
Tasks / Routing read live control-plane data (`/api/fleet`, `/api/workers`,
`/api/tasks`, `/api/fleet/decide`) when the bridge is up; otherwise
static demo rows. Roles (admin/operator/viewer) are a local demo gate,
not authentication. A standalone fake-data preview lives at
`prototype/dummy.html`.

## First-run wizard

1. Detect hardware.
2. Recommend a starter set (a big model that fits + a tiny router).
3. Download with progress.
4. Start servers and run a smoke prompt.
5. Done: tray, overlay and chat are ready.

## Interaction rules

- One primary action per screen; advanced settings live behind "Advanced".
- Every answer shows provenance (backend, model, local/cloud).
- Errors always say what to do next (for example a port conflict offers to
  stop the conflicting service or change the port).
- Keyboard-first: every main flow works without a mouse.
