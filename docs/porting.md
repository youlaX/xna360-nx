# Porting a new XNA game

What this engine does for any XNA 3.1 game on the Xbox 360, and what each new game is likely to need. The
Dishwasher (`games/dishwasher`) went through every step below; its notes (`games/dishwasher/docs/notes.md`) show what
each one looked like in practice.

**Never commit anything from the game or made from it** (assemblies, content, sound, video, effects, logs with its
paths are fine). `.gitignore` refuses the usual file types; keep work folders outside the repository.

## What the engine handles

| Part | Where | Covers |
|---|---|---|
| Package | `engine/xna360/stfs_extract.py`, `XnaNx/Package` | STFS packages (LIVE, PIRS, CON), the XEX stub with the .NET assembly (retail key) |
| Code | `XnaRelink`, `Xna31Compat` | XNA 3.1 → FNA (XNA 4.0): assembly and type references, the 3.1-only calls in `Relinker.cs`'s rules, Color(byte×4), Compact Framework → .NET; offline GamerServices, local-only Net, Storage on the SD card |
| Effects | `xenos_to_ps3.py`, `fx_port.py`, `XnaNx/Effects` | fx_2_0 effects with one pixel shader per pass and no vertex shader (what SpriteBatch effects use): Xenos microcode → ps_3_0, predication, loops, co-issue |
| Sound | `xwb_to_adpcm.py`, `XnaNx/Audio` | XACT wave banks (XMA, PCM) → MS-ADPCM/PCM, one gain for all banks; sound and cue banks (`.xsb`, `.xgs`) as they are |
| Video | `wmv_to_ogv.py`, `xnanx.c` | WMV (WMV3 + WMA2) → Ogg Theora/Vorbis for FNA's VideoPlayer |
| Switch | `engine/nx` | the NRO: Mono AOT for FNA and the preparation, the game's code in Mono's interpreter, RomFS, saves on the SD card, sound threads, one FAudio device |

Not handled yet (a game that needs one of these needs engine work first): XNA 4.0 games (the relinker maps 3.1);
effects with vertex shaders or several shaders per pass; Xbox Live features beyond offline stubs; Kinect, Avatars;
native code (XEX files with PowerPC code: that is what ReXGlue-based ports are for).

Xna31Compat holds the members The Dishwasher references. A new game will reference others: they go into
`Xna31Compat` (or a new rule in `Relinker.cs`), for every game, not into the game's folder.

## Steps

You need the checkouts and toolchain from the main README, a .NET 9 SDK on PATH (the toolchain's), and the package.

1. **Start the game's folder.** `scripts/new_game.sh <folder> <id> <titleId>`, then fill in `name` and `assembly` in
   `games/<folder>/game.json` (`games/_template/README.md` explains each key). The title ID is the folder name above
   the package; if you do not know the assembly's name yet, run step 2 once and look in `<work>/assemblies/`.

2. **Prepare on the PC.** `scripts/prepare.sh games/<folder> <package> <work> <renut_nx_ultimate_base>` (with
   `FNA_SRC=<FNA>/src` for the API check). It unpacks everything into `<work>/title` and writes the reports:
   - `reports/refs.md`: every type and member the game uses from XNA and .NET, marked when FNA has no such name.
     This is the list of what `Xna31Compat` and the relinker may need.
   - `reports/effects.txt`: the effects found, and `reports/fx/*.md` their disassembly. The step after it runs each
     translated shader on the CPU against the Xenos original (`xenos_ps3_check.py`): every effect must pass.
   - `reports/audio.json`: the gain used and every entry's SNR.

3. **Relink and build.** `scripts/build_full.sh games/<folder> <work> <FNA> <terrabuilder-nx> <toolchain> <out>`.
   The relink lists every reference it cannot resolve (`<work>/reports/relink.txt`): add them to `Xna31Compat`, or
   a rule to `Relinker.cs` when the call's shape changed in XNA 4.0, until there are none. Without a
   `relink-expected.txt` it drafts one in `<work>/reports/`: check the counts, then copy it into the game's folder.

4. **Play it on the desktop.** In `<work>/title`, with FNA's native libraries:
   `XNA31COMPAT_LOG=1 dotnet XnaLauncher.dll <assembly>.dll`. `XNALAUNCHER_PAD="8:start 12:a"` presses buttons for
   you (`engine/xna360/XnaLauncher/ScriptedPad.cs`), so it runs headless under Xvfb too. Crashes land in
   `crash.txt`. Most of a port's time goes here: missing members, 3.1 behaviour the game relies on (render targets,
   storage, threads), files opened by relative paths.

5. **Check the on-device preparation.** `scripts/test_desktop.sh games/<folder> <package> <work> <FNA> <toolchain>
   <renut_nx_ultimate_base>` runs XnaNx's steps against step 2's outputs, then a whole preparation as the Switch runs
   it, and compares every file. Everything must be identical. Then fix `audioGainDb` to the number in
   `reports/audio.json` and `effectDirs` to where `reports/effects.txt` found them: both save time on the Switch.

6. **On the Switch.** The full build from step 3 (`<out>/sdcard/switch/<id>.nro`) first: it is the quickest way to
   see the game run there. Then the release: `scripts/build_release.sh games/<folder> ...`, which holds nothing from
   the game. Add an `icon.py` (your own art) and a README for players in the game's folder, and the game to the table
   in the main README.

## Where to look when something goes wrong

- Switch log: `sd:/switch/<id>-log.txt` (Mono's and the game's output, and the preparation's).
- A crash on the Switch that the desktop does not have: paths (`sdmc:/` paths need `SystemNative_MkDir`, see
  `Xna31Compat/Storage.cs`), something AOT cannot do, or timing.
- Crackling sound: the link wraps in `build_nro.py` (`LINK_WRAPS`).
- A wrong-looking effect: `xenos_ps3_check.py` on that effect, then its `reports/fx/*.md`.
