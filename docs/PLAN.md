# Plan

Realistic, trimmed plan for the Aetherin app: the Llama-app experience plus
fleet orchestration and bigger-than-VRAM model support.

**Status (2026-12-24):** v0.1 and the fleet brain are further along than
the milestone table below suggests. The native `app/` builds (1,920 tests),
the prototype runs live against a real llama-server router, and the
control plane (`docs/CONTROL-PLANE.md`) — fleet pool, policies, planner,
routing, worker protocol, audit — is built and live-smoked in Python
(`prototype/backend/control_plane.py`, 26 tests). What remains is wiring
the tested C# Fleet/Routing into the WinUI shell, cloud, and the PWA.

```mermaid
flowchart LR
    subgraph Pillars
        A["A. App shell<br/>Llama UI · install · engine detect · HF"]
        B["B. Fleet + mobile<br/>LAN backends · phone workers · policies"]
        C["C. Big models<br/>planner · overflow flags · presets"]
    end
    A --> V1["v0.1 Shell + engine"]
    B --> V2["v0.2 Fleet brain"]
    B --> V4["v0.4 Workers"]
    C --> V2
    C --> V5["v0.5 Memory + polish"]
    V1 --> V2 --> V3["v0.3 Smart routing"] --> V4 --> V5 --> V10["v1.0 Release"]
```

## Three pillars

| Pillar | What ships | Estimate |
| --- | --- | --- |
| **A. App shell** | Llama-Windows UI as the base; detect the best llama.cpp build (CUDA for NVIDIA, Vulkan fallback, SYCL for Intel, CPU last) and validate it with a tiny load; direct Hugging Face downloads into the shared cache | 2-3 weeks |
| **B. Fleet + mobile** | LAN desktops as OpenAI backends; phones as task workers (register/lease/result), not chat backends; policy routing, privacy classes, audit | 3-4 weeks MVP, 6-8 solid |
| **C. Big models** | Planner over llama.cpp's own mechanisms (`--fit`, `-ncmoe`, mmap streaming, KV quantization, context presets); Strata used as reference, not copied | 1-2 weeks |
| **D. Cloud + web shell** | models.dev catalog (330 providers, OpenAI-compatible proxy in the bridge), `allow_cloud` enforcement, responsive PWA shell for phone/tablet chat | 2-3 weeks |

Honest limits:

- **C:** Strata's real edge is a custom C++ memory engine; replicating it is a
  months-long engine project. The product ships the planner + flags + UI over
  llama.cpp's existing overflow support.
- **B:** a phone as a chat backend is slow and flaky; a phone as a worker
  (hashing, OCR hand-off, classification) is useful and already proven.

## Milestones

| Version | Scope | Estimate |
| --- | --- | --- |
| **v0.1 "Shell + engine"** | Fork builds, router mode with two models, chat, basic settings | 1 week |
| **v0.2 "Fleet brain"** | Backend pool, policies, proxy, audit, fit report, fleet UI | 2-3 weeks |
| **v0.3 "Smart"** | Orchestration mode, route test, routing badges, privacy | 2 weeks |
| **v0.4 "Workers"** | Task board, phone workers, batch jobs | 3-4 weeks |
| **v0.5 "Daily driver"** | Memory management, UI polish, benchmarks, profiles | 2 weeks |
| **v1.0 "Release"** | Packaging (MSIX), extensibility, docs, release | 2-3 weeks |
| **v1.1 "Cross-platform"** | Cloud models (models.dev), responsive web shell, account sync service | 3-4 weeks |
| **Total** | | **~13-18 weeks** part-time |

Critical path: base repo -> builds -> architecture -> engine -> fleet ->
proxy -> routing -> release. UI work and fleet work can run in parallel.
Cross-platform/cloud (v1.1) depends on the bridge proxy only, so it can
start in parallel with the native shell. See `docs/CROSS-PLATFORM.md` for
the evaluation and open decisions.

## v1.0 scope

Includes: tray + overlay + chat; HF catalog and downloads; engine detection;
router mode with big + small model; smart routing with a badge; fleet pool
with policies, privacy and audit; fit/overflow planner; LAN peers; phone
workers and batch jobs; benchmark CLI; MSIX sideload; docs.

Not in v1.0: NPU support beyond the backend abstraction (device availability
varies), a custom memory engine, cloud backends, multi-user LAN serving, a
benchmarks UI, Store submission.

## Definition of done

1. Install to first answer under 5 minutes.
2. Every answer shows provenance (backend, model, local/cloud).
3. `private` never selects a cloud backend (test-enforced).
4. Router offloads at least 40% of a realistic chat mix to the small model
   without regressions on hard prompts.
5. Crash-free sessions above 99%.
6. No telemetry and no API key in logs (test-enforced).

## Risks

| Risk | Mitigation |
| --- | --- |
| Upstream Llama-Windows moves fast; fork drift | Keep changes in new projects, sync monthly, upstream the routing feature |
| Porting Python logic to C# drifts | Golden tests comparing Python and C# on the same inputs |
| Entry/mid-tier VRAM (8-16 GB) with two models | Planner refuses bad loads, LRU unload, q8_0 KV, context presets |
| NPUs are optional and vary by device | Keep the backend abstraction; test on OpenVINO CPU/iGPU; document the NPU path |
| Hardware claims age badly | Benchmark per device profile and show measured numbers, never marketing ones |
| Scope creep | The v1.0 cut list above; everything else goes to the backlog |

## Next steps (updated 2026-12-24)

1. ~~Confirm the product name and the Aetherin/Aetheris relationship.~~ Done:
   Aetherin (see `docs/IDEAS.md`).
2. ~~Start v0.1: fork, rename, build.~~ Done: `app/` builds, 1,920 tests.
3. ~~Wire router mode and prove it with a chat request.~~ Done: live-proven
   2026-12-24 (llama-server `:9931` + bridge `:8903`, real SSE, timings).
4. ~~Port the PocketFleet backend registry with tests.~~ Done in C#
   (`Aetherin.Fleet`, `Aetherin.Routing`) and Python control plane.
5. **Wire C# Fleet/Routing into the WinUI shell** — contracts exist in
   both stacks; the shell UI is the missing half.
6. **Cloud** (models.dev) behind `allow_cloud`; **PWA** shell.
7. Harden the daily driver: one supervised command, graceful failures.

## v0.1 build notes (2026-12-24)

- MSIX builds locally via `dotnet msbuild Aetherin.csproj -t:Build
  -p:Configuration=Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64
  -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=false`
  (VS BuildTools MSBuild alone cannot resolve Microsoft.NET.Sdk; dotnet
  msbuild can). Verified: unsigned `Aetherin_0.16.0.0_x64.msix` (70 MB,
  identity `MerlinTribukait.Aetherin`, all assemblies incl. Fleet/
  Routing/Profiles). Install via `Add-AppxPackage` (dev mode) or the
  staged `Add-AppDevPackage.ps1`.
- First-answer smoke still requires a signed install + a loaded model;
  do it on the release tag, not on unsigned builds.
