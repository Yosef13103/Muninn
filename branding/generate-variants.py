from pathlib import Path
import json, re, sys, hashlib
from fontTools.ttLib import TTFont
from fontTools.varLib.instancer import instantiateVariableFont
from fontTools.pens.svgPathPen import SVGPathPen

root = Path(__file__).resolve().parent
svg = root / "svg"
base = (svg / "app.svg").read_text(encoding="utf-8")
states = {"off": None, "standby": "#FAC246", "game": "#EF4855", "desktop": "#43A9FF", "companion": "#8773FF"}
for name, color in states.items():
    # Static concept uses reserved upper-right badge space. The runtime overlay
    # remains independent so Windows and the existing tray layout can place it.
    dot = "" if color is None else f'<circle cx="84" cy="16" r="12" fill="#171420"/><circle cx="84" cy="16" r="8" fill="{color}"/>'
    (svg / f"state-{name}.svg").write_text(base.replace("</svg>", dot + "</svg>"), encoding="utf-8")
    overlay = "" if color is None else f'<circle cx="8" cy="8" r="6.5" fill="{color}" stroke="#1B2028" stroke-width="1.5"/>'
    (svg / f"overlay-{name}.svg").write_text(f'<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 16 16">{overlay}</svg>', encoding="utf-8")
font = TTFont(sys.argv[1])
def outline(text, weight, size, x, y, spacing, color):
    instance = instantiateVariableFont(font, {"wght": weight}, inplace=False)
    gs = instance.getGlyphSet()
    cmap = instance.getBestCmap()
    scale = size / instance["head"].unitsPerEm
    paths = []
    for ch in text:
        glyph = gs[cmap[ord(ch)]]
        pen = SVGPathPen(gs)
        glyph.draw(pen)
        if pen.getCommands():
            paths.append(f'<path d="{pen.getCommands()}" transform="translate({x:.3f} {y:.3f}) scale({scale:.8f} {-scale:.8f})"/>')
        x += glyph.width * scale + spacing
    return f'<g fill="{color}">{"".join(paths)}</g>'
inter = (svg / "wordmark-dark.svg").read_text(encoding="utf-8")
# Preserve the exact approved artwork, including its raven path.
mark = inter.split('<g fill="#F8F7FC">', 1)[0].split('viewBox="0 0 455 135">', 1)[1]
jakarta = '<svg xmlns="http://www.w3.org/2000/svg" width="455" height="135" viewBox="0 0 455 135">' + mark + outline("Muninn", 800, 68, 145, 76, -1.7, "#F8F7FC") + outline("Never lose a moment.", 400, 23, 146, 111, -0.25, "#BDB3D3") + "</svg>"
(svg / "wordmark-jakarta-dark.svg").write_text(jakarta, encoding="utf-8")
def inner(s): return s[s.index(">")+1:s.rindex("</svg>")]
comparison = '<svg xmlns="http://www.w3.org/2000/svg" width="550" height="340" viewBox="0 0 550 340"><rect width="550" height="340" rx="16" fill="#171420"/><g transform="translate(24 24)">' + inner(inter) + '</g><text x="170" y="156" fill="#BDB3D3" font-size="14" font-family="Segoe UI, sans-serif">Inter Display ExtraBold — approved reference</text><g transform="translate(24 180)">' + inner(jakarta) + '</g><text x="170" y="321" fill="#BDB3D3" font-size="14" font-family="Segoe UI, sans-serif">Plus Jakarta Sans ExtraBold — candidate</text></svg>'
(svg / "typography-comparison.svg").write_text(comparison, encoding="utf-8")
parts = ['<svg xmlns="http://www.w3.org/2000/svg" width="600" height="208" viewBox="0 0 600 208"><rect width="600" height="208" rx="16" fill="#171420"/>']
for i,(name,color) in enumerate(states.items()):
    x = 10 + 118*i
    parts.append(f'<g transform="translate({x} 10)">{inner((svg / f"state-{name}.svg").read_text())}</g>')
    parts.append(f'<text x="{x+50}" y="126" text-anchor="middle" fill="#F8F7FC" font-family="Segoe UI, sans-serif" font-size="14">{name.title()}</text>')
    for j,size in enumerate((16,24,32)):
        parts.append(f'<g transform="translate({x+6+30*j} 145) scale({size/100})">{inner((svg / f"state-{name}.svg").read_text())}</g>')
parts.append("</svg>")
(svg/"states-preview.svg").write_text("".join(parts),encoding="utf-8")
(root/"font-source.json").write_text(json.dumps({"family":"Plus Jakarta Sans","weight":800,"source":"https://github.com/google/fonts/tree/main/ofl/plusjakartasans","blob_sha":sys.argv[2],"sha256":hashlib.sha256(Path(sys.argv[1]).read_bytes()).hexdigest(),"license":"SIL OFL 1.1","note":"Outlined logo art only. Font binary not included. Inter reference retained."},indent=2)+"\n",encoding="utf-8")
