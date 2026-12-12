#!/usr/bin/env python3
"""Builds a game's NRO with terrabuilder-nx's toolchain. Everything game-specific comes from games/<game>/:
game.json (id, name, title ID, assembly, author, version...), relink-expected.txt (optional) and icon.py (optional).
Two variants:

  --variant byo    the release: no part of the game. FNA, Xna31Compat, XnaNx (the on-device preparation) and
                   Mono.Cecil AOT-compiled, plus native FFmpeg/Theora/Vorbis and ReXGlue's shader disassembler
                   (engine/nx/native), and game.json in RomFS. The player copies their own package to
                   sd:/switch/<id>/; the first start prepares it there and the game's code then runs in Mono's
                   interpreter.
  --variant full   the relinked game, FNA (with fna-switch.patch) and Xna31Compat AOT-compiled, the game folder in
                   RomFS: a personal build from the player's own files, never to be shared.

    build_nro.py --game games/<game> --variant byo --runtime-dir <dir with XnaNx.dll, FNA.dll, Xna31Compat.dll>
                 --rexglue <renut_nx_ultimate_base checkout> --terrabuilder <terrabuilder-nx checkout>
                 --toolchain <toolchain dir> --fna-src <FNA checkout with fna-switch.patch> --work <dir> --out <dir>
    build_nro.py --game games/<game> --variant full --title <WORK_DIR>/title --terrabuilder ... --toolchain ...
                 --fna-src ... --work <dir> --out <dir>

Needs Docker or Podman and terrabuilder-nx's build image (devkitpro/devkita64 at the digest in its
terrabuilder_pkg/containers.py), and the prebuilt toolchain (terrabuilder-toolchain-2026-11-01.tar.xz, unpacked).
For full, the game folder must already hold the Switch FNA.dll, Xna31Compat.dll, the relinked game and the ported
effects (scripts/build_full.sh does all of it).

Stages (each in the build image, with the work directory at /build, terrabuilder-nx at /work, this repository at
/dw and the toolchain at its usual mounts):
  1. RomFS: the game folder (full) or the preparation's assemblies and game.json (byo), the .NET 9 framework,
     CoreLib, the controller database, the launcher's config and the ICU data.
  2. Native: Theorafile for AArch64 (videos), its dlopen shim, and the launcher objects with Theorafile (and, byo,
     the xnanx helper) added to mono-nx's library table.
  3. AOT: the modules through mono-aot-cross, with terrabuilder-nx's compile script (make_aot.py).
  4. Link: terrabuilder-nx's link_nro.py with the generated main.c (make_main.py), then elf2nro again with the icon.
Output: <out>/sdcard/switch/<id>.nro, the only file to copy to the SD card: the launcher's config and the ICU data are
inside it (romfs:/mono/), and its log goes to sd:/switch/<id>-log.txt.
"""
import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
IMAGE = "docker.io/devkitpro/devkita64@sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282"
DESKTOP_ONLY = {"XnaLauncher.dll", "XnaLauncher.pdb", "XnaLauncher.deps.json", "XnaLauncher.runtimeconfig.json",
                "XnaLauncher", "HostLoader.dll", "crash.txt"}
VARIANTS = ("byo", "full")
# devkitPro portlibs for the byo native helper (pkg-config --static libavformat libavcodec theoraenc vorbisenc ogg)
XNANX_LIBS = ["-lavformat", "-lbz2", "-lavcodec", "-ldav1d", "-lswresample", "-lavutil", "-ltheoraenc", "-ltheoradec",
              "-lvorbisenc", "-lvorbis", "-logg", "-lz"]
TOOLCHAIN_ALIASES = {"sdk": "/mono-nx", "mono-nx-native": "/mono-nx/native", "native-deps": "/fna-install"}
ICU = "sdk/icu/libnx/share/icu/77.1/icudt77l.dat"
# terrabuilder-nx's release link wraps (terrabuilder_pkg/cli.py BEHAVIOR_WRAPS). They switch on nx_audio.o (audio
# threads on their own core above the game, a 1024-sample buffer: without them the mixer starves and the sound
# crackles), nx_gpu_timing.o's frame pacing and nx_input.o's text input.
LINK_WRAPS = [
    "SDL_StartTextInput", "SDL_StopTextInput",
    "SDL_SetThreadPriority", "SDL_OpenAudioDevice", "audrenWaitFrame", "SDL_PauseAudioDevice",
    "SDL_CloseAudioDevice", "nwindowDequeueBuffer", "nwindowQueueBuffer", "nwindowSetSwapInterval",
    "nwindowConfigureBuffer",
]

