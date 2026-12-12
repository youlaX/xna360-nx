// DishwasherNx: the entry assembly of the game-free dishwasher-nx.nro.
//
// The NRO carries no part of The Dishwasher: Vampire Smile. The player copies their own Xbox Live Arcade package
// (title 58410A21, the file in 58410A21/000D0000) anywhere under sd:/switch/dishwasher-nx/. On the first start this
// program prepares it there, once, into sd:/switch/dishwasher-nx/game/: the files unpacked, the game's assembly taken
// out of its XEX stub and relinked to FNA, the 17 effects ported to ps_3_0, the XMA wave banks rebuilt as MS-ADPCM,
// the trailer converted to Ogg Theora. Then it starts the NRO again, and from then on runs the game from that folder
// (the game's code in Mono's interpreter: nothing compiled from it can ship).
//
//   DishwasherNx                    prepare if needed, else play          (what the NRO runs)
//   DishwasherNx prepare [root]     prepare only
//   DishwasherNx play [root]        play only
//   DishwasherNx test <work_dir>    desktop: check each step against scripts/prepare.sh's outputs
//
// Paths: DWNX_ROOT (default sdmc:/switch/dishwasher-nx), DWNX_RUNTIME (FNA.dll, Xna31Compat.dll and
// gamecontrollerdb.txt; default romfs:/ on the Switch, else this program's folder), DWNX_NRO (the NRO, to relaunch).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DishwasherNx.Package;

namespace DishwasherNx
{
	static class Program
	{
		public const uint TitleId = 0x58410A21, ContentType = 0x000D0000;
		const string Stamp = ".dwnx-prepared";
		const string StampVersion = "dwnx-prepare 1";

		static string Root => Environment.GetEnvironmentVariable("DWNX_ROOT") ?? "sdmc:/switch/dishwasher-nx";
		static string Runtime => Environment.GetEnvironmentVariable("DWNX_RUNTIME")
			?? (Native.IsDir("romfs:/") ? "romfs:/" : AppContext.BaseDirectory);

		static string Join(string a, string b) => a.EndsWith("/") ? a + b : a + "/" + b;

		static int Main(string[] args)
		{
			string mode = args.Length > 0 ? args[0] : "auto";
			if (args.Length > 1 && mode != "test") Environment.SetEnvironmentVariable("DWNX_ROOT", args[1]);
			switch (mode)
			{
				case "test": return SelfTest.Run(args[1]);
				case "prepare": return Prepare(relaunch: false) ? 0 : 1;
				case "play": return Play();
				default:
					string game = Join(Root, "game");
					bool prepared = Native.IsFile(Join(game, Stamp)) && File.ReadAllText(Join(game, Stamp)).Trim() == StampVersion;
					if (prepared) return Play();
					return Prepare(relaunch: true) ? 0 : 1;
			}
		}

		// ------------------------------------------------------------------ play
		static int Play()
		{
			string game = Join(Root, "game");
			Environment.SetEnvironmentVariable("FNA_NX_TITLE_LOCATION", game);
			Environment.SetEnvironmentVariable("XNA31COMPAT_TITLE_DIR", game);
			if (ChDir(game) != 0) throw new IOException("cannot enter " + game);
			string runtime = Runtime;
			// FNA and Xna31Compat: the runtime finds them itself on the Switch (RomFS is on its assembly path); on the
			// desktop they come from DWNX_RUNTIME, each loaded once (two copies of FNA would be two Game types).
			var loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
			AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
			{
				string name = new AssemblyName(e.Name).Name;
				lock (loaded)
				{
					if (loaded.TryGetValue(name, out var a)) return a;
					string p = Join(runtime, name + ".dll");
					if (!Native.IsFile(p)) return null;
					return loaded[name] = Assembly.LoadFrom(p);
				}
			};
			ScriptedPad.StartFromEnvironment();   // desktop testing only (XNALAUNCHER_PAD)
			var asm = Assembly.Load(File.ReadAllBytes(Join(game, "DishwasherGame.dll")));
			var entry = asm.EntryPoint ?? throw new InvalidOperationException("the game has no entry point");
			try
			{
				object r = entry.Invoke(null, entry.GetParameters().Length == 0 ? null : new object[] { Array.Empty<string>() });
				return r is int code ? code : 0;
			}
			catch (TargetInvocationException e) when (e.InnerException != null)
			{
				Console.Error.WriteLine(e.InnerException);
				throw;
			}
		}

