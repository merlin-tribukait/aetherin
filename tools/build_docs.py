#!/usr/bin/env python3
"""Build the Aetherin documentation site.

- Generates a landing page (hero, what is being built, docs grid).
- Converts every Markdown file under docs/ into HTML with the Aetherin design
  system (tokens/fonts from aetherin-hq/design).
- Renders ```mermaid fences with the locally vendored mermaid.min.js (offline).
- Generates a grouped sidebar, breadcrumbs, per-page table of contents and a
  client-side nav filter.

Usage:  python tools/build_docs.py
Output: ./site/  (open ./site/index.html)
"""

import html
import os
import re
import shutil
from datetime import datetime

import markdown

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DOCS = os.path.join(ROOT, "docs")
OUT = os.path.join(ROOT, "site")
ASSETS = os.path.join(ROOT, "assets")

GROUP_ORDER = ["Project", "Design", "Engineering", "Reference"]

TEMPLATE = """<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{title} · Aetherin</title>
<meta name="description" content="Aetherin documentation">
<link rel="icon" type="image/svg+xml" href="{root}assets/brand/favicon.svg">
<link rel="stylesheet" href="{root}assets/css/aetherin.css">
</head>
<body>
<aside class="sidebar">
  <a class="brand" href="{root}index.html" style="text-decoration:none">
    <img class="brand-mark" src="{root}assets/brand/aetherin-crest.svg" alt="Aetherin crest">
    <div>
      <div class="brand-name">Aetherin</div>
      <div class="brand-sub">docs · {date}</div>
    </div>
  </a>
  <input id="navfilter" class="search" type="search" placeholder="Filter docs…" autocomplete="off">
  <nav id="nav">
  {nav}
  </nav>
</aside>
<div class="scrim" id="scrim"></div>
<div class="main">
  <div class="topbar">
    <button class="menu-btn" id="menubtn" type="button" aria-label="Open navigation" aria-expanded="false">☰</button>
    <div class="breadcrumbs">{breadcrumbs}</div>
    <div class="topbar-meta">
      <span class="badge dot">stable docs</span>
      <span class="badge">{title}</span>
    </div>
  </div>
  <main class="content">
{back}
{toc}
{body}
  </main>
  <footer class="footer">
    <span>Aetherin · docs generated {date}</span>
    <span>design: aetherin-hq/design · build: tools/build_docs.py</span>
  </footer>
</div>
<script>
  const filter = document.getElementById('navfilter');
  filter.addEventListener('input', () => {{
    const q = filter.value.trim().toLowerCase();
    document.querySelectorAll('#nav .nav-link').forEach(a => {{
      a.style.display = !q || a.textContent.toLowerCase().includes(q) ? '' : 'none';
    }});
    document.querySelectorAll('#nav .nav-group').forEach(g => {{
      const any = [...g.querySelectorAll('.nav-link')].some(a => a.style.display !== 'none');
      g.style.display = any ? '' : 'none';
    }});
  }});

  // mobile off-canvas navigation
  const menuBtn = document.getElementById('menubtn');
  const scrim = document.getElementById('scrim');
  function setNav(open) {{
    document.body.classList.toggle('nav-open', open);
    menuBtn.setAttribute('aria-expanded', String(open));
  }}
  menuBtn.addEventListener('click', () => setNav(!document.body.classList.contains('nav-open')));
  scrim.addEventListener('click', () => setNav(false));
  document.querySelectorAll('#nav a').forEach(a => a.addEventListener('click', () => setNav(false)));
  window.addEventListener('resize', () => {{ if (window.innerWidth > 900) setNav(false); }});
</script>
<script src="{root}assets/js/mermaid.min.js"></script>
<script>
  if (window.mermaid) {{
    mermaid.initialize({{ startOnLoad: true, theme: "dark",
      themeVariables: {{ fontFamily: "archivo, sans-serif", primaryColor: "#1B2024",
        primaryBorderColor: "#38E8FF", lineColor: "#8E98A3", textColor: "#F4F5F6" }} }});
  }}
</script>
</body>
</html>
"""

