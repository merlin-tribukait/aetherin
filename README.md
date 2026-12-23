# Aetherin

Docs-first home for the Aetherin local-AI stack: one app and one API over every
tier of compute you own (GPU, iGPU, NPU, CPU, phones, LAN, cloud), with smart
routing between a small fast model and a big instruction model.

This repository currently holds the **documentation site and the project plan**.
Code follows the milestones in `docs/PLAN.md`.

## Quick start

```powershell
python tools/build_docs.py
start site\index.html
```

Live prototype: <https://merlin-tribukait.github.io/aetherin/prototype/>

The site is generated from `docs/*.md` with the Aetherin design system
(tokens and fonts from [aetherin-hq/design](https://github.com/aetherin-hq/design)).
`site/` is fully derived - never edit it by hand.

## Layout

```
aetherin/
├─ docs/                  # source documentation (Markdown)
│  ├─ STATE.md            # where the project stands right now
│  ├─ PLAN.md             # realistic plan and milestones
│  ├─ SYSTEM-TIERS.md     # Low / Medium / High hardware tiers
│  ├─ UI.md               # UI structure and screens
│  ├─ PROTOTYPE.md        # runnable interactive prototype
│  ├─ DESIGN.md           # design system reference
│  └─ ARCHITECTURE.md     # target architecture and project structure
├─ prototype/index.html    # interactive prototype (open via http.server)
├─ tools/build_docs.py    # Markdown -> static HTML (Aetherin design, Mermaid)
├─ assets/                # fonts, CSS, mermaid.min.js
├─ site/                  # generated output (git-ignored)
└─ README.md
```

## License

GPL-3.0 - see `LICENSE`.