CONFIG_INI = """[mono]
logging = true
runtime_logging = false
icu = romfs:/mono/etc/icudt77l.dat
assembly_dir = "romfs:/mono/lib_net9.0;romfs:/"
config_dir = romfs:/mono/etc
default_assembly = {assembly}.dll

[nx]
file_io_redirect = sdmc:/switch/{id}-log.txt
exit_process_on_end = true
force_full_application = true
"""


def modules(args):
    """AOT modules (file names; the first is the entry assembly) and the LLVM ones (assembly names)."""
    g = args.game
    if args.variant == "full":
        return [g["assembly"] + ".dll", "FNA.dll", "Xna31Compat.dll"], [g.get("assemblyName", g["assembly"]), "FNA"]
    return ["XnaNx.dll", "FNA.dll", "Xna31Compat.dll", "Mono.Cecil.dll", "Mono.Cecil.Rocks.dll"], ["XnaNx", "FNA"]


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def engine():
    for e in ("docker", "podman"):
        if shutil.which(e):
            return e
    sys.exit("Docker or Podman is required")


def container(args, cmd, entry="sh"):
    mounts = ["-v", f"{args.work}:/build", "-v", f"{args.terrabuilder}:/work:ro", "-v", f"{REPO}:/dw:ro",
              "-v", f"{args.toolchain}:/toolchain:ro"]
    if getattr(args, "rexglue", None):
        mounts += ["-v", f"{args.rexglue}:/rexglue:ro"]
    for comp, target in TOOLCHAIN_ALIASES.items():
        mounts += ["-v", f"{args.toolchain / comp}:{target}:ro"]
    env = ["-e", "PATH=/opt/devkitpro/devkitA64/bin:/opt/devkitpro/tools/bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin"]
    argv = [engine(), "run", "--rm", "--network=none", *env, *mounts, "-w", "/mono-nx", "--entrypoint", entry, IMAGE, *cmd]
    print("+", " ".join(cmd)[:200], flush=True)
    subprocess.run(argv, check=True)


# ------------------------------------------------------------------ 1. RomFS
def stage_romfs(args):
    romfs = args.work / "romfs"
    if romfs.exists():
        shutil.rmtree(romfs)
    if args.variant == "full":
        for name in modules(args)[0]:
            if not (args.title / name).is_file():
                sys.exit(f"missing {name} in {args.title}")
        def ignore(d, names):
            top = Path(d) == args.title
            return {n for n in names if (top and n in DESKTOP_ONLY) or n.endswith(".so") or ".so." in n}
        shutil.copytree(args.title, romfs, ignore=ignore)
    else:
        romfs.mkdir(parents=True)
        for name in ("XnaNx.dll", "FNA.dll", "Xna31Compat.dll"):
            if not (args.runtime_dir / name).is_file():
                sys.exit(f"missing {name} in {args.runtime_dir}")
            shutil.copy2(args.runtime_dir / name, romfs / name)
        for name in ("Mono.Cecil.dll", "Mono.Cecil.Rocks.dll"):
            shutil.copy2(args.toolchain / "cecil" / name, romfs / name)
        # what XnaNx needs to know about the game (engine/XnaNx/Game.cs), and the relink's expected rewrites
        shutil.copy2(args.game_dir / "game.json", romfs / "game.json")
        if (args.game_dir / "relink-expected.txt").is_file():
            shutil.copy2(args.game_dir / "relink-expected.txt", romfs / "relink-expected.txt")
    fw = args.toolchain / "runtime/framework"
    for dll in sorted(fw.glob("*.dll")):
        if dll.name != "System.Private.CoreLib.dll":
            shutil.copy2(dll, romfs / dll.name)
    for dll in sorted((args.toolchain / "facades").glob("*.dll")):       # mscorlib etc. must shadow the closure
        shutil.copy2(dll, romfs / dll.name)
    (romfs / "mono/lib_net9.0").mkdir(parents=True)
    # the launcher's config and the ICU data, read from RomFS before Mono starts (make_main.py)
    (romfs / "mono/etc").mkdir(parents=True)
    (romfs / f"mono/{args.game['id']}.ini").write_text(CONFIG_INI.format(**args.game))
    shutil.copy2(args.toolchain / ICU, romfs / "mono/etc" / Path(ICU).name)
    shutil.copy2(args.toolchain / "runtime/corelib/System.Private.CoreLib.dll", romfs / "mono/lib_net9.0")
    shutil.copy2(args.terrabuilder / "native/gamecontrollerdb.txt", romfs / "gamecontrollerdb.txt")
    n = sum(1 for p in romfs.rglob("*") if p.is_file())
    print(f"romfs: {n} files, {sum(p.stat().st_size for p in romfs.rglob('*') if p.is_file()) >> 20} MiB")


