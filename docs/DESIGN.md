# Design

Aetherin is a local-first LLM app. One interface, one accent, one
provenance line per answer. This document is the design spec: how every
surface should look, how components behave, and what the states are.
Implementation status is not tracked here — this describes the target,
not the code.

## 1. Identity

The dimensional crest is the product identity. Signal cyan (`#38E8FF`)
is the primary channel, relay violet (`#8B6BFF`) the secondary. The
crest's void (`#04060C`) is the page background; panels raise through
`#0A101D` → `#0F1829` → `#1C2A44`. Everything else is text, border, or
status.

| Asset | Use |
|---|---|
| `assets/brand/aetherin-crest.svg` | Primary logo, window headers, sidebar brand mark |
| `assets/brand/aetherin-full.png` | Crest with wordmark, portal / social |
| `favicon.svg` | Site favicon |

The `#FF6901` orange belongs to the Merlin brand (shared with the
design repo's Aetheris entry) and is **not** used here. Games Reborn is
ruby red. Aetherin is cyan → violet, always.

## 2. Tokens

Source of truth: `assets/css/aetherin.css` `:root`. Values below are
the contract; code maps onto these names, never raw hexes.

### Color

| Token | Value | Use |
|---|---|---|
| `--ax-accent` | `#38E8FF` | CTAs, links, focus rings, active states, the signal channel |
| `--ax-accent-hover` | `#73C8FF` | Hover on accent elements |
| `--ax-accent-glow` | `rgba(56,232,255,.25)` | Focus glow, selected card halo |
| `--ax-accent-subtle` | `rgba(56,232,255,.10)` | Active nav, selected rows, user bubbles |
| `--ax-accent-2` | `#8B6BFF` | Relay violet — secondary signal, routing "why" text |
| `--ax-bg` | `#04060C` | Page / window background (the void) |
| `--ax-bg-subtle` | `#0A101D` | Sidebar, flyout, overlay card |
| `--ax-surface-1` | `#0F1829` | Cards, assistant bubbles, inputs |
| `--ax-surface-2` | `#0F1829` | Inline code, raised rows |
| `--ax-surface-3` | `#1C2A44` | Progress tracks, raised elements |
| `--ax-border-subdued` | `#1C2A44` | Dividers |
| `--ax-border` | `#1C2A44` | Inputs, outlines |
| `--ax-border-strong` | `#52617A` | Window / modal borders |
| `--ax-text-1` | `#E8EEFA` | Primary text (ice) |
| `--ax-text-2` | `#8A97B3` | Secondary text |
| `--ax-text-3` | `#52617A` | Muted, mono labels |
| `--ax-text-inverse` | `#04060C` | Text on accent fills |
| `--ax-success` | `#10B981` | Healthy, loaded, done |
| `--ax-warning` | `#F59E0B` | Loading, tight VRAM, stale |
| `--ax-danger` | `#EF4444` | Errors, destructive |
| `--ax-info` | `#38E8FF` | Informational |
| `--ax-brand-alloy` | `#A8B4CB` | Crest alloy shell only |

### Spacing, radius, shadow

- **Spacing — 4px grid only.** `--space-1` 4 · `--space-2` 8 ·
  `--space-3` 12 · `--space-4` 16 · `--space-5` 20 · `--space-6` 24 ·
  `--space-8` 32 · `--space-10` 40 · `--space-12` 48 · `--space-16` 64.
- **Radius.** `--radius-xs` 4 · `--radius-sm` 6 · `--radius-md` 8 ·
  `--radius-lg` 12 · `--radius-xl` 16 · `--radius-full` 9999 (chips,
  pills, progress). Bubbles use `radius-lg` with one square corner
  (see §5).
- **Shadow.** `--shadow-sm` 0 1px 2px / 40% · `--shadow-md` 0 4px 12 /
  50% · `--shadow-lg` 0 12px 32 / 60%. Windows and modals use
  `--shadow-lg` plus a 1px border — never blur.
- **Sidebar width.** `--sidebar-w` 264px. Content column 1024px
  centered; 1100px cap for large displays.

### Typography

| Role | Font | Size / weight |
|---|---|---|
| Display / headings | `darkerGrotesque` | 700, tight line-height |
| Body / UI | `archivo` | 15px, 1.6 line-height |
| Code / labels / provenance | `berkeleyMono` | 11–12px, uppercase + letter-spacing for labels |

Three font families maximum. No new fonts, ever.

## 3. Rules

**Do**

- One accent. Hierarchy comes from size, weight, and color opacity —
  not from new colors.
- Accent only on interactive elements and the active state.
- 150–300ms micro-interactions; respect `prefers-reduced-motion`.
- Focus ring: 2px accent outline, 2px offset.
- Every answer carries a provenance line (see §5).
- Errors always say what to do next.

**Don't**

- No colors outside the palette — extend the tokens first.
- No blur / backdrop-blur anywhere (Mica is a platform effect, not a
  CSS blur; the prototype is flat).
- No zebra striping in tables or lists.
- No duplicate component patterns — one button, one card, one chip.
- No arbitrary spacing or radii — use the scales.
- No marketing numbers. Speeds and fit verdicts are measured on the
  actual machine or not shown.

## 4. Layout

### Main window (desktop)

```
┌────────────────────────────────────────────────────────────────────┐
│  ● Aetherin   [Auto ▾] [big ▾]        GPU · 6.1/12.2 GB · Local   │
├──────────────┬─────────────────────────────────────────────────────┤
│ Home         │  Chat                                               │
│ Chat         │  ┌───────────────────────────────────────────────┐ │
│ Models       │  │  you: …                                       │ │
│ Fleet        │  │                                               │ │
│ Routing      │  │  ┌─ assistant bubble ───────────────────────┐ │ │
│ Tasks        │  │  │  reply text                             │ │ │
│ Profiles     │  │  │  routed to: big · BIG · llm-router+key  │ │ │
│ Settings     │  │  │  92 tok/s · 5.4 s · CUDA · local        │ │ │
│              │  │  └──────────────────────────────────────────┘ │ │
│              │  └───────────────────────────────────────────────┘ │
│              │  [ 📎 ] [ 🛠 ] [ 💭 ]            [ Send ]         │
└──────────────┴────────────────────────────────────────────────────┘
```

- Nav: 212px, left border on the active item, accent-subtle fill.
- Topbar: status dot, brand, routing-mode pill, pinned-model pill,
  GPU + net state at right.
- Views scroll independently; the composer is pinned at the bottom.
- ≤900px: nav becomes an off-canvas drawer behind a hamburger; scrim
  only at ≤900px.

### Tray flyout

Compact, anchored bottom-right above the taskbar, 420px wide:

```
┌──────────────────────────────────────┐
│ Aetherin                 ● Local     │
│ big · 9B-class Q5 · 92 tok/s        │
│ router · LFM 1.2B · 8 W             │
│ ──────────────────────────────────── │
│ [ Open chat ]    [ Quick chat ]      │
│ [ Start all ]    [ Stop all ]        │
│ ──────────────────────────────────── │
│ Recently used models…               │
│ ──────────────────────────────────── │
│ Hub search                          │
│ [ Search Hugging Face models… ]      │
│ Browse more                         │
│ ──────────────────────────────────── │
│ Aetherin 0.1.0 · llama.cpp bXXXX    │
└──────────────────────────────────────┘
```

Model rows: tile (initial, gradient surface), name, mono meta line
(role · quant · size), load/stop action. Running rows get a green dot
on the tile.

### Quick chat overlay

Borderless spotlight card, centered, `min(720px, 92vw)`. Header: crest,
model chip (status dot + model name, amber when nothing is loaded).
Body: one question, one streaming answer, provenance under it.
Footer: composer + hint. Hides on `Esc` or deactivation — never closes
the conversation; the thread survives.

### Console (management)

Docs-site shell, taskbar-visible: 264px sidebar (brand, filter,
grouped nav), sticky breadcrumb topbar with signal gradient, 1024px
centered content, off-canvas sidebar ≤900px. Sections:

Overview · Home / Status · Chat · Models · Hub & Downloads · Service ·
Fleet & Devices · Routing · Tasks & Workers · Profiles & Benchmarks ·
Users & Roles · Settings · Audit log

The console is a view over the same state — Home/Chat/Models/Hub
mirror the main window; Fleet/Routing/Tasks/Profiles are the
management surfaces. Role gate (admin/operator/viewer) is a local
demo gate, not authentication.

### Taskbar

44px strip: AETHERIN (main window) · Console · Quick chat · tray icon
(right). Three explicit buttons — no global hotkeys in the web build.

## 5. Components

### Chat bubbles

- **User** — right-aligned, max 82%, `surface-1` → accent-subtle fill,
  1px accent border, `radius-lg` with the bottom-right corner square.
- **Assistant** — left-aligned, max 82%, `surface-1`, subtle border,
  top-left corner square.
- **Who line** — mono, uppercase, `text-3`: `You` / `Aetherin · Auto`.
- **Body** — 1.55 line-height, word-break. Markdown rendered (headings,
  lists, code, tables, blockquotes, links in accent).
- **Route line** — dashed top border, mono 12px:
  `routed to: <b>big · BIG</b> · llm-router+keyword · <span class="why">why: forced keyword: code</span>`
  The `why` span is violet (`--ax-accent-2`).
- **Timings line** — below the route line:
  `92 tok/s · 5.4 s · CUDA · local` (measured from the stream's
  timings chunk; never estimated).
- **Typing indicator** — three accent dots, 1s pulse, staggered 0.15s.
- **Stop** — `■ Stop` button appears only while streaming; cancelling
  keeps the partial reply and marks it `stopped · partial`.
- **Empty state** — dashed-border note with a primary action
  ("Start all models"), never bare text.

### Buttons

- `.btn` — surface-2 fill, border, 13.5px, 8px radius.
- `.btn.primary` — accent fill, inverse text.
- `.btn.danger` — border turns danger on hover.
- `.btn.sm` — 5×11px padding, 12.5px.
- Disabled: 45% opacity, no pointer. `lock()` state disables with a
  title explaining the required role.

### Chips, cards, panels, tables

- **Chip** — mono 11px pill; `.ok` success, `.warn` warning, `.cy`
  accent. Status only.
- **Card** — `surface-1`, subtle border, `radius-lg`, 14×16 padding.
  Header in mono uppercase `text-3`; `.big` in 26px heading font.
- **Panel** — card with a mono uppercase title and a row body.
- **KPI** — card with a 26px number and a muted sub-line.
- **Table** — 13.5px, mono header uppercase 11px `text-3`, row
  dividers `border-subdued`, first column `text-1`. No zebra rows.
- **Progress** — 6px track (`surface-3`), accent → violet gradient fill.
- **Segmented control** — pill container, active segment accent fill.
- **Inputs** — `surface-1` fill, border, 9–12px padding; focus turns
  border accent. Search inputs max-width 420px.

### Model rows

Tile (36px, initial letter, surface gradient), name (600), mono meta
(role chip · quant · size), action button right. Running state: green
dot on the tile. Loading: spinner ring. Failed: danger border + reason.

### Status dot

8–9px circle: green `success` (running/healthy), amber `warning`
(loading/unhealthy), grey `text-3` (unknown). Always paired with text
— never color alone.

## 6. States

| State | Look | Meaning |
|---|---|---|
| `loaded` | green chip | Model resident in a child process |
| `loading` | amber chip + ring | Load in progress |
| `unloaded` | neutral chip | Installed, not resident |
| `sleeping` | neutral chip | Idle-freed, wakes on next request |
| `downloading` | progress bar | Fetching from Hub |
| `failed` | danger chip + reason | Load crashed (exit code shown) |
| `unreachable` | amber chip | Bridge / llama-server down → demo mode |
| `demo` | badge in topbar | No backend; canned replies, no numbers |

Demo and live share one UI. Demo marks itself everywhere it would
otherwise invent data: canned replies say "demo reply · no server",
benchmarks say they need the live bridge, fleet cards fall back to
tier estimates labelled as such.

## 7. Motion

- Typing dots: 1s pulse, staggered.
- Windows/modals: fade + scale from 0.97.
- Micro-interactions: 150–300ms, `prefers-reduced-motion` disables.
- Progress bars: 0.3s width transition.
- No parallax, no ambient animation, no blur.

## 8. Responsive

- ≤900px: console sidebar off-canvas (hamburger + scrim); main window
  nav collapses to drawer.
- ≤760px: bottom nav replaces the sidebar; flyout becomes a bottom
  sheet; composer and touch targets ≥44px.
- Content never exceeds 1100px; large displays keep the same measure.

## 9. Surfaces map

| Surface | Shape | Entry |
|---|---|---|
| Main window | Resizable, 1180×720 max, nav + view | Taskbar AETHERIN / tray Open |
| Tray flyout | 420px, anchored bottom-right | Tray icon |
| Quick chat overlay | `min(720px, 92vw)` centered | Quick chat button |
| Console | Full-screen, taskbar visible, 1024px content | Console button |
| Settings | Dialog, 960×560, nav pages | Flyout gear / tray |

## 10. What the design refuses

- Website-hosted management. The console is a local view.
- A second store. Console and main window share one state object.
- Marketing numbers. Speeds, fit verdicts, and watts are measured or
  labelled as estimates.
- Native mobile apps. The web shell is the mobile surface.
