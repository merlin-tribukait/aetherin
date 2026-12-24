# Architecture

Target architecture for the Aetherin app: a native Windows shell (fork of
Llama-Windows, WinUI 3 / C#) that owns the model servers and the routing, with
one OpenAI-compatible endpoint.

```mermaid
flowchart TB
    subgraph Shell["WinUI 3 shell"]
        Tray["Tray + flyout"]
        Overlay["Alt+Space overlay"]
        Pages["Pages: Chat · Models · Fleet · Routing · Tasks · Profiles · Settings"]
    end
    subgraph Services["App services (C#)"]
        Catalog["Catalog: HF search + downloads"]
        Engine["LlamaCpp: manager · runner · presets · overrides"]
        Fleet["Fleet: backend pool · policies · planner · audit"]
        Routing["Routing: classifier · rules · decisions"]
        Workers["Workers: task board · batch"]
        Profiles["Profiles: device profiles · benchmarks"]
        Config["Common: settings.json · fleet.toml · models.user.ini"]
    end
    subgraph Local["Local engines"]
        Router["llama-server router mode<br/>--models-preset · --models-max · margin"]
        Ext["Strata / OpenVINO / other<br/>OpenAI-compatible servers"]
    end
    Remote["LAN peers · cloud APIs (models.dev)"]
    subgraph Web["Web shell (PWA, responsive)"]
        WebChat["Chat · Models · Settings"]
    end
    Web --> Remote
    Web --> Router
    Pages --> Fleet
    Pages --> Routing
    Pages --> Catalog
    Pages --> Workers
    Fleet --> Router
    Fleet --> Ext
    Fleet --> Remote
    Routing --> Fleet
    Engine --> Router
    Catalog --> Config
    Workers --> Remote
```

## Request flow

```mermaid
sequenceDiagram
    participant U as User (chat/overlay/API)
    participant R as Routing
    participant F as Fleet
    participant B as Backend
    U->>R: prompt + policy (auto/smart/private/...)
    R->>R: classify (small model + heuristics)
    R-->>F: tier (big/small/pin) + reason
    F->>F: rank backends (health, inflight, policy, privacy)
    F->>B: POST /v1/chat/completions (stream)
    B-->>F: SSE chunks
    F-->>U: stream + provenance badge
    F->>F: audit entry
```

## Project structure (code phase)

```
Aetherin/
├─ Aetherin.slnx
├─ global.json                     # SDK 10 pin, rollForward latestMajor
├─ docs/                           # this documentation
├─ src/
│  ├─ Aetherin/                    # WinUI 3 shell
│  │  ├─ Views/                    # Home, Chat, Models, Fleet, Routing, Tasks, Profiles, Settings
│  │  ├─ Controls/                 # RoutingBadge, ModelCard, DeviceCard, Sparkline
│  │  ├─ MainWindow.xaml(.cs)       # tray flyout
│  │  ├─ OverlayWindow.xaml(.cs)
│  │  └─ SettingsWindow.xaml(.cs)
│  ├─ Aetherin.Common/             # settings, logging, INI/TOML, DPAPI
│  ├─ Aetherin.Catalog/            # HF search/download, model metadata
│  ├─ Aetherin.LlamaCpp/           # server lifecycle, presets, overrides, memory estimates
│  ├─ Aetherin.Fleet/              # backend pool, policies, planner, audit
│  ├─ Aetherin.Routing/            # classifier, rules, decision log
│  ├─ Aetherin.Workers/            # task-board client, batch jobs
│  └─ Aetherin.Profiles/           # device profiles, benchmark storage
├─ tests/                          # xUnit per service
├─ packaging/                      # MSIX, winget
├─ scripts/                        # dev.ps1, bench.ps1, mock-backend.py
└─ assets/
```

## Where each capability comes from

| Capability | Source | How |
| --- | --- | --- |
| Chat UI, tray, overlay, catalog | Llama-Windows | Fork the shell |
| Server lifecycle, presets, overrides | Llama-Windows `LlamaApp.LlamaCpp` | Keep and extend |
| Multi-model serving, tools, multimodal | llama.cpp | Router mode + server features |
| Backend pool, policies, privacy, audit | PocketFleet | Port `backends.py`, `planner.py`, `server.py` logic to C# |
| Phone workers, batch | PocketFleet | Keep the HTTP protocol; phone script stays Python |
| Cloud models | models.dev | OpenAI-compatible proxy in the bridge; keys in SQLite `secrets` (server-side only) |
| Web shell (mobile/tablet) | Prototype HTML | Responsive PWA; chat over cloud/LAN, no on-device inference |
| Memory overflow, expert pool | Strata (reference) | Use llama.cpp flags via the planner; do not copy the engine |
| Smart routing | Orchestrator | Port the classifier and conservative rules |

## Configuration

| File | Owner | Contents |
| --- | --- | --- |
| `settings.json` | app | UI state, port/token, hotkey, paths, defaults |
| `fleet.toml` | user | backends, policies, `allow_cloud`, planner margins |
| `models.user.ini` | user | per-model llama.cpp overrides |
| `model-context-presets.ini` | generated | router presets (do not edit) |
| `profiles/*.json` | app | measured device profiles |
| `audit.jsonl` | app (optional) | persisted routing audit |
