"""Check an extraction against a map's own weight files. Part of FS25 Weight Extractor, by MARVVV. Needs numpy and Pillow.

A map's <map>.i3d.terrain.lod.type.cache holds the same paint as its weight PNGs, so extracting that file must give
back the map's weight files, pixel for pixel. This compares every layer and checks the PNGs are 8-bit greyscale.

    python -I compare_with_map.py <map.i3d> <extracted folder> [--game-dir <FS25 install>] [--scale N]
"""
import argparse
import re
import sys
from pathlib import Path

import numpy as np
from PIL import Image

Image.MAX_IMAGE_PIXELS = None
GAME_DIRS = [Path(p) for p in (
    "C:/Program Files (x86)/Steam/steamapps/common/Farming Simulator 25",
    "C:/Program Files/Steam/steamapps/common/Farming Simulator 25",
    "C:/Program Files/Epic Games/FarmingSimulator25",
    "C:/Program Files (x86)/Farming Simulator 2025",
)]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("i3d", type=Path)
    ap.add_argument("out", type=Path)
    ap.add_argument("--game-dir", type=Path, default=None,
                    help="the FS25 install folder; needed when the map's layers come from $data (the base maps)")
    ap.add_argument("--scale", type=int, default=1, help="the extraction is this many times larger than the map's files")
    args = ap.parse_args()
    text = args.i3d.read_bytes().decode("iso-8859-1")
    files = dict(re.findall(r'<File fileId="(\d+)" filename="([^"]+)"', text))
    a, b = text.find("<Layers"), text.find("</Layers>")
    layers = re.findall(r'<Layer name="([^"]+)"[^>]*?weightMapId="(\d+)"', text[a:b])
    bad, total, texels = [], np.zeros(1), 0
    for index, (name, fid) in enumerate(layers):
        ref = files[fid]
        if ref.startswith("$data/"):
            game = args.game_dir or next((g for g in GAME_DIRS if (g / "data").is_dir()), None)
            if game is None:
                sys.exit("%s comes from the game's data folder: give the FS25 install with --game-dir" % ref)
            src = game / "data" / ref[6:]
        else:
            src = args.i3d.parent / ref
        got_path = args.out / Path(ref).name
        if not got_path.is_file():
            bad.append("%s: not written" % got_path.name)
            continue
        im = Image.open(got_path)
        if im.mode != "L" or im.info.get("interlace"):
            bad.append("%s: mode %s, not 8-bit greyscale" % (got_path.name, im.mode))
        got = np.asarray(im)
        want = np.asarray(Image.open(src).convert("L"))
        if args.scale > 1:
            want = np.repeat(np.repeat(want, args.scale, axis=0), args.scale, axis=1)
        if got.shape != want.shape:
            bad.append("%s: %s, the map's is %s" % (got_path.name, got.shape, want.shape))
            continue
        diff = int((got != want).sum())
        if diff:
            bad.append("%s (layer %d %s): %d texels differ" % (got_path.name, index, name, diff))
        total = total + got.astype(np.uint16) if total.shape != (1,) else got.astype(np.uint16)
        texels = got.size
    if total.shape != (1,) and int((total != 255).sum()):
        bad.append("%d texels do not hold exactly one layer" % int((total != 255).sum()))
    print("%s: %d layers, %d texels each" % (args.i3d.name, len(layers), texels))
    for line in bad:
        print("  FAIL " + line)
    print("  IDENTICAL to the map's weight files" if not bad else "  %d problems" % len(bad))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
