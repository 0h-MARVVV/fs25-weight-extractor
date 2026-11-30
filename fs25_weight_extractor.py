#!/usr/bin/env python3
"""FS25 Weight Extractor (script version), by MARVVV.

Farming Simulator 25 keeps the terrain paint of a savegame in terrain.lod.type.cache, not in weight PNGs.
This turns that file back into the map's *_weight.png files (8-bit greyscale, one per terrain layer).

Needs only Python 3.6 or later: no extra packages. Works on Windows, Linux and macOS.

    python fs25_weight_extractor.py <savegame folder or .cache file> --out <folder> [--i3d <map.i3d>] [--heightmap]

    --i3d        the map's i3d, for the layer names. Without it the files are numbered: layer000_weight.png is the
                 first <Layer> of the map's i3d, and so on.
    --heightmap  also copy the save's terrain.heightmap.png as dem.png (for ground sculpted in game)

File format (little-endian): magic 66 AC DC 10, uint32 version (1), uint32 size, then size x size texels of 2 bytes,
rows from the top. Byte 0 is the painted layer: its index, from 0, in <Layer> order inside the i3d's <Layers>.
Byte 1 is not paint and is ignored: it names the ground overlay drawn on top (255 = none; for field ground such as
cultivated or sown it is an index into the i3d's <OverlayLayer> list).
"""
import argparse
import os
import re
import shutil
import struct
import sys
import zlib

VERSION = "1.0"
MAGIC = 0x10DCAC66


class ExtractError(Exception):
    pass


def read_cache(path):
    """-> (size, layer index of every texel as bytes)."""
    with open(path, "rb") as f:
        raw = f.read()
    if len(raw) < 12 or struct.unpack_from("<I", raw, 0)[0] != MAGIC:
        raise ExtractError("%s is not a terrain.lod.type.cache (wrong first bytes)." % os.path.basename(path))
    version, size = struct.unpack_from("<II", raw, 4)
    if version != 1 or not 1 <= size <= 16384 or len(raw) != 12 + size * size * 2:
        raise ExtractError("%s has a layout this tool does not know (version %d, size %d, %d bytes). Nothing was written."
                           % (os.path.basename(path), version, size, len(raw)))
    return size, raw[12::2]


def attr(tag, name):
    m = re.search(r'\s%s\s*=\s*"([^"]*)"' % name, tag)
    return m.group(1) if m else None


def read_layers(i3d_path):
    """The terrain layers of a map i3d, in the order the paint file counts them: [(layer name, output file name)]."""
    with open(i3d_path, "rb") as f:
        text = f.read().decode("iso-8859-1")
    a, b = text.find("<Layers"), text.find("</Layers>")
    if a < 0 or b < a:
        raise ExtractError("No terrain <Layers> in %s. Pick the map's own i3d (the one with the terrain)." % i3d_path)
    files = {}
    for tag in re.findall(r"<File\s[^>]*>", text):
        if attr(tag, "fileId") is not None and attr(tag, "filename") is not None:
            files[attr(tag, "fileId")] = attr(tag, "filename")
    layers, used = [], set()
    for tag in re.findall(r"<Layer\s[^>]*>", text[a:b]):
        name = attr(tag, "name") or "layer%03d" % len(layers)
        ref = files.get(attr(tag, "weightMapId"))
        fn = os.path.basename(ref.replace("\\", "/")) if ref else name + "_weight.png"
        if not fn.lower().endswith(".png"):
            fn = os.path.splitext(fn)[0] + ".png"
        if fn.lower() in used:
            fn = "%s_%03d.png" % (os.path.splitext(fn)[0], len(layers))
        used.add(fn.lower())
        layers.append((name, fn))
    if not layers:
        raise ExtractError("The map i3d lists no terrain layers.")
    return layers


def png_grey8(size, pixels):
    """An 8-bit greyscale PNG of size x size from one byte per pixel."""
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    rows = b"".join(b"\x00" + pixels[y * size:(y + 1) * size] for y in range(size))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 0, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(rows, 6)) + chunk(b"IEND", b""))


def extract(source, out_dir, i3d=None, heightmap=False, log=print):
    cache = os.path.join(source, "terrain.lod.type.cache") if os.path.isdir(source) else source
    if not os.path.isfile(cache):
        raise ExtractError("There is no terrain.lod.type.cache in that folder. Pick a savegame folder that has been saved at least once."
                           if os.path.isdir(source) else "File not found: %s" % source)
    size, idx = read_cache(cache)
    highest = max(idx)
    log("Paint file: %s, %d x %d texels, layers 0 to %d in use" % (os.path.basename(cache), size, size, highest))
    if i3d:
        layers = read_layers(i3d)
        log("Map: %s, %d terrain layers" % (os.path.basename(i3d), len(layers)))
        if highest >= len(layers):
            raise ExtractError("The save paints layer number %d, but this map has only %d layers (0 to %d). That is not the map "
                               "this save was played on. Nothing was written." % (highest, len(layers), len(layers) - 1))
    else:
        layers = [("layer%03d" % i, "layer%03d_weight.png" % i) for i in range(highest + 1)]
        log("No map i3d given: the files are numbered (layer000_weight.png = the first <Layer> of the map's i3d, and so on).")
    os.makedirs(out_dir, exist_ok=True)
    report = ["FS25 Weight Extractor %s (script)" % VERSION, "Paint file: %s (%d x %d)" % (os.path.basename(cache), size, size),
              "Map i3d:    %s" % (os.path.basename(i3d) if i3d else "(none given)"), "", "index  texels      share   file"]
    painted = 0
    for index, (name, fn) in enumerate(layers):
        table = bytearray(256)
        table[index] = 255
        mask = idx.translate(bytes(table))          # 255 where the texel holds this layer, else 0
        texels = mask.count(b"\xff")
        painted += texels > 0
        with open(os.path.join(out_dir, fn), "wb") as f:
            f.write(png_grey8(size, mask))
        report.append("%5d  %10d  %6.2f %%  %s" % (index, texels, 100.0 * texels / len(idx), fn))
    copied = False
    if heightmap:
        hm = os.path.join(os.path.dirname(cache), "terrain.heightmap.png")
        if os.path.isfile(hm):
            shutil.copyfile(hm, os.path.join(out_dir, "dem.png"))
            copied = True
        else:
            log("No terrain.heightmap.png next to the paint file: height map not copied.")
    with open(os.path.join(out_dir, "extraction_report.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(report) + "\n")
    log("Wrote %d weight files (%d of the layers are painted somewhere), %d x %d px%s." % (
        len(layers), painted, size, size, ", and dem.png" if copied else ""))
    log("Folder: %s" % out_dir)
    return len(layers)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("source", help="a savegame folder, or a terrain.lod.type.cache file")
    ap.add_argument("--out", required=True, help="folder for the weight files")
    ap.add_argument("--i3d", help="the map's i3d")
    ap.add_argument("--heightmap", action="store_true", help="also copy terrain.heightmap.png as dem.png")
    args = ap.parse_args()
    try:
        extract(args.source, args.out, args.i3d, args.heightmap)
    except ExtractError as e:
        print("STOPPED: %s" % e)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
