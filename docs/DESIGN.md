# Design system

Sourced from `aetherin-hq/design` (canonical). This document is the digest used
by the docs site; the design repository is the source of truth.

## Tokens

| Token | Value | Use |
| --- | --- | --- |
| `--ax-accent` | `#38E8FF` | CTAs, links, focus rings, active states |
| `--ax-accent-hover` | `#73C8FF` | Hover |
| `--ax-accent-subtle` | `rgba(255,105,1,.1)` | Active nav, selected rows |
| `--ax-bg` | `#04060C` | Page background |
| `--ax-bg-subtle` | `#0A101D` | Sidebar |
| `--ax-surface-1` | `#0F1829` | Cards, code blocks |
| `--ax-surface-2` | `#0F1829` | Inputs, inline code |
| `--ax-surface-3` | `#1C2A44` | Raised elements |
| `--ax-border-subdued` | `#1C2A44` | Dividers |
| `--ax-border` | `#1C2A44` | Inputs, outlines |
| `--ax-text-1` | `#E8EEFA` | Primary text |
| `--ax-text-2` | `#8A97B3` | Secondary |
| `--ax-text-3` | `#52617A` | Muted |
| `--ax-success` | `#10B981` | Success |
| `--ax-warning` | `#F59E0B` | Warning |
| `--ax-danger` | `#EF4444` | Errors, destructive |
| `--ax-info` | `#38E8FF` | Info |

Spacing is a 4px grid (`--space-1` = 4px ... `--space-16` = 64px). Radii:
4 / 6 / 8 / 12 / 16 / full. Shadows: sm/md/lg.

## Typography

| Role | Font | Notes |
| --- | --- | --- |
| Headings | `darkerGrotesque` | Display, tight line height |
| Body / UI | `archivo` | 15px base, 1.6 line height |
| Code / labels | `berkeleyMono` | Small caps labels, code |
| Max families | 3 | Never introduce another font |

## Rules

Do:
- Use `#38E8FF` for interactive elements.
- Use the 4px grid for every margin, padding and gap.
- Use the radius and shadow scales, never arbitrary values.
- Respect `prefers-reduced-motion`; motion is 150-300ms for micro-interactions.
- Keep one accent; hierarchy comes from size, weight and color opacity.

Don't:
- Don't add colors outside the palette; extend the tokens first.
- Don't add font families.
- Don't use blur or backdrop-blur effects.
- Don't zebra-stripe tables or lists.
- Don't duplicate component patterns.

## Docs site mapping

`assets/css/aetherin.css` implements this digest for the generated docs site:
fixed sidebar with brand mark and grouped nav, sticky top bar with breadcrumbs
and badges, 1024px content column, styled tables/code/blockquotes, Mermaid
diagrams on surface cards, and a responsive fallback below 900px.

## Brand and logo

Canonical palette: `brand_tokens.css` / `brand_tokens.json` in `aetherin-hq/design/DESIGN-Collection/04-Aetherin/06_design_tokens/` (void `#04060C`, panel `#0A101D`, raised `#0F1829`, edge `#1C2A44`, ice `#E8EEFA`, muted `#8A97B3`, signal cyan `#38E8FF`, relay violet `#8B6BFF`). Status: success `#10B981`, warning `#F59E0B`, danger `#EF4444`. `assets/css/aetherin.css` and `prototype/index.html` map these onto the `--ax-*` tokens; the native app uses the same hexes in `App.xaml` / `ServerStatusPresentation.cs`.

The canonical Aetherin logo is the **dimensional crest** (`assets/brand/`):

| Asset | Source | Use |
| --- | --- | --- |
| `aetherin-crest.svg` | `/var/www/coming-soon/aetherin/logo.svg` on the Aetherin VPS (aetherin.org) | Primary logo, docs sidebar brand mark |
| `favicon.svg` | `/var/www/coming-soon/aetherin/favicon.svg` | Site favicon |
| `aetherin-full.png` | `aetherin.org/assets/aetherin-full.png` | Crest with wordmark, portal/social |

Crest palette (the Aetherin project identity used by the docs site):

| Token | Value |
| --- | --- |
| `--ax-accent` | `#38E8FF` (cyan signal channel) |
| `--ax-accent-hover` | `#73C8FF` |
| `--ax-accent-2` | `#8B6BFF` (violet signal channel) |
| `--ax-brand-alloy` | `#A8B4CB` (alloy shell) |

Note: `DESIGNs/projects/aetheris/tokens/tokens.json` declares `#FF6901` as the
Aetheris accent (shared with the Merlin brand), and Games Reborn is ruby red
(`#b81414` / `#ff263b`). The Aetherin identity used here is the crest's
cyan/violet, not either of those.

## Where the design sources live

In the `aetherin-hq/design` checkout:

- `DESIGNs/static/system.css` - full token set and components.
- `DESIGNs/static/fonts/` - the woff2 fonts copied into `assets/fonts/`.
- `DESIGNs/projects/aetheris/docs/references/` - DESIGN.md, COMPONENTS.md,
  INTERACTIONS.md, LAYOUT.md, VISUAL_GUIDE.md.
- `DESIGN-Collection/02-Merlin-Tribukait/06_design_tokens/` - brand tokens
  (CSS, JSON, Tailwind preset).
