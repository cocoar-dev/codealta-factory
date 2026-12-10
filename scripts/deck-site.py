#!/usr/bin/env python3
"""Makes the web page of the slide deck, for GitHub Pages, from its HTML export.

The deck is the artifact `artifacts/factory-deck`. Its page is the branch `gh-pages`,
served at https://cocoar-dev.github.io/codealta-factory/.

To publish the deck again after a change:

1. In a CodeAlta session of this repository, export it (any folder git ignores, or outside the repository):
       alta artifact export factory-deck --format html --out <export.html>
   and take a picture of its first slide for the card of a link, 1920x1080:
       alta artifact op factory-deck render-previews   with {"slides": ["intro"], "scale": 1.0, "contactSheet": false}
2. Make the page in a worktree of the branch, and push it:
       git worktree add <folder> gh-pages
       ./scripts/deck-site.py <export.html> <folder> --image <intro.png>
       git -C <folder> add -A && git -C <folder> commit -m "Publish the deck" && git -C <folder> push
       git worktree remove <folder>

The page is the export with two additions:

- the tags that X, LinkedIn and chat programs read for the card of a link (Open Graph), and
- navigation by tap, click, swipe and buttons, with the slide in the address (`#5`).
  The export of CodeAlta moves between slides with the keyboard only, which a phone does not have:
  remove NAVIGATION here once the export brings its own.
"""

import argparse
import html
import re
import shutil
import sys
from pathlib import Path

MARKER = "<!-- deck-site -->"

DESCRIPTION = (
    "Workflows of agents, checks and decisions in CodeAlta, from an issue to a merged pull request: "
    "agents think, the workflow checks, people decide."
)

# The three colours of the deck: agent, workflow, person.
ICON = (
    "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 32 32'%3E"
    "%3Crect width='32' height='32' rx='7' fill='%230b0d12'/%3E"
    "%3Crect x='5' y='12' width='6' height='8' rx='2' fill='%23ff6aa9'/%3E"
    "%3Crect x='13' y='12' width='6' height='8' rx='2' fill='%2335d9b8'/%3E"
    "%3Crect x='21' y='12' width='6' height='8' rx='2' fill='%23ffbf47'/%3E%3C/svg%3E"
)

HEAD = """{marker}
  <meta name="description" content="{description}">
  <link rel="canonical" href="{url}">
  <link rel="icon" href="{icon}">
  <meta property="og:type" content="website">
  <meta property="og:title" content="{title}">
  <meta property="og:description" content="{description}">
  <meta property="og:url" content="{url}">
  <meta property="og:image" content="{url}preview.png">
  <meta property="og:image:width" content="1920">
  <meta property="og:image:height" content="1080">
  <meta property="og:image:alt" content="{title}: the first slide of the deck">
  <meta name="twitter:card" content="summary_large_image">
  <meta name="twitter:title" content="{title}">
  <meta name="twitter:description" content="{description}">
  <meta name="twitter:image" content="{url}preview.png">
"""

