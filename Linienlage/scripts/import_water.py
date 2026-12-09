#!/usr/bin/env python3
"""Build a small, offline Vienna water SVG from public Stadt Wien WFS geometry."""
import argparse
import collections
import html
import json
import math
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import urlopen

WFS = "https://data.wien.gv.at/daten/geo"
CATALOGUES = (
    "https://www.data.gv.at/datasets/ac4c2ac5-6be4-4471-bbf4-f09228f5db04?locale=de",
    "https://www.data.gv.at/katalog/datasets/ac478f32-3e3b-4c04-bc7d-aa75069b6367",
    "https://www.data.gv.at/katalog/datasets/80dd5f90-8ed9-49b8-9b6e-d3c40eb46023",
)
WATER_FILTER = ('<ogc:Filter xmlns:ogc="http://www.opengis.net/ogc">'
                '<ogc:PropertyIsGreaterThan><ogc:PropertyName>GEWAESSER</ogc:PropertyName>'
                '<ogc:Literal>0</ogc:Literal></ogc:PropertyIsGreaterThan></ogc:Filter>')
STANDING = {"Neue Donau", "Alte Donau", "Heustadelwasser", "Mühlwasser", "Kaiserwasser"}
FLOW = {"Donau": ("#294d58", 10), "Neue Donau": ("#3a6570", 3.2),
        "Donaukanal": ("#3e6771", 2.6), "Wienfluss": ("#538084", 1.65),
        "Liesingbach": ("#31565d", 1.2), "Halterbach": ("#31565d", 1.0)}
# Label placements are cartographic, not point coordinates from the source.
LABELS = (
    ("Donau", 16.4150, 48.2077, 42, "major"),
    ("Neue Donau", 16.3909, 48.2564, 33, ""),
    ("Alte Donau", 16.4117, 48.2367, 31, ""),
    ("Donaukanal", 16.4307, 48.1833, 25, ""),
    ("Donauinsel", 16.4690, 48.1856, 39, "island"),
    ("Wienfluss", 16.2939, 48.1849, 0, ""),
    ("Liesingbach", 16.4680, 48.1390, 0, ""),
)

def features(layer, source=None):
    if source is not None:
        value = json.loads((source / (layer + ".json")).read_text(encoding="utf-8"))
    else:
        query = {"service":"WFS", "version":"1.1.0", "request":"GetFeature",
                 "typeName":"ogdwien:"+layer, "srsName":"EPSG:4326", "outputFormat":"json"}
        if layer == "FMZKGEWOGD":
            query["FILTER"] = WATER_FILTER
        with urlopen(WFS + "?" + urlencode(query), timeout=80) as stream:
            raw = stream.read(24_000_001)
        if len(raw) > 24_000_000:
            raise ValueError(f"{layer}: response too large")
        value = json.loads(raw)
    if value.get("type") != "FeatureCollection" or not value.get("features"):
        raise ValueError(f"{layer}: expected non-empty GeoJSON FeatureCollection")
    return value["features"]

def xy(lon,lat):
    # Identical local equirectangular projection to import_gtfs.py.
    if not (15 < lon < 18 and 47 < lat < 50):
        raise ValueError(f"Unexpected coordinate order: {lon}, {lat}")
    return round(42 + (lon - 16.24) * 2720, 1), round(44 + (48.32 - lat) * 4150, 1)

def simplify(points, error):
    if len(points) < 3:
        return points
    keep = {0, len(points) - 1}
    work = [(0, len(points) - 1)]
    while work:
        a, b = work.pop()
        x0,y0 = points[a]; x1,y1 = points[b]
        dx,dy = x1-x0,y1-y0
        den = dx*dx+dy*dy
        dist, at = error*error, None
        for i in range(a+1,b):
            x,y = points[i]
            t = max(0,min(1,((x-x0)*dx+(y-y0)*dy)/den)) if den else 0
            d = (x-x0-t*dx)**2 + (y-y0-t*dy)**2
            if d > dist:
                dist, at = d, i
        if at is not None:
            keep.add(at)
            work.extend(((a,at),(at,b)))
    return [points[i] for i in sorted(keep)]

def area(points):
    return abs(sum(x*b-y*a for (x,y),(a,b) in zip(points, points[1:]+points[:1]))) / 2

def visible(points):
    xs,ys=zip(*points)
    return max(xs)>=55 and min(xs)<=830 and max(ys)>=180 and min(ys)<=887

def path(points, close=False):
    return 'M'+'L'.join(f'{x:g},{y:g}' for x,y in points)+('Z' if close else '')

