# dishwasher-nx: notes

The Dishwasher: Vampire Smile, Xbox Live Arcade, to the Nintendo Switch as homebrew. Every game-specific finding and
decision, with its evidence. The project began from renut_nx_ultimate_base (ChanseyIsTheBest), whose static
recompilation does not fit an XNA game ([ultimate-base-compatibility-log.md](ultimate-base-compatibility-log.md));
it now runs the game's own .NET code on FNA (route C below). Results so far: [findings.md](findings.md). Next orders:
[CONTINUE.md](../../../docs/CONTINUE.md).

Paths in entries before the 2026-12-12 entry "the repository becomes xna360-nx" are the old layout: `tools/xna360` is
now `engine/xna360`; `tools/dishwasher/DishwasherNx` is `engine/XnaNx`; `tools/dishwasher/nx` is `engine/nx`
(its `native/dwnx*` files are `xnanx*`); the game's own files are in `games/dishwasher`; `scripts/build_switch.sh` is
`scripts/build_full.sh`.

## The game

| | |
|---|---|
| Name | The Dishwasher: Vampire Smile |
| Short name | `dishwasher` (folder `dishwasher-nx`, Ryujinx data `ryu-data\dishwasher`, SD `sdmc:/switch/dishwasher-nx`) |
| Title ID | `58410A21` (from its Xbox Marketplace product id `66acd000-77fe-1000-9115-d80258410a21`; confirm from the XEX header and with `switch_remote.py title`) |
| Kind | Xbox Live Arcade, 2011-04-06; Ska Studios, published by Microsoft Game Studios |
| Engine | **Microsoft XNA** (C# on the .NET Compact Framework for Xbox 360) |
| Players | Co-op, local and online (Xbox Live) |
| Trial | Yes: the marketplace trial is "The Dishwasher: VS". Expect XamContentGetLicenseMask: set `license_mask = 1` in the toml (S4ep1-nx) |
| Picture | 2D, comic-book art; the first XBLA game with stereoscopic 3D (that mode is out of scope) |
| Title update / DLC | Unknown until the package is extracted |

## Step 0, before anything in the prompt: is this an XNA game the base can run?

This is the first port from the base whose game is written in .NET. Nothing in the base or renut-nx's docs covers it
(the base mentions XNA once, in ultimate-fixes.md row 75, only to cite XNA's float-texture filtering rules).

**Why it matters.** An XNA game on the 360 is C# compiled to CIL, not PowerPC. The XNA runtime is the .NET Compact
Framework for Xbox 360, and its JIT compiler turns the game's CIL into PowerPC code in memory while the game runs.
ReXGlue's code generation is static: it translates the PowerPC code that is in the XEX ahead of time. It would translate
the runtime (the CLR, its JIT, the XNA Framework's native parts) but not the game's own code, which does not exist as
PowerPC until the JIT makes it. The first call into JIT-made code is an "unregistered function" stop, and
`tools/built_ptr_scan.py` cannot find these addresses, because they are made at run time, not built from constants in
the code.

**Triage, from the extracted package (needs the game files, none of it is committed):**

1. Extract with `tools/stfs_extract.py` into `<WORK_DIR>\game` (and `update`, `dlc`).
2. List every file by kind and size. Managed assemblies are PE files whose CLI metadata starts with `BSJB`: list each
   `.dll` / `.exe` that has it (the game's own assembly, Microsoft.Xna.Framework*.dll, mscorlib, System*). `.xnb` files
   are XNA content (their header byte 4 is the platform: `x` = Xbox 360).
3. Read `default.xex`: its size, its import libraries (an XNA launcher imports xboxkrnl and xam like any game; look
   for executable-memory allocation, NtAllocateVirtualMemory / MmAllocatePhysicalMemoryEx with execute protection, and
   for the runtime being inside the XEX or loaded from the package), and which XNA version (3.1 or 4.0) the assemblies
   reference.
4. Write the answers here. They decide the route.

**Triage results (2026-12-11, from the user's own package `58410A21\000D0000`, 159 MB, 1,101 files; nothing of it
is in this repo).**

| What | Found |
|---|---|
| `default.xex` | Native, 364 KB (image 0xF0000), original name `TitleLauncher.pe`: XNA's launcher. XDK 2.0.8275, media ID 4A54DBAD, version 0.0.0.2, title 58410A21 |
| `Runtime/v3.1/RuntimeHost.xex` | Native, 3 MB, `RuntimeHost.pe`: the .NET Compact Framework CLR with its JIT and XNA's native side (D3D9, D3DX9, XACT3, XAudio2, XMedia, XHV2, Xbox Live). Loaded by the launcher at run time: a second module |
| `game.exe.xex` | A stub (`StubBin.dll`, basic compression) carrying the game as a resource "ASSEMBLY". Decrypted: a .NET assembly, CLR v2.0.50727, **IL only** (CLI flag 0x1), no P/Invoke. 494 types, 3,960 methods, 4,079 fields |
| Other managed assemblies | `Runtime/v3.1/*.dll.xex`: mscorlib, System, System.Core, System.Xml(.Linq), Microsoft.Xna.Framework(.Game), the same stub form (LZX compressed). **XNA 3.1** |
| What the game uses | XNA Graphics (SpriteBatch, Effect), Audio (XACT: SoundBank, WaveBank), Input, Media (VideoPlayer), Storage (StorageDevice selector), GamerServices (Guide, gamer pictures, achievements), Net; its own threads (System.Threading) |
| Content | 415 `.xnb` (XNA content, Xbox platform), 17 compiled effects in `Content/fx` (378-1,054 bytes each: small 2D post effects), Ska's own data (`.zkx`, `.zdx`, `.zex`, `.zcx`, `.zsx`...: 600+ files), 8 `.resources` string tables (8 languages) |
| Audio | XACT 3 wave banks, version 45, **every entry XMA** (fx 156, music 13, solo 12, vox 92); music.xwb is 67 MB of the 159 |
| Video | One WMV, `Content/vids/trailer240.wmv` (8 MB) |

**What it means.** All of the game's logic, 3,960 methods, is CIL that the CLR in RuntimeHost.xex JIT-compiles while it
runs. ReXGlue would translate only the launcher and the runtime. Route A means an interpreter or JIT for everything the
game does, plus two native modules instead of one. Route C works on the part that matters: the assembly is IL only, with
no native calls, and only depends on XNA 3.1 and the base class library.

Route C's known work: XNA 3.1 to FNA's 4.0 API (Effect and render-state changes, StorageDevice, GamerServices, Guide and
Net shimmed), the 17 Xbox-compiled effects written again as HLSL (they are small), the Xbox `.xnb` and XMA wave banks
converted at install time from the player's own files, and the big unknown: an ahead-of-time .NET runtime for Switch
homebrew. Little of the Renut base carries over to route C.

**Route C has a working Switch runtime: terrabuilder-nx (JohnUzoka/terrabuilder-nx, read 2026-12-11).** It builds a
Switch NRO of desktop Terraria (FNA) from the user's own copy: Mono through mono-nx and a libnx fork of dotnet/runtime,
static AOT (LLVM optional), an interpreter fallback and no JIT; FNA3D on Mesa/Nouveau (OpenGL), FAudio with XACT,
SDL, all of it in devkitPro's devkitA64 image, with offline Mono.Cecil IL patchers for the game's assemblies. Its
`docs/porting-fna-games.md` is the method for another FNA game. Vanilla Terraria is tested on hardware (audio,
multiplayer join, frame rate). That answers route C's biggest unknown. What it does not cover, and this game needs:

| Gap | Plan |
|---|---|
| Terraria is already an FNA game (GOG's Linux build); Steam's XNA build is refused | Relink our assembly from XNA 3.1 (Xbox) to FNA offline. XnaToFna (0x0ade) does this for XNA 4.0 PC games and relinks GamerServices and Net to FNA.NetStub; 3.1-to-4.0 API differences (effects, render states, storage) get Cecil patches of our own |
| .NET CF 360 assemblies (mscorlib 2.0.50727, Xbox-only members) | Retarget the references to the modern BCL; list every member the game uses that the BCL lacks |
| 17 effects compiled for the Xenos | Written again as HLSL and built as fx_2_0 for FNA's MojoShader (2D post effects, 378-1,054 bytes each) |
| Xbox `.xnb` content, XNA 3.1 format | Check what FNA's ContentReader accepts (platform `x`, format version); convert at install time from the player's files if needed |
| XACT 3 banks, version 45, every wave XMA | Check FAudio's XACT version range; convert the waves to PCM or ADPCM at install time from the player's files (FAudio has no XMA decoder without FFmpeg) |
| GamerServices, Guide, StorageDevice, Xbox Live co-op | Stubs: one local profile, saves in the SD folder, achievements as a local list, local co-op only |
| One WMV trailer | Leave it out or convert it; it is a trailer |

The plan in order (route C): (1) a PC prototype first: the relinked assembly on desktop FNA and modern .NET or Mono,
to the title screen and gameplay; (2) the content, effect and audio converters, as install-time tools fed only the
player's files; (3) the Switch build with terrabuilder-nx's toolchain (AOT, the MVID check, RomFS); (4) hardware tests
by its ladder. Little of the Renut base carries over; its rules (no game data in the repo, the user's own copy,
console-decided performance) do.

**The routes, to decide from the triage (the user's decision; none started):**

| Route | What | Uses the base? | Main cost and risk |
|---|---|---|---|
| A. Recompile the runtime, run the JIT's output | ReXGlue translates the XEX (the CLR and the JIT) as usual; the SDK gets a path for code made at run time: a PowerPC interpreter, or a PowerPC-to-ARM64 JIT on the Switch (libnx's jit API, Atmosphère) and to x64 on the PC | Yes: Renut, the SDK, the kernel, audio | New SDK work nobody has done in these ports; all game logic runs interpreted or dynamically translated, so the machine copies, PGO and the hot-function track mostly do not apply to it |
| B. Ahead-of-time translation of the JIT's output | Run the PC build with an interpreter (route A's), log each JIT-made function's PowerPC, and feed them to the code generation as extra functions keyed by their CIL method | Yes | The JIT's addresses and code change between runs (allocation, inlining, GC); needs a stable key from the CLR's method tables. Research first |
| C. Run the game's CIL on a modern .NET runtime | The player's own assemblies and `.xnb` content on FNA (or MonoGame) with an ahead-of-time .NET for Switch homebrew, with shims for the Xbox-only XNA parts (GamerServices, Guide, Net, storage) | Little: not ReXGlue, not Renut | A different project (no Renut renderer, no code generation); needs a Switch homebrew .NET AOT toolchain and big-endian Xbox `.xnb` reading; legal and practical checks on using the 360 assemblies |

**Evidence from tekken6-nx (xsaja/tekken6-nx, read 2026-12-11).** A native C++ game (XDK 2.0.8276), not XNA, so it
does not answer the question. Its SDK, the same ReXGlue lineage, confirms route A's cost: the JIT was removed, not
left switched off. `sdk/src/system/xthread.cpp` says "JIT execution replaced with direct function calls",
`sdk/src/system/elf_module.cpp` "No JIT backend to notify about executable code", and `xboxkrnl_module.cpp` leaves PIX
commands and GenerateTrampoline as "TODO: JIT". Code made at run time has nothing to run on. What to borrow from it:

- Its `docs/plan.md` "phase 0 inventory" table (disc, title ID, media ID, XEX size and SHA-256, the XDK of each static
  library, data files, title update and DLC): use the same table for step 0. For an XNA game, add the managed
  assemblies and the XNA version.
- It started from an existing PC recompilation (tekken6-recomp) and took only the platform-neutral SDK hunks into the
  katamari-nx runtime. Before step 1, look for an existing recompilation or Xenia notes for this game.
- Release shape: an installer web page that builds the zip from the player's own copy, and the NRO launched from a
  Sphaira forwarder with a 39-bit address space, which gives it all four cores (three from Sphaira's list).
- Its threading findings (PulseEvent, mutant waits) are already in the base as ports 400-404 (step 7 k).

## Decision

- 2026-12-11: **route C** (the user agreed to start it). Routes A and B need new SDK work (an interpreter or JIT for
  code made at run time) for all 3,960 of the game's methods; route C runs that code directly, and terrabuilder-nx
  has the Switch side working on hardware.

## What is done

- 2026-12-11: the project made from the base; the prompt filled in; step 0 triage (above); the compatibility log.
- 2026-12-11: this repository started for route C, with the general XNA-on-Xbox tools in `tools/xna360` and
  `scripts/prepare.sh`. Done from the user's package, in a Linux workspace without .NET (results in
  [findings.md](findings.md)):
  - the game assembly taken out of its XEX stub (`xex_stub_decrypt.py`);
  - all 415 XNBs decompressed (`xnb_unpack.c`, a port of FNA's LZX decoder); FNA reads their textures as they are
    (a DXT5 atlas decoded with only the byte swap FNA applies is correct);
  - the 4 XACT wave banks rebuilt from XMA to MS-ADPCM and PCM and verified entry by entry (worst 25.3 dB SNR),
    since FAudio has no XMA decoder on the Switch;
  - the trailer converted to Ogg Theora, the format FNA plays;
  - the API survey (`cil_refs.py`): the XNA 3.1 calls that need bridges, and the Xbox Live parts that need stubs;
  - the 17 effects disassembled (`xenos_disasm`, built from the base's sdk; `fx_dump.py`).

- 2026-12-11: the compatibility layer, relinker and launcher written (not compiled; no .NET here). The stand-ins
  cover every GamerServices, Net and Storage member the game references, by name, with the signatures from
  `cil_refs.py`. The game drives local co-op through NetworkSession, so the offline Net runs a real local
  session. XNA 3.1 AlphaBlend maps to FNA's NonPremultiplied. `prepare.sh` now builds the whole game folder, not
  only Content: the game reads maps/, chars/ and scene/ from its own folder. All 124 fixed paths the game opens
  match the files exactly, including letter case.

- 2026-12-12: step 1 rerun from the user's package in a new Linux workspace (no .NET, no Docker daemon; NuGet and
  dot.net blocked by its network settings). `prepare.sh` gave the same results as findings.md: 1129 entries
  extracted, DishwasherGame.dll 1,253,376 bytes, the 4 banks verified (worst 25.3 dB, none under 25 dB, gain
  -4.67 dB), the trailer as Theora/Vorbis, the refs report (258 external types, 49 XNA names not in FNA) and all
  17 effect dumps. So the scripts reproduce from a clean checkout. Step 2 needs .NET: to run on the user's PC.

- 2026-12-12: **step 2, the build and the relink.** The workspace has no NuGet access, but terrabuilder-nx's prebuilt
  toolchain (a GitHub release asset, SHA-256 952ef74b...) carries a .NET 9.0.102 SDK and Mono.Cecil 0.11.5. The
  projects now target net9.0 (the Switch runtime is .NET 9.0.3) and XnaRelink takes Cecil from the toolchain
  (`-p:CecilDir`). Everything compiled on the first try. The relink matched all 10 expected counts (310 rewrites) and
  listed 17 unresolved references: 16 were Get/Set/Address/.ctor of multi-dimensional arrays (the runtime provides
  them; the check now looks at the element type instead) and one was XNA 3.1's `Color(byte,byte,byte,byte)`, which
  4.0 dropped. Bytes are int32 on the IL stack and already in 0-255, so the call now goes to `Color(int,int,int,int)`
  with the same stack, for newobj and in-place calls alike. Result: 0 unresolved, DishwasherGame.dll written.
- 2026-12-12: **FNA.** FNA ee5f78d (26.12) built for net9.0. The toolchain's Switch FNA3D and FAudio are pinned
  commits, not releases; every FNA3D (79) and FAudio (157) entry point FNA imports is exported by them, so this FNA
  pairs with them. Switch changes in source (`tools/dishwasher/nx/fna-switch.patch`, written for this port after
  the behaviour of terrabuilder-nx's FnaPatches): title root from `FNA_NX_TITLE_LOCATION`, a bound render target is unbound on dispose instead of
  throwing, one FAudio device for XACT and SoundEffect when `FNA_SHARED_AUDIO=1`, SuppressGCTransition on the 16 hot
  FNA3D calls. Terrabuilder's input latch hooks are left out (Terraria-specific); the Switch controller mapping comes
  from its gamecontrollerdb.txt in RomFS, which FNA loads itself.
- 2026-12-12: **step 3, desktop.** Native FNA3D, FAudio (SDL2) and Theorafile built from FNA's submodules against the
  system SDL2 (headers from SDL's SDL2 branch). In Xvfb with Mesa llvmpipe the game reached FNA3D and then failed on
  the first effect, as expected (Xbox effects). With the ported effects (step 4) it runs: the Ska logo, the autosave
  notice, the title screen. Xvfb's MIT-SHM extension makes Mesa's present fail with BadDrawable: run Xvfb with
  `-extension MIT-SHM`. To drive it without a pad, XnaLauncher has an optional scripted SDL virtual controller
  (`XNALAUNCHER_PAD="30:start 36:a"`, ScriptedPad.cs, desktop only). With it: main menu, single player, story mode,
  the intro caption and the first level, with the filter effects on screen. The game wrote `settings.sav` and
  `data.sav` through the offline StorageDevice, and a restart read them without error.
- 2026-12-12: **step 4, the effects, without fxc.** No HLSL compiler for D3D9 is reachable here (fxc is Windows-only;
  vkd3d's sources are not on an allowed host), so the effects are ported from the Xbox microcode directly:
  `xenos_to_ps3.py` translates the xenos_disasm text into ps_3_0 bytecode. Semantics come from ReXGlue's ucode.h.
  Vector and scalar co-issue are computed into scratch registers before any write; ps (the previous scalar result)
  and p0 live in temps; predicated instructions and the one forward `(!p0) jmp` (map) become `cmp` selects, so no
  ps_3_0 predicates or branches are used; the two loops (burst, killburst) become `rep` with the loop constant read
  from the shader blob (i31 = 7: 1 + 7 samples x 0.125). Literals c252-c255 move to c220-c223. `fx360.py` reads and
  writes D3DX effect binaries following MojoShader's parser; `fx_port.py` keeps every parameter (types from the Xbox
  constant table), technique and pass, maps the Xbox pixel-shader state 93 to the PC's 147, and writes the new XNB.
  Checks: `xenos_ps3_check.py` runs the Xenos code and the ps_3_0 code on CPU interpreters with random inputs: 17/17
  agree on 300 cases each. MojoShader (FNA3D's copy) parses all 17 effects and emits GLSL. Not compared on screen
  with the 360 yet.
- 2026-12-12: **step 6, the Switch build.** `tools/dishwasher/nx/build_nro.py` runs terrabuilder-nx's toolchain in
  its devkitA64 image (pulled from Docker Hub; the pinned digest is the 20260219 tag). RomFS: the game folder without
  desktop files, the .NET 9 framework and facades, CoreLib, gamecontrollerdb.txt. Launcher: terrabuilder-nx's
  objects, with `main.c` made by `make_main.py` (its own `/mono/dishwasher-nx.ini`, so a Terraria build's
  `/mono/config.ini` is untouched; entry DishwasherGame.dll; the cwd stays `romfs:/` because the game opens maps/,
  chars/ and scene/ relative to it; saves to `sdmc:/switch/dishwasher-nx/save`), and Theorafile added: built for
  AArch64 from FNA's lib/Theorafile, with a dlopen shim of its 13 `tf_` functions and a `libtheorafile` entry in
  mono-nx's library table (the toolchain had none, and FNA needs it for the trailer). AOT: `compile_aot.py` and
  PrepareAot are terrabuilder-nx's with the module list as arguments; the game's assembly name is `game`. LLVM for
  the game and FNA. Link: terrabuilder-nx's link_nro.py, then elf2nro again with the game's own icon. Result:
  `dishwasher-nx.nro`, 613,066,996 bytes, SHA-256 1867c4b9..., in `sdcard/` with `mono/dishwasher-nx.ini` and the
  ICU data. From terrabuilder-nx, edited at build time from the user's checkout (it publishes no license for its
  own code, so this repository carries only the edits): main.c (make_main.py) and the AOT scripts (make_aot.py,
  since 2026-12-12; they were copies before); everything else is used from the checkout as it is.

- 2026-12-12: **first hardware run.** The NRO boots to the title screen on the Switch (OpenGL on nouveau, Mesa
  20.1; 4 controllers found with the Switch mapping). The first button press closed it: the game opens its storage
  then, and `Directory.CreateDirectory("sdmc:/switch/dishwasher-nx/save")` hit a runtime assert
  (`PathInternal.IsDirectorySeparator(fullPath[0])`): the libnx runtime accepts device paths for files, but
  CreateDirectory wants a full path starting with '/'. A rooted "/switch/..." is not an option, because the cwd
  stays romfs:/ for the game's relative reads. Fix: `Xna31Compat.Paths.EnsureDirectory` makes folders under a
  device path with libSystem.Native's `SystemNative_MkDir` (which mono-nx's shim provides), one level at a time.
  It was checked on Linux with a relative `sdmc:` folder: it creates the nested folders, reports "created"
  correctly, and the save file writes. NRO rebuilt: SHA-256 a3fe5644...

- 2026-12-12: **sound crackled on hardware.** Cause: terrabuilder-nx's nx_audio.o was linked but inactive. It only
  takes over through link wraps (`--wrap=SDL_OpenAudioDevice,SDL_SetThreadPriority,audrenWaitFrame,...`), which
  terrabuilder passes for release builds (BEHAVIOR_WRAPS) and build_nro.py did not. Without them SDL's mixer and
  FACT's thread run at the game thread's priority on core 0, which Horizon does not time-slice, so audio
  underruns. build_nro.py now passes the same 11 wraps (audio threads moved to core 2 above the game, a 1024-sample
  buffer, frame pacing, text input); `__wrap_SDL_OpenAudioDevice` and the others are confirmed in the ELF. NRO
  SHA-256 2d4ef6c3... To check on hardware.
- 2026-12-12: **Switch button labels, parked at the user's request.** On the Switch, SDL maps the face buttons by
  position (the log: `a:b1,b:b0,x:b3,y:b2`), so the game's "A" is the bottom button, labelled B. Ready but switched
  off: FNA swaps A/B and X/Y when `FNA_NX_LABEL_BUTTONS=1` (fna-switch.patch; the launcher does not set it), and
  `tools/dishwasher/switch_glyphs.py` redraws the prompts in sprites.xnb in Switch style (dark buttons with the
  game's own letters, L R ZL ZR, - and +). The controls diagram (gfx/controller.xnb, an Xbox 360 pad drawing) is
  not done.
- 2026-12-12: **the release shape, decided by the user: the game file on the SD card.** The final NRO carries
  nothing from the game. The player puts their own package on the SD card, and the NRO prepares it on first run
  (STFS, XEX, XNB, XMA to ADPCM, the effect port, the relink) and runs the game's code in Mono's interpreter (no AOT
  of game code can ship). To plan once the prototype plays well: the on-device XMA decoder, the conversion time,
  and the interpreter's speed.

- 2026-12-12: **the release: a game-free NRO (bring your own game).** `scripts/build_release.sh`, build_nro.py
  `--variant byo`. The NRO holds FNA, Xna31Compat, DishwasherNx, Mono.Cecil (all AOT; LLVM for FNA and DishwasherNx),
  the .NET framework, terrabuilder-nx's controller mapping, and a native helper (`tools/dishwasher/nx/native`):
  FFmpeg 7 (devkitPro switch-ffmpeg: xma2, wmv3, wmav2, asf), libtheoraenc/libvorbisenc/libogg, ReXGlue's Xenos
  disassembler (BSD-3, from Xenia) compiled for AArch64, and file helpers. No game file and no string from the
  game's code are in it (checked: RomFS listing, `strings` on the ELF). Its icon is our own (make_icon.py).
  The player copies their package anywhere under sd:/switch/dishwasher-nx/. On the first start DishwasherNx
  (tools/dishwasher/DishwasherNx) prepares it into sd:/switch/dishwasher-nx/game/ on a libnx text screen: STFS
  extraction, the XEX stub decrypted (AES in C#: the Switch runtime has no native crypto) and the assembly cut
  out, the relink (Relinker.cs, shared with XnaRelink), the 17 effects ported (C# ports of fx360/fx_port/
  xenos_to_ps3; the disassembly from the native helper), the 4 banks rebuilt (XMA decoded by FFmpeg; FFmpeg's
  MS-ADPCM encoder ported to C#, since devkitPro's FFmpeg has no encoder; the same 25 dB rule), the trailer
  converted to Ogg Theora/Vorbis in C. Game XNBs stay compressed: FNA reads LZX itself. Then it asks hbloader to
  start the NRO again (envSetNextLoad, the NRO's path from argv[0] as DWNX_NRO), and later starts go straight to
  the game: the relinked assembly is loaded from the SD card and runs in Mono's interpreter (nothing compiled from
  the game can ship).
  Checks on the desktop, against prepare.sh's outputs from the same package: the extracted assembly, all 17
  effects, all 4 banks and the relinked DLL are byte-identical; the trailer converts; the whole preparation takes
  16 s on the PC (a few minutes expected on the Switch). Played from the prepared folder (a Switch-style relative
  `sdmc:` folder, compressed XNBs): title, menus, a level. Found and fixed on the way: FFmpeg took `sdmc:/...` for a
  protocol (now `file:`); the desktop resolver loaded FNA twice. Not yet run on hardware: the text screen, the
  relaunch, the preparation's speed and memory on the Switch, and the interpreter's frame rate in play.
- 2026-12-12: the personal full-game build is kept (build_nro.py `--variant full`, never to be shared). Both NROs
  now name "youla" as their author.

- 2026-12-12: **one file on the SD card.** The launcher now mounts RomFS at the start of main() and reads its
  config (romfs:/mono/dishwasher-nx.ini) and the ICU data (romfs:/mono/etc/icudt77l.dat) from it, with
  device-absolute paths so the default device stays the SD card; the embedded-BCL mount later is skipped
  (make_main.py). The log moved to sd:/switch/dishwasher-nx-log.txt (a folder that always exists; the launcher
  stops if it cannot open its log). Both variants: only switch/dishwasher-nx.nro is copied now. NROs: release
  f2970864..., personal 0fff9eec...

- 2026-12-12: **the repository becomes xna360-nx**, a base for other XNA 3.1 Xbox 360 games, with this game as the
  first in `games/`. Everything that was not about this game moved to `engine/`, and what was is read from
  `games/dishwasher/game.json` (package IDs, XEX name, assembly and assembly name, sound gain, effect folder, author,
  version), `relink-expected.txt` and `icon.py`. DishwasherNx became XnaNx: the same build for every game, reading
  game.json and relink-expected.txt from the NRO's RomFS. Its native helper is `xnanx` (library and symbols renamed),
  its environment `XNANX_ROOT`/`XNANX_RUNTIME`/`XNANX_NRO`, its stamp `.xnanx-prepared` (a folder prepared by the
  pre-release is prepared again once). New for other games: automatic sound gain when game.json gives none (a pass
  over every bank first, as xwb_to_adpcm.py), effects found by their type reader when it gives no folders, every
  WMV converted (not only the first), the relink accepted without expected counts when nothing is unresolved.
  The effect writer's creator string is now "xna360-nx fx_port" (in fx_port.py and FxPort.cs alike): the 17
  effects differ from before by that string only (with the old string, all 17 are byte-identical to the earlier
  run). Checks after the move, with this package: prepare.sh's outputs are identical to the earlier run (assembly,
  4 banks, 1078 files); XnaNx test passes; a whole desktop preparation takes 23 s and its 1078 files are identical
  to prepare.sh's (XNBs compared unpacked); the relinked DLL is byte-identical to the one in the hardware-tested
  build; the prepared game plays on the desktop through `XnaNx play` (menus, autosave screen). The generated main.c
  differs from the hardware-tested one only in comments and the XnaNx names. Fixed on the way: `XnaNx play` on the
  desktop with a relative root lost its path after changing folder; prepare.sh's ffmpeg calls read the loop's
  stdin. Guide for the next game: `docs/porting.md`.

## What is next

The release on hardware: the first start (text screen, preparation time, relaunch), then play speed in Mono's
interpreter compared with the full build. Then step 5 (audio level, still -4.67 dB) and the parked Switch button
labels.
