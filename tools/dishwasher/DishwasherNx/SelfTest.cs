// Desktop check of the on-device preparation against what scripts/prepare.sh made from the same package:
//   DishwasherNx test <work_dir>
// work_dir is prepare.sh's: game/ (the extracted package), assemblies/, title/ (its outputs), fx-pc/ (its effects).
using System;
using System.IO;
using System.Linq;
using DishwasherNx.Package;

namespace DishwasherNx
{
	static class SelfTest
	{
		public static int Run(string w)
		{
			int bad = 0;
			void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "BAD ")} {what}"); if (!ok) bad++; }

			// XEX -> assembly, byte for byte
			var asm = Xex.Assembly(Xex.Image(File.ReadAllBytes(Path.Combine(w, "game/game.exe.xex"))));
			Check($"XEX: game assembly ({asm.Length} bytes) = prepare.sh's",
				asm.SequenceEqual(File.ReadAllBytes(Path.Combine(w, "assemblies/DishwasherGame.dll"))));

			// effects: unpack + port, byte for byte with fx_port.py
			foreach (var f in Directory.GetFiles(Path.Combine(w, "game/Content/fx"), "*.xnb").OrderBy(x => x))
			{
				var un = Content.Xnb.Unpack(File.ReadAllBytes(f));
				var ported = Effects.FxPort.PortXnb(un, Native.XenosDisasm);
				var reference = File.ReadAllBytes(Path.Combine(w, "fx-pc", Path.GetFileName(f)));
				Check($"effect {Path.GetFileName(f)} = fx_port.py's", ported.SequenceEqual(reference));
			}

			// one small bank: byte for byte, or report where it differs
			string tmp = Path.Combine(Path.GetTempPath(), "dwnx-test");
			Directory.CreateDirectory(tmp);
			foreach (var name in new[] { "vox.xwb", "fx.xwb" })
			{
				string src = Path.Combine(w, "game/Content/sfx", name), dst = Path.Combine(tmp, name);
				var t = System.Diagnostics.Stopwatch.StartNew();
				var (count, pcm) = Audio.WaveBanks.Convert(src, dst);
				var a = File.ReadAllBytes(dst);
				var b = File.ReadAllBytes(Path.Combine(w, "title/Content/sfx", name));
				int same = 0;
				for (int i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] == b[i]) same++;
				Check($"bank {name}: {count} entries ({pcm} PCM) in {t.Elapsed.TotalSeconds:0.0}s, {a.Length} vs {b.Length} bytes, " +
					$"{100.0 * same / Math.Max(a.Length, b.Length):0.000}% identical", a.SequenceEqual(b));
			}
			Console.WriteLine(bad == 0 ? "all checks passed" : $"{bad} checks failed");
			return bad == 0 ? 0 : 1;
		}
	}
}
