# Findings, 2026-12-11 (updated 2026-12-12)

What the user's own package of The Dishwasher: Vampire Smile (XBLA, title 58410A21) holds and what each part needs to
run on FNA. Every number here comes from `scripts/prepare.sh` and the tools in `tools/xna360`; run them again to check.
None of the game's files, code or data are in this repository.

## The package

159 MB, 1,101 files, STFS (LIVE), content type 0x000D0000.

| Part | What it is |
|---|---|
| `default.xex` | XNA's native launcher (`TitleLauncher.pe`), XDK 2.0.8275 |
| `Runtime/v3.1/RuntimeHost.xex` | The .NET Compact Framework CLR with its JIT, and XNA's native side |
| `Runtime/v3.1/*.dll.xex` | mscorlib, System, System.Core, System.Xml(.Linq), Microsoft.Xna.Framework(.Game): XNA 3.1 |
| `game.exe.xex` | A stub (`StubBin.dll`) whose resource "ASSEMBLY" is the game: a .NET assembly, IL only, no P/Invoke; 494 types, 3,960 methods |
| `Content/` | 415 XNB, 4 XACT wave banks + 4 sound banks + global settings, 1 WMV |
| `maps/`, `chars/`, `scene/`, `solo/`, `world/`, `worldmap/` | Ska Studios' own data (`.zkx`, `.zdx`, `.zex`, `.zcx`, `.zsx`, `.zgx`, `.zwx`, `.zax`, `.dw2`): read by the game's code with BinaryReader, plain files for FNA |
| `YukiText*.resources` | The game's text in 8 languages, read with a file-based ResourceManager |
| Root PNGs, `ArcadeInfo.xml` | Dashboard art and achievements list: useful for local achievements |

## Content and FNA

| Kind | Count | FNA | Done |
|---|---|---|---|
| Textures | 394 (360 DXT5, 30 DXT1, 4 Color) | FNA reads Xbox (`x`) XNBs of version 4 (XNA 3.1) and byte-swaps Xbox textures (`X360TexUtil`). A DXT5 atlas decoded with only that swap is correct, so the data is linear (not tiled) | Nothing needed; XNBs are decompressed by `xnb_unpack` for the tools, FNA itself reads LZX |
| Fonts | 3 SpriteFonts | Same readers in 3.1 and 4.0 | To check on the PC |
| Effects | 17 | Not loadable: compiled for the Xenos GPU (big-endian D3D effects, `ps_3_0`, Xbox microcode). MojoShader needs D3D9 bytecode | Ported: each Xenos shader translated to `ps_3_0` (`xenos_to_ps3.py`), the effect rewritten little-endian with its parameters, technique and pass (`fx_port.py`); MojoShader loads all 17 |
| Video | 1 WMV (61 s trailer) | FNA plays Theora and looks for a `.ogv` next to the `.wmv` | Converted (`wmv_to_ogv.py`) |
| Audio | 4 wave banks, XACT 3 version 45, every entry XMA | FAudio reads Xbox (big-endian) banks of version 45, but decodes XMA only through Windows Media Foundation or GStreamer: not on the Switch | Rebuilt as little-endian banks (`xwb_to_adpcm.py`), checked (`xwb_verify.py`) |

### Audio result

| Bank | Entries | XMA in | Out | MS-ADPCM | PCM (ADPCM under 25 dB) | Worst SNR |
|---|---|---|---|---|---|---|
| fx | 156 | 4.2 MB | 21.4 MB | 79 | 77 | 25.3 dB |
| music | 13 | 66.9 MB | 167.9 MB | 13 | 0 | 28.8 dB |
| solo | 12 | 10.5 MB | 64.2 MB | 11 | 1 | 27.0 dB |
| vox | 92 | 1.9 MB | 8.7 MB | 78 | 14 | 25.3 dB |

The XMA decodes to peaks of +4.7 dB over full scale (the 360 mixed in floats and clipped only at the end), so every
bank is lowered by the same -4.67 dB to keep their balance. **Open:** bring the level back, for example with the
global settings' category volumes (`sfxproj.xgs`, XACT allows up to +6 dB), and compare by ear with the 360.

MS-ADPCM blocks are 256 bytes per channel (500 samples), stored as XACT's `wBlockAlign + 22`, the rule FAudio's
`FACT.c` uses; the verifier decodes every entry by that rule and compares it with the XMA.

## What the game calls (cil_refs.py, against FNA's source)

References: mscorlib 3.5, System 3.5, Microsoft.Xna.Framework 3.1, Microsoft.Xna.Framework.Game 3.1.

### XNA 3.1 calls with no FNA (4.0) equivalent of the same shape

