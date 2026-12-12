// Desktop check of the on-device preparation against what scripts/prepare.sh made from the same package:
//   XnaNx test <work_dir>          (game.json from XNANX_RUNTIME, as when playing)
// work_dir is prepare.sh's: game/ (the extracted package), assemblies/, title/ (its outputs), fx-pc/ (its effects),
// reports/audio.json (the gain it used).
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using XnaNx.Package;

namespace XnaNx
{
	static class SelfTest
	{
		public static int Run(string w)
		{
			var cfg = Program.Game;
			int bad = 0;
			void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "BAD ")} {what}"); if (!ok) bad++; }

			// XEX -> assembly, byte for byte
			var asm = Xex.Assembly(Xex.Image(File.ReadAllBytes(Path.Combine(w, "game", cfg.Xex))));
			Check($"XEX: game assembly ({asm.Length} bytes) = prepare.sh's",
				asm.SequenceEqual(File.ReadAllBytes(Path.Combine(w, "assemblies", cfg.Assembly + ".dll"))));

			// effects: unpack + port, byte for byte with fx_port.py (fx-pc/ keeps their paths under the game folder)
			string fxpc = Path.Combine(w, "fx-pc");
			if (Directory.Exists(fxpc))
				foreach (var r in Directory.GetFiles(fxpc, "*.xnb", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
				{
					string rel = Path.GetRelativePath(fxpc, r);
					var un = Content.Xnb.Unpack(File.ReadAllBytes(Path.Combine(w, "game", rel)));
					var ported = Effects.FxPort.PortXnb(un, Native.XenosDisasm);
					Check($"effect {rel} = fx_port.py's", Content.Xnb.IsEffect(un) && ported.SequenceEqual(File.ReadAllBytes(r)));
				}

			// the two smallest banks, with prepare.sh's gain: byte for byte, or report where they differ
			double gainDb = cfg.AudioGainDb ?? JsonDocument.Parse(File.ReadAllBytes(Path.Combine(w, "reports/audio.json")))
				.RootElement.GetProperty("gain_db").GetDouble();
			string tmp = Path.Combine(Path.GetTempPath(), "xnanx-test");
			Directory.CreateDirectory(tmp);
			string gameDir = Path.Combine(w, "game");
			var banks = Directory.GetFiles(gameDir, "*.xwb", SearchOption.AllDirectories)
				.OrderBy(f => new FileInfo(f).Length).Take(2);
			foreach (var src in banks)
			{
				string rel = Path.GetRelativePath(gameDir, src), dst = Path.Combine(tmp, Path.GetFileName(src));
				var t = System.Diagnostics.Stopwatch.StartNew();
				var (count, pcm) = Audio.WaveBanks.Convert(src, dst, gainDb);
				var a = File.ReadAllBytes(dst);
				var b = File.ReadAllBytes(Path.Combine(w, "title", rel));
				int same = 0;
				for (int i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] == b[i]) same++;
				Check($"bank {rel}: {count} entries ({pcm} PCM) in {t.Elapsed.TotalSeconds:0.0}s, {a.Length} vs {b.Length} bytes, " +
					$"{100.0 * same / Math.Max(a.Length, b.Length):0.000}% identical", a.SequenceEqual(b));
			}
			Console.WriteLine(bad == 0 ? "all checks passed" : $"{bad} checks failed");
			return bad == 0 ? 0 : 1;
		}
	}
}
