#!/usr/bin/env python3
"""
Vectorize the in-game map background texture into GeoJSON.

Usage:
    python vectorize_map_background.py <game>
    python vectorize_map_background.py ets2

Requires:
    pip install numpy scipy scikit-image shapely Pillow

Input:
    map_data/<game>/map_background/map_info.json
    map_data/<game>/map_background/map0.dds ... map3.dds  (exported by TsMap.Cli)

Output (consumed by docker-tippecanoe.sh as extra layers of <game>.pmtiles):
    map_data/<game>/geojson/land.geojson      land polygons, property kind = "game" | "outside"
    map_data/<game>/geojson/borders.geojson   country border lines

The texture is sampled in game space and reprojected with the same Lambert
Conformal Conic transform (and ETS2 UK rescale) used for roads, so coastlines
and borders stay aligned with the vector road network at every zoom level.
"""

from __future__ import annotations

import json
import math
import sys
from pathlib import Path

import numpy as np
from PIL import Image
from scipy import ndimage
from shapely.geometry import LineString, MultiPolygon, Polygon
from shapely.ops import unary_union
from shapely.strtree import STRtree
from skimage import measure, morphology

DDS_MAGIC = b"DDS "
# Quadrant layout of material/ui/map/map0..map3.dds (verified visually):
#   map0 = TL,  map2 = TR
#   map1 = BL,  map3 = BR
QUADRANT_LAYOUT = [
    ("map0", 0, 0),
    ("map2", 1, 0),
    ("map1", 0, 1),
    ("map3", 1, 1),
]
EARTH_RADIUS_METERS = 6_370_997.0
LENGTH_OF_DEGREE = EARTH_RADIUS_METERS * math.pi / 180.0
LAND_ALPHA_THRESHOLD = 96
OUTSIDE_GRAY_THRESHOLD = 26
BORDER_GRAY_THRESHOLD = 110
BORDER_ALPHA_THRESHOLD = 180
COAST_RIM_PX = 3
SIMPLIFY_PX = 0.4
MIN_LAND_AREA_PX = 4.0
MIN_BORDER_LENGTH_PX = 6.0
COORD_DECIMALS = 5


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(1)

    game = sys.argv[1]
    root = Path(__file__).parent.parent
    bg_dir = root / "map_data" / game / "map_background"
    out_dir = root / "map_data" / game / "geojson"
    out_dir.mkdir(parents=True, exist_ok=True)

    info = json.loads((bg_dir / "map_info.json").read_text())
    projection = info["projection"]
    bbox = info["texture_bbox_game"]

    rgba = assemble_quadrants(bg_dir)
    height, width = rgba.shape[:2]
    print(f"Texture: {width}x{height}px")

    alpha = rgba[..., 3].astype(np.float32)
    gray = rgba[..., 0].astype(np.float32)

    apply_uk_scale = detect_uk_scale_space(
        alpha > LAND_ALPHA_THRESHOLD, bbox, projection, root / "map_data" / game / "Cities.json"
    )
    to_lonlat = make_pixel_projector(bbox, width, height, projection, apply_uk_scale)

    print("Vectorizing land ...")
    land = mask_to_polygons(alpha, LAND_ALPHA_THRESHOLD)
    print(f"  {len(land)} land polygons")

    print("Vectorizing out-of-game land ...")
    # Dark gray marks land outside the playable area; restrict to land so
    # the fully transparent sea (gray 0) is not picked up.
    outside_field = np.where(alpha > LAND_ALPHA_THRESHOLD, OUTSIDE_GRAY_THRESHOLD * 2 - gray, -1.0)
    outside = mask_to_polygons(outside_field, OUTSIDE_GRAY_THRESHOLD)
    print(f"  {len(outside)} out-of-game polygons")

    print("Vectorizing borders ...")
    # The texture also paints a bright rim along coastlines; the coast is already
    # the land polygon edge, so keep only bright pixels away from the sea.
    coastal = ndimage.binary_dilation(alpha <= LAND_ALPHA_THRESHOLD, iterations=COAST_RIM_PX)
    borders = mask_to_lines(
        (gray > BORDER_GRAY_THRESHOLD) & (alpha > BORDER_ALPHA_THRESHOLD) & ~coastal
    )
    print(f"  {len(borders)} border lines")

    write_geojson(
        out_dir / "land.geojson",
        [feature(polygon_coords(p, to_lonlat), {"kind": "game"}, "MultiPolygon") for p in land]
        + [feature(polygon_coords(p, to_lonlat), {"kind": "outside"}, "MultiPolygon") for p in outside],
    )
    write_geojson(
        out_dir / "borders.geojson",
        [feature([[round_pt(to_lonlat(x, y)) for x, y in line.coords]], {}, "MultiLineString") for line in borders],
    )
    print(f"Done: {out_dir / 'land.geojson'}, {out_dir / 'borders.geojson'}")


