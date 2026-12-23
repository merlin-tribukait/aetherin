# System tiers

Aetherin targets three classes of hardware. The tiers are a guide for what the
app should offer and what users should expect - not hard limits. The planner
measures the real machine at runtime and decides from that.

```mermaid
flowchart LR
    subgraph Low["Low - entry"]
        L1["CPU only / small iGPU<br/>8-16 GB RAM"]
    end
    subgraph Medium["Medium - mainstream"]
        M1["dGPU 8-16 GB VRAM<br/>32 GB RAM · optional NPU"]
    end
    subgraph High["High - workstation"]
        H1["dGPU 24 GB+ / unified 48 GB+<br/>64-128 GB RAM · NPU"]
    end
    L1 -->|"small models, router, remote/cloud"| F1["Chat + routing + workers"]
    M1 -->|"7-14B locally, orchestration"| F2["Full local experience"]
    H1 -->|"30-70B, long context, multi-model"| F3["Fleet hub + heavy models"]
```

## Tier profiles

| | **Low** | **Medium** | **High** |
| --- | --- | --- | --- |
| Typical device | Entry laptop, mini PC, old desktop | Gaming laptop / mainstream desktop, 16-24 GB Apple | Workstation, high-end desktop, 32 GB+ Apple |
| CPU | 4-8 cores | 8-16 cores | 16-32+ cores |
| RAM | 8-16 GB | 32 GB | 64-128 GB |
| GPU | None or small iGPU (shared) | dGPU 8-16 GB VRAM or iGPU | dGPU 24 GB+ or unified 48 GB+ |
| NPU | None or low-TOPS | Optional (10-45 TOPS) | Present (45+ TOPS) |
| Storage | 50 GB free | 150 GB+ free | 500 GB+ free |

## What runs where

All numbers are approximate and depend on the model, quantization and backend -
the app always shows a measured estimate for the actual machine.

| Capability | **Low** | **Medium** | **High** |
| --- | --- | --- | --- |
| Largest local model | 1-4B (Q4) | 7-14B (Q4-Q6) | 30-70B quantized, MoE |
| Comfortable context | 4-8k | 16-64k | 128k+ |
| Concurrent models | 1 | 2-3 (LRU) | 4+ |
| Small router model | Yes (tiny) | Yes | Yes |
| Big instruction model | Remote/cloud only | Yes | Yes |
| Orchestration (big + small) | Router + remote big | Fully local | Fully local, multiple tiers |
| Vision / audio | Remote | Yes (if model supports) | Yes |
| Embeddings / rerank | Small | Yes | Yes, concurrent |
| Phone / edge workers | Yes (as worker) | Yes | Yes (coordinator) |
| LAN peers | As client | Both | Hub for the whole fleet |
| Expected generation speed | 2-15 tok/s | 20-90 tok/s | 30-120+ tok/s |
| Typical use | Chat, classify, route | Daily driver, coding | Heavy models, long context, serving |

## Result differences

What actually changes between the tiers:

1. **Model size and context** - the dominant factor. Low runs a small model with
   a short context; High runs a large one with a long context.
2. **Whether orchestration is fully local** - Low can still orchestrate, but the
   "big" model is remote (LAN peer or cloud); Medium and High run both locally.
3. **Concurrency** - Medium keeps two or three models loaded with LRU eviction;
   High keeps several and can dedicate one per role (chat, router, embeddings).
4. **Feature availability** - vision, embeddings and draft models are only
   usable when the hardware can hold them alongside the chat model.
5. **Speed** - decode is memory-bandwidth bound, so a better GPU helps but a
   bigger pool of devices mostly adds *capacity* and *choice*, not raw speed.

## How the app uses the tiers

- First run detects the hardware and maps it to a tier for the recommendation
  only; the planner still computes the real plan (fit, context, backend).
- The model catalog marks each model with the minimum tier and a fit verdict.
- Benchmarks are stored per device profile, so tier claims are replaced by the
  user's measured numbers over time.
- The UI never hides a feature because of a tier - it explains when a feature
  would need a remote backend or a smaller context instead.
