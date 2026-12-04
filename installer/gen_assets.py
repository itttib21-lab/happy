#!/usr/bin/env python3
"""Generate installer/app.ico and installer/embedded_mod.zip from Mods/FPSChess4P."""

import io
import os
import pathlib
import struct
import zipfile
import zlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
INST_DIR = ROOT / "installer"
MOD_SRC = ROOT / "Mods" / "FPSChess4P"
EXCLUDED_NAMES = {"user_config.lua", "diagnostic_dump.txt", ".DS_Store", "Thumbs.db"}


def _png_chunk(tag: bytes, data: bytes) -> bytes:
    crc = zlib.crc32(tag + data) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)


def encode_rgba_png(size: int, rgba: bytearray) -> bytes:
    raw = bytearray()
    stride = size * 4
    for y in range(size):
        raw.append(0)  # filter type None
        start = y * stride
        raw.extend(rgba[start : start + stride])
    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    idat = zlib.compress(bytes(raw), 9)
    return (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", ihdr)
        + _png_chunk(b"IDAT", idat)
        + _png_chunk(b"IEND", b"")
    )


def render_icon(size: int) -> bytearray:
    """Render a crisp 4-player cross-chessboard + crosshair emblem as RGBA."""
    buf = bytearray(size * size * 4)

    def blend(x: int, y: int, r: int, g: int, b: int, a: int) -> None:
        if x < 0 or y < 0 or x >= size or y >= size or a <= 0:
            return
        idx = (y * size + x) * 4
        if a == 255 or buf[idx + 3] == 0:
            buf[idx] = r
            buf[idx + 1] = g
            buf[idx + 2] = b
            buf[idx + 3] = a
            return
        fa = a / 255.0
        ba = buf[idx + 3] / 255.0
        oa = fa + ba * (1.0 - fa)
        if oa > 0.0:
            buf[idx] = int((r * fa + buf[idx] * ba * (1.0 - fa)) / oa)
            buf[idx + 1] = int((g * fa + buf[idx + 1] * ba * (1.0 - fa)) / oa)
            buf[idx + 2] = int((b * fa + buf[idx + 2] * ba * (1.0 - fa)) / oa)
            buf[idx + 3] = int(oa * 255.0)

    # Rounded dark-navy badge with subtle vertical gradient and golden rim
    pad = max(1.0, size * 0.04)
    radius = size * 0.22
    rim = max(1.0, size * 0.045)
    half = size * 0.5
    inner_half = half - pad - radius

    for y in range(size):
        fy = y + 0.5
        t = y / max(1, size - 1)
        bg_r = int(20 + 10 * (1.0 - t))
        bg_g = int(27 + 14 * (1.0 - t))
        bg_b = int(45 + 22 * (1.0 - t))
        for x in range(size):
            fx = x + 0.5
            dx = max(0.0, abs(fx - half) - inner_half)
            dy = max(0.0, abs(fy - half) - inner_half)
            dist = (dx * dx + dy * dy) ** 0.5
            edge = radius - dist
            if edge <= -0.5:
                continue
            alpha = 255 if edge >= 0.5 else int((edge + 0.5) * 255)
            if dist > radius - rim:
                blend(x, y, 224, 178, 76, alpha)  # subtle gold border
            else:
                blend(x, y, bg_r, bg_g, bg_b, alpha)

    # 8x8 stylized cross grid (2x2 corners removed, representing the 14x14 4P cross board)
    board_margin = size * 0.16
    board_px = size - board_margin * 2.0
    cells = 8
    cell_px = board_px / cells

    for cy in range(cells):
        for cx in range(cells):
            in_left = cx < 2
            in_right = cx >= 6
            in_top = cy < 2
            in_bottom = cy >= 6
            if (in_left or in_right) and (in_top or in_bottom):
                continue

            light = (cx + cy) % 2 == 0
            # Color the 4 wings by player team colors:
            # Top = Red, Left = Blue, Bottom = White, Right = Charcoal/Amber, Center = Slate board
            if in_top:
                col = (232, 74, 85) if light else (178, 42, 54)
            elif in_bottom:
                col = (244, 246, 250) if light else (196, 204, 218)
            elif in_left:
                col = (72, 152, 245) if light else (42, 102, 188)
            elif in_right:
                col = (94, 104, 122) if light else (46, 52, 66)
            else:
                col = (212, 218, 228) if light else (68, 79, 102)

            x0 = int(round(board_margin + cx * cell_px))
            y0 = int(round(board_margin + cy * cell_px))
            x1 = int(round(board_margin + (cx + 1) * cell_px))
            y1 = int(round(board_margin + (cy + 1) * cell_px))
            for py in range(y0, y1):
                for px in range(x0, x1):
                    blend(px, py, col[0], col[1], col[2], 255)

    # Crisp gold FPS crosshair ring in center
    ring_r = size * 0.165
    ring_w = max(1.0, size * 0.036)
    tick_in = ring_r - ring_w * 0.4
    tick_out = ring_r + size * 0.08
    tick_hw = max(0.75, size * 0.022)
    dot_r = max(1.0, size * 0.032)

    for y in range(size):
        fy = y + 0.5 - half
        for x in range(size):
            fx = x + 0.5 - half
            d = (fx * fx + fy * fy) ** 0.5
            # Outer dark halo for readability over light squares
            if abs(d - ring_r) <= ring_w * 0.95 or d <= dot_r + ring_w * 0.55:
                blend(x, y, 16, 20, 30, 190)
            if (abs(fx) <= tick_hw + 0.8 and tick_in <= abs(fy) <= tick_out + 0.8) or (
                abs(fy) <= tick_hw + 0.8 and tick_in <= abs(fx) <= tick_out + 0.8
            ):
                blend(x, y, 16, 20, 30, 190)

            # Gold crosshair strokes
            if abs(d - ring_r) <= ring_w * 0.52 or d <= dot_r:
                blend(x, y, 250, 204, 82, 255)
            if (abs(fx) <= tick_hw and tick_in <= abs(fy) <= tick_out) or (
                abs(fy) <= tick_hw and tick_in <= abs(fx) <= tick_out
            ):
                blend(x, y, 250, 204, 82, 255)

    return buf


