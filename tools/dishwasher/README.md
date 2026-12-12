# tools/dishwasher

Parts for The Dishwasher: Vampire Smile only (the general XNA-on-Xbox tools are in `tools/xna360`).

- `relink-expected.txt`: the calls XnaRelink must rewrite in this game, with their counts.
- `DishwasherNx/`: the release's entry assembly. On the Switch it finds the player's package on the SD card,
  prepares it (STFS, XEX, relink, effects, wave banks, trailer) and then runs the game. `DishwasherNx test <work_dir>`
  checks every step on a PC against `scripts/prepare.sh`'s outputs.
- `nx/`: the Switch build. `build_nro.py` (two variants: `byo`, the release, and `full`, a personal build), the
  generators that edit terrabuilder-nx's launcher and AOT scripts at build time (`make_main.py`, `make_aot.py`),
  the FNA patch for the Switch (`fna-switch.patch`, MS-PL like FNA), the NRO icon (`make_icon.py`) and the native
  helper (`native/`: FFmpeg, Theora/Vorbis, the Xenos disassembler, file and console functions).
- `switch_glyphs.py`: redraws the game's button prompts in Switch style (not used yet).
