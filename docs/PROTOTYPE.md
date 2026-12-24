# Prototype

`prototype/index.html` is a runnable, interactive prototype of the Aetherin
desktop app. It is a single self-contained HTML file (plus the shared
`assets/` fonts, CSS tokens and brand art) — no build step, no
Live on GitHub Pages: <https://merlin-tribukait.github.io/aetherin/prototype/>
(served from the `prototype/` folder of the `gh-pages` branch, alongside the
shared `assets/` it references). Embedded below — or
[open it full-screen](https://merlin-tribukait.github.io/aetherin/prototype/).

**Live backend mode:** When served locally via the bridge (`prototype/backend/serve.py`),
the prototype connects to a real llama-server router for model discovery, load/stop,
and streaming chat with actual token/s metrics. The same HTML degrades gracefully
to demo mode when the bridge is unavailable (e.g., GitHub Pages).

<div class="proto-embed">
  <iframe src="https://merlin-tribukait.github.io/aetherin/prototype/"
          title="Aetherin desktop prototype — interactive"
          loading="lazy" referrerpolicy="no-referrer"></iframe>
</div>
<p class="proto-caption">Interactive prototype, embedded. Use the taskbar buttons: AETHERIN (main window), Quick chat (overlay),
tray icon (flyout), and Console (admin console). The frame is a
scaled-down desktop, so the layout is best judged full-screen.</p>

Locally, serve the repository root over
HTTP (the relative asset paths need a server):

```powershell
python -m http.server 8000   # from the repository root
# then open http://127.0.0.1:8000/prototype/
```

**With live backend:** Run the bridge proxy to connect to llama-server:

```powershell
# Start llama-server in router mode (discovery + load/unload control)
llama-server --models-dir "$HOME/.llama/models" --models-max 2 --models-memory-margin 1024 --host 127.0.0.1 --port 9931 --ctx-size 8192 --jinja --no-ui --log-file prototype/backend/server.log

# Start the bridge proxy (serves prototype + proxies /api/* to llama-server)
python3 prototype/backend/serve.py --no-start-llama --port 8903
# Then open http://127.0.0.1:8903/
```

The bridge runs on port 8903, serves `index.html` and assets, and proxies
`/api/*` requests to llama-server on port 9931. CORS is handled transparently.

## What it shows

Three surfaces, modelled on the llama.app app (WinUI, `Llama-Windows`):

| Surface | Trigger | Behaviour |
|---|---|---|
| Main window | Taskbar Aetherin button | Nav: Home, Chat, Models, Fleet & Devices, Routing, Tasks & Workers, Profiles & Benchmarks, Settings |
| Tray flyout | Tray icon (bottom-right) | Brand header → installed models → "Browse more" → catalog families → Hub search → version footer |
| Overlay | Taskbar **Quick chat** button (or flyout → Quick chat) | Spotlight chat; hides on `Esc` instead of closing |

One in-memory state object drives all three: loading, stopping, downloading
and tier switching in one surface are reflected in the others immediately.

Fourth surface, opened from the taskbar **Console** button: a full-screen
management console (13 sections: Overview, Home / Status, Chat, Models,
Hub & Downloads, Service, Fleet & Devices, Routing, Tasks & Workers,
Profiles & Benchmarks, Users & Roles, Settings, Audit log) in the
docs-site shell — fixed 264px sidebar with a filter, sticky breadcrumb
topbar, centered 1024px content, off-canvas sidebar at ≤900px. It is a
view over the app, not a second store: Home/Chat/Models/Hub mirror the
main window's views and share its state, threads, routing and download
flows. Fleet, Tasks and Routing read **live control-plane data** when
the bridge is up (`/api/fleet`, `/api/workers`, `/api/tasks`,
`/api/fleet/decide`, `/api/fleet/chat` — see `docs/CONTROL-PLANE.md`) and
fall back to static demo rows without it. Profiles stay static demo data.
It reuses the same state, `loadModel`/`unloadModel`, `refreshModels`
and the demo/live split; roles (admin/operator/viewer) are a local demo
gate only, not authentication, and the console audit log persists
locally in `localStorage` (`aetherin.console.v1`) — fleet decisions
additionally persist server-side in `state.db`. Settings dual-write
localStorage and (when live) `POST /api/settings`. A standalone
fake-data preview lives at `prototype/dummy.html` (no backend, resets
on reload).

## How it behaves (demo mode, no backend)

When served without the bridge (e.g., GitHub Pages or plain HTTP server), the
prototype runs in demo mode:

- **Chat** streams a canned reply (rendered as Markdown) with a ■ Stop
  button, shows the routing provenance as `UI.md` requires, and keeps a
  capped, persisted chat history (last 40 entries, `localStorage`) that is
  restored on reload. The tier selects the tok/s range and the "big" model
  from `SYSTEM-TIERS.md`.
- **Home** switches Low / Medium / High and recomputes the recommendation,
  GPU line and tok/s expectations — the same tiers the docs define.
- **Flyout** load/download actions animate progress and cancel; the update
  banner dismisses. Hub search filters a local list.
- **Overlay** shares the same chat history; with no model loaded (live mode)
  it says so instead of failing silently.

## How it behaves (live backend)

When served via the bridge with llama-server running:

- **Chat** streams real replies from the local LLM via SSE (`/api/v1/chat/completions`)
  with the full conversation history, renders Markdown, and supports
  ■ Stop (aborts the stream, keeps the partial reply). Actual token/s
  metrics come from the `timings` chunk: `67 tok/s · 202 tok · CUDA · local`.
  The model selection uses the actual model IDs returned by the server.
  Quant, size and VRAM estimates come from the server's `meta` / `memory.min`.
- **Models** table shows real models discovered from llama-server (`GET /api/models`),
  with live `serverStatus` chips (unloaded/loading/loaded). Load/Stop buttons
  call `POST /api/models/load` and `POST /api/models/unload`, then refresh.
- **Router mode:** llama-server runs with `--models-dir --models-max 2 --models-memory-margin`,
  exposing all GGUF models in the directory with automatic load/unload control.
  Two models can be loaded simultaneously (e.g., a 9B coder + a 1.2B router).
- **Health check:** The bridge exposes `/api/health` as a liveness probe;
  llama-server exposes `/health` and `/props` (shows `"role":"router"`).

## What it is not

- Not a production app: no OS tray icon and no system service integration.
  Chat threads and settings are persisted in `localStorage`.
  In live backend mode, the actual llama-server and bridge processes must
  be managed externally.
- Hugging Face downloads are wired via the bridge (`POST /api/download`).
  Multi-file GGUFs (split shards) are refused in the UI with an explanation;
  single-file GGUFs download into `~/.llama/models` and are then loadable.
- Visual decisions follow `docs/DESIGN.md` and `docs/UI.md` (cyan → violet
  signal palette, `#0B0D0E` surfaces, mono provenance lines). Fidelity is
  layout-level, not pixel-level: the WinUI Mica backdrop is approximated with
  flat surfaces and the brand gradient.
- In demo mode, model names, sizes and speeds are the generic values from the
  docs. In live backend mode, the actual GGUF filenames and sizes from the
  server are used.

## Next steps

1. ~~Integrate OS tray icon and system service~~ Done in the native app
   (`app/`: real tray, Alt+Space, supervisor via `tools/service.py`).
   The prototype still simulates the tray in-page by design.
2. ~~Replace `localStorage` with SQLite for settings~~ Done for the
   control plane: bridge `state.db` (settings, secrets, audit, backend
   overlay) via `/api/settings` and `/api/keys`; chat threads still
   persist in `localStorage` (demo fallback by design).
3. ~~Add a real WinUI/C# app shell~~ Done as a fork (`app/`); remaining
   work is wiring Fleet/Routing into the shell UI.
4. Cloud backends behind `allow_cloud` (models.dev catalog), then the
   responsive PWA shell. See `docs/CROSS-PLATFORM.md` §6.
