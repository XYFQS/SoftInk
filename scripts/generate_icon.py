"""Generate crisp 128x128 PNG and Windows ICO icons for SoftInk.
Zero third-party dependencies (uses Python stdlib zlib + struct).
"""
from __future__ import annotations

import math
import os
import struct
import zlib


def write_png(path: str, width: int, height: int, rgba: bytearray) -> None:
    def chunk(tag: bytes, data: bytes) -> bytes:
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)

    raw = bytearray()
    stride = width * 4
    for y in range(height):
        raw.append(0)  # filter type 0
        raw.extend(rgba[y * stride : (y + 1) * stride])

    png = bytearray(b"\x89PNG\r\n\x1a\n")
    png.extend(chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)))
    png.extend(chunk(b"IDAT", zlib.compress(bytes(raw), level=9)))
    png.extend(chunk(b"IEND", b""))

    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(png)


def clamp(v: float, lo: float = 0.0, hi: float = 1.0) -> float:
    return lo if v < lo else hi if v > hi else v


def smoothstep(edge0: float, edge1: float, x: float) -> float:
    t = clamp((x - edge0) / (edge1 - edge0))
    return t * t * (3.0 - 2.0 * t)


def sd_rounded_box(px: float, py: float, bx: float, by: float, r: float) -> float:
    qx = abs(px) - bx + r
    qy = abs(py) - by + r
    return math.hypot(max(qx, 0.0), max(qy, 0.0)) + min(max(qx, qy), 0.0) - r


def sd_segment(px: float, py: float, ax: float, ay: float, bx: float, by: float) -> float:
    pax, pay = px - ax, py - ay
    bax, bay = bx - ax, by - ay
    h = clamp((pax * bax + pay * bay) / (bax * bax + bay * bay + 1e-9))
    return math.hypot(pax - bax * h, pay - bay * h)


def blend(dst: list[float], src: tuple[float, float, float, float]) -> None:
    sa = src[3]
    if sa <= 0.0:
        return
    da = dst[3]
    out_a = sa + da * (1.0 - sa)
    if out_a <= 1e-6:
        return
    for i in range(3):
        dst[i] = (src[i] * sa + dst[i] * da * (1.0 - sa)) / out_a
    dst[3] = out_a


def generate_icon(output_path: str, size: int = 128) -> None:
    buf = bytearray(size * size * 4)

    for y in range(size):
        for x in range(size):
            # Normalized coords in [-1, 1]
            nx = (x + 0.5) / size * 2.0 - 1.0
            ny = (y + 0.5) / size * 2.0 - 1.0

            col = [0.0, 0.0, 0.0, 0.0]

            # Background rounded square: Warm Espresso Charcoal (#24211E -> #1A1816)
            d_bg = sd_rounded_box(nx, ny, 0.88, 0.88, 0.26)
            bg_alpha = 1.0 - smoothstep(-0.018, 0.018, d_bg)
            if bg_alpha > 0.0:
                t = clamp((nx + ny + 2.0) * 0.25)
                r = 0.12 + 0.05 * (1.0 - t)
                g = 0.11 + 0.045 * (1.0 - t)
                b = 0.10 + 0.04 * (1.0 - t)
                gloss = (1.0 - smoothstep(-0.88, 0.10, ny)) * 0.04
                blend(col, (clamp(r + gloss), clamp(g + gloss), clamp(b + gloss), bg_alpha))

            # Subtle inner warm paper frame
            d_book = sd_rounded_box(nx, ny + 0.03, 0.64, 0.54, 0.11)
            book_a = (1.0 - smoothstep(-0.015, 0.015, d_book)) * 0.07
            if book_a > 0.0:
                blend(col, (0.95, 0.92, 0.86, book_a))

            # Warm Alabaster "A" on left-center
            stroke = 0.062
            d_a1 = sd_segment(nx, ny, -0.44, 0.32, -0.22, -0.34)
            d_a2 = sd_segment(nx, ny, -0.22, -0.34, 0.00, 0.32)
            d_a3 = sd_segment(nx, ny, -0.37, 0.11, -0.07, 0.11)
            d_a = min(d_a1, d_a2, d_a3) - stroke
            a_alpha = 1.0 - smoothstep(-0.016, 0.016, d_a)
            if a_alpha > 0.0:
                blend(col, (0.95, 0.93, 0.89, a_alpha))

            # Muted Terracotta '文' accent on right (#D47958)
            d_r1 = sd_segment(nx, ny, 0.14, -0.22, 0.52, -0.22) - 0.048
            d_r2 = sd_segment(nx, ny, 0.33, -0.36, 0.33, -0.22) - 0.048
            d_r3 = sd_segment(nx, ny, 0.44, -0.20, 0.18, 0.32) - 0.048
            d_r4 = sd_segment(nx, ny, 0.22, -0.10, 0.48, 0.32) - 0.048
            d_zh = min(d_r1, d_r2, d_r3, d_r4)
            zh_alpha = 1.0 - smoothstep(-0.016, 0.016, d_zh)
            if zh_alpha > 0.0:
                blend(col, (0.83, 0.47, 0.34, zh_alpha))

            # Delicate terracotta bottom rule
            d_bar = sd_rounded_box(nx, ny - 0.62, 0.34, 0.035, 0.03)
            bar_a = (1.0 - smoothstep(-0.014, 0.014, d_bar)) * 0.88
            if bar_a > 0.0:
                blend(col, (0.83, 0.47, 0.34, bar_a))

            idx = (y * size + x) * 4
            buf[idx + 0] = int(round(clamp(col[0]) * 255))
            buf[idx + 1] = int(round(clamp(col[1]) * 255))
            buf[idx + 2] = int(round(clamp(col[2]) * 255))
            buf[idx + 3] = int(round(clamp(col[3]) * 255))

    write_png(output_path, size, size, buf)
    print(f"Generated icon: {output_path} ({size}x{size})")


def write_ico_from_png(png_path: str, ico_path: str, size: int = 128) -> None:
    """Wrap a PNG inside a valid Vista+ Windows .ico container (zero dependencies)."""
    with open(png_path, "rb") as f:
        png_bytes = f.read()
    # ICONDIR (6 bytes) + ICONDIRENTRY (16 bytes) + PNG payload
    w_byte = 0 if size >= 256 else size
    h_byte = 0 if size >= 256 else size
    header = struct.pack("<HHH", 0, 1, 1)
    entry = struct.pack("<BBBBHHII", w_byte, h_byte, 0, 0, 1, 32, len(png_bytes), 22)
    os.makedirs(os.path.dirname(ico_path), exist_ok=True)
    with open(ico_path, "wb") as f:
        f.write(header + entry + png_bytes)
    print(f"Generated ICO: {ico_path}")


if __name__ == "__main__":
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    out_png = os.path.join(root, "src", "SoftInk", "Assets", "icon.png")
    out_ico = os.path.join(root, "src", "SoftInk", "Assets", "app.ico")
    generate_icon(out_png)
    write_ico_from_png(out_png, out_ico)
