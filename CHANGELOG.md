# Changelog

## 1.0 (29 November 2026)

First release.

- Turns a savegame's `terrain.lod.type.cache` back into the map's `*_weight.png` files.
- Finds a mod map's i3d by itself, from the mod folder or the mod's zip; numbered output without an i3d.
- Optional copy of the save's height map as `dem.png`.
- Scales the output to the size of the map's own weight files.
- Window with drag and drop and a dark mode; `--cli` for scripts; a plain-Python script that does the same job.
