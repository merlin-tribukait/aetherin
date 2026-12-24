---
name: aetherin-prototype
description: >-
  Use when working on the Aetherin prototype (prototype/index.html,
  prototype/backend/serve.py), live/demo mode, llama-server router, bridge
  ports, model load/unload, SSE chat, or HF downloads. Encodes the repo's
  state model, demo/live split, and verified endpoints.
---

# Aetherin prototype

## Layout

- `prototype/index.html` — single-file vanilla JS app. All state lives in
  `window.state` (line ~343); mutate it, then call `syncSurfaces()` /
  `render*()`. Never touch DOM outside the render functions.
- `prototype/backend/serve.py` — stdlib bridge on port **8903** proxying
  `/api/*` to llama-server on **9931** (router mode). See
  `docs/PROTOTYPE.md` for behaviour.
- `memory/memory.py` — project memory DB. Record decisions/gotchas there,
  not in chat prose.

## Demo / live split (non-negotiable)

Every live path (`state.live`) must have a demo twin. `loadModel`,
`unloadModel`, `startRealDownload`, `streamChat` all branch on it. The
static/GitHub Pages build must work with no backend: `refreshModels()`
falls back to `state.demoModels` and demo chat types canned `REPLIES`.

## Verified endpoints

- `GET /api/models`, `POST /api/models/load|unload` with body `{"model": id}`
  (there is no `GET /models/{id}/unload` — 404).
- Chat: `POST /api/v1/chat/completions`, SSE; final chunk carries
  `timings.predicted_per_second` → meta line `NN tok/s · N tok · CUDA · local`.
- Downloads: `POST /api/download {repo_id, filename}` → `download_id`;
  poll `GET /api/download?id=…`. `huggingface_hub` is imported lazily inside
  `_run_hf_download` — keep it that way so the bridge starts without the
  package. Large GGUF downloads show progress 50 until done; verify by file
  appearing in `~/.llama/models/<repo_id>/`, not the UI bar.

## Run / verify

```powershell
python tools/setup_mcp.py          # project MCP servers (filesystem, sqlite)
python prototype/backend/serve.py --no-start-llama --port 8903
python -m http.server 8000         # demo mode from repo root
curl -s http://127.0.0.1:8903/api/health
python3 -m py_compile prototype/backend/serve.py   # after backend edits
```

Extract the inline `<script>` and run `node --check` after JS edits. No test
suite exists — browser smoke on both modes is the verification.