def read_dds(path: Path) -> np.ndarray:
    """
    Read a DDS texture as an RGBA uint8 array.

    Pillow decodes the block-compressed variants (DXT1/3/5, BC7 — used e.g. by
    ATS and mods); SCS's plain B8G8R8A8 DX10 textures (DXGI format 91, used by
    ETS2) are not supported by Pillow, so those are read as raw pixels.
    """
    try:
        with Image.open(path) as img:
            return np.asarray(img.convert("RGBA"))
    except NotImplementedError:
        return read_dds_bgra8(path)


def read_dds_bgra8(path: Path) -> np.ndarray:
    """Read an uncompressed B8G8R8A8 DDS (with or without DX10 header) as RGBA."""
    data = path.read_bytes()
    if data[:4] != DDS_MAGIC:
        raise ValueError(f"{path} is not a DDS file")
    header = np.frombuffer(data, dtype="<u4", count=31, offset=4)
    height, width = int(header[2]), int(header[3])
    pixel_format_flags = int(header[19])
    fourcc = data[84:88]
    offset = 128
    if pixel_format_flags & 0x4 and fourcc == b"DX10":
        offset += 20
    elif pixel_format_flags & 0x4:
        raise ValueError(f"{path}: unsupported DDS format {fourcc!r}")
    pixels = np.frombuffer(data, dtype=np.uint8, count=width * height * 4, offset=offset)
    bgra = pixels.reshape(height, width, 4)
    return bgra[..., [2, 1, 0, 3]]


def assemble_quadrants(bg_dir: Path) -> np.ndarray:
    tiles = {name: read_dds(bg_dir / f"{name}.dds") for name, _, _ in QUADRANT_LAYOUT}
    h, w = next(iter(tiles.values())).shape[:2]
    combined = np.zeros((h * 2, w * 2, 4), dtype=np.uint8)
    for name, col, row in QUADRANT_LAYOUT:
        combined[row * h:(row + 1) * h, col * w:(col + 1) * w] = tiles[name]
    return combined


def make_pixel_projector(bbox: dict, width: int, height: int, projection: dict, apply_uk_scale: bool = True):
    x_min, z_min = float(bbox["x_min"]), float(bbox["z_min"])
    game_w = float(bbox["x_max"]) - x_min
    game_h = float(bbox["z_max"]) - z_min

    def to_lonlat(px: float, py: float) -> tuple[float, float]:
        game_x = x_min + px / width * game_w
        game_z = z_min + py / height * game_h
        return game_to_wgs84(game_x, game_z, projection, apply_uk_scale)

    return to_lonlat


def detect_uk_scale_space(land: np.ndarray, bbox: dict, projection: dict, cities_path: Path) -> bool:
    """
    Decide whether the texture is drawn in raw game space (UK at its authored
    1:15 scale, e.g. ProMods) or in the in-game map space where the UK is
    already shrunk by the 0.75 rescale (SCS's own texture). Returns True when
    the UK rescale must still be applied to texture pixels (raw space).

    Both hypotheses place the UK cities on the texture; the right one puts
    them on land, the wrong one drops several of them into the sea.
    """
    if not projection.get("use_ets2_uk_scale") or not cities_path.exists():
        return True

    cities = [c for c in json.loads(cities_path.read_text(encoding="utf-8")) if c.get("Country") == "uk"]
    if len(cities) < 5:
        return True

    height, width = land.shape
    x_min, z_min = float(bbox["x_min"]), float(bbox["z_min"])
    game_w = float(bbox["x_max"]) - x_min
    game_h = float(bbox["z_max"]) - z_min
    offset_x, offset_z = (float(v) for v in projection["map_offset"])

    def on_land(game_x: float, game_z: float) -> bool:
        px = int((game_x - x_min) / game_w * width)
        py = int((game_z - z_min) / game_h * height)
        return 0 <= px < width and 0 <= py < height and bool(land[py, px])

    raw_hits = sum(on_land(c["X"], c["Y"]) for c in cities)
    shrunk_hits = 0
    for c in cities:
        x, z = apply_uk_rescale(c["X"] - offset_x, c["Y"] - offset_z)
        shrunk_hits += on_land(x + offset_x, z + offset_z)

    raw_space = raw_hits >= shrunk_hits
    print(
        f"UK cities on texture land: raw space {raw_hits}/{len(cities)}, "
        f"map space {shrunk_hits}/{len(cities)} -> texture is in "
        f"{'raw game space (applying UK rescale)' if raw_space else 'in-game map space (UK already rescaled)'}"
    )
    return raw_space


