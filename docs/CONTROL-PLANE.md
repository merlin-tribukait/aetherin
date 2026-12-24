# Control plane — plan & prototype

Status: **prototype in progress** (2026-12-24). The bridge
(`prototype/backend/serve.py`) is promoted from dumb proxy to the single
local decision point. Web console and WinUI shell stay thin clients.

## 1. Decision

One process owns the pool **on the machine**. Clients never decide where a
prompt goes; they ask the control plane. No public website manages LAN
devices — that would expose inference endpoints and API keys to the
internet, and per-token orchestration cannot afford a website round-trip.

```
WinUI shell / web console (thin clients, same state)
        │ HTTP :8903, loopback only, no auth
        ▼
Control plane (prototype/backend/serve.py + control_plane.py)
  · fleet.toml registry (backends, policies, allow_cloud)
  · routing: forced keywords → LLM classifier → heuristic → backend pick
  · fit planner (gpu_full / dual / expert / stream / remote / cloud)
  · worker registry + task lease board
  · audit log · settings · secrets (SQLite, server-side only)
        │ OpenAI-compatible HTTP
        ▼
llama-server router :9931 · LAN peers · cloud APIs · phone workers
```

Every backend speaks OpenAI HTTP (`/v1/chat/completions`). Local
llama-server, a LAN peer, a models.dev provider, and a worker are
interchangeable cells of one pool (`BackendCfg` in
`app/Aetherin.Fleet/Fleet.cs` is the parity target).

## 2. What already exists (parity sources)

| Piece | Source | State |
|---|---|---|
| Backend pool, policies, utility scoring | `app/Aetherin.Fleet/Fleet.cs` | ✅ tested, **not wired into shell** |
| Fit planner | `app/Aetherin.Fleet/Planner.cs` | ✅ tested, **not wired** |
| Big-vs-router decision | `app/Aetherin.Engine/Router.cs` | ✅ golden-tested |
| Backend pick + audit | `app/Aetherin.Routing/RoutingService.cs` | ✅ tested, **not wired** |
| Audit ring (1000) | `app/Aetherin.Fleet/AuditLog.cs` | ✅ |
| Bridge proxy + downloads | `prototype/backend/serve.py` | ✅ live-proven |
| Worker register/lease/heartbeat | PocketFleet protocol | ✅ **implemented here** (`control_plane.py` `WorkerRegistry`, `worker.py` client; live-smoked) |

This prototype ports the tested C# contracts to Python stdlib so the web
console can use them today, and adds the missing worker protocol. The C#
projects remain the long-term home; Python and C# must agree on policy
weights, keyword lists, and audit shape (golden tests in both).

## 3. Components

### 3.1 `control_plane.py` (pure, unit-tested, no I/O except `tomllib`)

- `PROFILES` / `DEFAULT_SPEED` / `POLICIES` — exact port of `Fleet.cs`.
- `BackendCfg` / `BackendState` — immutable config + mutable runtime state.
- `FleetRegistry` — `candidates(policy)`, `pick(policy)`, `rank(policy)`,
  `check()` (HTTP `/health` probe). Cloud excluded unless `allow_cloud`
  and policy ≠ `private`; falls back to local-only on empty pool.
- `Planner.candidates(info, hw, backends, allow_cloud)` → plans with
  llama.cpp flags (`-ngl 99 --fit on`, `-ts`, `-lm mmap`, …);
  `choose_plan(plans, policy)` scores with the same PROFILES.
- `Router.decide(prompt, models, settings, classifier)` — forced keywords,
  then classifier delegate, then heuristic. Pure; classifier injected.
- `RoutingService.decide(...)` — cloud pin only when `allow_cloud` and not
  `private`; then model pick, then backend pick; every call audited.
- `AuditLog` — ring buffer, capacity 1000, newest-first.
- `WorkerRegistry` + `TaskBoard` — register, heartbeat (30s TTL), lease
  (60s, renewable), complete/fail, capability match. Lease expiry is lazy
  (checked on access), no background thread.
- `Store` — SQLite `prototype/backend/state.db` (git-ignored): `settings`
  JSON, `secrets` (never returned by API, presence only), `audit` rows,
  `fleet_backends` overlay, `workers`/`tasks` persistence. `secrets` is
  plaintext in the prototype — production must encrypt (DPAPI on Windows).

### 3.2 `serve.py` (HTTP surface)

Existing routes untouched. New:

| Route | Purpose |
|---|---|
| `GET /api/fleet` | backends + runtime state, `allow_cloud`, policy |
| `POST /api/fleet/reload` | re-read `fleet.toml` + SQLite overlay |
| `POST /api/fleet/backends` | add a backend (SQLite overlay) |
| `GET /api/fleet/audit?limit=` | audit rows, newest first |
| `POST /api/fleet/decide` | dry-run decision for a prompt (no proxying) |
| `POST /api/fleet/chat` | decide + stream SSE from the chosen backend; audit on completion |
| `GET/POST /api/workers`, `POST /api/workers/{id}/heartbeat` | worker registry |
| `GET/POST /api/tasks`, `POST /api/tasks/lease`, `POST /api/tasks/{id}/complete`, `POST /api/tasks/{id}/fail` | task board |
| `GET/POST /api/settings` | app settings (server wins when live) |
| `GET/POST /api/keys` | secret **presence** only; values never returned |

### 3.3 `worker.py` (phone/desktop worker prototype)

Stdlib-only: register → heartbeat loop → lease → run kind (`echo`, `hash`)
→ complete. Proves the protocol end-to-end without a phone.

### 3.4 Console (frontend)

- `state.fleet` cache via `refreshFleet()` (live only; demo keeps static
  cards). Fleet section renders real backends + audit rows; Tasks section
  renders real workers/tasks with submit/register actions; Routing
  section uses `/api/fleet/decide` + policy picker when live, local
  `routeFor()` otherwise. Fleet chat test streams `/api/fleet/chat`.
- Settings dual-write: `localStorage` always; `POST /api/settings` when live.

## 4. Security boundaries

- Loopback only (`127.0.0.1`). No auth — never expose publicly.
- `allow_cloud` defaults **off**; `private` policy never selects cloud
  (test-enforced). Keys: server-side SQLite only, never in browser
  storage, never in logs, never returned by any endpoint.
- Workers are trusted LAN devices only; no remote registration.

## 5. Rollout (this prototype → later)

1. ✅ This prototype: control plane in Python, console wired, tests + live smoke.
2. Wire `Aetherin.Fleet`/`Routing` into the WinUI shell (C# parity, same contracts).
3. Cloud catalog (models.dev) behind the same `allow_cloud` gate.
4. PWA shell over the same endpoints (decided, deferred).
5. Sync service (deferred — see `docs/CROSS-PLATFORM.md` §6).

## 6. Explicitly not built

- Website/cloud-hosted control plane. Static Pages stays a viewer.
- A Strata engine. Strata is a reference; the planner + llama.cpp flags
  (`--fit`, `-ncmoe`, mmap, KV quant) do the job.
- Native iOS/Android. Phones stay workers.
- Multi-user LAN serving, account sync, NPU beyond the backend abstraction.

## 7. Verification (done 2026-12-24)

- `python -m unittest discover -s prototype/backend` — 26 tests pass
  (policy/pick/planner/router/worker/store).
- `python3 -m py_compile` all Python files; `node --check` on extracted
  `<script>`.
- Live smoke: llama-server + bridge, `fleet/decide` + `fleet/chat`
  (real tokens, audited), `worker.py` lease/complete cycle, console
  browser smoke in live mode (Fleet/Tasks/Routing sections).