# ------------------------------------------------------------------ 2. Native
def theorafile_sources(makefile):
    """TFSRC_ARCH_GENERIC from Theorafile's Makefile: the portable C sources."""
    out, on = [], False
    for line in makefile.read_text().splitlines():
        if line.startswith("TFSRC_ARCH_GENERIC ="):
            on = True
            continue
        if on:
            item = line.strip().rstrip("\\").strip()
            if item:
                out.append(item)
            if not line.rstrip().endswith("\\"):
                break
    assert "theorafile.c" in out, out
    return out


def xnanx_script(args, bl, cc):
    """Shell lines that build libxnanx.a (xnanx.c with FFmpeg/Theora/Vorbis), libxnanx_xenos.a (ReXGlue's
    disassembler) and dl_shim_Xnanx.c, in the build image."""
    d = args.work / "xnanx"
    if d.exists():
        shutil.rmtree(d)
    d.mkdir()
    shutil.copytree(HERE / "native", d / "src", ignore=shutil.ignore_patterns("*.sh"))
    sdk = "/rexglue/sdk"
    cxx = ("aarch64-none-elf-g++ -include /build/xnanx/src/xnanx_xenos_compat.h -std=gnu++23 -O2 -DSPDLOG_NO_TZ_OFFSET "
           + " ".join(bl.ARCH) + f" -D__SWITCH__ -DFMT_HEADER_ONLY -I{sdk}/include -I{sdk}/thirdparty/fmt/include "
           f"-I{sdk}/thirdparty/spdlog/include -I{sdk}/thirdparty -I/opt/devkitpro/libnx/include")
    xsrc = ["/build/xnanx/src/xnanx_xenos.cpp", "/build/xnanx/src/xnanx_xenos_stubs.cpp",
            f"{sdk}/src/graphics/pipeline/shader/translator.cpp", f"{sdk}/src/graphics/pipeline/shader/translator_disasm.cpp",
            f"{sdk}/src/graphics/pipeline/shader/shader.cpp", f"{sdk}/src/graphics/format/ucode.cpp",
            f"{sdk}/src/core/string_buffer.cpp"]
    lines = ["cd /build/xnanx", "rm -f *.o *.a"]
    lines += [f"{cxx} -c {f} -o x_$(basename {f} .cpp).o" for f in xsrc]
    lines += ["aarch64-none-elf-ar rcs libxnanx_xenos.a x_*.o",
              f"{cc} -I/opt/devkitpro/libnx/include -I/opt/devkitpro/portlibs/switch/include -c src/xnanx.c -o xnanx.o",
              "aarch64-none-elf-ar rcs libxnanx.a xnanx.o",
              "{ echo '#include \"dl_shim_base.h\"'; echo 'void *getsym_Xnanx(const char *name)'; echo '{';"
              " aarch64-none-elf-nm -g --defined-only libxnanx.a libxnanx_xenos.a | awk '$2==\"T\" && $3 ~ /^xnanx_/ {print \"\\tSYM_RESOLVE(\" $3 \");\"}' | sort -u;"
              " echo '\\treturn NULL;'; echo '}'; } > /build/native/dl_shim_Xnanx.c",
              "grep -c SYM_RESOLVE /build/native/dl_shim_Xnanx.c"]
    return lines


