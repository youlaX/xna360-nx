# xna360-nx

Xbox 360 games written in C# with XNA 3.1 (Xbox Live Arcade) on the Nintendo Switch as homebrew, from **your own
copy** of each game.

**This repository contains no game files and nothing made from them, and neither do the release NROs it builds.**
Each game is prepared on your Switch, from your own package, the first time you start it.

## Games

| Game | Folder | NRO | State |
|---|---|---|---|
| The Dishwasher: Vampire Smile (Ska Studios, 2011) | [games/dishwasher](games/dishwasher) | `dishwasher-nx.nro` | Plays on hardware (personal build); release v0.1.0 is a pre-release |

How to play a game: its folder's README. Releases: [Releases](../../releases).

## Playing (every game)

You need a Switch running custom firmware, and your own Xbox 360 package of the game: the file inside its
`<title ID>\<content type>` folder (for example `58410A21\000D0000`).

1. Copy `<id>.nro` to `sd:/switch/`.
2. Copy your package into `sd:/switch/<id>/` (the file, or its whole title ID folder).
3. Start it from the Homebrew Menu in full-application mode: hold R while starting any game.

The first start prepares the game on the SD card, on a text screen (a few minutes), then starts again by itself.
After that it goes straight to the game. The prepared game is in `sd:/switch/<id>/game/`, saves in
`sd:/switch/<id>/save/`, the log in `sd:/switch/<id>-log.txt`. To prepare again, delete the `game` folder.

## How it works

XNA games are .NET bytecode, not PowerPC, so the static recompilation behind other Xbox 360 ports does not apply
([why](games/dishwasher/docs/ultimate-base-compatibility-log.md)). This engine runs the game's own .NET code on
[FNA](https://github.com/FNA-XNA/FNA), and on the Switch on Mono through the toolchain of
[terrabuilder-nx](https://github.com/JohnUzoka/terrabuilder-nx). On the device, the preparation (`engine/XnaNx`):

- finds the package by its title ID, unpacks the STFS container and takes the game's assembly out of its XEX stub;
- relinks it from XNA 3.1 to FNA and `Xna31Compat` (XNA 3.1-only calls, offline Xbox Live, storage);
- ports the Xbox effects by translating their Xenos microcode to Direct3D 9 `ps_3_0`;
- rebuilds the XMA sound banks as MS-ADPCM, which FAudio plays on the Switch;
- converts the WMV videos to Ogg Theora.

The game's code then runs in Mono's interpreter: nothing compiled from it can ship. Everything else (FNA, the compat
layer, the preparation) is compiled ahead of time into the NRO, which is the same for every game except for its
`game.json`, name and icon.

## Adding a game

A game is a folder in `games/` with a `game.json` (its id, title ID, assembly name...), and, once it works, a
`relink-expected.txt` and an `icon.py`. Most of the work is finding what the game needs that the engine does not do
yet. Step by step: [docs/porting.md](docs/porting.md). Start from [games/_template](games/_template).

## Building

On Linux, with Docker or Podman, and these checkouts: [FNA](https://github.com/FNA-XNA/FNA) (26.12),
[terrabuilder-nx](https://github.com/JohnUzoka/terrabuilder-nx) and its prebuilt toolchain release (which also
provides the .NET 9 SDK), and [renut_nx_ultimate_base](https://github.com/ChanseyIsTheBest/renut_nx_ultimate_base)
(its ReXGlue SDK holds the Xenos shader disassembler).

- A release, with no game file at all:
  `scripts/build_release.sh games/<game> <FNA> <terrabuilder-nx> <toolchain> <renut_nx_ultimate_base> <out_dir>`
- On a PC, from your package: `scripts/prepare.sh games/<game> <package> <work_dir> <renut_nx_ultimate_base>`, then
  `scripts/test_desktop.sh` (checks the on-device preparation against it and plays the game on the desktop) and
  `scripts/build_full.sh` (the desktop game folder and a personal NRO with your game inside: never share it).

## Layout

- `engine/xna360/`: tools for any XNA game on the Xbox 360: package, XEX and XNB readers, XACT XMA conversion,
  the Xenos-to-`ps_3_0` effect translator with its CPU cross-check, an API survey against FNA, and three .NET
  projects: `Xna31Compat`, `XnaRelink` and `XnaLauncher` (desktop, with a scripted virtual pad for testing).
- `engine/XnaNx/`: the on-device preparation and the entry point of every release NRO.
- `engine/nx/`: the Switch build (`build_nro.py`), the generators that edit terrabuilder-nx's launcher and AOT
  scripts at build time, the FNA patch for the Switch, the default icon and the native helper (`native/`: FFmpeg,
  Theora/Vorbis, the Xenos disassembler, file and console functions).
- `games/<game>/`: one folder per game: `game.json`, `relink-expected.txt`, `icon.py`, its notes.
- `scripts/`: `prepare.sh`, `test_desktop.sh`, `build_full.sh`, `build_release.sh`, `new_game.sh`.
- `docs/`: [porting a new game](docs/porting.md), [next steps](docs/CONTINUE.md).

## Credits and licenses

- The games belong to their makers: bring your own copy. Ska Studios: The Dishwasher: Vampire Smile.
- [FNA](https://github.com/FNA-XNA/FNA), FNA3D, FAudio, Theorafile (Ethan Lee and contributors); `fna-switch.patch`
  is a patch to FNA and stays under FNA's Ms-PL.
- [terrabuilder-nx](https://github.com/JohnUzoka/terrabuilder-nx) (JohnUzoka): the Switch toolchain, launcher and
  build scripts this engine builds on. Used from your checkout; this repository holds only its edits to them.
- [mono-nx](https://github.com/exelix11/mono-nx) (exelix11), .NET's runtime and Mono, Mono.Cecil (Jb Evain).
- [renut_nx_ultimate_base](https://github.com/ChanseyIsTheBest/renut_nx_ultimate_base) (ChanseyIsTheBest), and its
  ReXGlue SDK (Tom Clay, BSD-3-Clause, derived from [Xenia](https://xenia.jp)): the Xenos disassembler, compiled into
  the NRO.
- The LZX decoder (libmspack, Stuart Caie; Ali Scissons; FNA): MS-PL/LGPL, see `engine/xna360/LzxDecoder-LICENSE.txt`.
- FFmpeg, libtheora, libvorbis, libogg (devkitPro portlibs), linked into the NRO under their licenses.
- devkitPro, libnx, Atmosphère.

This repository is under the [GNU GPL v3](LICENSE), except where a file says otherwise. Not affiliated with Microsoft
or with any game's makers.

By youla.
