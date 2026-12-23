#!/usr/bin/env python3
"""Build the Aetherin documentation site.

- Converts README.md and every Markdown file under docs/ into HTML with the
  Aetherin design system (tokens/fonts from aetherin-hq/design).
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
<div class="main">
  <div class="topbar">
    <div class="breadcrumbs">{breadcrumbs}</div>
    <div class="topbar-meta">
      <span class="badge dot">stable docs</span>
      <span class="badge">{title}</span>
    </div>
  </div>
  <main class="content">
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
</script>
<script src="{root}assets/js/mermaid.min.js"></script>
<script>
  if (window.mermaid) {{
    mermaid.initialize({{ startOnLoad: true, theme: "dark",
      themeVariables: {{ fontFamily: "archivo, sans-serif", primaryColor: "#1B2024",
        primaryBorderColor: "#FF6901", lineColor: "#8E98A3", textColor: "#F4F5F6" }} }});
  }}
</script>
</body>
</html>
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


def discover():
    pages = []
    for dirpath, _dirs, files in os.walk(DOCS):
        for f in sorted(files):
            if not f.endswith(".md"):
                continue
            rel = os.path.relpath(os.path.join(dirpath, f), DOCS).replace("\\", "/")
            pages.append(rel)
    pages.sort(key=lambda p: (p.count("/"), p.lower()))
    return pages


def slug(rel):
    if rel == "README.md":
        return "index"
    return rel[:-3].replace("/", "-")


def group_of(rel):
    if rel == "README.md":
        return "Overview"
    parts = rel.split("/")
    if len(parts) == 1:
        return "Project"
    return parts[0].capitalize()


def build():
    if os.path.isdir(OUT):
        shutil.rmtree(OUT)
    os.makedirs(OUT)
    if os.path.isdir(ASSETS):
        shutil.copytree(ASSETS, os.path.join(OUT, "assets"))

    date = datetime.now().strftime("%Y-%m-%d")

    # (nav rel, source path, output file, depth)
    items = []
    readme = os.path.join(ROOT, "README.md")
    if os.path.exists(readme):
        items.append(("README.md", readme, "index.html", 0))
    for rel in discover():
        items.append(
            (rel, os.path.join(DOCS, rel), slug(rel) + ".html", rel.count("/"))
        )

    texts, titles = {}, {}
    for rel, full, _out, _depth in items:
        try:
            with open(full, "r", encoding="utf-8", errors="replace") as f:
                texts[rel] = f.read()
        except OSError:
            texts[rel] = ""
        titles[rel] = page_title(texts[rel], os.path.basename(rel)[:-3])

    groups = {}
    for rel, _full, _out, _depth in items:
        groups.setdefault(group_of(rel), []).append(rel)
    order = ["Overview", "Project"] + [
        g for g in GROUP_ORDER + sorted(groups) if g not in ("Overview", "Project")
    ]

    made = []
    for rel, _full, out_rel, depth in items:
        body, toc = md_to_html(texts[rel])
        title = titles[rel]
        root = "../" * depth

        nav_parts = []
        for g in order:
            glist = groups.get(g) or []
            if not glist:
                continue
            links = []
            for p in glist:
                active = " active" if p == rel else ""
                links.append(
                    f'<a class="nav-link{active}" href="{root}{slug(p)}.html">'
                    f"{html.escape(titles.get(p, p))}</a>"
                )
            nav_parts.append(
                f'<div class="nav-group"><div class="nav-group-title">{g}</div>'
                + "".join(links)
                + "</div>"
            )

        crumbs = (
            f'<a href="{root}index.html">Aetherin</a> / '
            f"<b>{group_of(rel)}</b> / {html.escape(title)}"
        )
        toc_block = ""
        if toc and "<li>" in toc:
            toc_block = (
                '<div class="toc"><div class="toc-title">On this page</div>'
                + toc
                + "</div>"
            )

        page = TEMPLATE.format(
            title=html.escape(title),
            date=date,
            root=root,
            nav="\n".join(nav_parts),
            breadcrumbs=crumbs,
            toc=toc_block,
            body=body,
        )
        with open(os.path.join(OUT, out_rel), "w", encoding="utf-8") as f:
            f.write(page)
        made.append(out_rel)

    print(f"Built {len(made)} pages into {OUT}: {', '.join(made)}")


if __name__ == "__main__":
    build()
