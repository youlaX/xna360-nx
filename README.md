# dishwasher-nx

The Dishwasher: Vampire Smile (Ska Studios, Xbox Live Arcade, 2011) on the Nintendo Switch as homebrew, made from
**your own copy** of the Xbox 360 game. Work in progress: nothing runs yet.

The game is written in C# with Microsoft XNA 3.1. Its code is .NET bytecode, not PowerPC, so the static
recompilation behind other Xbox 360 ports (ReXGlue, Renut) does not apply
([why](docs/ultimate-base-compatibility-log.md)). This port instead runs the game's own .NET code on
[FNA](https://github.com/FNA-XNA/FNA), and on the Switch through the Mono ahead-of-time toolchain of
[terrabuilder-nx](https://github.com/JohnUzoka/terrabuilder-nx).

**This repository contains no game files and nothing made from them.** Everything game-derived is produced locally
from your package and stays out of git.

## Status

| Part | State |
|---|---|
| Package survey | Done ([findings](docs/findings.md)) |
| Content for FNA: textures, video | Done: textures load as they are; the trailer is converted to Theora |
| Audio: XMA wave banks to MS-ADPCM/PCM | Done and verified |
| API survey: XNA 3.1 bridges, Xbox Live stubs | Done |
| Effects: 17 disassembled | Done; HLSL rewrites to do |
| Relink tool, compat layer, stubs, launcher | Written, not compiled yet ([orders](docs/CONTINUE.md)) |
| Desktop prototype | To do |
| Switch build and hardware tests | To do |

## Layout

- `scripts/prepare.sh`: from your package to everything the port needs, in a work folder outside the repo.
- `tools/xna360/`: tools for any XNA game on the Xbox 360 (package and XEX readers, the assembly out of its stub, an
  LZX XNB unpacker, XACT XMA-to-ADPCM conversion and verification, WMV to Theora, an API survey against FNA, a Xenos
  effect disassembler), and three .NET projects: `Xna31Compat` (XNA 3.1 bridges and offline Xbox Live and storage),
  `XnaRelink` (rewrites the game to target FNA and that layer) and `XnaLauncher` (runs it on desktop).
- `tools/dishwasher/`: parts for this game only: the expected relink counts so far.
- `docs/`: [notes](docs/dishwasher-notes.md), [findings](docs/findings.md), [next orders](docs/CONTINUE.md).

## Credits

- Ska Studios: The Dishwasher: Vampire Smile. Bring your own copy.
- ChanseyIsTheBest: renut_nx_ultimate_base, which this project started from. `stfs_extract.py` and `xex_info.py` come
  from it, and `xenos_disasm` builds against its ReXGlue sdk (Xenia's shader code).
- FNA-XNA: FNA and FAudio. `xnb_unpack.c` ports FNA's LzxDecoder (Stuart Caie, Ali Scissons; MS-PL/LGPL, see
  `tools/xna360/LzxDecoder-LICENSE.txt`).
- John Uzoka: terrabuilder-nx; exelix11: mono-nx.
- 0x0ade: XnaToFna.

License: GPL-3.0 (see LICENSE), except `tools/xna360/xnb_unpack.c`, which keeps its MS-PL/LGPL dual license.
