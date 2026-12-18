"""Turns assets/icons/*.svg into everything BadVault draws icons with:

  src/BadVault/Assets/BadVaultIcons.ttf   the icon font (one character per SVG)
  src/BadVault/Icons.cs                   a name for every character: Icons.Playlist
  web/write/src/icons.js                  the same drawings for Write mode's toolbar

Run it after adding or changing an SVG, and commit the results (the app builds without Python):

  pip install fonttools shapely
  python tools/build_icons.py
  cd web/write && npm run build           only when an icon used by Write mode changed

The SVG rules are in docs/ICON_SPEC.md: 24 x 24, one colour, strokes or fills made of
path / circle / rect. Fonts only know filled outlines, so strokes are widened here.
"""
import math
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

from fontTools.fontBuilder import FontBuilder
from fontTools.misc.transform import Identity
from fontTools.pens.recordingPen import RecordingPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.svgLib.path import parse_path
from fontTools.ttLib import newTable
from shapely.geometry import LinearRing, LineString, Point, Polygon
from shapely.geometry.polygon import orient
from shapely.ops import unary_union

ROOT = Path(__file__).resolve().parent.parent
SVGS = ROOT / "assets" / "icons"
FONT = ROOT / "src" / "BadVault" / "Assets" / "BadVaultIcons.ttf"
CSHARP = ROOT / "src" / "BadVault" / "Icons.cs"
SCRIPT = ROOT / "web" / "write" / "src" / "icons.js"

EM = 2048
# The part of the 24 x 24 canvas that fills the font size. The drawings keep 2 units free on
# each side; trimming one of them makes an icon about as big as Windows' own at the same size.
TRIM = 1
SCALE = EM / (24 - 2 * TRIM)
FIRST_CHARACTER = 0xE100  # private use area
CURVE_STEPS = 24


# ---------- SVG to outlines ----------

def transform_of(element):
    t = Identity
    for name, args in re.findall(r"(\w+)\(([^)]*)\)", element.get("transform", "")):
        n = [float(v) for v in re.split(r"[\s,]+", args.strip())]
        if name == "translate":
            t = t.translate(n[0], n[1] if len(n) > 1 else 0)
        elif name == "scale":
            t = t.scale(n[0], n[1] if len(n) > 1 else n[0])
        elif name == "rotate":
            cx, cy = n[1:] if len(n) == 3 else (0, 0)
            t = t.translate(cx, cy).rotate(math.radians(n[0])).translate(-cx, -cy)
        else:
            raise ValueError(f"transform '{name}' is not supported")
    return t


def lines_of(path):
    """The subpaths of a path's d attribute, as (points, closed)."""
    pen = RecordingPen()
    parse_path(path, pen)
    result, points = [], []
    for op, args in pen.value:
        if op == "moveTo":
            points = [args[0]]
        elif op == "lineTo":
            points.append(args[0])
        elif op in ("curveTo", "qCurveTo"):
            control = [points[-1], *args]
            degree = len(control) - 1
            for i in range(1, CURVE_STEPS + 1):
                t = i / CURVE_STEPS
                weights = [math.comb(degree, k) * (1 - t) ** (degree - k) * t ** k for k in range(degree + 1)]
                points.append(tuple(sum(w * p[axis] for w, p in zip(weights, control)) for axis in (0, 1)))
        elif op in ("closePath", "endPath"):
            result.append((points, op == "closePath"))
    return result


def rect_path(e):
    x, y, w, h = (float(e.get(k, 0)) for k in ("x", "y", "width", "height"))
    r = float(e.get("rx", e.get("ry", 0)))
    if r == 0:
        return f"M{x} {y}h{w}v{h}h{-w}z"
    a = f"a{r} {r} 0 0 1 "
    return (f"M{x + r} {y}h{w - 2 * r}{a}{r} {r}v{h - 2 * r}{a}{-r} {r}"
            f"h{2 * r - w}{a}{-r} {-r}v{2 * r - h}{a}{r} {-r}z")


def shapes_of(element, fill, stroke, width, transform):
    """Every filled area of an element and its children, in canvas units."""
    tag = element.tag.split("}")[-1]
    fill, stroke = element.get("fill", fill), element.get("stroke", stroke)
    width = float(element.get("stroke-width", width))
    transform = transform.transform(transform_of(element))
    if tag in ("svg", "g"):
        for child in element:
            yield from shapes_of(child, fill, stroke, width, transform)
        return
    if tag == "path":
        lines = lines_of(element.get("d"))
    elif tag == "rect":
        lines = lines_of(rect_path(element))
    elif tag == "circle":
        cx, cy, r = (float(element.get(k, 0)) for k in ("cx", "cy", "r"))
        lines = lines_of(f"M{cx - r} {cy}a{r} {r} 0 1 1 {2 * r} 0a{r} {r} 0 1 1 {-2 * r} 0z")
    else:
        raise ValueError(f"<{tag}> is not supported")
    thickness = width / 2 * math.sqrt(abs(transform[0] * transform[3] - transform[1] * transform[2]))
    for points, closed in lines:
        points = transform.transformPoints(points)
        points = [p for i, p in enumerate(points) if i == 0 or math.dist(p, points[i - 1]) > 1e-6]
        if fill != "none" and len(points) > 2:
            yield Polygon(points).buffer(0)
        if stroke != "none":
            if len(points) == 1:
                line = Point(points[0])
            elif closed and len(points) > 2:
                line = LinearRing(points)
            else:
                line = LineString(points)
            yield line.buffer(thickness, quad_segs=12)


