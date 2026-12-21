"""
Draws images/icon.png (512x512) for Friend List Cleanup.
Made with code, not generative AI.

Needs: pip install cairocffi   (macOS also: brew install cairo)
Run from anywhere: python3 images/make_icon.py
"""
import math, os
import cairocffi as cairo

S = 512
surf = cairo.ImageSurface(cairo.FORMAT_ARGB32, S, S)
c = cairo.Context(surf)

def rrect(x, y, w, h, r):
    c.new_sub_path()
    c.arc(x + w - r, y + r, r, -math.pi / 2, 0)
    c.arc(x + w - r, y + h - r, r, 0, math.pi / 2)
    c.arc(x + r, y + h - r, r, math.pi / 2, math.pi)
    c.arc(x + r, y + r, r, math.pi, 3 * math.pi / 2)
    c.close_path()

# Background tile
rrect(0, 0, S, S, 96)
g = cairo.LinearGradient(0, 0, 0, S)
g.add_color_stop_rgb(0, 0.20, 0.27, 0.42)
g.add_color_stop_rgb(1, 0.11, 0.15, 0.25)
c.set_source(g)
c.fill()

# List card
cx, cy, cw, ch = 56, 64, 400, 384
rrect(cx, cy, cw, ch, 36)
c.set_source_rgb(0.96, 0.95, 0.91)
c.fill()

names = ["Aria Valen", "Corin Ashe", "Mira Thorne", "Joss Wren", "Elan Hart"]
removed = 2  # the faded, struck-out one
row_h = 68
top = cy + 32
c.select_font_face("DejaVu Sans", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD)
c.set_font_size(34)
for i, n in enumerate(names):
    y = top + i * row_h
    mid = y + row_h / 2
    faded = i == removed
    # avatar dot
    c.arc(cx + 50, mid, 18, 0, 2 * math.pi)
    if faded:
        c.set_source_rgb(0.75, 0.74, 0.71)
    else:
        c.set_source_rgb(*[(0.36, 0.62, 0.45), (0.37, 0.52, 0.78), None, (0.80, 0.55, 0.30), (0.62, 0.45, 0.75)][i])
    c.fill()
    # name
    c.set_source_rgb(*((0.66, 0.65, 0.62) if faded else (0.15, 0.17, 0.23)))
    c.move_to(cx + 86, mid + 12)
    c.show_text(n)
    if faded:
        ext = c.text_extents(n)
        c.set_line_width(5)
        c.set_line_cap(cairo.LINE_CAP_ROUND)
        c.set_source_rgb(0.82, 0.27, 0.25)
        c.move_to(cx + 80, mid)
        c.line_to(cx + 92 + ext[4], mid)
        c.stroke()
    # divider
    if i < len(names) - 1:
        c.set_source_rgba(0.15, 0.17, 0.23, 0.10)
        c.rectangle(cx + 28, y + row_h - 1, cw - 56, 2)
        c.fill()

# Remove badge
bx, by, br = 404, 404, 64
c.arc(bx, by, br + 10, 0, 2 * math.pi)
c.set_source_rgb(0.11, 0.15, 0.25)
c.fill()
c.arc(bx, by, br, 0, 2 * math.pi)
c.set_source_rgb(0.85, 0.30, 0.27)
c.fill()
c.set_source_rgb(1, 1, 1)
rrect(bx - 34, by - 8, 68, 16, 8)
c.fill()

surf.write_to_png(os.path.join(os.path.dirname(os.path.abspath(__file__)), "icon.png"))