		// ------------------------------------------------------------------ prepare
		static bool Prepare(bool relaunch)
		{
			Native.dwnx_console_init();
			var sw = Stopwatch.StartNew();
			void Say(string s) { Native.Print(s + "\n"); Console.WriteLine("[dwnx] " + s); }
			Say("dishwasher-nx: preparing The Dishwasher: Vampire Smile from your own package.");
			Say("This happens once and takes a few minutes. Keep the console awake.\n");
			try
			{
				new Preparer(Root, Runtime, Say).Run();
				File.WriteAllText(Join(Join(Root, "game"), Stamp), StampVersion + "\n");
				Say($"\nDone in {sw.Elapsed.TotalMinutes:0.0} minutes.");
				string nro = Environment.GetEnvironmentVariable("DWNX_NRO");
				if (relaunch && nro != null && Native.Relaunch(nro))
				{
					Say("Starting the game...");
					Native.dwnx_console_exit();
					return true;
				}
				Say("Press + to exit, then start dishwasher-nx again to play.");
				while (Native.dwnx_console_wait_plus() != 0) System.Threading.Thread.Sleep(16);
				Native.dwnx_console_exit();
				return true;
			}
			catch (Exception e)
			{
				Say("\nPreparation failed:\n" + e.Message);
				Console.Error.WriteLine(e);
				Say("\nThe details are in sd:/switch/dishwasher-nx-log.txt. Press + to exit.");
				while (Native.dwnx_console_wait_plus() != 0) System.Threading.Thread.Sleep(16);
				Native.dwnx_console_exit();
				return false;
			}
		}

