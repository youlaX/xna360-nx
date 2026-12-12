#!/usr/bin/env python3
"""Builds dishwasher-nx.nro: the relinked game, FNA (with fna-switch.patch) and Xna31Compat, AOT-compiled for the
Switch with terrabuilder-nx's toolchain and linked into an NRO with the game folder in RomFS.

    build_nro.py --title <WORK_DIR>/title --terrabuilder <terrabuilder-nx checkout> --toolchain <toolchain dir>
                 --fna-src <FNA checkout with fna-switch.patch> --work <build dir> --out <output dir>

Needs Docker or Podman and terrabuilder-nx's build image (devkitpro/devkita64 at the digest in its
terrabuilder_pkg/containers.py), and the prebuilt toolchain (terrabuilder-toolchain-2026-11-01.tar.xz, unpacked).
The game folder must already hold the Switch FNA.dll, Xna31Compat.dll, the relinked DishwasherGame.dll and the
ported effects (docs/CONTINUE.md).

Stages (each in the build image, with the work directory at /build, terrabuilder-nx at /work, this repository at
/dw and the toolchain at its usual mounts):
  1. RomFS: the game folder without desktop files, the .NET 9 framework, CoreLib, the controller database.
  2. Native: Theorafile for AArch64 (the trailer), its dlopen shim, and the launcher objects with Theorafile added
     to mono-nx's library table.
  3. AOT: DishwasherGame, FNA and Xna31Compat through mono-aot-cross (LLVM for the game and FNA).
  4. Link: terrabuilder-nx's link_nro.py with the Dishwasher main.c, then elf2nro again with the game's icon.
Output: <out>/sdcard/ to copy to the SD card root (switch/dishwasher-nx.nro, mono/dishwasher-nx.ini, mono/etc/ICU).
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
REPO = HERE.parents[2]
IMAGE = "docker.io/devkitpro/devkita64@sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282"
DESKTOP_ONLY = {"XnaLauncher.dll", "XnaLauncher.pdb", "XnaLauncher.deps.json", "XnaLauncher.runtimeconfig.json",
                "HostLoader.dll", "crash.txt"}
MODULES = ["DishwasherGame.dll", "FNA.dll", "Xna31Compat.dll"]
LLVM_MODULES = ["game", "FNA"]          # assembly names (DishwasherGame.dll is "game")
TOOLCHAIN_ALIASES = {"sdk": "/mono-nx", "mono-nx-native": "/mono-nx/native", "native-deps": "/fna-install"}
ICU = "sdk/icu/libnx/share/icu/77.1/icudt77l.dat"
TITLE = "The Dishwasher: Vampire Smile"
AUTHOR = "Ska Studios (dishwasher-nx port)"
VERSION = "0.1.0"
# terrabuilder-nx's release link wraps (terrabuilder_pkg/cli.py BEHAVIOR_WRAPS). They switch on nx_audio.o (audio
# threads on their own core above the game, a 1024-sample buffer: without them the mixer starves and the sound
# crackles), nx_gpu_timing.o's frame pacing and nx_input.o's text input.
LINK_WRAPS = [
    "SDL_StartTextInput", "SDL_StopTextInput",
    "SDL_SetThreadPriority", "SDL_OpenAudioDevice", "audrenWaitFrame", "SDL_PauseAudioDevice",
    "SDL_CloseAudioDevice", "nwindowDequeueBuffer", "nwindowQueueBuffer", "nwindowSetSwapInterval",
    "nwindowConfigureBuffer",
]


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
    for name in MODULES:
        if not (args.title / name).is_file():
            sys.exit(f"missing {name} in {args.title}")
    def ignore(d, names):
        top = Path(d) == args.title
        return {n for n in names if (top and n in DESKTOP_ONLY) or n.endswith(".so") or ".so." in n}
    shutil.copytree(args.title, romfs, ignore=ignore)
    fw = args.toolchain / "runtime/framework"
    for dll in sorted(fw.glob("*.dll")):
        if dll.name != "System.Private.CoreLib.dll":
            shutil.copy2(dll, romfs / dll.name)
    for dll in sorted((args.toolchain / "facades").glob("*.dll")):       # mscorlib etc. must shadow the closure
        shutil.copy2(dll, romfs / dll.name)
    (romfs / "mono/lib_net9.0").mkdir(parents=True)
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


def stage_native(args):
    sys.path.insert(0, str(args.terrabuilder))
    from scripts.launcher import build_launcher as bl          # its object list and compile flags
    nat = args.work / "native"
    if nat.exists():
        shutil.rmtree(nat)
    (nat / "objects").mkdir(parents=True)
    # main.c next to a copy of terrabuilder-nx's native/shared (compile_main.sh includes ../../shared)
    shutil.copytree(args.terrabuilder / "native/shared", nat / "shared")
    (nat / "dishwasher/source").mkdir(parents=True)
    subprocess.run([sys.executable, str(HERE / "make_main.py"), str(args.terrabuilder),
                    str(nat / "dishwasher/source/main.c")], check=True)
    # mono-nx's dl_shim.c with Theorafile registered (FNA's DllImport name: libtheorafile)
    src = (args.toolchain / "mono-nx-native/shared/dl_shim.c").read_text()
    def edit(old, new):
        nonlocal src
        assert src.count(old) == 1, old
        src = src.replace(old, new)
    edit('// FNA native libraries\n', '// FNA native libraries\nREGISTER_LIBRARY(Theorafile, "libtheorafile", 0x113)\n')
    edit('    CHECK_LIB_NAME(name, CompressionNative);\n', '    CHECK_LIB_NAME(name, CompressionNative);\n\tCHECK_LIB_NAME(name, Theorafile);\n')
    edit('\t\tCHECK_LIB_SYMBOL(CompressionNative)\n', '\t\tCHECK_LIB_SYMBOL(CompressionNative)\n\t\tCHECK_LIB_SYMBOL(Theorafile)\n')
    (nat / "dl_shim.c").write_text("/* mono-nx dl_shim.c with Theorafile added by dishwasher-nx build_nro.py */\n" + src)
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
    objects = {}
    sources = {**bl.MONO_NX_SOURCES, **bl.REPO_SOURCES}
    sources["dl_shim.o"] = "/build/native/dl_shim.c"
    sources = {k: v.replace("/work/native/shared/", "/build/native/shared/") for k, v in sources.items()}
    names = list(bl.LINK_ORDER) + ["nx_audio.o", "nx_gpu_timing.o", "dl_shim_Theorafile.o"]
    sources["dl_shim_Theorafile.o"] = "/build/native/dl_shim_Theorafile.c"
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
    (nat / "link-arguments.json").write_text(json.dumps(link, indent=2) + "\n")


# ------------------------------------------------------------------ 3. AOT
def stage_aot(args):
    aot = args.work / "aot"
    if aot.exists():
        shutil.rmtree(aot)
    aot.mkdir()
    cmd = ["/dw/tools/dishwasher/nx/compile_aot.py", "--game-dir", "/build/romfs", "--output-dir", "/build/aot",
           "--corelib-dir", "/toolchain/runtime/corelib", "--runtime-dir", "/toolchain/runtime/framework",
           "--cross-compiler", "/mono-nx/dotnet_runtime/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross",
           "--llvm-compiler-dir", "/toolchain/aot-compiler", "--cecil-path", "/toolchain/cecil/Mono.Cecil.dll",
           "--dotnet", "/toolchain/dotnet/dotnet", "--framework-aot", "/toolchain/framework-aot", "--jobs", str(args.jobs)]
    for m in MODULES:
        cmd += ["--module", m]
    for m in LLVM_MODULES:
        cmd += ["--llvm-module", m]
    container(args, cmd, entry="/usr/bin/python3")


# ------------------------------------------------------------------ 4. Link
def stage_link(args):
    out = args.work / "link"
    if out.exists():
        shutil.rmtree(out)
    container(args, ["/work/scripts/native/link_nro.py", "--aot-manifest", "/build/aot/build-manifest.json",
                     "--romfs", "/build/romfs", "--launcher", "/build/native", "--out", "/build/link",
                     "--main-source", "/build/native/dishwasher/source/main.c",
                     "--link-arguments", "/build/native/link-arguments.json",
                     "--title", TITLE, "--author", AUTHOR, "--version", VERSION,
                     *(f"--wrap={w}" for w in LINK_WRAPS)], entry="/usr/bin/python3")
    # the game's own icon (from the player's package), as elf2nro wants it: 256x256 JPEG
    icon = args.title / "GameIcon.png"
    if icon.is_file():
        subprocess.run(["convert", str(icon), "-resize", "256x256!", "-quality", "95", str(out / "icon.jpg")], check=True)
        container(args, ["-c", "cd /build/link && elf2nro mono_nx_fna.elf dishwasher-nx.nro --nacp=mono_nx_fna.nacp "
                         "--romfsdir=/build/romfs --icon=icon.jpg"])
    else:
        shutil.copy2(out / "mono_nx_fna.nro", out / "dishwasher-nx.nro")


def package(args):
    sd = args.out / "sdcard"
    if sd.exists():
        shutil.rmtree(sd)
    (sd / "switch").mkdir(parents=True)
    (sd / "mono/etc").mkdir(parents=True)
    nro = sd / "switch/dishwasher-nx.nro"
    shutil.copy2(args.work / "link/dishwasher-nx.nro", nro)
    (sd / "mono/dishwasher-nx.ini").write_text("""[mono]
