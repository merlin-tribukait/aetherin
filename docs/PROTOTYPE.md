# Prototype

`prototype/index.html` is a runnable, interactive prototype of the Aetherin
desktop app. It is a single self-contained HTML file (plus the shared
`assets/` fonts, CSS tokens and brand art) — no build step, no backend, no
Live on GitHub Pages: <https://merlin-tribukait.github.io/aetherin/prototype/>
(served from the `prototype/` folder of the `gh-pages` branch, alongside the
shared `assets/` it references). Embedded below — or
[open it full-screen](https://merlin-tribukait.github.io/aetherin/prototype/).

<div class="proto-embed">
  <iframe src="https://merlin-tribukait.github.io/aetherin/prototype/"
          title="Aetherin desktop prototype — interactive"
          loading="lazy" referrerpolicy="no-referrer"></iframe>
</div>
<p class="proto-caption">Interactive prototype, embedded. Use the tray icon for the
flyout and <kbd>Alt</kbd>+<kbd>Space</kbd> for the overlay; the frame is a
scaled-down desktop, so the layout is best judged full-screen.</p>

Locally, serve the repository root over
HTTP (the relative asset paths need a server):

```powershell
python -m http.server 8000   # from the repository root
# then open http://127.0.0.1:8000/prototype/
```

## What it shows

Three surfaces, modelled on the llama.app app (WinUI, `Llama-Windows`):

| Surface | Trigger | Behaviour |
|---|---|---|
| Main window | Taskbar Aetherin button | Nav: Home, Chat, Models, Fleet & Devices, Routing, Tasks & Workers, Profiles & Benchmarks, Settings |
| Tray flyout | Tray icon (bottom-right) | Brand header → installed models → "Browse more" → catalog families → Hub search → version footer |
| Overlay | `Alt+Space` | Spotlight chat; hides on `Esc` instead of closing |

One in-memory state object drives all three: loading, stopping, downloading
and tier switching in one surface are reflected in the others immediately.

## How it behaves (no backend)

- **Chat** streams a canned reply and shows the routing provenance, as
  `UI.md` requires: `routed to: big · BIG · llm-router+keyword · why: code
  keyword matched` plus `92 tok/s · 5.4 s · CUDA · local`. The tier selects
  the tok/s range and the "big" model from `SYSTEM-TIERS.md`.
- **Home** switches Low / Medium / High and recomputes the recommendation,
  GPU line and tok/s expectations — the same tiers the docs define.
- **Flyout** load/download actions animate progress and cancel; the update
  banner dismisses. Hub search filters a local list.
- **Overlay** remembers the last prompt in the page; with no model loaded it
  says so instead of failing silently.

## What it is not

- Not a real app: no llama.cpp server, no Hugging Face downloads, no
  persistence, no tray icon in the OS. The state resets on reload.
- Visual decisions follow `docs/DESIGN.md` and `docs/UI.md` (cyan → violet
  signal palette, `#0B0D0E` surfaces, mono provenance lines). Fidelity is
  layout-level, not pixel-level: the WinUI Mica backdrop is approximated with
  flat surfaces and the brand gradient.
- Model names, sizes and speeds are the generic values from the docs, not
  measured values for any specific machine. `Profiles & Benchmarks` is the
  surface that will eventually hold measured evidence.

## Next steps

1. Wire the flyout's Load/Download actions to the llama.cpp server and the
   Hugging Face Hub (the first milestone in `PLAN.md`).
2. Replace the canned chat replies with a streaming WebUI host, as in
   `Llama-Windows/Views/OverlayWindow.xaml`.
3. Replace the tier switcher with planner-measured hardware profiles
   (`docs/SYSTEM-TIERS.md`: tiers are recommendations, not limits).