LANDING_BODY = """
<section class="hero">
  <img class="hero-logo" src="{root}assets/brand/aetherin-crest.svg" alt="Aetherin crest">
  <div class="hero-eyebrow">Aetherin · local AI stack</div>
  <h1 class="hero-title">Local AI, made usable.</h1>
  <p class="hero-tagline">One app. One API. Every tier of compute you own.</p>
  <p class="hero-desc">
    Aetherin is being built as a Windows tray app and chat workspace in front of
    llama.cpp: a fleet scheduler across GPU, iGPU, NPU, CPU, LAN machines, phones
    and cloud, smart routing between a small fast model and a big instruction
    model, and a planner that runs models bigger than your VRAM - with a UI that
    stays out of the way.
  </p>
  <div class="cta-row">
    <a class="btn btn-primary" href="PLAN.html">Read the plan →</a>
    <a class="btn" href="STATE.html">Current state</a>
    <a class="btn" href="ARCHITECTURE.html">Architecture</a>
    <a class="btn" href="#docs">Browse docs</a>
  </div>
</section>

<div class="section-title">What is being built</div>
<div class="card-grid">
  <div class="feature-card">
    <div class="feature-icon">01</div>
    <h3>App shell</h3>
    <p>The Llama-app experience: tray flyout, Alt+Space overlay, model catalog,
       one-click Hugging Face downloads, automatic detection of the best
       llama.cpp build (CUDA, Vulkan, SYCL, CPU).</p>
    <div class="meta">2-3 weeks · v0.1</div>
  </div>
  <div class="feature-card">
    <div class="feature-icon">02</div>
    <h3>Fleet + mobile</h3>
    <p>One OpenAI-compatible endpoint over GPU, iGPU, NPU, CPU, LAN peers,
       phones and cloud. Policy routing, privacy classes, provenance and an
       audit trail; phones join as task workers.</p>
    <div class="meta">3-4 weeks MVP · v0.2-v0.4</div>
  </div>
  <div class="feature-card">
    <div class="feature-icon">03</div>
    <h3>Bigger models</h3>
    <p>A planner that picks context, KV cache and overflow strategy so 9B+
       models fit on 12 GB, with an honest fit verdict before anything loads.</p>
    <div class="meta">1-2 weeks · v0.2-v0.5</div>
  </div>
</div>

<div class="section-title" id="docs">Documentation</div>
<div class="doc-grid">
{doc_cards}
</div>
"""


def md_to_html(text):
    md = markdown.Markdown(
        extensions=["tables", "fenced_code", "toc", "sane_lists", "attr_list"]
    )
    body = md.convert(text)
    body = re.sub(
        r'<pre><code class="language-mermaid">(.*?)</code></pre>',
        lambda m: '<div class="mermaid">' + html.unescape(m.group(1)) + "</div>",
        body,
        flags=re.S,
    )
    return body, getattr(md, "toc", "")


def page_title(text, fallback):
    m = re.search(r"^#\s+(.+)$", text, re.M)
    if not m:
        return fallback.replace("-", " ").replace("_", " ")
    return re.sub(r"[`*_]", "", m.group(1)).strip()


def first_paragraph(text):
    for line in text.splitlines():
        t = line.strip()
        if not t or t[0] in "#>-|!`" or t.startswith("["):
            continue
        return re.sub(r"[`*_\[\]]", "", t)[:180]
    return "Documentation source."


def discover():
    pages = []
    for dirpath, _dirs, files in os.walk(DOCS):
        for f in sorted(files):
            if f.endswith(".md"):
                rel = os.path.relpath(os.path.join(dirpath, f), DOCS).replace("\\", "/")
                pages.append(rel)
    pages.sort(key=lambda p: (p.count("/"), p.lower()))
    return pages


def slug(rel):
    return rel[:-3].replace("/", "-")


def group_of(rel):
    parts = rel.split("/")
    if len(parts) == 1:
        return "Project"
    return parts[0].capitalize()


