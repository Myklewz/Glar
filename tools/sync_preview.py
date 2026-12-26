#!/usr/bin/env python3
"""Copies the shared glass shader core into preview/index.html and docs/glass.js.

Run this after editing src/Glar/Shaders/GlassCore.hlsli, so the browser
preview and the website show exactly what the app draws.
"""
from pathlib import Path

root = Path(__file__).resolve().parent.parent
core = (root / "src/Glar/Shaders/GlassCore.hlsli").read_text(encoding="utf-8")
begin, end = "// CORE BEGIN\n", "// CORE END\n"
for name in ("preview/index.html", "docs/glass.js"):
    path = root / name
    text = path.read_text(encoding="utf-8")
    a, b = text.index(begin) + len(begin), text.index(end)
    path.write_text(text[:a] + core.replace("`", "'").rstrip("\n") + "\n" + text[b:], encoding="utf-8")
    print(name, "updated")