NAVIGATION = """
<style>
  .deck-hud { display: none; }
  .site-nav { position: fixed; left: 50%; bottom: max(14px, env(safe-area-inset-bottom)); transform: translateX(-50%); z-index: 200;
    display: flex; align-items: center; gap: 4px; padding: 4px; border-radius: 999px; background: rgba(15, 23, 42, 0.8); color: #f8fafc;
    font: 600 14px/1 system-ui, sans-serif; font-variant-numeric: tabular-nums; transition: opacity 240ms ease; user-select: none; -webkit-user-select: none; }
  .site-nav button { width: 44px; height: 44px; padding: 0 0 4px; border: 0; border-radius: 50%; background: transparent; color: inherit; font: 400 28px/1 system-ui, sans-serif; cursor: pointer; }
  .site-nav button:hover:not(:disabled) { background: rgba(255, 255, 255, 0.14); }
  .site-nav button:disabled { opacity: 0.3; cursor: default; }
  .site-nav span { min-width: 62px; text-align: center; }
  .site-hint { position: fixed; left: 0; right: 0; bottom: 84px; z-index: 199; display: none; padding: 0 24px; color: #a9b2c3; font: 14px/1.4 system-ui, sans-serif; text-align: center; }
  @media (hover: hover) { html[data-pointer-idle="true"] .site-nav { opacity: 0.3; } }
  @media (orientation: portrait) and (max-width: 700px) { .site-hint { display: block; } }
  /* A phone held sideways: the slide fills the screen, so the bar is small, in the corner over the slide's own number. */
  @media (max-height: 500px) {
    .site-nav { left: auto; right: max(8px, env(safe-area-inset-right)); bottom: 6px; transform: none; gap: 0; padding: 2px; font-size: 12px; }
    .site-nav button { width: 34px; height: 34px; font-size: 22px; }
    .site-nav span { min-width: 46px; }
    html[data-pointer-idle="true"] .site-nav { opacity: 0.3; }
  }
</style>
<script>
(() => {
  const command = window.__codealtaPresentCommand, state = window.__codealtaPresentState;
  if (!command || !state || window.parent !== window) return;

  const bar = document.createElement('nav');
  bar.className = 'site-nav';
  bar.setAttribute('aria-label', 'Slides');
  bar.innerHTML = '<button type="button" data-go="prev" aria-label="Previous slide">&#8249;</button><span></span>'
    + '<button type="button" data-go="next" aria-label="Next slide">&#8250;</button>';
  const hint = document.createElement('p');
  hint.className = 'site-hint';
  hint.textContent = 'Turn your phone for larger slides. Tap or swipe for the next one.';
  document.body.append(hint, bar);
  const [prev, next] = bar.querySelectorAll('button');
  const label = bar.querySelector('span');

  const sync = () => {
    const s = state();
    label.textContent = (s.index + 1) + ' / ' + s.slideCount;
    prev.disabled = s.index === 0 && s.step === 0;
    next.disabled = s.index === s.slideCount - 1 && s.step === s.maxStep;
    if (location.hash !== '#' + (s.index + 1)) history.replaceState(null, '', '#' + (s.index + 1));
  };
  const go = (cmd) => { command({ cmd }); sync(); };

  bar.addEventListener('click', (e) => {
    e.stopPropagation();
    const button = e.target.closest('button');
    if (button && !button.disabled) go(button.dataset.go);
  });
  // A tap or a click on the slide: the left third goes back, the rest goes on.
  document.addEventListener('click', (e) => {
    if (e.target.closest('a, button, input') || String(window.getSelection())) return;
    go(e.clientX < window.innerWidth / 3 ? 'prev' : 'next');
  });
  let start = null;
  document.addEventListener('touchstart', (e) => {
    start = e.touches.length === 1 ? { x: e.touches[0].clientX, y: e.touches[0].clientY } : null;
  }, { passive: true });
  document.addEventListener('touchend', (e) => {
    if (!start || window.visualViewport && window.visualViewport.scale > 1.01) { start = null; return; }
    const dx = e.changedTouches[0].clientX - start.x, dy = e.changedTouches[0].clientY - start.y;
    start = null;
    if (Math.abs(dx) > 48 && Math.abs(dx) > Math.abs(dy) * 1.5) go(dx < 0 ? 'next' : 'prev');
  }, { passive: true });
  // The keys are the player's; the bar and the address follow them.
  window.addEventListener('keyup', sync);

  const fromAddress = () => {
    const n = Number.parseInt(location.hash.slice(1), 10);
    if (n >= 1 && n <= state().slideCount) command({ cmd: 'jump', index: n - 1 });
    sync();
  };
  window.addEventListener('hashchange', fromAddress);
  fromAddress();
})();
</script>
"""


def main() -> int:
    parser = argparse.ArgumentParser(description="Makes the web page of the slide deck from its HTML export.")
    parser.add_argument("export", type=Path, help="the HTML export of the deck (alta artifact export --format html)")
    parser.add_argument("folder", type=Path, help="the folder of the page, such as a worktree of gh-pages")
    parser.add_argument("--image", type=Path, required=True, help="a picture of the first slide, for the card of a link")
    parser.add_argument("--url", default="https://cocoar-dev.github.io/codealta-factory/", help="the address of the page")
    args = parser.parse_args()

    page = args.export.read_text(encoding="utf-8")
    if MARKER in page:
        print(f"{args.export} is a page this script made: give it the export of CodeAlta.", file=sys.stderr)
        return 1
    title = re.search(r"<title>(.*?)</title>", page, re.S)
    if not title or "</body>" not in page or "__codealtaPresentCommand" not in page:
        print(f"{args.export} is not an HTML export of a slide deck of CodeAlta.", file=sys.stderr)
        return 1

    url = args.url if args.url.endswith("/") else args.url + "/"
    head = HEAD.format(
        marker=MARKER,
        title=html.escape(html.unescape(title.group(1).strip()), quote=True),
        description=html.escape(DESCRIPTION, quote=True),
        url=html.escape(url, quote=True),
        icon=ICON,
    )
    page = page.replace("</title>", "</title>\n  " + head.strip(), 1)
    body_end = page.rindex("</body>")
    page = page[:body_end] + NAVIGATION + page[body_end:]

    args.folder.mkdir(parents=True, exist_ok=True)
    (args.folder / "index.html").write_text(page, encoding="utf-8")
    preview = args.folder / "preview.png"
    if args.image.resolve() != preview.resolve():
        shutil.copyfile(args.image, preview)
    # The page is plain files: GitHub Pages must not run Jekyll over it.
    (args.folder / ".nojekyll").write_text("", encoding="utf-8")
    print(f"{args.folder / 'index.html'}: {len(page) // 1024} KiB, for {url}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
