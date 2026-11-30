# FS25 Weight Extractor

Turns the terrain paint of a **Farming Simulator 25** savegame back into weight files for your map.

When you paint the ground in game (the landscaping paint tool, or a placeable that paints under itself), the game
doesn't save weight PNGs. It keeps the paint in one file in the savegame folder: `terrain.lod.type.cache`. This tool
reads that file and writes the map's `*_weight.png` files from it: one 8-bit greyscale PNG per terrain layer, 255
where the layer is painted and 0 elsewhere. That's what GIANTS Editor itself writes.

So you can paint in game, with the textures at full quality and your vehicles around you, and bring the result back
into the map.

![FS25 Weight Extractor](docs/window.png)

## Download

Get `FS25_WeightExtractor_v1.0.zip` from [Releases](../../releases). It holds the exe, a README, the Python script
and the source. `SHA256SUMS.txt` next to it lists the checksums.

Needs Windows 10 or 11 (.NET Framework 4.5 or later, which they include). The Python script runs anywhere.

## How to use it

1. Paint in game and **save** the game.
2. Start `FS25WeightExtractor.exe`.
3. Drop the savegame folder on the window (or use Browse). Savegames are in
   `Documents\My Games\FarmingSimulator2025\savegame1`, `savegame2`, ...
4. Map i3d:
   - For a mod map the tool finds it by itself, from the mod folder or from the mod's zip.
   - For a base game map pick it yourself: `<game folder>\data\maps\mapUS\mapUS.i3d` (or mapEU, mapAS).
   - You can leave it empty. The files are then numbered: `layer000_weight.png` is the first `<Layer>` in the map's
     i3d, `layer001` the second, and so on.
5. Press **Extract weight files**. It takes a few seconds.
6. The files are in the output folder, with `extraction_report.txt` listing how much of the map each layer covers.

Tick **Also copy the save's height map** if you sculpted the ground in game too. You get `dem.png`, which is the
savegame's `terrain.heightmap.png` (the same format as a map's height map).

The savegame and the map are only read. Nothing is changed in either.

The window starts dark when Windows is set to dark apps, light otherwise. Tick or untick **Dark mode** at the top
right to change it.

## Putting the files into your map

1. Close GIANTS Editor.
2. Make a backup copy of your map's data folder (where the `*_weight.png` files are).
3. Copy the extracted PNGs into that folder and let them replace the old ones.
   Replace **all** of them, not just the layers you painted: a spot that changed from grass to gravel has to leave
   the grass file too.
4. Open the map in GIANTS Editor, check the paint, and save. The editor rebuilds its terrain cache files when it saves.
5. Start a **new** savegame to see the map's own paint. An old savegame keeps using its own copy.

If the paint in game still looks old in the distance, delete `<map>.i3d.terrain.lod.type.cache` next to the map's
i3d and save the map in the editor once more.

## Good to know

- Use the i3d of the map version the savegame was played on. The paint file only stores layer numbers, so the layers
  must be in the same order. If the save uses a layer number the map doesn't have, the tool stops and says so.
- FS25 holds one layer per spot of ground, so nothing is lost: the weight files come out exactly as the editor would
  save them.
- Fields aren't terrain paint. The cultivated, sown and stubble ground of a field is drawn on top of the paint and
  lives in the density maps, so it isn't in the weight files. The paint under the field is.
- Foliage (grass, bushes) isn't extracted.
- If your map's weight files are a different size from the save's paint, the output is scaled to the map's size.
- Made for and checked with FS25. Savegames of FS22 and FS19 have a file with the same name, but this tool hasn't
  been tested with them.

## "Windows protected your PC"

The exe isn't signed, so SmartScreen may warn the first time: **More info › Run anyway**. If you'd rather not run an
exe, build it yourself from `src/` (below), or use the Python script, which does the same job with plain Python 3:

```
python fs25_weight_extractor.py <savegame folder> --out <folder> --i3d <map.i3d> [--heightmap]
```

The exe also runs without its window:

```
FS25WeightExtractor.exe --cli <savegame folder> --out <folder> [--i3d <map.i3d>] [--heightmap] [--keep-size]
```

## Building from source

`src/Program.cs` is the whole program. `src\build.bat` builds `FS25WeightExtractor.exe` with the C# compiler that is
part of Windows (.NET Framework 4); nothing needs installing.

## How it was checked

A map's own `<map>.i3d.terrain.lod.type.cache` holds the same paint as its weight files. Extracting that file gives
back the map's weight files pixel for pixel on all three FS25 base maps (mapUS, mapEU, mapAS) and on a 4x mod map,
with the exe and with the script. A new savegame's paint file equals its map's weight files on every spot.

You can repeat the check on any map with `tests/compare_with_map.py` (needs numpy and Pillow):

```
FS25WeightExtractor.exe --cli <map folder>\<map>.i3d.terrain.lod.type.cache --i3d <map>.i3d --out <folder>
python tests/compare_with_map.py <map>.i3d <folder> --game-dir "<FS25 install>"
```

## The file format, for tool makers

`terrain.lod.type.cache`, little-endian:

| Bytes | Meaning |
| --- | --- |
| 0-3 | magic `66 AC DC 10` |
| 4-7 | version (1) |
| 8-11 | size (2048 on a standard map, 4096 on the 4x map tested) |
| then | size × size texels of 2 bytes each, rows from the top, same way up as the weight PNGs |

- **Byte 0** of a texel is the painted layer: its index, counted from 0, in `<Layer>` order inside `<Layers>` of the
  map i3d.
- **Byte 1** isn't paint: it's the ground overlay drawn on top, 255 = none. For field ground (cultivated, sown, ...)
  it's an index into the i3d's `<OverlayLayer>` list.

The map's own `<map>.i3d.terrain.lod.type.cache` has the same format.

## Licence

MIT, see [LICENSE](LICENSE). Free to use and to share; credit MARVVV if you pass it on or build on it.

Not affiliated with GIANTS Software.