		// libSystem.Native: mono-nx provides it on the Switch, .NET on the desktop. Directory.CreateDirectory and
		// SetCurrentDirectory assert on device paths (sdmc:/...), so folders and the cwd go through these.
		[DllImport("libSystem.Native", EntryPoint = "SystemNative_MkDir")]
		static extern int MkDir([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
		[DllImport("libSystem.Native", EntryPoint = "SystemNative_ChDir")]
		static extern int ChDir([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

		public static void MkDirs(string path)
		{
			int colon = path.IndexOf(":/", StringComparison.Ordinal);
			if (colon <= 0 || path.IndexOf('/') < colon) { Directory.CreateDirectory(path); return; }   // desktop paths
			string cur = path.Substring(0, colon + 2);
			foreach (var part in path.Substring(colon + 2).Split('/', StringSplitOptions.RemoveEmptyEntries))
			{
				cur = Join(cur, part);
				MkDir(cur, 0x1FF);
			}
		}
	}

	/// <summary>The preparation steps, in order. Every output goes to root/game; temporary files to root/.work.</summary>
	sealed class Preparer
	{
		readonly string root, runtime, game, work;
		readonly Action<string> say;

		public Preparer(string root, string runtime, Action<string> say)
		{
			this.root = root; this.runtime = runtime; this.say = say;
			game = J(root, "game"); work = J(root, ".work");
		}

		static string J(string a, string b) => a.EndsWith("/") ? a + b : a + "/" + b;

		public string FindPackage()
		{
			var stack = new Stack<string>();
			stack.Push(root);
			while (stack.Count > 0)
			{
				string dir = stack.Pop();
				foreach (var (name, isDir) in Native.ListDir(dir))
				{
					string p = J(dir, name);
					if (isDir)
					{
						if (name != "game" && name != ".work") stack.Push(p);
						continue;
					}
					var probe = Stfs.Probe(p);
					if (probe.HasValue && probe.Value.Title == Program.TitleId && probe.Value.Content == Program.ContentType) return p;
				}
			}
			return null;
		}

		void RemoveTree(string dir)
		{
			foreach (var (name, isDir) in Native.ListDir(dir))
			{
				string p = J(dir, name);
				if (isDir) RemoveTree(p);
				else Native.Remove(p);
			}
			Native.Remove(dir);
		}

		public void Run()
		{
			say("[1/7] Looking for your package in " + root + " ...");
			if (Native.IsDir(work)) RemoveTree(work);          // a preparation that stopped half way
			string pkg = FindPackage() ?? throw new FileNotFoundException(
				"No package of The Dishwasher: Vampire Smile (title 58410A21) was found.\n" +
				"Copy the file from your 58410A21/000D0000 folder into " + root + "/ and start again.");
			say("      found " + pkg);
			Program.MkDirs(game);
			Program.MkDirs(work);

			say("[2/7] Unpacking the package ...");
			var xwb = new List<string>();
			string wmv = null;
			byte[] xex = null;
			var fx = new List<string>();
			using (var stfs = new Stfs(pkg))
			{
				var entries = stfs.Entries();
				var byIndex = entries.ToDictionary(e => e.Index);
				int n = 0;
				foreach (var e in entries)
				{
					string rel = stfs.PathOf(e, byIndex);
					if (rel.StartsWith("Runtime/", StringComparison.OrdinalIgnoreCase) || rel == "Runtime") continue;
					if (e.Dir) { Program.MkDirs(J(game, rel)); Program.MkDirs(J(work, rel)); continue; }
					string lower = rel.ToLowerInvariant();
					if (lower == "game.exe.xex")
					{
						var m = new MemoryStream();
						stfs.Extract(e, m);
						xex = m.ToArray();
						continue;
					}
					if (lower.EndsWith(".xex")) continue;
					bool toWork = lower.EndsWith(".xwb") || lower.EndsWith(".wmv") || lower.StartsWith("content/fx/");
					string dst = J(toWork ? work : game, rel);
					using (var o = File.Create(dst)) stfs.Extract(e, o);
					if (lower.EndsWith(".xwb")) xwb.Add(rel);
					else if (lower.EndsWith(".wmv")) wmv = rel;
					else if (lower.StartsWith("content/fx/") && lower.EndsWith(".xnb")) fx.Add(rel);
					if (++n % 100 == 0) say($"      {n} files");
				}
				say($"      {n} files");
			}
			if (xex == null) throw new InvalidDataException("game.exe.xex is missing from the package");

			say("[3/7] Taking the game out of its Xbox stub and relinking it to FNA ...");
			var asmBytes = Xex.Assembly(Xex.Image(xex));
			string orig = J(work, "DishwasherGame.orig.dll");
			File.WriteAllBytes(orig, asmBytes);
			var expected = Relinker.ParseExpected(ReadResource("relink-expected.txt"));
			var log = new StringWriter();
			bool ok = Relinker.Relink(orig, J(runtime, "FNA.dll"), J(runtime, "Xna31Compat.dll"), J(game, "DishwasherGame.dll"), expected, log);
			Console.WriteLine(log);
			if (!ok) throw new InvalidDataException("the relink did not match (an unexpected version of the game?):\n" +
				string.Join("\n", log.ToString().Split('\n').Where(l => l.StartsWith("BAD") || l.StartsWith("unresolved")).Take(8)));

			say($"[4/7] Porting the {fx.Count} effects to the Switch's GPU ...");
			foreach (var rel in fx)
			{
				var unpacked = Content.Xnb.Unpack(File.ReadAllBytes(J(work, rel)));
				File.WriteAllBytes(J(game, rel), Effects.FxPort.PortXnb(unpacked, Native.XenosDisasm));
			}

			say($"[5/7] Converting the {xwb.Count} sound banks (the longest step) ...");
			foreach (var rel in xwb)
			{
				string name = Path.GetFileName(rel);
				int last = -1;
				var (count, pcm) = Audio.WaveBanks.Convert(J(work, rel), J(game, rel), progress: p =>
				{
					// one line per 10%
					var parts = p.Split(' ')[1].Split('/');
					int pct = int.Parse(parts[0]) * 100 / int.Parse(parts[1]) / 10 * 10;
					if (pct != last) { last = pct; say($"      {name}: {pct}%"); }
				});
			}

			say("[6/7] Converting the trailer ...");
			if (wmv != null)
			{
				string ogv = J(game, Path.ChangeExtension(wmv, ".ogv"));
				int r = Native.WmvToOgv(J(work, wmv), ogv);
				if (r != 0) say($"      the trailer could not be converted ({r}); the game runs without it");
			}

			say("[7/7] Finishing ...");
			string db = J(runtime, "gamecontrollerdb.txt");
			if (Native.IsFile(db)) File.WriteAllBytes(J(game, "gamecontrollerdb.txt"), File.ReadAllBytes(db));
			RemoveTree(work);
		}

		static IEnumerable<string> ReadResource(string name)
		{
			using var s = typeof(Preparer).Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
			using var r = new StreamReader(s);
			return r.ReadToEnd().Split('\n');
		}
	}
}
