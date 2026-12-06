#!/usr/bin/env python3
"""Package the built client plugin for r2modman's local mod import."""

import json
import struct
import zlib
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile


def png_chunk(kind, data):
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))


def icon():
    rows = bytearray()
    for y in range(256):
        rows.append(0)
        for x in range(256):
            beam = abs(y - (220 - 3 * x // 4)) < 3 and 24 <= x <= 232
            rows.extend((255, 54, 54) if beam else (23, 31, 41))
    header = struct.pack(">IIBBBBB", 256, 256, 8, 2, 0, 0, 0)
    return (b"\x89PNG\r\n\x1a\n" + png_chunk(b"IHDR", header) +
            png_chunk(b"IDAT", zlib.compress(bytes(rows), 9)) + png_chunk(b"IEND", b""))


project = Path(__file__).resolve().parent
assembly = project / "bin/Release/net35/H3MP.LaserSync.dll"
manifest = json.loads((project / "manifest.json").read_text(encoding="utf-8"))
output = project.parents[1] / "artifacts" / (
    manifest["name"] + "-" + manifest["version_number"] + ".zip"
)
if not assembly.is_file():
    raise SystemExit("Build the release plugin before packaging: " + str(assembly))
output.parent.mkdir(parents=True, exist_ok=True)
with ZipFile(output, "w", ZIP_DEFLATED) as package:
    package.write(assembly, "plugins/H3MP.LaserSync.dll")
    package.write(project / "manifest.json", "manifest.json")
    package.write(project / "README.md", "README.md")
    package.writestr("icon.png", icon())
print(output)
