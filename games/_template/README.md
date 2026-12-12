# games/_template

The starting point of a new game: `scripts/new_game.sh <folder> <id> <titleId>` copies it to `games/<folder>/`.
Then follow [docs/porting.md](../../docs/porting.md).

## game.json

| Key | Needed | What |
|---|---|---|
| `id` | yes | Short name, lower case: the NRO (`<id>.nro`) and the SD card folders (`sd:/switch/<id>/`, `<id>-log.txt`). End it in `-nx`. |
| `name` | yes | The game's full name: the NRO's title and the preparation's messages. |
| `titleId` | yes | The package's title ID, 8 hex digits: the folder name above the package (`58410A21`). |
| `contentType` | yes | The folder the package is in, under the title ID: `000D0000` for Xbox Live Arcade. |
| `xex` | no | The XEX stub holding the .NET assembly, in the package's root. Default `game.exe.xex`. |
| `assembly` | yes | The file name the relinked game is written as, without `.dll`. Usually the game's own (`reports/refs.md` after `prepare.sh` shows it). |
| `assemblyName` | no | The assembly's own name in its metadata, when it is not `assembly` (The Dishwasher's file `DishwasherGame` is assembly `game`). Used for the full build's LLVM step. |
| `audioGainDb` | no | One gain for all wave banks, in dB, or `"auto"` (default): as much as the loudest bank needs to fit 16 bits. Once you know it, write the number `prepare.sh` reports (`reports/audio.json`): it saves a pass over every bank on the Switch. |
| `effectDirs` | no | Folders whose `.xnb` files are effects (`["Content/fx/"]`). Without it, the Switch checks every `.xnb`. `prepare.sh` lists them in `reports/effects.txt`. |
| `author` | no | The NRO's author. |
| `version` | no | The NRO's version. Default `0.1.0`. |

## Other files

- `relink-expected.txt`: the calls XnaRelink must rewrite, with their counts. `scripts/build_full.sh` drafts it
  (`<work>/reports/relink-expected.txt`) when the game has none. With it, a package of another version (other counts)
  is refused instead of half-working.
- `icon.py`: draws the release NRO's icon: `python3 icon.py <out.png>`, 256x256, your own art, nothing from the game.
  Without it, `engine/nx/make_icon.py` draws the id and name.
- `docs/`: your notes.
