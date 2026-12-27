#!/usr/bin/env python3
"""Build a local r2modman package from an original H3MP DLL and the compiled extension."""

import argparse
import json
import os
import struct
import zlib
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile


def png_chunk(kind, data):
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))


def icon_png():
    rows = bytearray()
    for y in range(256):
        rows.append(0)
        for x in range(256):
            beam = abs(y - (220 - 3 * x // 4)) < 3 and 24 <= x <= 232
            rows.extend((255, 54, 54) if beam else (23, 31, 41))
    header = struct.pack(">IIBBBBB", 256, 256, 8, 2, 0, 0, 0)
    return (b"\x89PNG\r\n\x1a\n" + png_chunk(b"IHDR", header) +
            png_chunk(b"IDAT", zlib.compress(bytes(rows), 9)) + png_chunk(b"IEND", b""))


parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument(
    "--h3mp-dll",
    default=os.environ.get("H3MP_ORIGINAL_ASSEMBLY"),
    help="path to the original H3MP.dll",
)
parser.add_argument(
    "--side-mod-dll",
    default=os.environ.get("H3MP_SIDE_MOD_ASSEMBLY"),
    help="path to the rebuilt H3MPV2 side-mod DLL",
)
parser.add_argument(
    "--open-nat-dll",
    default=str(Path.home() / ".nuget/packages/open.nat/2.1.0/lib/net35/Open.Nat.dll"),
)
args = parser.parse_args()

project = Path(__file__).resolve().parent
repo = project.parents[1]
original_h3mp = Path(args.h3mp_dll) if args.h3mp_dll else None
side_mod = Path(args.side_mod_dll) if args.side_mod_dll else project / "bin/Release/H3MP.dll"
laser_sync = repo / "src/H3MP.LaserSync/bin/Release/net35/H3MP.LaserSync.dll"
open_nat = Path(args.open_nat_dll)
threading = open_nat.with_name("System.Threading.dll")
manifest = json.loads((project / "manifest.json").read_text(encoding="utf-8"))
output = repo / "artifacts" / (manifest["name"] + "-" + manifest["version_number"] + ".zip")

for label, path in (
    ("original H3MP assembly", original_h3mp),
    ("rebuilt H3MP side-mod assembly", side_mod),
    ("built H3MP laser/password extension", laser_sync),
    ("Open.NAT dependency", open_nat),
    ("System.Threading dependency", threading),
):
    if path is None or not path.is_file():
        raise SystemExit(f"Missing {label}: {path or 'pass --h3mp-dll/--side-mod-dll'}")

output.parent.mkdir(parents=True, exist_ok=True)
with ZipFile(output, "w", ZIP_DEFLATED) as package:
    package.write(project / "manifest.json", "manifest.json")
    package.write(project / "PACKAGE-README.md", "README.md")
    package.write(project / "LICENSE.md", "LICENSE.md")
    package.writestr("icon.png", icon_png())
    package.write(original_h3mp, "BepInEx/plugins/H3MP/H3MP.dll")
    package.write(side_mod, "BepInEx/plugins/H3MP/H3MP.SideMod.dll")
    package.write(laser_sync, "BepInEx/plugins/H3MP/H3MP.LaserSync.dll")
    package.write(open_nat, "BepInEx/plugins/H3MP/Open.Nat.dll")
    package.write(threading, "BepInEx/plugins/H3MP/System.Threading.dll")

print(output)
