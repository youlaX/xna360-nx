# Continue here

Orders for the next session on dishwasher-nx. Paste the block below into a new chat, in a workspace that has this
repository and the game package. Everything done so far is in [findings.md](findings.md) and
[dishwasher-notes.md](dishwasher-notes.md); why the Renut/ReXGlue route was dropped is in
[ultimate-base-compatibility-log.md](ultimate-base-compatibility-log.md).

## Where it stopped (2026-12-11)

Done, in a cloud workspace with no .NET:

- Route chosen: C. The game's .NET code runs on FNA, and on the Switch through terrabuilder-nx's Mono AOT toolchain.
- Package unpacked and surveyed. The game is one IL-only XNA 3.1 assembly.
- Content: FNA reads the textures as they are. The trailer is converted to `.ogv`. Every wave bank is rebuilt
  from XMA to MS-ADPCM or PCM and verified entry by entry.
- API survey: the full list of XNA 3.1 calls that need a bridge, and the Xbox Live parts that need stubs.
- All 17 effects disassembled, with their parameter registers.
- `scripts/prepare.sh` redoes all of this from the package in one command, and builds the game folder (`title/`).
- Written but not compiled: the compatibility layer (`Xna31Compat`), the relinker (`XnaRelink`) and the desktop
  launcher (`XnaLauncher`), with the expected rewrite counts in `tools/dishwasher/relink-expected.txt`.

Not started: everything that needs .NET, a Windows PC or a Switch.

## The orders

```text
You are continuing dishwasher-nx: a port of The Dishwasher: Vampire Smile (Xbox Live Arcade, title 58410A21) to the
Nintendo Switch as homebrew, by running the game's own .NET code on FNA, built for the Switch with terrabuilder-nx's
toolchain (Mono AOT, no JIT). Read docs/CONTINUE.md, docs/findings.md and docs/dishwasher-notes.md first. They hold
every finding so far.

Rules, from renut_nx_ultimate_base and terrabuilder-nx:
- The player's own copy only. No game file, no assembly, no content and nothing made from them (patched assemblies,
  converted banks, effect dumps, AOT objects) is ever committed. Those live in a work folder outside the repo;
  .gitignore blocks them.
- Every finding and decision goes into docs/dishwasher-notes.md with its evidence. Keep docs/findings.md current.
- Tools that would serve any XNA Xbox game go in tools/xna360 (general). Dishwasher-only parts go in
  tools/dishwasher. That keeps the way open to an XNA base later.
- Commit after each step that works, with my GitHub noreply address.
- Ask me only when a decision cannot be undone. Otherwise decide, write why in the notes and go on.

Inputs:
- Game package: <PACKAGE> (the file in 58410A21\000D0000)
- Work folder (outside the repo): <WORK_DIR>
- renut_nx_ultimate_base checkout, only for the effect disassembler: <BASE_DIR>
- FNA source (git clone https://github.com/FNA-XNA/FNA): <FNA_DIR>
- terrabuilder-nx (git clone https://github.com/JohnUzoka/terrabuilder-nx), for step 6: <TERRABUILDER_DIR>

Steps, in order:

1. Prepare. Run scripts/prepare.sh <PACKAGE> <WORK_DIR> <BASE_DIR>, with FNA_SRC=<FNA_DIR>/src set. Check that its
   output matches docs/findings.md: 4 banks verified, no entry under 25 dB, the refs report, 17 effect dumps.

2. Build and run the relink. The code is written but has never been compiled (the workspace that wrote it had no
   .NET). Fix compile errors first, keeping behaviour:
   a. tools/xna360/Xna31Compat (dotnet build -c Release -p:FnaDll=<FNA.dll>): the bridge for XNA 3.1-only calls
      (Bridge.cs), and offline GamerServices, Net and Storage with the exact signatures the game references.
   b. tools/xna360/XnaRelink (dotnet build -c Release), then:
      XnaRelink <WORK_DIR>/assemblies/DishwasherGame.dll <FNA.dll> <Xna31Compat.dll>
                <WORK_DIR>/title/DishwasherGame.dll tools/dishwasher/relink-expected.txt
      It writes nothing unless every count matches and every reference resolves. Each "unresolved" line is an API
      gap: add it to Xna31Compat (a stub with the exact signature) or a rule in XnaRelink, and record it in the
      notes. XnaToFna (0x0ade/XnaToFna) and FNA.NetStub are references for anything missed.
   c. Copy FNA.dll, Xna31Compat.dll and FNA's native libraries (fnalibs) into <WORK_DIR>/title.

3. Desktop prototype. Build tools/xna360/XnaLauncher into <WORK_DIR>/title and run it there, with
   XNA31COMPAT_LOG=1. A crash is written to title/crash.txt. Goals, in order: the title screen, the menus with a
   pad, a level, the audio, a save and a reload, then two players. Write every crash and its fix into the notes.
   Effects are not needed for the first boot. If loading one fails, skip it in the compat layer and log it.
   Check in particular:
   - Sprite edges: XNA 3.1 AlphaBlend is mapped to BlendState.NonPremultiplied. If edges look dark or light, the
     textures may be premultiplied after all; try BlendState.AlphaBlend.
   - Local co-op runs through the offline NetworkSession (Net.cs): players 2-4 sign in when their pad connects.
   - Saves: StorageDevice.OpenContainer(string, bool, out bool). The meaning of its two bools is inferred; check
     that a save survives a restart.
   - Text: YukiText*.resources through ResourceManager.CreateFileBasedResourceManager.

4. Effects. For each of the 17, write HLSL from <WORK_DIR>/reports/fx/<name>.md, keeping the parameter names and
   registers. Literals are c252-c255. The effect is drawn by SpriteBatch with s0 as the sprite texture. Compile
   with fxc /T fx_2_0 and load them in place of the Xbox ones: a content override in the compat layer, or new XNBs
   made by a tool. Compare each one on screen with the 360 (videos of the original are fine for reference). The
   HLSL source is ours and can be committed. The dumps cannot.

5. Audio level. The banks were lowered 4.67 dB to fit 16 bits. Bring the level back: the global settings'
   category volumes in sfxproj.xgs (up to +6 dB), or FAudio's master volume. Compare by ear.

6. Switch build. Follow terrabuilder-nx's docs/porting-fna-games.md and its pipeline: the relinked game,
   Xna31Compat and the stubs, AOT-compiled with its toolchain; FNA with its patches; the content in RomFS; saves
   on the SD card. Its devkitA64 image and toolchain need Docker or Podman and about 3 GB. The NRO is named
   dishwasher-nx.nro.

7. Hardware, by terrabuilder-nx's ladder: launch, title, menus, a level, audio, save and load, sustained play,
   then two-player local co-op. Record the frame rate, at default clocks, in the notes.

Stop and report after each numbered step, with what works, what does not, and what the next step needs.
```

## Notes for whoever runs it

- Step 1 runs in a Linux workspace like the one that wrote this, with ffmpeg, Python with numpy and cryptography,
  and a C++23 compiler. Steps 2-5 need .NET. Step 6 needs Docker or Podman. Step 7 needs a Switch running custom
  firmware.
- The repository that started this, the full copy of renut_nx_ultimate_base, is not needed any more. Only its
  `sdk` (for `xenos_disasm`) and its two tools copied into `tools/xna360` are used.
