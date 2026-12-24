# Aetherin

Local-first LLM desktop app: one app and one API over every tier of compute
you own (GPU, iGPU, NPU, CPU, phones, LAN, cloud), with smart routing between
a small fast model and a big instruction model.

Design-first. The documentation describes how the app should look and behave;
the code follows it. Start with the design docs:

- `docs/DESIGN.md` — tokens, components, layout, states
- `docs/UI.md` — every screen and surface, screen by screen
- `docs/SYSTEM-TIERS.md` — Low / Medium / High hardware classes

Portal: [aetherin.org](https://aetherin.org/) · Live docs:
<https://merlin-tribukait.github.io/aetherin/>

## Quick start

```powershell
python tools/build_docs.py
start site\index.html
```

Live prototype: <https://merlin-tribukait.github.io/aetherin/prototype/>

The site is generated from `docs/*.md` with the Aetherin design system
(tokens and fonts from [aetherin-hq/design](https://github.com/aetherin-hq/design)).
`site/` is fully derived — never edit it by hand.

## Layout

```
aetherin/
├─ docs/                  # design documentation (Markdown)
│  ├─ DESIGN.md          # tokens, components, layout, states
│  ├─ UI.md              # every screen and surface
│  └─ SYSTEM-TIERS.md    # Low / Medium / High hardware tiers
├─ app/                   # native WinUI 3 app (C#)
├─ prototype/             # interactive prototype + bridge
│  ├─ index.html          # web shell (demo or live via bridge)
│  └─ backend/            # serve.py + control_plane.py + worker.py
├─ tools/                 # build_docs.py, service installer/supervisor
├─ assets/                # fonts, CSS, mermaid.min.js
├─ site/                  # generated output (git-ignored)
└─ README.md
```

## License

MIT — see `LICENSE`.
