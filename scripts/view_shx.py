#!/usr/bin/env python3
# Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
# SPDX-License-Identifier: AGPL-3.0-only
"""Render an SHX font as a PNG glyph sheet or text sample.

Install the Python-only dependencies with:
    py -m pip install ezdxf Pillow

Examples:
    py scripts/view_shx.py CADViewerControl/Resources/Fonts/simplex.shx
    py scripts/view_shx.py simplex.shx --text "SHX Preview"
"""

from __future__ import annotations

import argparse
import math
import re
from pathlib import Path
from typing import Iterable

from ezdxf.fonts.shapefile import ShapeFile, ShapeFileException, readfile
from ezdxf.path import Path as EzdxfPath
from PIL import Image, ImageDraw, ImageFont


Point = tuple[float, float]
Polyline = list[Point]


def path_polylines(path: EzdxfPath) -> list[Polyline]:
    """Flatten an ezdxf SHX path into line segments suitable for Pillow."""
    result: list[Polyline] = []
    for sub_path in path.sub_paths():
        points = [(float(point.x), float(point.y)) for point in sub_path.flattening(0.2)]
        if points:
            result.append(points)
    return result


def path_bounds(polylines: Iterable[Polyline]) -> tuple[float, float, float, float] | None:
    points = [point for polyline in polylines for point in polyline]
    if not points:
        return None
    xs = [point[0] for point in points]
    ys = [point[1] for point in points]
    return min(xs), min(ys), max(xs), max(ys)


def draw_polylines(
    draw: ImageDraw.ImageDraw,
    polylines: Iterable[Polyline],
    *,
    origin_x: float,
    baseline_y: float,
    scale: float,
    color: tuple[int, int, int],
    width: int = 2,
) -> None:
    for polyline in polylines:
        if len(polyline) < 2:
            continue
        pixels = [
            (round(origin_x + x * scale), round(baseline_y - y * scale))
            for x, y in polyline
        ]
        draw.line(pixels, fill=color, width=width, joint="curve")


def display_label(code: int, is_font: bool) -> str:
    if is_font:
        label = f"U+{code:04X}"
        if 32 <= code <= 126:
            label += f"  {chr(code)}"
        return label
    return f"Shape {code}"


def read_shx_version(source: Path) -> str:
    """Read the format signature from the SHX file's first header line."""
    with source.open("rb") as stream:
        signature = stream.readline(128).decode("ascii", errors="replace").strip()
    match = re.search(r"(\d+(?:\.\d+)?)\s*$", signature)
    if match:
        format_name = signature[: match.start()].strip()
        return f"{match.group(1)} ({format_name})"
    return f"unknown ({signature or 'empty header'})"


def render_glyph_sheet(
    shape_file: ShapeFile,
    source: Path,
    output: Path,
    *,
    shx_version: str,
    columns: int,
    cell_width: int,
    cell_height: int,
) -> tuple[int, int]:
    codes = sorted(shape_file.shapes)
    if not codes:
        raise ValueError("The SHX file contains no drawable glyphs.")

    rows = math.ceil(len(codes) / columns)
    header_height = 34
    image = Image.new("RGB", (columns * cell_width, header_height + rows * cell_height), "white")
    draw = ImageDraw.Draw(image)
    label_font = ImageFont.load_default()

    raw_name = getattr(shape_file, "name", b"")
    if isinstance(raw_name, bytes | bytearray):
        font_name = bytes(raw_name).decode("ascii", errors="replace").strip("\x00 ")
    else:
        font_name = str(raw_name)
    file_kind = "font" if shape_file.is_font else "shape file"
    title = f"{source.name}  |  SHX {shx_version}  |  {font_name or file_kind}  |  {len(codes)} glyphs"
    draw.text((8, 8), title, fill=(25, 35, 50), font=label_font)

    above = float(getattr(shape_file, "above", 0))
    below = float(getattr(shape_file, "below", 0))
    metric_height = above + below
    for index, code in enumerate(codes):
        column, row = index % columns, index // columns
        left = column * cell_width
        top = header_height + row * cell_height
        label_top = top + cell_height - 20
        content_top = top + 7
        content_bottom = label_top - 5
        available_width = cell_width - 16
        available_height = max(1, content_bottom - content_top)

        draw.rectangle(
            (left, top, left + cell_width - 1, top + cell_height - 1),
            outline=(224, 228, 233),
            width=1,
        )
        try:
            glyph = shape_file.render_shape(code)
            polylines = path_polylines(glyph)
        except Exception as error:  # A malformed glyph should not hide the rest of the font.
            draw.text((left + 5, content_top + 8), "render error", fill=(190, 40, 40), font=label_font)
            draw.text(
                (left + 5, label_top),
                display_label(code, shape_file.is_font),
                fill=(35, 45, 60),
                font=label_font,
            )
            continue

        bounds = path_bounds(polylines)
        if bounds is not None:
            min_x, min_y, max_x, max_y = bounds
            glyph_width = max(max_x - min_x, 1e-6)
            glyph_height = max(max_y - min_y, 1e-6)
            scale_height = max(metric_height, glyph_height) if shape_file.is_font else glyph_height
            scale = min(available_width / glyph_width, available_height / max(scale_height, 1e-6))
            origin_x = left + (cell_width - glyph_width * scale) / 2 - min_x * scale

            if shape_file.is_font and metric_height > 0:
                baseline_y = content_top + (available_height - metric_height * scale) / 2 + above * scale
                draw.line(
                    (left + 5, round(baseline_y), left + cell_width - 6, round(baseline_y)),
                    fill=(224, 232, 239),
                    width=1,
                )
            else:
                baseline_y = content_top + (available_height - glyph_height * scale) / 2 + max_y * scale

            draw_polylines(
                draw,
                polylines,
                origin_x=origin_x,
                baseline_y=baseline_y,
                scale=scale,
                color=(20, 35, 55),
                width=2,
            )

        draw.text(
            (left + 5, label_top),
            display_label(code, shape_file.is_font),
            fill=(35, 45, 60),
            font=label_font,
        )

    output.parent.mkdir(parents=True, exist_ok=True)
    image.save(output)
    return image.size