def stage_native(args):
    sys.path.insert(0, str(args.terrabuilder))
    from scripts.launcher import build_launcher as bl          # its object list and compile flags
    nat = args.work / "native"
    if nat.exists():
        shutil.rmtree(nat)
    (nat / "objects").mkdir(parents=True)
    # main.c next to a copy of terrabuilder-nx's native/shared (compile_main.sh includes ../../shared)
    shutil.copytree(args.terrabuilder / "native/shared", nat / "shared")
    (nat / "game/source").mkdir(parents=True)
    subprocess.run([sys.executable, str(HERE / "make_main.py"), str(args.terrabuilder),
                    str(nat / "game/source/main.c"), args.variant, str(args.game_dir / "game.json")], check=True)
    # mono-nx's dl_shim.c with Theorafile registered (FNA's DllImport name: libtheorafile)
    src = (args.toolchain / "mono-nx-native/shared/dl_shim.c").read_text()
    def edit(old, new):
        nonlocal src
        assert src.count(old) == 1, old
        src = src.replace(old, new)
    edit('// FNA native libraries\n', '// FNA native libraries\nREGISTER_LIBRARY(Theorafile, "libtheorafile", 0x113)\n')
    edit('    CHECK_LIB_NAME(name, CompressionNative);\n', '    CHECK_LIB_NAME(name, CompressionNative);\n\tCHECK_LIB_NAME(name, Theorafile);\n')
    edit('\t\tCHECK_LIB_SYMBOL(CompressionNative)\n', '\t\tCHECK_LIB_SYMBOL(CompressionNative)\n\t\tCHECK_LIB_SYMBOL(Theorafile)\n')
    if args.variant == "byo":                   # XnaNx's native half, DllImport name "xnanx"
        edit('REGISTER_LIBRARY(Theorafile, "libtheorafile", 0x113)\n',
             'REGISTER_LIBRARY(Theorafile, "libtheorafile", 0x113)\nREGISTER_LIBRARY(Xnanx, "xnanx", 0x114)\n')
        edit('\tCHECK_LIB_NAME(name, Theorafile);\n', '\tCHECK_LIB_NAME(name, Theorafile);\n\tCHECK_LIB_NAME(name, Xnanx);\n')
        edit('\t\tCHECK_LIB_SYMBOL(Theorafile)\n', '\t\tCHECK_LIB_SYMBOL(Theorafile)\n\t\tCHECK_LIB_SYMBOL(Xnanx)\n')
    (nat / "dl_shim.c").write_text("/* mono-nx dl_shim.c with Theorafile (and xnanx) added by xna360-nx build_nro.py */\n" + src)
    tf = "/build/fna-theorafile"
    if (args.work / "fna-theorafile").exists():
        shutil.rmtree(args.work / "fna-theorafile")
    shutil.copytree(args.fna_src / "lib/Theorafile", args.work / "fna-theorafile",
                    ignore=shutil.ignore_patterns("*.so", "*.a", "*.o", "visualc*", "Xcode"))
    cc = "aarch64-none-elf-gcc " + " ".join(bl.ARCH) + " -O2 -ffunction-sections -D__SWITCH__"
    script = ["set -eu", f"cd {tf}", "rm -f *.o",
              # theorafile.c, libtheora (decoder), libvorbis, libogg: the same file list as its Makefile
              f"for f in {' '.join(theorafile_sources(args.fna_src / 'lib/Theorafile/Makefile'))}; do {cc} -I. -Ilib "
              f"-Ilib/ogg -Ilib/vorbis -Ilib/theora -c $f -o $(echo $f | tr / _).o; done",
              "aarch64-none-elf-ar rcs libtheorafile.a *.o",
              # dlopen shim: every exported tf_ symbol
              "{ echo '#include \"dl_shim_base.h\"'; echo 'void *getsym_Theorafile(const char *name)'; echo '{';"
              " aarch64-none-elf-nm -g --defined-only libtheorafile.a | awk '$2==\"T\" && $3 ~ /^tf_/ {print \"\\tSYM_RESOLVE(\" $3 \");\"}' | sort -u;"
              " echo '\\treturn NULL;'; echo '}'; } > /build/native/dl_shim_Theorafile.c",
              "grep -c SYM_RESOLVE /build/native/dl_shim_Theorafile.c"]
    if args.variant == "byo":
        script += xnanx_script(args, bl, cc)
    objects = {}
    sources = {**bl.MONO_NX_SOURCES, **bl.REPO_SOURCES}
    sources["dl_shim.o"] = "/build/native/dl_shim.c"
    sources = {k: v.replace("/work/native/shared/", "/build/native/shared/") for k, v in sources.items()}
    names = list(bl.LINK_ORDER) + ["nx_audio.o", "nx_gpu_timing.o", "dl_shim_Theorafile.o"]
    sources["dl_shim_Theorafile.o"] = "/build/native/dl_shim_Theorafile.c"
    if args.variant == "byo":
        names.append("dl_shim_Xnanx.o")
        sources["dl_shim_Xnanx.o"] = "/build/native/dl_shim_Xnanx.c"
    for obj in names:
        argv = bl.compile_argv(obj, sources[obj], f"/build/native/objects/{obj}", diagnostics=False)
        argv = [a.replace("-I/work/native/shared", "-I/build/native/shared") for a in argv]
        objects[obj] = {"source": sources[obj], "argv": argv, "path": f"/build/native/objects/{obj}"}
        script.append(" ".join(f"'{a}'" for a in argv))
    (nat / "build.sh").write_text("\n".join(script) + "\n")
    container(args, ["/build/native/build.sh"])
    for obj, entry in objects.items():
        host = nat / "objects" / obj
        entry["sha256"], entry["bytes"] = sha256(host), host.stat().st_size
    (nat / "launcher-build.json").write_text(json.dumps({"profile": "release", "diagnostics": False,
                                                          "objects": objects}, indent=2) + "\n")
    # link arguments: terrabuilder-nx's vanilla set, plus the Theorafile shim and library
    link = json.loads((args.terrabuilder / "native/interpreter/link-arguments.json").read_text())
    link["launcher_objects"].append("dl_shim_Theorafile.o")
    link["libraries"].insert(link["libraries"].index("/fna-install/lib/libFNA3D.a"), f"{tf}/libtheorafile.a")
    if args.variant == "byo":
        link["launcher_objects"].append("dl_shim_Xnanx.o")
        at = link["libraries"].index("/fna-install/lib/libFNA3D.a")
        link["libraries"][at:at] = ["/build/xnanx/libxnanx.a", "/build/xnanx/libxnanx_xenos.a",
                                    "-L/opt/devkitpro/portlibs/switch/lib", *XNANX_LIBS, "-lstdc++"]
    (nat / "link-arguments.json").write_text(json.dumps(link, indent=2) + "\n")


