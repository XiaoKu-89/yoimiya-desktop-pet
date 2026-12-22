"""Bake the v2.0 runtime chroma-key result into real RGBA sprites.

The v2.0 program removed the near-white background every time a sprite was
loaded.  This script performs that same segmentation once, recolors the thin
white halo with neighboring outline colors, and writes optimized RGBA PNGs.

Usage:
    python prepare_assets.py
    python prepare_assets.py --source <v2.0 folder> --output <assets folder>
"""

from __future__ import annotations

import argparse
from collections import deque
from pathlib import Path

from PIL import Image


PROJECT_DIR = Path(__file__).resolve().parent.parent
DEFAULT_SOURCE = PROJECT_DIR.parent.parent / "dist" / "宵宫桌宠_v2.0"
DEFAULT_OUTPUT = PROJECT_DIR / "assets"

SPRITES = {
    "01_idle": ["01_idle_open.png", "02_idle_blink.png"],
    "02_click": ["01_jump.png", "02_shy.png", "03_laugh.png"],
    "03_drag": ["01_panic.png", "02_land.png"],
    "04_resize": ["01_big_happy.png", "02_small_sad.png"],
    "05_extra": ["01_wave.png", "02_think.png", "03_dance.png"],
}


def runtime_key(image: Image.Image) -> Image.Image:
    """Faithful port of v2.0 LoadWithTransparentBackground, using RGBA order."""
    rgba = image.convert("RGBA")
    width, height = rgba.size
    pixels = bytearray(rgba.tobytes())

    def is_background(offset: int) -> bool:
        return (
            pixels[offset + 3] >= 128
            and pixels[offset + 2] > 240
            and pixels[offset + 1] > 240
            and pixels[offset] > 240
        )

    visited = bytearray(width * height)
    queue: deque[int] = deque()

    def seed(x: int, y: int) -> None:
        if 0 <= x < width and 0 <= y < height:
            pixel_index = y * width + x
            offset = pixel_index * 4
            if not visited[pixel_index] and is_background(offset):
                visited[pixel_index] = 1
                queue.append(offset)

    for x in range(width):
        seed(x, 0)
        seed(x, height - 1)
    for y in range(1, height - 1):
        seed(0, y)
        seed(width - 1, y)

    while queue:
        offset = queue.popleft()
        x = (offset % (width * 4)) // 4
        y = offset // (width * 4)
        pixels[offset + 3] = 0
        seed(x - 1, y)
        seed(x + 1, y)
        seed(x, y - 1)
        seed(x, y + 1)

    seen = bytearray(width * height)
    for y in range(height):
        for x in range(width):
            pixel_index = y * width + x
            offset = pixel_index * 4
            if (
                seen[pixel_index]
                or pixels[offset + 3] == 0
                or pixels[offset + 2] <= 210
                or pixels[offset + 1] <= 210
                or pixels[offset] <= 210
            ):
                continue

            component: list[int] = []
            component_queue: deque[int] = deque([offset])
            seen[pixel_index] = 1
            touches_transparent = False
            while component_queue:
                current = component_queue.popleft()
                component.append(current)
                cx = (current % (width * 4)) // 4
                cy = current // (width * 4)
                for dy in (-1, 0, 1):
                    for dx in (-1, 0, 1):
                        if dx == 0 and dy == 0:
                            continue
                        nx, ny = cx + dx, cy + dy
                        if 0 <= nx < width and 0 <= ny < height:
                            next_index = ny * width + nx
                            next_offset = next_index * 4
                            if pixels[next_offset + 3] == 0:
                                touches_transparent = True
                            elif (
                                not seen[next_index]
                                and pixels[next_offset + 2] > 210
                                and pixels[next_offset + 1] > 210
                                and pixels[next_offset] > 210
                            ):
                                seen[next_index] = 1
                                component_queue.append(next_offset)

            if touches_transparent and len(component) < 200:
                for current in component:
                    pixels[current + 3] = 0

    # v2.0 used a white alpha=40 halo. Keep its softness, but borrow outline
    # colors from adjacent opaque pixels instead of leaving a white fringe.
    recolored: dict[int, tuple[int, int, int]] = {}
    for y in range(height):
        for x in range(width):
            offset = (y * width + x) * 4
            if pixels[offset + 3] != 0:
                continue
            red = green = blue = count = 0
            for dy in (-1, 0, 1):
                for dx in (-1, 0, 1):
                    if dx == 0 and dy == 0:
                        continue
                    nx, ny = x + dx, y + dy
                    if 0 <= nx < width and 0 <= ny < height:
                        neighbor = (ny * width + nx) * 4
                        if pixels[neighbor + 3] == 255:
                            red += pixels[neighbor]
                            green += pixels[neighbor + 1]
                            blue += pixels[neighbor + 2]
                            count += 1
            if count:
                recolored[offset] = (red // count, green // count, blue // count)

    for offset, (red, green, blue) in recolored.items():
        pixels[offset] = red
        pixels[offset + 1] = green
        pixels[offset + 2] = blue
        pixels[offset + 3] = 40

    # RGB under fully transparent pixels is never visible; zeroing it also
    # gives cleaner, smaller output for straight-alpha decoders.
    for offset in range(0, len(pixels), 4):
        if pixels[offset + 3] == 0:
            pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = 0

    result = Image.frombytes("RGBA", (width, height), bytes(pixels))
    return result


def make_icon(idle: Image.Image, destination: Path) -> None:
    alpha_bounds = idle.getchannel("A").getbbox()
    if alpha_bounds is None:
        raise ValueError("idle sprite has no opaque pixels")
    cropped = idle.crop(alpha_bounds)
    side = int(max(cropped.size) * 1.10)
    canvas = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    canvas.alpha_composite(cropped, ((side - cropped.width) // 2, (side - cropped.height) // 2))
    canvas.save(
        destination,
        format="ICO",
        sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)],
    )


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", type=Path, default=DEFAULT_SOURCE)
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    args = parser.parse_args()

    source: Path = args.source
    output: Path = args.output
    if not source.is_dir():
        raise SystemExit(f"Source directory not found: {source}")

    total_before = 0
    total_after = 0
    idle_result: Image.Image | None = None
    for folder, files in SPRITES.items():
        destination_dir = output / folder
        destination_dir.mkdir(parents=True, exist_ok=True)
        for filename in files:
            source_path = source / folder / filename
            if not source_path.is_file():
                raise SystemExit(f"Missing source sprite: {source_path}")
            original = Image.open(source_path)
            baked = runtime_key(original)
            destination = destination_dir / filename
            baked.save(destination, format="PNG", optimize=True, compress_level=9)
            original_bytes = source_path.stat().st_size
            baked_bytes = destination.stat().st_size
            total_before += original_bytes
            total_after += baked_bytes
            alpha = baked.getchannel("A")
            histogram = alpha.histogram()
            print(
                f"{filename:<22} {original_bytes // 1024:>4} KB -> {baked_bytes // 1024:>3} KB | "
                f"transparent={histogram[0]:>6} soft={sum(histogram[1:255]):>4} opaque={histogram[255]:>5}"
            )
            if filename == "01_idle_open.png":
                idle_result = baked

    assert idle_result is not None
    make_icon(idle_result, output / "app.ico")
    print(f"Sprites: {total_before / 1024:.0f} KB -> {total_after / 1024:.0f} KB; wrote {output / 'app.ico'}")


if __name__ == "__main__":
    main()