def render_text_sample(
    shape_file: ShapeFile,
    source: Path,
    output: Path,
    text: str,
    shx_version: str,
) -> tuple[int, int]:
    if not shape_file.is_font:
        raise ValueError("--text can only be used with an SHX font file.")
    if not text:
        raise ValueError("--text must contain at least one character.")

    glyph = shape_file.render_text(text)
    polylines = path_polylines(glyph)
    bounds = path_bounds(polylines)
    if bounds is None:
        raise ValueError("The requested text produced no drawable strokes.")

    min_x, min_y, max_x, max_y = bounds
    image_width, image_height = 1600, 300
    margin = 24
    glyph_width = max(max_x - min_x, 1e-6)
    glyph_height = max(max_y - min_y, 1e-6)
    scale = min((image_width - margin * 2) / glyph_width, (image_height - margin * 2 - 32) / glyph_height)
    above = float(getattr(shape_file, "above", 0))
    baseline_y = margin + 22 + above * scale

    image = Image.new("RGB", (image_width, image_height), "white")
    draw = ImageDraw.Draw(image)
    label_font = ImageFont.load_default()
    draw.text(
        (margin, 7),
        f"{source.name}  |  SHX {shx_version}  |  {text}",
        fill=(25, 35, 50),
        font=label_font,
    )
    draw.line(
        (margin, round(baseline_y), image_width - margin, round(baseline_y)),
        fill=(224, 232, 239),
        width=1,
    )
    draw_polylines(
        draw,
        polylines,
        origin_x=margin - min_x * scale,
        baseline_y=baseline_y,
        scale=scale,
        color=(20, 35, 55),
        width=3,
    )

    output.parent.mkdir(parents=True, exist_ok=True)
    image.save(output)
    return image.size


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Read an SHX file with Python and write a PNG preview.",
        epilog=(
            "Install dependencies: py -m pip install ezdxf Pillow. "
            "Without --text, all glyphs are drawn as a labeled sheet."
        ),
    )
    parser.add_argument("shx_file", type=Path, help="input .shx file")
    parser.add_argument("-o", "--output", type=Path, help="PNG output path")
    parser.add_argument("--text", help="render this text sample instead of a glyph sheet")
    parser.add_argument("--columns", type=int, default=16, help="glyph sheet columns (default: 16)")
    parser.add_argument("--cell-width", type=int, default=100, help="glyph cell width in pixels")
    parser.add_argument("--cell-height", type=int, default=104, help="glyph cell height in pixels")
    parser.add_argument("--open", action="store_true", help="open the generated PNG")
    args = parser.parse_args()

    if args.columns < 1 or args.cell_width < 48 or args.cell_height < 48:
        parser.error("--columns must be positive and cell dimensions must be at least 48 pixels")
    if not args.shx_file.is_file():
        parser.error(f"input file not found: {args.shx_file}")

    suffix = "_sample.png" if args.text is not None else "_glyphs.png"
    output = args.output or args.shx_file.with_name(args.shx_file.stem + suffix)
    try:
        shx_version = read_shx_version(args.shx_file)
        shape_file = readfile(str(args.shx_file))
        print(f"SHX version: {shx_version}")
        if args.text is None:
            size = render_glyph_sheet(
                shape_file,
                args.shx_file,
                output,
                shx_version=shx_version,
                columns=args.columns,
                cell_width=args.cell_width,
                cell_height=args.cell_height,
            )
        else:
            size = render_text_sample(shape_file, args.shx_file, output, args.text, shx_version)
    except (OSError, ShapeFileException, ValueError, IndexError) as error:
        parser.error(str(error))

    print(f"Wrote {output.resolve()} ({size[0]} x {size[1]} px)")
    if args.open:
        Image.open(output).show()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
