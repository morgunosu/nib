#!/usr/bin/env python3
"""
nib logo: a 16x16 pixel pen nib. One source bitmap, scaled by whole blocks only,
so every size stays crisp (no thin lines, no anti-aliasing).

writes: assets/nib.ico (16..256), assets/logo-<n>.png, assets/logo.svg
stdlib only (zlib + struct), no PIL.
"""
import os
import struct
import sys
import zlib

LOGO = [
    "................",
    "...###########..",
    "..#############.",
    "..#############.",
    "..#############.",
    "..#####...#####.",
    "..#####...#####.",
    "...#####.#####..",
    "...#####.#####..",
    "....####.####...",
    ".....###.###....",
    ".....###.###....",
    "......##.##.....",
    ".......#.#......",
    "........#.......",
    "................",
]

INK = (0x87, 0xD7, 0x5F, 0xFF)   # tty green
PAPER = (0x00, 0x00, 0x00, 0xFF)  # black


def render(size):
    """RGBA rows for an icon of `size` px. Sizes that are not a multiple of 16 get a centered black margin."""
    scale = max(1, size // 16)
    off = (size - 16 * scale) // 2
    rows = []
    for y in range(size):
        row = bytearray()
        for x in range(size):
            lx, ly = (x - off) // scale, (y - off) // scale
            inside = 0 <= lx < 16 and 0 <= ly < 16 and x >= off and y >= off
            row += bytes(INK if inside and LOGO[ly][lx] == "#" else PAPER)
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
            '<rect width="16" height="16" fill="#000"/><g fill="#87d75f">' + "".join(rects) + "</g></svg>\n")


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "..", "assets")
    os.makedirs(out, exist_ok=True)
    sizes = [16, 24, 32, 48, 64, 128, 256]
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
