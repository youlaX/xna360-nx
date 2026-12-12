# dishwasher-nx

The Dishwasher: Vampire Smile (Ska Studios, Xbox Live Arcade, 2011) on the Nintendo Switch as homebrew, from
**your own copy** of the Xbox 360 game.

**This repository contains no game files and nothing made from them, and neither does the NRO it builds.** The game
is prepared on your Switch, from your own package, the first time you start it.

## Playing

You need a Switch running custom firmware, and your own Xbox Live Arcade package of the game: the file inside its
`58410A21\000D0000` folder.

1. Copy `dishwasher-nx.nro` to `sd:/switch/`.
2. Copy your package into `sd:/switch/dishwasher-nx/` (the file, or the whole `58410A21` folder).
3. Start dishwasher-nx from the Homebrew Menu in full-application mode: hold R while starting any game.

The first start prepares the game on the SD card, on a text screen (a few minutes), then starts again by itself.
After that it goes straight to the game. The prepared game is in `sd:/switch/dishwasher-nx/game/`, saves in
`sd:/switch/dishwasher-nx/save/`, the log in `sd:/switch/dishwasher-nx-log.txt`. To prepare again, delete the
`game` folder.

## How it works

The game is written in C# with Microsoft XNA 3.1: its code is .NET bytecode, not PowerPC, so the static
recompilation behind other Xbox 360 ports does not apply ([why](docs/ultimate-base-compatibility-log.md)). This port
runs the game's own .NET code on [FNA](https://github.com/FNA-XNA/FNA), and on the Switch on Mono through the toolchain
of [terrabuilder-nx](https://github.com/JohnUzoka/terrabuilder-nx). On the device, the preparation:

- unpacks the STFS package and takes the game's assembly out of its XEX stub;
- relinks it from XNA 3.1 to FNA and `Xna31Compat` (XNA 3.1-only calls, offline Xbox Live, storage);
- ports the 17 Xbox effects by translating their Xenos microcode to Direct3D 9 `ps_3_0`;
- rebuilds the XMA sound banks as MS-ADPCM, which FAudio plays on the Switch;
- converts the trailer to Ogg Theora.

The game's code then runs in Mono's interpreter: nothing compiled from it can ship. Everything else (FNA, the compat
layer, the preparation) is compiled ahead of time into the NRO.

## Status

| Part | State |
|---|---|
| Desktop (Linux) | Plays: menus, levels, saves; every preparation step byte-identical to the PC tools |
| Switch, personal full build | Plays on hardware: title, menus, gameplay, sound |
| Switch, release (bring your own game) | Built; first hardware run pending |
| Open | Sound about 4.7 dB quieter than on the 360; Switch button labels (ready, not enabled); two-player co-op untested |

Details: [notes](docs/dishwasher-notes.md), [findings](docs/findings.md), [next steps](docs/CONTINUE.md).

## Building

On Linux, with Docker or Podman, and these checkouts: [FNA](https://github.com/FNA-XNA/FNA) (26.12),
[terrabuilder-nx](https://github.com/JohnUzoka/terrabuilder-nx) and its prebuilt toolchain release (which also
provides the .NET 9 SDK), and [renut_nx_ultimate_base](https://github.com/ChanseyIsTheBest/renut_nx_ultimate_base)
(its ReXGlue SDK holds the Xenos shader disassembler).

- The release, with no game file at all:
  `scripts/build_release.sh <FNA> <terrabuilder-nx> <toolchain> <renut_nx_ultimate_base> <out_dir>`
- A personal build with your game inside (never share it): `scripts/prepare.sh` on your package, then
  `scripts/build_switch.sh`.

## Layout

- `tools/xna360/`: tools for any XNA game on the Xbox 360: package, XEX and XNB readers, XACT XMA conversion,
  the Xenos-to-`ps_3_0` effect translator with its CPU cross-check, an API survey against FNA, and three .NET
  projects: `Xna31Compat`, `XnaRelink` and `XnaLauncher` (desktop, with a scripted virtual pad for testing).
- `tools/dishwasher/`: this game's parts: `DishwasherNx` (the on-device preparation) and `nx/` (the Switch build).
- `scripts/`: `prepare.sh`, `build_switch.sh`, `build_release.sh`.
- `docs/`: notes, findings and next steps.

## Credits and licenses

- Ska Studios: The Dishwasher: Vampire Smile. Bring your own copy.
- [FNA](https://github.com/FNA-XNA/FNA), FNA3D, FAudio, Theorafile (Ethan Lee and contributors); `fna-switch.patch`
  is a patch to FNA and stays under FNA's Ms-PL.
- [terrabuilder-nx](https://github.com/JohnUzoka/terrabuilder-nx) (JohnUzoka): the Switch toolchain, launcher and
  build scripts this port builds on. Used from your checkout; this repository holds only its edits to them.
- [mono-nx](https://github.com/exelix11/mono-nx) (exelix11), .NET's runtime and Mono, Mono.Cecil (Jb Evain).
- [renut_nx_ultimate_base](https://github.com/ChanseyIsTheBest/renut_nx_ultimate_base) (ChanseyIsTheBest), and its
  ReXGlue SDK (Tom Clay, BSD-3-Clause, derived from [Xenia](https://xenia.jp)): the Xenos disassembler, compiled into
  the NRO.
- The LZX decoder (libmspack, Stuart Caie; Ali Scissons; FNA): MS-PL/LGPL, see `tools/xna360/LzxDecoder-LICENSE.txt`.
- FFmpeg, libtheora, libvorbis, libogg (devkitPro portlibs), linked into the NRO under their licenses.
- devkitPro, libnx, Atmosphère.

This repository is under the [GNU GPL v3](LICENSE), except where a file says otherwise. Not affiliated with Ska
Studios or Microsoft.

Port by youla.