def polygon_paths(geometry, threshold, error):
    typ=geometry.get("type")
    coordinates=geometry.get("coordinates",[])
    polys=[coordinates] if typ=="Polygon" else coordinates if typ=="MultiPolygon" else []
    for polygon in polys:
        if not polygon:
            continue
        exterior = [xy(*p[:2]) for p in polygon[0]]
        if not exterior or not visible(exterior) or area(exterior) < threshold:
            continue
        rings=[]
        for ring in polygon:
            r=[xy(*p[:2]) for p in ring]
            if len(r)>=4 and area(r)>=.4:
                simplified=simplify(r,error)
                if len(simplified)>=4 and area(simplified)>=.36:
                    rings.append(path(simplified,True))
        if rings:
            yield ''.join(rings)

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source-dir",type=Path,help="Use existing WFS GeoJSON files named by layer instead of downloading")
    parser.add_argument("--output",type=Path,default=Path(__file__).resolve().parents[1]/"Client/wwwroot/data/water.svg")
    args=parser.parse_args()
    flows=collections.defaultdict(list)
    for f in features("FLIESSGEWOGD",args.source_dir):
        name=f["properties"].get("NAME")
        if name not in FLOW:
            continue
        g=f["geometry"]; segments=[g["coordinates"]] if g["type"]=="LineString" else g["coordinates"]
        for line in segments:
            points=[xy(*p[:2]) for p in line]
            if len(points)>1 and visible(points):
                flows[name].append(path(simplify(points,.50)))
    assert {"Donau","Neue Donau","Donaukanal","Wienfluss"} <= flows.keys()
    standing=collections.defaultdict(list)
    for f in features("STEHENDEGEWOGD",args.source_dir):
        name=f["properties"].get("NAME")
        if name in STANDING:
            standing[name].extend(polygon_paths(f["geometry"],1.5,.58))
    assert {"Alte Donau","Neue Donau"} <= standing.keys()
    shores=[]
    for f in features("FMZKGEWOGD",args.source_dir):
        if f["properties"].get("LAYER") in {"Natürliches Gewässer","Gerinne"}:
            shores.extend(polygon_paths(f["geometry"],2.6,.57))
    assert len(shores)>35
    esc=html.escape
    svg=['<svg xmlns="http://www.w3.org/2000/svg" width="1000" height="1100" viewBox="0 0 1000 1100">',
         '<title>Gewässerkarte Wien</title>',
         '<desc>'+esc("Gewässernetz, Stehende Gewässer & Mehrzweckkarte — Stadt Wien / ViennaGIS, CC BY 4.0; Auswahl, vereinfacht und neu projiziert. "+' '.join(CATALOGUES))+'</desc>',
         '<g fill="none" stroke-linecap="round" stroke-linejoin="round">']
    for name in FLOW:
        color,width=FLOW[name]
        for d in flows[name]:
            svg.append(f'<path d="{d}" stroke="{color}" stroke-width="{width:g}"/>')
    svg.extend(['</g>','<g fill="#315965" stroke="#48737a" stroke-width=".58" fill-rule="evenodd">'])
    svg.extend(f'<path d="{d}"/>' for d in shores)
    svg.extend(['</g>','<g fill="#3c6470" stroke="#527c82" stroke-width=".72" fill-rule="evenodd">'])
    for name in sorted(standing):
        svg.extend(f'<path d="{d}"/>' for d in standing[name])
    svg.extend(['</g>','<g font-family="system-ui,sans-serif" font-weight="650" font-size="8.6" letter-spacing="1" paint-order="stroke" stroke="#152420" stroke-width="2.1" stroke-linejoin="round">'])
    for label,lon,lat,angle,kind in LABELS:
        x,y=xy(lon,lat)
        color="#9bc1c0" if kind=="major" else "#78958a" if kind=="island" else "#81a6a7"
        size="11.5" if kind=="major" else "8.9"
        svg.append(f'<text x="{x:g}" y="{y:g}" fill="{color}" font-size="{size}" transform="rotate({angle} {x:g} {y:g})">{esc(label.upper())}</text>')
    svg.extend(['</g>','</svg>'])
    args.output.parent.mkdir(exist_ok=True,parents=True)
    args.output.write_text('\n'.join(svg)+'\n',encoding="utf-8")
    print(f"{sum(map(len,flows.values()))} stream segments, {len(shores)} shoreline polygons, "
          f"{sum(map(len,standing.values()))} named standing-water polygons, {args.output.stat().st_size} bytes")

if __name__=="__main__":
    main()
