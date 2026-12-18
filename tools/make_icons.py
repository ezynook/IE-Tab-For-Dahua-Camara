"""Generates the extension PNG icons and app.ico (stdlib only)."""
import math, struct, sys, zlib
from pathlib import Path

BLUE = (26, 95, 180)
WHITE = (255, 255, 255)

def pixel(x, y, n):
    # 4x4 supersampling for smooth edges
    acc = [0, 0, 0, 0]
    for sy in range(4):
        for sx in range(4):
            px = (x + (sx + 0.5) / 4) / n
            py = (y + (sy + 0.5) / 4) / n
            r = 0.2  # rounded-square corner radius
            dx = max(abs(px - 0.5) - (0.5 - r), 0)
            dy = max(abs(py - 0.5) - (0.5 - r), 0)
            if math.hypot(dx, dy) > r:
                continue
            d = math.hypot(px - 0.5, py - 0.5)
            col = WHITE if 0.20 <= d <= 0.32 else BLUE
            if d < 0.10:
                col = WHITE
            acc[0] += col[0]; acc[1] += col[1]; acc[2] += col[2]; acc[3] += 255
    return tuple(int(v / 16) if i < 3 and acc[3] else int(v / 16) for i, v in enumerate(acc)) if acc[3] else (0, 0, 0, 0)

def rgba(n):
    rows = []
    for y in range(n):
        row = bytearray()
        for x in range(n):
            r, g, b, a = pixel(x, y, n)
            if a:
                k = 255 / a * (a / 255)  # colours already averaged over covered samples only
                cov = a  # alpha = coverage
                cnt = cov * 16 / 255
                r, g, b = (int(c * 16 / cnt) if cnt else 0 for c in (r, g, b))
            row += bytes((min(r, 255), min(g, 255), min(b, 255), a))
        rows.append(bytes(row))
    return rows

def png(n):
    raw = b"".join(b"\x00" + r for r in rgba(n))
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", n, n, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))

root = Path(sys.argv[1])
for n in (16, 48, 128):
    (root / "extension" / "icons" / f"{n}.png").write_bytes(png(n))

sizes = (16, 32, 48, 256)
images = [png(n) for n in sizes]
header = struct.pack("<HHH", 0, 1, len(sizes))
offset = 6 + 16 * len(sizes)
entries = b""
for n, data in zip(sizes, images):
    entries += struct.pack("<BBBBHHII", n % 256, n % 256, 0, 0, 1, 32, len(data), offset)
    offset += len(data)
(root / "app" / "app.ico").write_bytes(header + entries + b"".join(images))
print("ok")
