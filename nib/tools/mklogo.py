#!/usr/bin/env python3
"""Build the lowercase nib wordmark for Windows, using only the standard library."""
import os
import struct
import sys
import zlib

# Stem width 2, counters and tracking 1. Align each edge independently to
# the device grid so 125% and 150% display scales use the whole icon.
LOGO = [
    "................",
    "................",
    "................",
    ".......##.##....",
    ".......##.##....",
    "..........##....",
    ".####..##.####..",
    ".#####.##.#####.",
    ".##.##.##.##.##.",
    ".##.##.##.##.##.",
    ".##.##.##.##.##.",
    ".##.##.##.#####.",
    ".##.##.##.####..",
    "................",
    "................",
    "................",
]

INK = bytes.fromhex("87d75fff")
PAPER = bytes.fromhex("080a09ff")
CLEAR = bytes(4)


def render(size):
    grid = [int((p + 0.5) * 16 / size) for p in range(size)]
    radius = size * 3 / 16
    rows = []
    for y, gy in enumerate(grid):
        row = bytearray()
        dy = max(0, radius - min(y + 0.5, size - y - 0.5))
        for x, gx in enumerate(grid):
            dx = max(0, radius - min(x + 0.5, size - x - 0.5))
            if dx * dx + dy * dy > radius * radius:
                row += CLEAR
            else:
                row += INK if LOGO[gy][gx] == "#" else PAPER
        rows.append(bytes(row))
    return rows


def png(rows):
    h, w = len(rows), len(rows[0]) // 4
    raw = b"".join(b"\x00" + r for r in rows)

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    return (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9))
            + chunk(b"IEND", b""))


def ico(images):
    """images: list of (size, png bytes). PNG-in-ICO, supported since Vista."""
    head = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries, blobs = b"", b""
    for size, data in images:
        dim = 0 if size >= 256 else size
        entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset)
        blobs += data
        offset += len(data)
    return head + entries + blobs


def svg():
    rects = []
    for y, line in enumerate(LOGO):
        x = 0
        while x < 16:
            if line[x] == "#":
                start = x
                while x < 16 and line[x] == "#":
                    x += 1
                rects.append(f'<rect x="{start}" y="{y}" width="{x - start}" height="1"/>')
            else:
                x += 1
    return ('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" shape-rendering="crispEdges">'
            '<rect width="16" height="16" rx="3" fill="#080a09"/><g fill="#87d75f">' + "".join(rects) + "</g></svg>\n")


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "..", "assets")
    os.makedirs(out, exist_ok=True)
    sizes = [16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 80, 96, 128, 256]
    pngs = [(s, png(render(s))) for s in sizes]
    for s, data in pngs:
        with open(os.path.join(out, f"logo-{s}.png"), "wb") as f:
            f.write(data)
    with open(os.path.join(out, "nib.ico"), "wb") as f:
        f.write(ico(pngs))
    with open(os.path.join(out, "logo.svg"), "w", encoding="ascii") as f:
        f.write(svg())
    print(f"wrote {len(sizes)} png, nib.ico, logo.svg -> {os.path.abspath(out)}")


if __name__ == "__main__":
    main()