def encode_bmp_ico_entry(size: int, rgba: bytearray) -> bytes:
    """Encode uncompressed 32-bit BGRA DIB + AND mask for classic small ICO sizes."""
    header = struct.pack(
        "<IIIHHIIIIII",
        40,  # biSize
        size,  # biWidth
        size * 2,  # biHeight (XOR + AND)
        1,  # biPlanes
        32,  # biBitCount
        0,  # BI_RGB
        size * size * 4,  # biSizeImage
        0,
        0,
        0,
        0,
    )
    pixels = bytearray()
    for y in range(size - 1, -1, -1):
        for x in range(size):
            i = (y * size + x) * 4
            pixels.extend((rgba[i + 2], rgba[i + 1], rgba[i], rgba[i + 3]))
    row_bytes = ((size + 31) // 32) * 4
    and_mask = bytes(row_bytes * size)
    return header + bytes(pixels) + and_mask


def build_ico(out_path: pathlib.Path) -> None:
    sizes = [16, 32, 48, 256]
    images = []
    for sz in sizes:
        rgba = render_icon(sz)
        if sz == 256:
            images.append((sz, encode_rgba_png(sz, rgba)))
        else:
            images.append((sz, encode_bmp_ico_entry(sz, rgba)))

    buf = io.BytesIO()
    buf.write(struct.pack("<HHH", 0, 1, len(images)))
    offset = 6 + 16 * len(images)
    for sz, data in images:
        dim = 0 if sz >= 256 else sz
        buf.write(struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset))
        offset += len(data)
    for _, data in images:
        buf.write(data)

    out_path.write_bytes(buf.getvalue())
    print(f"[OK] Generated {out_path.relative_to(ROOT)} ({out_path.stat().st_size} bytes)")


def build_embedded_zip(out_path: pathlib.Path) -> None:
    if not MOD_SRC.is_dir():
        raise SystemExit(f"Mod folder not found: {MOD_SRC}")

    files = sorted(
        p
        for p in MOD_SRC.rglob("*")
        if p.is_file() and p.name not in EXCLUDED_NAMES and not p.name.endswith(".log")
    )
    with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        for p in files:
            rel = p.relative_to(ROOT).as_posix()  # "Mods/FPSChess4P/..."
            info = zipfile.ZipInfo(rel, date_time=(2026, 12, 4, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            zf.writestr(info, p.read_bytes())

    print(
        f"[OK] Generated {out_path.relative_to(ROOT)} "
        f"({len(files)} files, {out_path.stat().st_size} bytes)"
    )


def main() -> None:
    INST_DIR.mkdir(parents=True, exist_ok=True)
    build_ico(INST_DIR / "app.ico")
    build_embedded_zip(INST_DIR / "embedded_mod.zip")


if __name__ == "__main__":
    main()