| Call | Uses | Bridge |
|---|---|---|
| `SpriteBatch.Begin(SpriteBlendMode)` | 90 | `Begin(SpriteSortMode.Deferred, BlendState.*)`: AlphaBlend, Additive, None |
| `SpriteBatch.Begin(SpriteBlendMode, SpriteSortMode, SaveStateMode)` | 27 | Same, keeping the sort mode; SaveStateMode dropped (4.0 sets states each Begin) |
| `Effect.Begin()` / `End()` | 19 / 19 | Remove; the pass's `Apply()` does the work |
| `EffectPass.Begin()` / `End()` | 19 / 19 | `Apply()` / nothing. In 3.1 these come between an Immediate SpriteBatch.Begin and the draws: check the order |
| `GraphicsDevice.SetRenderTarget(int, RenderTarget2D)` | 45 | `SetRenderTarget(RenderTarget2D)` (index 0) |
| `new RenderTarget2D(device, w, h, mipLevels, SurfaceFormat)` | 18 | `new RenderTarget2D(device, w, h, mipLevels > 1, format, DepthFormat.None)` |
| `RenderTarget2D.GetTexture()` | 48 | The render target itself (in 4.0 it is a Texture2D) |
| `Microsoft.Xna.Framework.Graphics.Color` | about 900 | Moved to `Microsoft.Xna.Framework.Color` in 4.0: a type relink |
| `StorageDevice.OpenContainer`, `StorageContainer.Path`, `.TitleLocation` | 1, 4, 1 | A save folder on the device, and the content root |
| `Thread.SetProcessorAffinity` (Xbox-only .NET CF) | 6 | No-op |
| `ResourceManager.CreateFileBasedResourceManager` | 1 | Check it on modern .NET; else read the `.resources` with `ResourceReader` |

Unchanged in 4.0 and present in FNA: XACT (AudioEngine, WaveBank with the streaming constructor, SoundBank, Cue,
AudioCategory), GamePad (state, capabilities, vibration), Mouse, ContentManager, Game, GraphicsDeviceManager,
EffectParameter, GraphicsDevice.Textures and Clear, VideoPlayer, Rectangle, Vector2/3.

### Xbox Live: whole namespaces FNA does not have

GamerServices (Gamer 75 uses, SignedInGamer 66, Guide 37, GamerPresence 17, PropertyDictionary 20, achievements,
friends, privileges, the GamerServicesComponent) and Net (NetworkSession 168, LeaderboardReader/Entry 58 each,
LeaderboardWriter 9, LocalNetworkGamer 33, packets, invites). Stubs: one signed-in local player per controller,
Guide calls that return at once (storage selector, message boxes, marketplace: the full game unlocked), achievements
kept locally, no online sessions or leaderboards. FNA.NetStub (relinked by XnaToFna) is the starting point to check.

### Paths and file names

The game opens 124 fixed paths (content names and its own data files). All of them match the package's files
exactly, including letter case, so a case-sensitive file system (Linux, the Switch's RomFS) finds them. A few names
are built at run time (`gfx/chars/head` and a number, for example), so those are checked when the game runs.

### How the game draws with effects

In every method that uses an effect, the order is Effect.Begin, SpriteBatch.Begin (Deferred), EffectPass.Begin,
draws, EffectPass.End, SpriteBatch.End, Effect.End. The draws reach the GPU at SpriteBatch.End, while the effect is
still active. In FNA that is the effect argument of SpriteBatch.Begin, and that is how the bridge maps it.
SpriteBlendMode values in the calls: AlphaBlend 51, Additive 30, None 9. Every render target uses 3.1's
SurfaceFormat.Color (1).

## Effects

17 pixel-shader-only effects for SpriteBatch, 9 to 83 lines of Xenos microcode each. Literal constants live in the
last registers (c252-c255). Parameters per effect (from each shader's constant table):

| Effect | Parameters | Lines |
|---|---|---|
| bgrefract | 5 | 40 |
| bloom | 7 | 83 |
| burst, killburst | 4 | 24, 25 |
| comic | 4 (add, burn, a mask sampler) | 18 |
| creep, creeptv | 1 | 19, 30 |
| eightbit | 2 | 58 |
| fade | 5 | 70 |
| filter, oldfilter | 13 | 67, 74 |
| map | 8 | 29 |
| menu | 6 | 38 |
| rainbowthresh | 1 | 40 |
| threedee | 2 (two samplers: red from one, green and blue from the other) | 9 |
| thresh | 11 | 60 |
| toast | 3 | 11 |

Each is rewritten in HLSL from its dump, compiled for FNA (`fx_2_0`, with `fxc` on Windows), and loaded in place of
the Xbox one: by a content override, or by a new XNB with the PC effect.

## Port status (2026-12-12)

| Part | Result |
|---|---|
| Build | Xna31Compat, XnaRelink and XnaLauncher compile on .NET 9 with no NuGet (the SDK and Mono.Cecil of terrabuilder-nx's toolchain) |
| Relink | All 310 expected rewrites, 0 unresolved references (after two fixes: XNA 3.1's `Color(byte,byte,byte,byte)` and multi-dimensional array methods) |
| Effects | 17/17 translated; each checked on the CPU against the original Xenos code (300 random cases each, every predicate and jump branch) and compiled by MojoShader to GLSL |
| Desktop (Linux, Mesa llvmpipe, Xvfb, scripted pad) | Ska logo, title screen, main menu, single player, story intro, a level, saves written and read on restart |
| Switch build | `dishwasher-nx.nro` (613 MB, content in RomFS): game 14,259/14,259 methods AOT (LLVM), FNA 20,222/20,274, Xna31Compat 7,768/7,769 |
| Not yet tested | Anything on Switch hardware; two players; the trailer video; the audio level (still -4.67 dB) |
