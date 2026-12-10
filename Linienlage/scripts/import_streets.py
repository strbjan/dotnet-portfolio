#!/usr/bin/env python3
"""Build a label-free Vienna road backdrop from Stadt Wien's GIP street axes."""
from argparse import ArgumentParser
import json
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import urlopen

from import_water import simplify, visible, xy

WFS = "https://data.wien.gv.at/daten/geo"
SOURCE = "https://www.data.gv.at/datasets/1039ed7e-97fb-435f-b6cc-f6a105ba5e09?locale=de"
FILTER = ('<ogc:Filter xmlns:ogc="http://www.opengis.net/ogc">'
          '<ogc:PropertyIsLessThan><ogc:PropertyName>FRC</ogc:PropertyName>'
          '<ogc:Literal>7</ogc:Literal></ogc:PropertyIsLessThan></ogc:Filter>')
STYLES = {
    "collectors": ('#77837a', '.8', '.27'),
    "arterials": ('#869284', '1.18', '.43'),
    "expressways": ('#a4a488', '1.45', '.55'),
}


def load(source):
    if source:
        data = source.read_bytes()
    else:
        query = urlencode({
            "service": "WFS", "version": "1.1.0", "request": "GetFeature",
            "typeName": "ogdwien:STRASSENGRAPHOGD", "srsName": "EPSG:4326",
            "outputFormat": "json", "propertyName": "SHAPE,FRC,EDGECATEGORY,FOW", "FILTER": FILTER,
        })
        with urlopen(f"{WFS}?{query}", timeout=70) as stream:
            data = stream.read(24_000_001)
    if len(data) > 24_000_000:
        raise ValueError("Unexpectedly large street graph response")
    value = json.loads(data)
    if value.get("type") != "FeatureCollection" or not value.get("features"):
        raise ValueError("Expected a non-empty GeoJSON FeatureCollection")
    return value["features"]


def classify(p):
    rank, category = p.get("FRC"), p.get("EDGECATEGORY")
    if rank is None or not 0 <= rank <= 6 or p.get("FOW") not in {2, 3, 4}:
        return None  # exclude non-road edges and minor access ways
    if rank <= 1 or category in {"A", "S"}:
        return "expressways"
    if rank <= 2 or category == "B":
        return "arterials"
    if rank <= 4 or category == "L":
        return "collectors"
    return None  # omit municipal side streets at transit-map scale


def svg_path(points):
    # Quantize to half a map unit; keep endpoints shared by adjacent edges.
    points = [(round(x * 2) / 2, round(y * 2) / 2) for x, y in points]
    points = [p for i, p in enumerate(points) if not i or p != points[i-1]]
    if len(points) < 2:
        return None
    return "M" + " ".join(f"{x:g} {y:g}" for x, y in points)


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, help="Reuse a downloaded WFS GeoJSON response")
    parser.add_argument("--output", type=Path,
                        default=Path(__file__).resolve().parents[1] / "Client/wwwroot/data/streets.svg")
    args = parser.parse_args()
    paths = {k: set() for k in STYLES}
    for feature in load(args.source):
        tier = classify(feature.get("properties") or {})
        geometry = feature.get("geometry") or {}
        coordinates, kind = geometry.get("coordinates", []), geometry.get("type")
        if not tier:
            continue
        lines = [coordinates] if kind == "LineString" else coordinates if kind == "MultiLineString" else []
        for line in lines:
            points = [xy(*point[:2]) for point in line]
            if len(points) > 1 and visible(points):
                d = svg_path(simplify(points, .55))
                if d:
                    paths[tier].add(d)
    if any(len(value) < 20 for value in paths.values()):
        raise ValueError("Missing street hierarchy in published data")
    svg = [
        '<svg xmlns="http://www.w3.org/2000/svg" width="1000" height="1100" viewBox="0 0 1000 1100">',
        '<title>Ausgewähltes Wiener Straßennetz</title>',
        f'<desc>Stadt Wien / ViennaGIS: GIP Straßengraph Wien, CC BY 4.0; Auswahl, vereinfacht und neu projiziert. {SOURCE}</desc>',
        '<g fill="none" stroke-linecap="round" stroke-linejoin="round">',
    ]
    for key, (color, width, opacity) in STYLES.items():
        svg.append(f'<path id="{key}" stroke="{color}" stroke-width="{width}" opacity="{opacity}" d="{"".join(sorted(paths[key]))}"/>')
    svg.extend(["</g>", "</svg>"])
    args.output.write_text("\n".join(svg) + "\n", encoding="utf-8")
    print(", ".join(f"{key}: {len(value)}" for key, value in paths.items()), f"→ {args.output.stat().st_size:,} bytes")


if __name__ == "__main__":
    main()
