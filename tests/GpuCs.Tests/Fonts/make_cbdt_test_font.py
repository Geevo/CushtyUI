#!/usr/bin/env python3
"""Builds CbdtTest.ttf: a minimal colour-bitmap (CBDT/CBLC) font for the tests, with no outlines.

Glyph 1 maps to U+1F600 and has two strikes:
  32 ppem: 32x32, left half opaque red, right half opaque blue;
  64 ppem: 64x64, opaque green.
Run with: python3 -I make_cbdt_test_font.py  (writes CbdtTest.ttf next to this script).
"""
import os, struct, zlib

def png(w, h, pixel):
    raw = b''.join(b'\0' + b''.join(bytes(pixel(x, y)) for x in range(w)) for y in range(h))
    def chunk(t, d): return struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b''))

UPEM, ASC, DESC = 2048, 1638, -410
strikes = [
    (32, png(32, 32, lambda x, y: (255, 0, 0, 255) if x < 16 else (0, 0, 255, 255))),
    (64, png(64, 64, lambda x, y: (0, 255, 0, 255))),
]

# CBDT: header, then one format-17 record per strike (small metrics, length, PNG).
cbdt = bytearray(struct.pack('>HH', 3, 0))
offsets = []
for ppem, data in strikes:
    offsets.append(len(cbdt))
    # height, width, bearingX, bearingY, advance
    cbdt += struct.pack('>BBbbB', ppem, ppem, 0, int(ppem * 0.8), ppem) + struct.pack('>I', len(data)) + data
ends = offsets[1:] + [len(cbdt)]

# CBLC: header, BitmapSize records, then per strike an IndexSubTableArray (1 entry) + IndexSubTable format 1.
n = len(strikes)
cblc = bytearray(struct.pack('>HHI', 3, 0, n))
size_records = bytearray()
subtables = bytearray()
base = 8 + 48 * n
for i, (ppem, data) in enumerate(strikes):
    array_off = base + len(subtables)
    sub = struct.pack('>HHI', 1, 1, 8)                    # glyphs 1..1, subtable 8 bytes after the array
    sub += struct.pack('>HHI', 1, 17, offsets[i])         # index format 1, image format 17, data offset
    sub += struct.pack('>II', 0, ends[i] - offsets[i])    # sbit offsets for glyphs 1..2 (end)
    subtables += sub
    line = struct.pack('>bbBbbbbbbbbb', int(ppem * 0.8), -int(ppem * 0.2), ppem, 1, 0, 0, 0, 0, 0, 0, 0, 0)
    size_records += struct.pack('>IIII', array_off, len(sub), 1, 0) + line + line
    size_records += struct.pack('>HHBBBb', 1, 1, ppem, ppem, 32, 1)
cblc += size_records + subtables

head = struct.pack('>HHiIIHHqqhhhhHHhhh', 1, 0, 0x10000, 0, 0x5F0F3CF5, 0x000B, UPEM, 0, 0,
                   0, DESC, UPEM, ASC, 0, 8, 2, 0, 0)
hhea = struct.pack('>HHhhhHhhhhhhhhhhhH', 1, 0, ASC, DESC, 0, UPEM, 0, 0, UPEM, 1, 0, 0, 0, 0, 0, 0, 0, 2)
maxp = struct.pack('>IH', 0x00005000, 2)
hmtx = struct.pack('>HhHh', UPEM // 2, 0, UPEM, 0)
post = struct.pack('>IihhIIIII', 0x00030000, 0, -100, 50, 0, 0, 0, 0, 0)
# cmap: format 12, platform 3 encoding 10, one group U+1F600 -> glyph 1.
fmt12 = struct.pack('>HHIII', 12, 0, 16 + 12, 0, 1) + struct.pack('>III', 0x1F600, 0x1F600, 1)
cmap = struct.pack('>HH', 0, 1) + struct.pack('>HHI', 3, 10, 12) + fmt12
os2 = struct.pack('>HhHHHhhhhhhhhhhh10sIIII4sHHHhhhHH', 4, UPEM // 2, 400, 5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                  b'\0' * 10, 0, 0, 0, 0, b'NONE', 0x40, 0xFFFF, 0xFFFF, ASC, DESC, 0, ASC, -DESC) + b'\0' * 18
def name_table():
    recs = [(1, 'CBDT Test'), (2, 'Regular'), (4, 'CBDT Test'), (6, 'CBDTTest')]
    data = bytearray(); out = bytearray()
    for nid, s in recs:
        b = s.encode('utf-16-be')
        out += struct.pack('>HHHHHH', 3, 1, 0x409, nid, len(b), len(data)); data += b
    return struct.pack('>HHH', 0, len(recs), 6 + 12 * len(recs)) + out + data

tables = {b'CBDT': bytes(cbdt), b'CBLC': bytes(cblc), b'OS/2': os2, b'cmap': cmap, b'head': head, b'hhea': hhea,
          b'hmtx': hmtx, b'maxp': maxp, b'name': name_table(), b'post': post}

def checksum(d):
    d = d + b'\0' * (-len(d) % 4)
    return sum(struct.unpack('>%dI' % (len(d) // 4), d)) & 0xffffffff

tags = sorted(tables)
num = len(tags)
es = max(i for i in range(8) if 2 ** i <= num)
out = bytearray(struct.pack('>IHHHH', 0x00010000, num, 16 * 2 ** es, es, 16 * num - 16 * 2 ** es))
offset = 12 + 16 * num
body = bytearray()
for t in tags:
    d = tables[t]
    out += struct.pack('>4sIII', t, checksum(d), offset + len(body), len(d))
    body += d + b'\0' * (-len(d) % 4)
font = out + body
adj = (0xB1B0AFBA - checksum(bytes(font))) & 0xffffffff
head_off = struct.unpack('>I', font[12 + 16 * tags.index(b'head') + 8:][:4])[0]
font[head_off + 8:head_off + 12] = struct.pack('>I', adj)
open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'CbdtTest.ttf'), 'wb').write(font)
print(len(font), 'bytes')
