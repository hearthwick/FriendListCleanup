"""
Draws the README pictures: images/banner.svg and images/example.svg.
Made with code, not generative AI. Every name in them is made up.

Needs nothing but Python. Run from anywhere: python3 images/make_readme_art.py
"""
import os
from html import escape

HERE = os.path.dirname(os.path.abspath(__file__))
FONT = "font-family=\"'Segoe UI', 'Helvetica Neue', Arial, sans-serif\""
RED, ORANGE, GREEN, BLUE, GREY, WHITE = "#ef6a62", "#f0a04b", "#5fc98a", "#6fa8f5", "#8f98ab", "#eef1f7"


def text(x, y, s, size=15, fill=WHITE, weight=400):
    return f'<text x="{x}" y="{y}" font-size="{size}" fill="{fill}" font-weight="{weight}" {FONT}>{escape(s)}</text>'


def save(name, width, height, title, parts):
    svg = (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {height}" width="{width}" height="{height}" '
           f'role="img"><title>{escape(title)}</title>\n' + "\n".join(parts) + "\n</svg>\n")
    with open(os.path.join(HERE, name), "w", encoding="utf-8") as f:
        f.write(svg)


# --- Banner: the title beside a small version of the icon's list ---
people = [("Aria Valen", GREEN), ("Corin Ashe", BLUE), ("Mira Thorne", None), ("Joss Wren", ORANGE)]
banner = [
    '<defs><linearGradient id="bg" x1="0" y1="0" x2="0" y2="1">'
    '<stop offset="0" stop-color="#33456b"/><stop offset="1" stop-color="#1c2640"/></linearGradient></defs>',
    '<rect width="960" height="260" rx="24" fill="url(#bg)"/>',
    text(56, 122, "Friend List Cleanup", 50, WHITE, 700),
    text(58, 164, "Find friends who have stopped playing,", 21, "#c3cce0"),
    text(58, 194, "and make room on a full friend list.", 21, "#c3cce0"),
    '<rect x="650" y="34" width="254" height="192" rx="18" fill="#f5f2e8"/>',
]
for i, (name, colour) in enumerate(people):
    y = 66 + i * 43
    banner.append(f'<circle cx="680" cy="{y}" r="10" fill="{colour or "#bfbdb5"}"/>')
    banner.append(text(702, y + 7, name, 20, "#262b3b" if colour else "#a8a69e", 600))
    if colour is None:
        banner.append(f'<path d="M698 {y}h118" stroke="#d14540" stroke-width="3" stroke-linecap="round"/>')
banner += [
    '<circle cx="896" cy="214" r="34" fill="#1c2640"/><circle cx="896" cy="214" r="28" fill="#d94d45"/>',
    '<rect x="881" y="210" width="30" height="8" rx="4" fill="#fff"/>',
]
save("banner.svg", 960, 260, "Friend List Cleanup: find friends who have stopped playing", banner)

# --- Example of the results table (a drawing, not a screenshot) ---
columns = [("Friend", 50), ("Top job", 226), ("Newest achievement", 310), ("Seen online", 482), ("Profile change", 606), ("Verdict", 760)]
rows = [
    ["(Unable to Retrieve)", "–", "–", "–", "–", ("Character likely deleted", RED)],
    ["Mira Thorne", "90", "Mar 4, 2025", "–", "none since Nov 3", ("Likely inactive", RED)],
    ["Joss Wren", "72", "Hidden", "–", "none since Dec 8", ("Possibly inactive", ORANGE)],
    ["Elan Hart", "100", "Hidden", "–", "none since Dec 8", ("Can't tell", GREY)],
    ["Corin Ashe", "54", "Dec 2, 2026", "–", "none since Dec 8", ("New friend", BLUE)],
    ["Aria Valen", "100", "Dec 19, 2026", ("Dec 20, 2026", GREEN), ("Dec 15, 2026", GREEN), ("Active", GREEN)],
]
example = [
    '<rect width="960" height="306" rx="12" fill="#1b2030"/>',
    '<path d="M0 12a12 12 0 0 1 12-12h936a12 12 0 0 1 12 12v32H0z" fill="#2c3856"/>',
    text(20, 28, "Friend List Cleanup", 15, WHITE, 600),
]
for title, x in columns:
    example.append(text(x, 74, title, 14, "#b6c0d6", 600))
for i, row in enumerate(rows):
    y = 86 + i * 35
    if i % 2 == 0:
        example.append(f'<rect x="12" y="{y}" width="936" height="35" fill="#232a3d"/>')
    star = "#f2c94c" if row[0] == "Aria Valen" else "#454d63"
    example.append(f'<path transform="translate(31 {y + 17})" fill="{star}" d="M0-7 2-2.2 7-2.2 3.2 1 4.6 6 0 3-4.6 6-3.2 1-7-2.2-2-2.2z"/>')
    for (title, x), cell in zip(columns, row):
        value, colour = cell if isinstance(cell, tuple) else (cell, GREY if cell in ("–", "Hidden") or cell.startswith("none") else WHITE)
        example.append(text(x, y + 23, value, 15, colour))
save("example.svg", 960, 306, "Example results with made-up names", example)