logging = true
runtime_logging = false
icu = /mono/etc/icudt77l.dat
assembly_dir = "/mono/lib_net9.0;/mono/framework_net9.0;/"
config_dir = /mono/etc
default_assembly = DishwasherGame.dll

[nx]
file_io_redirect = /mono/dishwasher-nx-log.txt
exit_process_on_end = true
force_full_application = true
""")
    shutil.copy2(args.toolchain / ICU, sd / "mono/etc" / Path(ICU).name)
    receipt = {"nro": str(nro), "nro_sha256": sha256(nro), "nro_bytes": nro.stat().st_size,
               "assemblies": {m: sha256(args.work / "romfs" / m) for m in MODULES},
               "aot": json.loads((args.work / "aot/build-manifest.json").read_text())["status"]}
    (args.out / "receipt.json").write_text(json.dumps(receipt, indent=2) + "\n")
    print(json.dumps(receipt, indent=2))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for a in ("--title", "--terrabuilder", "--toolchain", "--fna-src", "--work", "--out"):
        ap.add_argument(a, type=Path, required=True)
    ap.add_argument("--jobs", type=int, default=2)
    ap.add_argument("--stages", default="romfs,native,aot,link,package")
    args = ap.parse_args()
    for a in ("title", "terrabuilder", "toolchain", "fna_src", "work", "out"):
        setattr(args, a, getattr(args, a).resolve())
    args.work.mkdir(parents=True, exist_ok=True)
    stages = {"romfs": stage_romfs, "native": stage_native, "aot": stage_aot, "link": stage_link, "package": package}
    for s in args.stages.split(","):
        print(f"== {s}", flush=True)
        stages[s](args)


if __name__ == "__main__":
    main()
