# Design system

Sourced from `aetherin-hq/design` (canonical). This document is the digest used
by the docs site; the full sources live in `D:\llama\aetherin-design` and the
design repo is the source of truth.

## Tokens

| Token | Value | Use |
| --- | --- | --- |
| `--ax-accent` | `#FF6901` | CTAs, links, focus rings, active states |
| `--ax-accent-hover` | `#E05A00` | Hover |
| `--ax-accent-subtle` | `rgba(255,105,1,.1)` | Active nav, selected rows |
| `--ax-bg` | `#0B0D0E` | Page background |
| `--ax-bg-subtle` | `#0F1214` | Sidebar |
| `--ax-surface-1` | `#14171A` | Cards, code blocks |
| `--ax-surface-2` | `#1B2024` | Inputs, inline code |
| `--ax-surface-3` | `#242B30` | Raised elements |
| `--ax-border-subdued` | `#1E2429` | Dividers |
| `--ax-border` | `#2A333C` | Inputs, outlines |
| `--ax-text-1` | `#F4F5F6` | Primary text |
| `--ax-text-2` | `#8E98A3` | Secondary |
| `--ax-text-3` | `#58636E` | Muted |
| `--ax-success` | `#10B981` | Success |
| `--ax-warning` | `#F59E0B` | Warning |
| `--ax-danger` | `#EF4444` | Errors, destructive |
| `--ax-info` | `#0EA5E9` | Info |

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
- Use `#FF6901` for interactive elements.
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

- `D:\llama\aetherin-design\DESIGNs\static\system.css` - full token set and
  components.
- `D:\llama\aetherin-design\DESIGNs\static\fonts\` - the woff2 fonts copied
  into `assets/fonts/`.
- `D:\llama\aetherin-design\DESIGNs\projects\aetheris\docs\references\` -
  DESIGN.md, COMPONENTS.md, INTERACTIONS.md, LAYOUT.md, VISUAL_GUIDE.md.
- `D:\llama\aetherin-design\DESIGN-Collection\02-Merlin-Tribukait\06_design_tokens\` -
  brand tokens (CSS, JSON, Tailwind preset).
