"""Bake the recent shelf's smooth black-to-library backdrop, without runtime effects."""
import random
import struct
import zlib
from pathlib import Path

size = 1024
random.seed(41)

def smooth(value):
    t = max(0.0, min(1.0, value))
    return t * t * t * (t * (t * 6 - 15) + 10)

rows = bytearray()
for y in range(size):
    rows.append(0)
    v = y / (size - 1)
    for x in range(size):
        u = x / (size - 1)
        # A genuinely black central stage, with long, flat-ended edge fades.
        side = smooth((abs(u - .5) - .34) / .16)
        top = 1 - smooth(v / .16)
        bottom = smooth((v - .60) / .40)
        blend = 1 - (1 - side) * (1 - top) * (1 - bottom)
        # Subtle fixed dithering avoids visible 8-bit contour bands. Pure black
        # and the exact library-grey boundary stay untouched.
        noise = (random.random() - .5) * .85 if 0 < blend < 1 else 0
        rows.extend(max(0, min(255, round(c * blend + noise))) for c in (36, 41, 48))

def chunk(kind, data):
    return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))

png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', size, size, 8, 2, 0, 0, 0))
png += chunk(b'IDAT', zlib.compress(rows, 9)) + chunk(b'IEND', b'')
target = Path(__file__).resolve().parents[2] / 'dotnet/RetroHub.App/Resources/Raw/recent-media/backdrop.png'
target.write_bytes(png)
print(f'Baked {size}x{size} recent backdrop: {len(png):,} bytes')
