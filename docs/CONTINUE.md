# Continue here

Where xna360-nx stands, and orders for the next session. The engine and how to add a game:
[porting.md](porting.md). The Dishwasher's log: [games/dishwasher/docs/notes.md](../games/dishwasher/docs/notes.md).

## Where it stopped (2026-12-12)

- The repository is an engine (`engine/`) plus one folder per game (`games/`). The Dishwasher is the first game.
- The Dishwasher: the personal full build plays on hardware with good sound. The release (bring your own game) is
  published as v0.1.0, a pre-release: built and checked on the desktop, not yet run on a Switch.
- After the move to `engine/` + `games/`, every check on the desktop gives the same files as before (notes,
  2026-12-12).

## Next

1. The Dishwasher release on hardware: the first start (text screen, preparation time, relaunch), then the play
   speed in Mono's interpreter against the full build. The log is `sd:/switch/dishwasher-nx-log.txt`.
2. The Dishwasher: sound level (-4.67 dB against the 360), the parked Switch button labels
   (`FNA_NX_LABEL_BUTTONS`, `games/dishwasher/switch_glyphs.py`), two-player co-op.
3. A second game, by [porting.md](porting.md). What it needs beyond The Dishwasher goes into the engine.

## Rules

- The player's own copy only. No game file, no assembly, no content and nothing made from them (patched
  assemblies, converted banks, effect dumps, AOT objects, NROs with the game) is ever committed or published. Work
  folders stay outside the repository; `.gitignore` blocks the usual types.
- What serves any XNA game goes in `engine/`; only a game's settings, icon and notes go in `games/<game>/`.
- Every finding goes into the game's notes with its evidence.
- Commits as youla, with the GitHub noreply address.

## Tools

Linux with ffmpeg, Python with numpy and cryptography, a C++23 compiler, Docker or Podman, and: FNA (26.12),
terrabuilder-nx and its toolchain release (terrabuilder-toolchain-2026-11-01.tar.xz, with the .NET 9 SDK),
renut_nx_ultimate_base (its ReXGlue SDK: the Xenos disassembler). Scripts: `prepare.sh`, `test_desktop.sh`,
`build_full.sh`, `build_release.sh`, `new_game.sh` (each says its arguments at its top).