def render_page(rel, text, all_pages, titles, summaries, date):
    body, toc = md_to_html(text)
    title = titles[rel]
    root = ""
    nav_groups = {"Overview": [None]}
    for p in all_pages:
        nav_groups.setdefault(group_of(p), []).append(p)
    nav_parts = []
    for g, plist in nav_groups.items():
        links = []
        for p in plist:
            if p is None:
                links.append(
                    f'<a class="nav-link{" active" if rel is None else ""}" '
                    'href="index.html">Overview</a>'
                )
            else:
                active = " active" if p == rel else ""
                links.append(
                    f'<a class="nav-link{active}" href="{slug(p)}.html">'
                    f"{html.escape(titles.get(p, p))}</a>"
                )
        nav_parts.append(
            f'<div class="nav-group"><div class="nav-group-title">{g}</div>'
            + "".join(links)
            + "</div>"
        )
    crumbs = '<a href="index.html">Aetherin</a> / ' + (
        f"<b>{group_of(rel)}</b> / {html.escape(title)}" if rel else "<b>Overview</b>"
    )
    toc_block = ""
    if toc and "<li>" in toc:
        toc_block = (
            '<div class="toc"><div class="toc-title">On this page</div>'
            + toc
            + "</div>"
        )
    back = '<a class="back-home" href="index.html">← Overview</a>' if rel else ""
    return TEMPLATE.format(
        title=html.escape(title),
        date=date,
        root=root,
        nav="\n".join(nav_parts),
        breadcrumbs=crumbs,
        toc=toc_block,
        back=back,
        body=body,
    )


def build():
    if os.path.isdir(OUT):
        shutil.rmtree(OUT)
    os.makedirs(OUT)
    if os.path.isdir(ASSETS):
        shutil.copytree(ASSETS, os.path.join(OUT, "assets"))

    date = datetime.now().strftime("%Y-%m-%d")
    pages = discover()
    texts, titles, summaries = {}, {}, {}
    for rel in pages:
        with open(
            os.path.join(DOCS, rel), "r", encoding="utf-8", errors="replace"
        ) as f:
            texts[rel] = f.read()
        titles[rel] = page_title(texts[rel], os.path.basename(rel)[:-3])
        summaries[rel] = first_paragraph(texts[rel])

    made = []
    for rel in pages:
        page = render_page(rel, texts[rel], pages, titles, summaries, date)
        with open(os.path.join(OUT, slug(rel) + ".html"), "w", encoding="utf-8") as f:
            f.write(page)
        made.append(slug(rel) + ".html")

    cards = []
    for rel in pages:
        cards.append(
            f'<a class="doc-card" href="{slug(rel)}.html">'
            f'<div class="doc-kicker">{group_of(rel)}</div>'
            f"<h3>{html.escape(titles[rel])}</h3>"
            f"<p>{html.escape(summaries[rel])}</p></a>"
        )
    landing_body = LANDING_BODY.format(root="", doc_cards="\n".join(cards))
    landing = TEMPLATE.format(
        title="Overview",
        date=date,
        root="",
        nav=(
            '<div class="nav-group"><div class="nav-group-title">Overview</div>'
            '<a class="nav-link active" href="index.html">Overview</a></div>'
            + "\n".join(
                f'<div class="nav-group"><div class="nav-group-title">{g}</div>'
                + "".join(
                    f'<a class="nav-link" href="{slug(p)}.html">{html.escape(titles[p])}</a>'
                    for p in pages
                    if group_of(p) == g
                )
                + "</div>"
                for g in sorted({group_of(p) for p in pages})
            )
        ),
        breadcrumbs='<a href="index.html">Aetherin</a> / <b>Overview</b>',
        toc="",
        back="",
        body=landing_body,
    )
    with open(os.path.join(OUT, "index.html"), "w", encoding="utf-8") as f:
        f.write(landing)

    print(f"Built {len(made) + 1} pages into {OUT}: index.html, {', '.join(made)}")


if __name__ == "__main__":
    build()