# ------------------------------------------------------------------ 3. AOT
def stage_aot(args):
    aot = args.work / "aot"
    if aot.exists():
        shutil.rmtree(aot)
    aot.mkdir()
    # terrabuilder-nx's AOT scripts with this port's edits, generated from its checkout (make_aot.py)
    subprocess.run([sys.executable, str(HERE / "make_aot.py"), str(args.terrabuilder), str(args.work / "aot-tools")], check=True)
    cmd = ["/build/aot-tools/compile_aot.py", "--game-dir", "/build/romfs", "--output-dir", "/build/aot",
           "--corelib-dir", "/toolchain/runtime/corelib", "--runtime-dir", "/toolchain/runtime/framework",
           "--cross-compiler", "/mono-nx/dotnet_runtime/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross",
           "--llvm-compiler-dir", "/toolchain/aot-compiler", "--cecil-path", "/toolchain/cecil/Mono.Cecil.dll",
           "--dotnet", "/toolchain/dotnet/dotnet", "--framework-aot", "/toolchain/framework-aot", "--jobs", str(args.jobs)]
    mods, llvm = modules(args)
    for m in mods:
        cmd += ["--module", m]
    for m in llvm:
        cmd += ["--llvm-module", m]
    container(args, cmd, entry="/usr/bin/python3")


