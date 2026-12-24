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

## Project structure (as built — `app/`, since 2026-12-24)

```
Aetherin/
├─ app/                            # native WinUI 3 app (single repo, no sibling clone)
│  ├─ Aetherin.slnx                # x86 / x64 / ARM64
│  ├─ global.json                  # SDK 10 pin, rollForward latestMajor
│  ├─ Aetherin.csproj              # WinUI 3 shell: MainWindow flyout, overlay, Settings
│  ├─ Aetherin.Common/             # settings, logging, INI/TOML, DPAPI (SecretProtector)
│  ├─ Aetherin.Engine/             # server lifecycle, presets, overrides, memory
│  │                               # estimates, Router + CloudCatalog (ported 2026-12-24)
│  ├─ Aetherin.HuggingFace/        # HF search/download, model families
│  ├─ Aetherin.Catalog/            # catalog metadata
│  ├─ Aetherin.Tests/              # xUnit for shell/Common
│  └─ Aetherin.Engine.Tests/       # xUnit for Engine (1214 tests, incl. Router/CloudCatalog)
├─ docs/                           # this documentation
├─ prototype/                      # web shell (PWA) + Python bridge (serve.py)
├─ tools/                          # build_docs.py, service installer
└─ assets/                         # fonts, CSS, brand art
```

Planned, not yet built: `Aetherin.Fleet/` (backend pool, policies, planner,
audit), `Aetherin.Routing/` (decision log on top of `Engine.Router`),
`Aetherin.Workers/`, `Aetherin.Profiles/`. Build with
`dotnet build app/Aetherin.csproj -p:Platform=x64`; tests via
`dotnet test app/Aetherin.Engine.Tests/Aetherin.Engine.Tests.csproj
-p:Platform=x64`.

## Where each capability comes from

| Capability | Source | How |
| --- | --- | --- |
| Chat UI, tray, overlay, catalog | Llama-Windows | Fork the shell |
| Server lifecycle, presets, overrides | Llama-Windows `LlamaApp.LlamaCpp` | Keep and extend (`Aetherin.Engine`) |
| Multi-model serving, tools, multimodal | llama.cpp | Router mode + server features |
| Backend pool, policies, privacy, audit | PocketFleet | Port `backends.py`, `planner.py`, `server.py` logic to C# — **not started** |
| Phone workers, batch | PocketFleet | Keep the HTTP protocol; phone script stays Python — **not started** |
| Cloud models | models.dev | `Aetherin.Engine.CloudCatalog` (ported 2026-12-24): catalog parsing, OpenAI SSE proxy, DPAPI keys in settings; bridge keeps the same contract |
| Web shell (mobile/tablet) | Prototype HTML | Responsive PWA; chat over cloud/LAN, no on-device inference |
| Memory overflow, expert pool | Strata (reference) | Use llama.cpp flags via the planner; do not copy the engine |
| Smart routing | Orchestrator | `Aetherin.Engine.Router` (ported 2026-12-24): forced keywords + LLM classifier + heuristic, golden-tested against the prototype |

## Configuration

| File | Owner | Contents |
| --- | --- | --- |
| `settings.json` | app | UI state, port/token, hotkey, paths, defaults |
| `fleet.toml` | user | backends, policies, `allow_cloud`, planner margins |
| `models.user.ini` | user | per-model llama.cpp overrides |
| `model-context-presets.ini` | generated | router presets (do not edit) |
| `profiles/*.json` | app | measured device profiles |
| `audit.jsonl` | app (optional) | persisted routing audit |
