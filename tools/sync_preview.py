#!/usr/bin/env python3
"""Copies the shared glass shader core into preview/index.html.

Run this after editing src/GlassDock/Shaders/GlassCore.hlsli, so the browser
preview shows exactly what the app draws.
"""
from pathlib import Path

root = Path(__file__).resolve().parent.parent
core = (root / "src/GlassDock/Shaders/GlassCore.hlsli").read_text(encoding="utf-8")
html_path = root / "preview/index.html"
html = html_path.read_text(encoding="utf-8")

begin, end = "// CORE BEGIN\n", "// CORE END\n"
if begin in html:
    a = html.index(begin) + len(begin)
    b = html.index(end)
    html = html[:a] + core.replace("`", "'") + html[b:]
else:
    html = html.replace("//__CORE__\n", begin + core.replace("`", "'") + end)

html_path.write_text(html, encoding="utf-8")
print("preview/index.html updated")
