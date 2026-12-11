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
- `scripts/prepare.sh` redoes all of this from the package in one command.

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

2. Relink tool (tools/dishwasher/relink, C# with Mono.Cecil, general parts in tools/xna360). It reads
   <WORK_DIR>/assemblies/DishwasherGame.dll and writes a copy that targets FNA and modern .NET:
   a. Assembly references: Microsoft.Xna.Framework 3.1 and .Game 3.1 become FNA. mscorlib and System 3.5
      (Compact Framework) become the modern framework.
   b. Type moves: Microsoft.Xna.Framework.Graphics.Color becomes Microsoft.Xna.Framework.Color.
   c. Each 3.1-only call in docs/findings.md becomes a call into a small compatibility assembly
      (Xna31Compat.dll, general): SpriteBatch.Begin with SpriteBlendMode, Effect and EffectPass Begin/End,
      SetRenderTarget(int, rt), the RenderTarget2D constructor, GetTexture, the storage calls, and
      Thread.SetProcessorAffinity as a no-op.
   d. GamerServices and Net go to a stub assembly. Start from what XnaToFna (0x0ade/XnaToFna) and FNA.NetStub
      already do, and check whether they cover XNA 3.1. Behaviour: one local signed-in player per pad, the Guide
      returns at once, the full game is unlocked (no trial), achievements are kept in a local file, there are no
      online sessions or leaderboards, and local co-op works.
   e. The build fails if an expected method or IL pattern is missing (terrabuilder-nx's rule). Count every
      rewrite and print the counts; they must match the survey (90 + 27 Begin calls and so on).

3. Desktop prototype (Windows or Linux, .NET 8 SDK, FNA with its native libraries). A launcher project that loads
   the relinked assembly with RootDirectory pointing at <WORK_DIR>/content and runs it. Goals in order: the title
   screen, the menus with a pad, a level, the audio, a save and a reload. Write every crash and fix into the notes.
   Use FNA's logging. Effects are not needed for the first boot. If an effect fails to load, make the compat layer
   draw without it, and log that.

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
