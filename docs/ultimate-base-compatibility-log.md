# dishwasher-nx: compatibility log against renut_nx_ultimate_base

Why The Dishwasher: Vampire Smile (XBLA, title 58410A21) cannot be ported with the ultimate base's method as it stands.
Times are Africa/Cairo (UTC+02:00), 2026-12-11. Every finding comes from the user's own package (`58410A21\000D0000`,
159,019,008 bytes, 1,101 files), extracted outside the repository; no game data is in this repo.

**Status: blocked at step 0. Nothing has been generated, built or run**, so the error below is the failure the base's
own code leads to, read from its source, not one seen in a log. It becomes an observed error at the first PC run.

## The error

```text
REX_FATAL: Call to invalid or unregistered function at guest address 0x????????
```

Raised by `sdk/src/system/function_dispatcher.cpp` (`InvalidFunctionTrap`) the first time the game's own code runs.
With `s4ep2_bad_call_registers` on, a `[bad call] target ... lr ...` line comes before it. The address will be in memory
the .NET runtime allocated for JIT output, not inside any XEX image, so it cannot be fixed by registering it in
`app/overrides.toml`: it changes from run to run and the code at it did not exist when the code was generated.

## Log

| Time | Step | Finding | Evidence |
|---|---|---|---|
| 19:29 | Read the base's prompt | The method assumes one native `default.xex` holding the game's code: code generation, then hooks, machine copies, PGO on that code | `docs/porting-a-360-game-prompt.md`, steps 1-9 |
| 19:30 | Engine | The game is built on Microsoft XNA (C# on the .NET Compact Framework for Xbox 360) | Wikipedia's infobox; Ska Studios: all its games are XNA |
| 19:31 | Base docs | No port from this base or renut-nx has been an XNA or .NET game. XNA is named once, in ultimate-fixes.md row 75, only as a source for float-texture filtering rules | `grep -ri xna docs/` |
| 19:48 | Package received | 159 MB, 1,101 files, extracted with the base's `tools/stfs_extract.py` | "1129 entries, 148.0 MiB written" |
| 19:49 | `default.xex` | Native but only the launcher: `TitleLauncher.pe`, image 0xF0000 (960 KB), XDK 2.0.8275 | `tools/xex_info.py` |
| 19:49 | `Runtime/v3.1/RuntimeHost.xex` | Native, 3 MB: the .NET CF CLR with its JIT and XNA's native side (D3D9, D3DX9, XACT3, XAudio2, XMedia, Xbox Live libraries). A second module, loaded at run time with XexLoadImage | `tools/xex_info.py` |
| 19:50 | `game.exe.xex` | A stub, `StubBin.dll`, whose resource "ASSEMBLY" is the game | `tools/xex_info.py`: resource_info `ASSEMBLY` |
| 19:51 | Decrypted `game.exe.xex` | The game is a .NET assembly, CLR v2.0.50727, IL only (CLI flags 0x1), no P/Invoke: 494 types, 3,960 methods, 4,079 fields. No PowerPC code of the game exists in the package | `tools/dishwasher/xex_basic_decrypt.py`; BSJB metadata at 0xF2830 |
| 19:51 | Other assemblies | mscorlib, System, System.Core, System.Xml(.Linq), Microsoft.Xna.Framework(.Game): XNA 3.1, the same stub form | `Runtime/v3.1/*.dll.xex` |
| 19:52 | Audio | XACT 3 wave banks (version 45), every entry XMA | fx.xwb, music.xwb, solo.xwb, vox.xwb headers |
| 19:53 | Base SDK | The SDK has no JIT and no path for code made at run time | see below |

## Where each part of the base fails

| Base part | What it assumes | What this game has | Result |
|---|---|---|---|
| Code generation (`tools/codegen.ps1`, `renut_manifest.toml`) | The game's functions are PowerPC in the XEX | Launcher and runtime are PowerPC; the game's 3,960 methods are CIL, made into PowerPC by the JIT while the game runs | Generates the runtime, not the game |
| The SDK's execution | Every guest function was translated ahead of time | Code written to memory and run | `sdk/src/system/xthread.cpp:861` "JIT execution replaced with direct function calls"; `sdk/src/system/elf_module.cpp:148` "No JIT backend to notify about executable code"; `xboxkrnl_module.cpp:59,91,111` "TODO: JIT" |
| `tools/built_ptr_scan.py` (port 191) | Missing targets are addresses built in code from constants | Targets are allocated at run time | Finds nothing to register |
| `app/overrides.toml` function registration | A fixed address, the same every run | JIT output moves with each run | Cannot be used |
| One module | Everything in `default.xex` | `RuntimeHost.xex` loaded with XexLoadImage (`sdk/src/kernel/xboxkrnl/xboxkrnl_modules.cpp:86`, LoadUserModule) | Its code would need its own generation; not tried |
| Machine copies, hot functions, hand-written natives, PGO (steps 6, 9) | The hot code is generated code | The hot code is the game's, which is JIT output | Would only speed up the runtime |
| Calling-convention census (step 2) | The generated code follows the 360 ABI | The JIT's code is not in the census | Does not cover the game |
| Renut renderer and D3D hooks (step 3) | Bound to the game's D3D functions | D3D9 is linked into `RuntimeHost.xex` and called by XNA's native layer | Could bind there, but only matters if the game's code can run |
| Audio (XMA path, step 5) | XMA through the SDK | XMA in XACT banks | Not a blocker by itself |

## What would fix it

- **Inside the base (route A):** an interpreter or JIT for guest code made at run time, PowerPC to ARM64 on the Switch,
  plus code generation for `RuntimeHost.xex` as a second module. New SDK work no port has done, and all the game's
  code would run through it, outside the base's speed work.
- **Outside the base (route C, recommended):** run the game's CIL directly on a modern .NET with FNA, the way
  terrabuilder-nx runs Terraria on Switch homebrew (Mono AOT, no JIT). Plan and gaps:
  [dishwasher-notes.md](dishwasher-notes.md).

## For the base's maintainers

Not a fault in the base: it was built for native games, and this is a game type it never targeted. A check worth
adding to its step 1: run `tools/xex_info.py` on every `.xex` in the package and stop if a module's original name is
`StubBin.dll` with an `ASSEMBLY` resource, or if a `Runtime/` folder with `RuntimeHost.xex` is present. Those mark an
XNA game.
