# Aetherin

Local-first LLM desktop app: one app and one API over every tier of compute
you own (GPU, iGPU, NPU, CPU, phones, LAN, cloud), with smart routing between
a small fast model and a big instruction model.

Docs-first; the runnable interactive prototype is in `prototype/`. The
control plane (fleet, routing, workers) lives in the Python bridge and
is documented in `docs/CONTROL-PLANE.md`; the native WinUI app is in
`app/`. Start with the idea summary: `docs/IDEAS.md`. Portal:
[aetherin.org](https://aetherin.org/) · Live docs:
<https://merlin-tribukait.github.io/aetherin/>

## Quick start

```powershell
python tools/build_docs.py
start site\index.html
```

Live prototype: <https://merlin-tribukait.github.io/aetherin/prototype/>
(also: <https://aetherin.org/> — portal; run locally via the bridge in
`docs/PROTOTYPE.md`).

The site is generated from `docs/*.md` with the Aetherin design system
(tokens and fonts from [aetherin-hq/design](https://github.com/aetherin-hq/design)).
`site/` is fully derived - never edit it by hand.

## Layout

```
aetherin/
├─ docs/                  # source documentation (Markdown)
│  ├─ IDEAS.md            # summary of all ideas, decisions, and state
│  ├─ STATE.md            # where the project stands right now
│  ├─ PLAN.md             # realistic plan and milestones
│  ├─ CONTROL-PLANE.md    # local decision point: fleet, routing, workers
│  ├─ CROSS-PLATFORM.md   # PWA / cloud / sync evaluation and decisions
│  ├─ SYSTEM-TIERS.md     # Low / Medium / High hardware tiers
│  ├─ UI.md               # UI structure and screens
│  ├─ PROTOTYPE.md        # runnable interactive prototype
│  ├─ DESIGN.md           # design system reference
│  └─ ARCHITECTURE.md     # target architecture and project structure
├─ app/                   # native WinUI 3 app (C#, 1,920 tests)
├─ prototype/             # interactive prototype + control-plane bridge
│  ├─ index.html          # web shell (demo or live via bridge)
│  └─ backend/            # serve.py + control_plane.py + worker.py
├─ tools/                 # build_docs.py, service installer/supervisor
├─ assets/                # fonts, CSS, mermaid.min.js
├─ site/                  # generated output (git-ignored)
└─ README.md
```

## License

MIT — see `LICENSE`.
