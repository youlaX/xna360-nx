# The Dishwasher: Vampire Smile (dishwasher-nx)

Ska Studios, Xbox Live Arcade, 2011. Title ID `58410A21`, package type `000D0000`.

## Playing

You need a Switch running custom firmware, and your own Xbox Live Arcade package of the game: the file inside its
`58410A21\000D0000` folder.

1. Copy `dishwasher-nx.nro` (from [Releases](../../../../releases)) to `sd:/switch/`.
2. Copy your package into `sd:/switch/dishwasher-nx/` (the file, or the whole `58410A21` folder).
3. Start dishwasher-nx from the Homebrew Menu in full-application mode: hold R while starting any game.

The first start prepares the game on the SD card, on a text screen (a few minutes), then starts again by itself.
After that it goes straight to the game. The prepared game is in `sd:/switch/dishwasher-nx/game/`, saves in
`sd:/switch/dishwasher-nx/save/`, the log in `sd:/switch/dishwasher-nx-log.txt`. To prepare again, delete the
`game` folder.

## Status

| Part | State |
|---|---|
| Desktop (Linux) | Plays: menus, levels, saves; every preparation step byte-identical to the PC tools |
| Switch, personal full build | Plays on hardware: title, menus, gameplay, sound |
| Switch, release (bring your own game) | v0.1.0 pre-release; first hardware run pending |
| Open | Sound about 4.7 dB quieter than on the 360; Switch button labels (ready, not enabled); two-player co-op untested |

## This folder

- `game.json`: what the engine needs to know: the package (`58410A21`/`000D0000`), the assembly
  (`DishwasherGame`, assembly name `game`), the fixed sound gain (-4.67 dB: the XMA decodes to a peak of 1.71),
  the effect folder (`Content/fx/`), author and version.
- `relink-expected.txt`: the 310 calls XnaRelink must rewrite, by kind: another count means another version of the
  game.
- `icon.py`: the release NRO's icon (our own art: a plate and a cleaver).
- `switch_glyphs.py`: redraws the game's button prompts in Switch style (not used yet).
- `docs/`: [notes](docs/notes.md) (the port's log), [findings](docs/findings.md) (what is in the package),
  [why not ReXGlue](docs/ultimate-base-compatibility-log.md).

Nothing in this game needed engine code of its own: everything it uses went into `engine/` (the XNA 3.1 calls in
`Xna31Compat`, the effect translator, the sound bank conversion).

## Building

    scripts/build_release.sh games/dishwasher <FNA> <terrabuilder-nx> <toolchain> <renut_nx_ultimate_base> <out>

Personal build and desktop checks: `scripts/prepare.sh games/dishwasher <package> <work> <renut_nx_ultimate_base>`,
then `scripts/test_desktop.sh` and `scripts/build_full.sh` (see the main README).