# ------------------------------------------------------------------ 4. Link
def stage_link(args):
    g = args.game
    nro = g["id"] + ".nro"
    out = args.work / "link"
    if out.exists():
        shutil.rmtree(out)
    container(args, ["/work/scripts/native/link_nro.py", "--aot-manifest", "/build/aot/build-manifest.json",
                     "--romfs", "/build/romfs", "--launcher", "/build/native", "--out", "/build/link",
                     "--main-source", "/build/native/game/source/main.c",
                     "--link-arguments", "/build/native/link-arguments.json",
                     "--title", g["name"] if args.variant == "full" else f"{g['name']} ({g['id']})",
                     "--author", g.get("author", ""), "--version", g.get("version", "0.1.0"),
                     *(f"--wrap={w}" for w in LINK_WRAPS)], entry="/usr/bin/python3")
    # the icon, as elf2nro wants it (256x256 JPEG). full: the game's own (GameIcon.png from the player's package);
    # byo: games/<game>/icon.py if there is one, else make_icon.py's from the game's id. Nothing from the game.
    if args.variant == "full":
        icon = args.title / "GameIcon.png"
    else:
        icon = args.work / "icon.png"
        own = args.game_dir / "icon.py"
        cmd = [str(own), str(icon)] if own.is_file() else [str(HERE / "make_icon.py"), str(icon), g["id"], g["name"]]
        subprocess.run([sys.executable, *cmd], check=True)
    if icon.is_file():
        subprocess.run(["convert", str(icon), "-resize", "256x256!", "-quality", "95", str(out / "icon.jpg")], check=True)
        container(args, ["-c", f"cd /build/link && elf2nro mono_nx_fna.elf {nro} --nacp=mono_nx_fna.nacp "
                         "--romfsdir=/build/romfs --icon=icon.jpg"])
    else:
        shutil.copy2(out / "mono_nx_fna.nro", out / nro)


def package(args):
    sd = args.out / "sdcard"
    if sd.exists():
        shutil.rmtree(sd)
    (sd / "switch").mkdir(parents=True)
    name = args.game["id"] + ".nro"
    nro = sd / "switch" / name
    shutil.copy2(args.work / "link" / name, nro)
    receipt = {"nro": str(nro), "nro_sha256": sha256(nro), "nro_bytes": nro.stat().st_size,
               "game": args.game["id"], "variant": args.variant,
               "assemblies": {m: sha256(args.work / "romfs" / m) for m in modules(args)[0]},
               "aot": json.loads((args.work / "aot/build-manifest.json").read_text())["status"]}
    (args.out / "receipt.json").write_text(json.dumps(receipt, indent=2) + "\n")
    print(json.dumps(receipt, indent=2))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", type=Path, required=True, help="the game's folder: games/<game> (with game.json)")
    ap.add_argument("--variant", choices=VARIANTS, default="byo")
    for a in ("--terrabuilder", "--toolchain", "--fna-src", "--work", "--out"):
        ap.add_argument(a, type=Path, required=True)
    ap.add_argument("--title", type=Path, help="full: the game folder (WORK_DIR/title)")
    ap.add_argument("--runtime-dir", type=Path, help="byo: XnaNx.dll, FNA.dll, Xna31Compat.dll")
    ap.add_argument("--rexglue", type=Path, help="byo: a renut_nx_ultimate_base checkout (its sdk: the disassembler)")
    ap.add_argument("--jobs", type=int, default=2)
    ap.add_argument("--stages", default="romfs,native,aot,link,package")
    args = ap.parse_args()
    if args.variant == "full" and not args.title:
        ap.error("--variant full needs --title")
    if args.variant == "byo" and not (args.runtime_dir and args.rexglue):
        ap.error("--variant byo needs --runtime-dir and --rexglue")
    for a in ("game", "title", "runtime_dir", "rexglue", "terrabuilder", "toolchain", "fna_src", "work", "out"):
        if getattr(args, a):
            setattr(args, a, getattr(args, a).resolve())
    args.game_dir = args.game
    args.game = json.loads((args.game_dir / "game.json").read_text())
    for k in ("id", "name", "titleId", "contentType", "assembly"):
        if k not in args.game:
            ap.error(f"{args.game_dir}/game.json has no {k}")
    args.work.mkdir(parents=True, exist_ok=True)
    stages = {"romfs": stage_romfs, "native": stage_native, "aot": stage_aot, "link": stage_link, "package": package}
    for s in args.stages.split(","):
        print(f"== {s}", flush=True)
        stages[s](args)


if __name__ == "__main__":
    main()