UK_SCALE_FACTOR = 0.775
UK_SCALE_CENTER_X = -49500.0
UK_SCALE_CENTER_Z = -8250.0


def is_in_uk_zone(x: float, z: float) -> bool:
    """UK zone in offset game units (see TsMap/MapProjection.cs for the rationale)."""
    return x < -44500.0 and z < -9000.0 and z > -77000.0 and not (x > -49500.0 and z > -12500.0)


def apply_uk_rescale(x: float, z: float) -> tuple[float, float]:
    """ETS2 authors the UK at a larger scale; shrink it around the Channel Tunnel like the in-game map does."""
    if is_in_uk_zone(x, z):
        return (
            (x - UK_SCALE_CENTER_X) * UK_SCALE_FACTOR + UK_SCALE_CENTER_X,
            (z - UK_SCALE_CENTER_Z) * UK_SCALE_FACTOR + UK_SCALE_CENTER_Z,
        )
    return x, z


def game_to_wgs84(game_x: float, game_z: float, projection: dict, apply_uk_scale: bool = True) -> tuple[float, float]:
    """Same transform as TsMap/MapProjection.cs and web-viewer coordinates.js."""
    origin_lat, origin_lon = (float(v) for v in projection["map_origin"])
    offset_x, offset_z = (float(v) for v in projection["map_offset"])
    factor_z, factor_x = (float(v) for v in projection["map_factor"])

    if projection.get("type") != "lambert_conic":
        return origin_lon + (game_x - offset_z) * factor_x, origin_lat + (game_z - offset_x) * factor_z

    x = game_x - offset_x
    z = game_z - offset_z

    if apply_uk_scale and projection.get("use_ets2_uk_scale"):
        x, z = apply_uk_rescale(x, z)

    phi1 = math.radians(float(projection["standard_parallel_1"]))
    phi2 = math.radians(float(projection["standard_parallel_2"]))
    phi0 = math.radians(origin_lat)
    lambda0 = math.radians(origin_lon)
    tan_half = lambda phi: math.tan(math.pi / 4 + phi / 2)
    n = math.log(math.cos(phi1) / math.cos(phi2)) / math.log(tan_half(phi2) / tan_half(phi1))
    f = math.cos(phi1) * tan_half(phi1) ** n / n
    rho0 = EARTH_RADIUS_METERS * f / tan_half(phi0) ** n

    lcc_x = x * factor_x * LENGTH_OF_DEGREE
    lcc_y = z * factor_z * LENGTH_OF_DEGREE
    rho = math.sqrt(lcc_x * lcc_x + (rho0 - lcc_y) * (rho0 - lcc_y))
    if n < 0:
        rho = -rho
    theta = math.atan2(lcc_x, rho0 - lcc_y)
    lat = 2 * math.atan((EARTH_RADIUS_METERS * f / rho) ** (1 / n)) - math.pi / 2
    lon = lambda0 + theta / n
    return math.degrees(lon), math.degrees(lat)