def glyph_of(svg):
    area = unary_union(list(shapes_of(ET.parse(svg).getroot(), "#000000", "none", 1, Identity))).simplify(0.006)
    if min(area.bounds) < 0 or max(area.bounds) > 24:
        raise ValueError(f"{svg.name} draws outside its 24 x 24 canvas: {[round(b, 1) for b in area.bounds]}")
    pen = TTGlyphPen(None)
    for polygon in getattr(area, "geoms", [area]):
        # SVG's y runs down and a font's runs up, so the outline is flipped, then wound the TrueType way.
        flip = lambda ring: [((x - TRIM) * SCALE, (24 - TRIM - y) * SCALE) for x, y in ring.coords]
        polygon = orient(Polygon(flip(polygon.exterior), [flip(hole) for hole in polygon.interiors]), sign=-1)
        for ring in (polygon.exterior, *polygon.interiors):
            points = [(round(x), round(y)) for x, y in ring.coords[:-1]]
            pen.moveTo(points[0])
            for p in points[1:]:
                pen.lineTo(p)
            pen.closePath()
    return pen.glyph()


# ---------- The three files ----------

def build_font(icons):
    glyphs = {".notdef": TTGlyphPen(None).glyph()}
    glyphs.update({name: glyph_of(svg) for name, (svg, _) in icons.items()})
    font = FontBuilder(EM, isTTF=True)
    font.setupGlyphOrder(list(glyphs))
    font.setupCharacterMap({code: name for name, (_, code) in icons.items()})
    font.setupGlyf(glyphs)
    font.setupHorizontalMetrics({n: (EM, getattr(g, "xMin", 0) or 0) for n, g in glyphs.items()})
    font.setupHorizontalHeader(ascent=EM, descent=0)
    font.setupNameTable({"familyName": "BadVault Icons", "styleName": "Regular",
                         "fullName": "BadVault Icons", "psName": "BadVaultIcons"})
    font.setupOS2(sTypoAscender=EM, sTypoDescender=0, sTypoLineGap=0, usWinAscent=EM, usWinDescent=0)
    font.setupPost()
    smooth = newTable("gasp")  # smooth edges at every size, no snapping to pixels
    smooth.version, smooth.gaspRange = 1, {0xFFFF: 0x000A}
    font.font["gasp"] = smooth
    font.font["head"].created = font.font["head"].modified = 3_000_000_000  # same input, same file
    font.font.recalcTimestamp = False
    font.save(FONT)


def pascal(name):
    return "".join(part.capitalize() for part in name.split("-"))


def build_csharp(icons):
    lines = "\n".join(f'    public const string {pascal(n)} = "\\u{code:04X}";' for n, (_, code) in icons.items())
    CSHARP.write_bytes(f"""// Written by tools/build_icons.py from assets/icons/*.svg. Don't edit: add an SVG and run it again.
namespace BadVault;

/// <summary>
/// BadVault's own icons: characters of the icon font (Assets/BadVaultIcons.ttf, resource "IconFont").
/// In XAML: Text="{{x:Static bv:Icons.Playlist}}" with the "Icon" style.
/// </summary>
public static class Icons
{{
{lines}
}}
""".encode())


def build_script(icons):
    out = ["// Written by tools/build_icons.py from assets/icons/*.svg. Don't edit.",
           "// The inside of each icon, for an <svg> that sets the stroke (see svg() in topbar.js).", ""]
    for name, (svg, _) in icons.items():
        body = re.search(r"<svg[^>]*>\s*<g[^>]*>(.*)</g>\s*</svg>", svg.read_text("utf-8"), re.S).group(1)
        body = body.replace("#000000", "currentColor").replace("'", "\\'").strip()
        first, *rest = pascal(name)
        out.append(f"export const {first.lower()}{''.join(rest)}Icon = '{body}';")
    SCRIPT.write_bytes(("\n".join(out) + "\n").encode())


def main():
    svgs = sorted(SVGS.glob("*.svg"), key=lambda p: p.stem)
    if not svgs:
        sys.exit(f"No SVGs in {SVGS}")
    icons = {svg.stem: (svg, FIRST_CHARACTER + i) for i, svg in enumerate(svgs)}
    build_font(icons)
    build_csharp(icons)
    build_script(icons)
    print(f"{len(icons)} icons, {FONT.stat().st_size // 1024} KB")


main()
