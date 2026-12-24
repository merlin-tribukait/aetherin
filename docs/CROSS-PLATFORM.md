# Cross-platform, cloud, and sync — evaluation

Status: **decisions made (2026-12-24); implementation partial.** The
local control plane (fleet, routing, workers, SQLite settings/secrets)
is built and live-smoked — see `docs/CONTROL-PLANE.md`. Cloud models
and the PWA shell are still unbuilt; sync is deferred. Decisions marked
✅ are made; open questions need a user call before coding.

## 1. What the current code actually is

- `prototype/index.html` — one desktop HTML file: main window (nav sidebar),
  tray flyout, Quick chat overlay (taskbar button), 13-section admin
  console. No PWA manifest, no service worker, no touch layout yet.
- `prototype/backend/serve.py` — stdlib Python bridge on `:8903`, now the
  **control plane** (`docs/CONTROL-PLANE.md`): proxies `/api/*` to a local
  `llama-server` router (`:9931`), owns the fleet registry, routing
  decisions, worker/task board, audit, and SQLite `state.db` (settings,
  secrets, audit). HF downloads included; supervisor (`tools/service.py`).
- Docs target a **WinUI 3 / C#** native app (`docs/ARCHITECTURE.md`, built
  in `app/`). Phones are **workers only** (implemented:
  `prototype/backend/worker.py`).

## 2. Mobile / tablet: what actually makes sense

| Role | Feasible? | Why |
|---|---|---|
| Chat client (cloud or LAN) | ✅ Yes | Same OpenAI-compatible SSE chat; works over HTTP. No local inference needed. |
| Local inference on-device | ❌ No (v1) | llama.cpp on phone is slow/flaky; PLAN.md already puts phones as workers, not chat backends. |
| Task worker (classify, OCR, hash) | ✅ Yes | PocketFleet already has a phone worker protocol (`/pocketfleet/workers/register`, lease, heartbeat). |
| Tray / overlay / hotkeys | ❌ No | Desktop-only concepts. Mobile equivalent is a home-screen / share sheet, not a tray. |
| Model downloads (GGUF) | ⚠️ No on mobile | GBs of storage, no GPU; cloud models instead. |

**Recommendation: a responsive web shell, not a native mobile app.** The
prototype is already HTML/CSS/JS — making it adaptive (bottom nav on
≤760px, full-width chat, touch targets ≥44px, flyout → bottom sheet,
overlay → full-screen sheet, PWA manifest + service worker for offline
shell) gives phone/tablet chat at a fraction of a native app's cost. The
WinUI app stays Windows-only; the web shell is the cross-platform surface.
Phones join the fleet as PocketFleet workers (unchanged plan).

## 3. Cloud models via models.dev

`https://models.dev/api.json` (verified 2026-12-24):

- **330 providers, 10,776 models**, one JSON document (~7.4 MB).
- Each provider: `id`, `api` (base URL or `null`), `env` (key var name),
  `npm` SDK type, `models` keyed by id with `name`, `description`,
  `limit.context`, `cost`, `modalities`, `open_weights`.
- **289 of 330 providers are OpenAI-compatible** (`@ai-sdk/openai-compatible`
  or a direct base URL); 41 use native SDKs (Anthropic, Google, Mistral,
  Groq…), 25 have no `api` (SDK-only). OpenRouter alone exposes 381 models
  through one OpenAI-compatible endpoint.

**What this means:** cloud routing can be *one* OpenAI-compatible proxy in
the bridge. The bridge already streams SSE from `llama-server`; a cloud
backend is the same request shape with a different base URL + API key.
Native-SDK providers (Anthropic/Google) need adapter shims — defer them;
cover the 289 compatible ones first.

### Cloud safety rules (must hold)

1. `allowCloud` defaults **off** (already persisted). `private` policy never
   selects a cloud backend (PLAN.md v1.0 rule).
2. Keys live **server-side only** — in the bridge's SQLite `secrets` table,
   entered via the Settings UI, never in git, never in browser storage.
3. Every cloud answer shows provenance (provider, model, cost estimate
   from models.dev `cost`).
4. Cloud calls go through the bridge (`/api/cloud/chat`), never direct from
   the browser (would leak keys and hit CORS).

## 4. Settings / configs: where do they live, shared across devices?

Three tiers, in order of trust:

| Tier | Store | Who uses it | Sync |
|---|---|---|---|
| **Local** | Bridge SQLite `state.db` (done) | Desktop prototype | — |
| **Account** | Linux server (see §5) | All devices of one user | ✅ |
| **Device** | `localStorage` (demo fallback) | Demo / offline | — |

**Recommendation: account sync on the Linux server** (`85.215.227.241`,
23 GB RAM, 337 GB free, nginx, docker group — verified). One small service
holding: user account (password + session), settings, threads, model
preferences, and **encrypted-at-rest provider keys**. Devices log in once;
settings/threads follow them. Local-only mode still works fully offline.

Alternatives considered:

- **Local-only + manual export/import** — no account work, but settings
  don't follow the user. Rejected as the only option.
- **GitHub Gist / cloud storage** — no auth model, keys in plaintext. Rejected.
- **Self-hosted Keycloak / PocketBase** — heavy; overkill for one user.
  A tiny custom service (Python stdlib + SQLite, same stack as the bridge)
  is enough and reuses `memory/memory.py` patterns.

## 5. Linux server: capacity check

Verified 2026-12-24 via SSH (`admin@85.215.227.241`): Ubuntu, 6 cores,
23 GiB RAM, 337 GB free, nginx serving the portal, docker available.
Enough for an account/sync service + static hosting of the web shell.
**Not** enough for local inference hosting (no GPU) — cloud models cover
the "big model" role there, same as the Low tier.

## 6. Decisions (2026-12-24)

1. **Mobile surface: responsive web shell (PWA).** Decided. No native
   iOS/Android app; the WinUI app stays Windows-only.
2. **Account sync: deferred.** No account/sync service. Local-only until
   explicitly reopened. Cloud + responsive PWA proceed without sync.
3. **Cloud keys: SQLite `secrets` table on the bridge** (Settings UI,
   server-side only). Not environment variables.

Implementation state (2026-12-24): the prototype was rolled back to the
tray/desktop-only baseline (`d6d02dc`), then the control plane was built
on top of it (fleet/routing/workers/SQLite — `docs/CONTROL-PLANE.md`).
Still unbuilt: (a) bridge cloud proxy + catalog, (b) responsive PWA
shell, (c) account sync (deferred). Order unchanged. The decisions above
stand; the local-control-plane part is now code, cloud/PWA are not.