def mask_to_polygons(field: np.ndarray, level: float) -> list[Polygon]:
    """Sub-pixel iso-contour of a scalar field, assembled into polygons with holes."""
    smooth = ndimage.gaussian_filter(field, sigma=0.6)
    padded = np.pad(smooth, 1, constant_values=smooth.min() - 1)
    rings = []
    for contour in measure.find_contours(padded, level):
        if len(contour) < 4:
            continue
        coords = [(c - 1.0, r - 1.0) for r, c in contour]
        ring = Polygon(coords)
        if not ring.is_valid:
            ring = ring.buffer(0)
        if ring.is_empty or ring.area < MIN_LAND_AREA_PX:
            continue
        rings.extend(ring.geoms if isinstance(ring, MultiPolygon) else [ring])

    rings.sort(key=lambda r: r.area, reverse=True)
    tree = STRtree(rings)
    depth = []
    for i, ring in enumerate(rings):
        pt = ring.representative_point()
        parents = [j for j in tree.query(pt) if j < i and rings[j].contains(pt)]
        depth.append(len(parents))

    shells = [(i, r) for i, r in enumerate(rings) if depth[i] % 2 == 0]
    holes = {i: [] for i, _ in shells}
    for i, ring in enumerate(rings):
        if depth[i] % 2 == 0:
            continue
        pt = ring.representative_point()
        parent = max(
            (j for j, s in shells if j < i and s.contains(pt)),
            key=lambda j: j,
            default=None,
        )
        if parent is not None:
            holes[parent].append(ring.exterior.coords)

    polygons = []
    for i, shell in shells:
        poly = Polygon(shell.exterior.coords, holes[i]).simplify(SIMPLIFY_PX, preserve_topology=True)
        if poly.is_valid and not poly.is_empty:
            polygons.append(poly)
    return polygons


def mask_to_lines(mask: np.ndarray) -> list[LineString]:
    """Skeletonize a thin-line mask and trace it into polylines."""
    mask = ndimage.binary_closing(mask, structure=morphology.disk(1))
    skeleton = morphology.skeletonize(mask)
    ys, xs = np.nonzero(skeleton)
    pixels = set(zip(ys.tolist(), xs.tolist()))

    def neighbours(p):
        y, x = p
        return [
            (y + dy, x + dx)
            for dy in (-1, 0, 1)
            for dx in (-1, 0, 1)
            if (dy or dx) and (y + dy, x + dx) in pixels
        ]

    degree = {p: len(neighbours(p)) for p in pixels}
    visited_edges = set()
    lines = []

    def walk(start, nxt):
        path = [start, nxt]
        visited_edges.add(frozenset((start, nxt)))
        prev, cur = start, nxt
        while degree[cur] == 2:
            cand = [n for n in neighbours(cur) if n != prev]
            if not cand:
                break
            n = cand[0]
            edge = frozenset((cur, n))
            if edge in visited_edges:
                break
            visited_edges.add(edge)
            path.append(n)
            prev, cur = cur, n
        return path

    for p in pixels:
        if degree[p] == 2:
            continue
        for n in neighbours(p):
            if frozenset((p, n)) not in visited_edges:
                lines.append(walk(p, n))
    # Closed loops with no junctions
    for p in pixels:
        if degree[p] == 2:
            for n in neighbours(p):
                if frozenset((p, n)) not in visited_edges:
                    lines.append(walk(p, n))
                    break

    merged = unary_union([LineString([(x, y) for y, x in path]) for path in lines if len(path) >= 2])
    geoms = merged.geoms if hasattr(merged, "geoms") else [merged]
    result = []
    for line in geoms:
        line = line.simplify(SIMPLIFY_PX, preserve_topology=False)
        if line.length >= MIN_BORDER_LENGTH_PX:
            result.append(line)
    return result


def polygon_coords(poly: Polygon, to_lonlat) -> list:
    rings = [poly.exterior.coords, *[i.coords for i in poly.interiors]]
    return [[[round_pt(to_lonlat(x, y)) for x, y in ring] for ring in rings]]


def round_pt(pt):
    return [round(pt[0], COORD_DECIMALS), round(pt[1], COORD_DECIMALS)]


def feature(coordinates, properties, geometry_type):
    return {
        "type": "Feature",
        "geometry": {"type": geometry_type, "coordinates": coordinates},
        "properties": properties,
    }


def write_geojson(path: Path, features: list):
    path.write_text(json.dumps({"type": "FeatureCollection", "features": features}, separators=(",", ":")))
    print(f"  wrote {path.name} ({path.stat().st_size / 1024:.0f} KB, {len(features)} features)")


if __name__ == "__main__":
    main()
