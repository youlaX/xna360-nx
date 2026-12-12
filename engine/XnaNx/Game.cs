// The game this NRO is for: games/<game>/game.json, which build_nro.py puts in the NRO's RomFS (romfs:/game.json)
// next to games/<game>/relink-expected.txt. Read with JsonDocument (no reflection: fine under Mono AOT).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace XnaNx
{
	sealed class Game
	{
		/// <summary>Short name: the NRO's file name and the SD card folder (sd:/switch/&lt;id&gt;).</summary>
		public string Id;
		/// <summary>The game's full name, for messages.</summary>
		public string Name;
		/// <summary>The XBLA package to look for: title ID and content type of its STFS header.</summary>
		public uint TitleId, ContentType;
		/// <summary>The XEX stub that holds the game's .NET assembly (in the package's root).</summary>
		public string Xex = "game.exe.xex";
		/// <summary>The file name the relinked game is written as (without .dll).</summary>
		public string Assembly;
		/// <summary>One gain for every wave bank (dB), or null for automatic: lower all banks by as much as the
		/// loudest needs to fit 16 bits (xwb_to_adpcm.py --gain-db auto).</summary>
		public double? AudioGainDb;
		/// <summary>Folders whose .xnb files are effects (prefixes, case-insensitive). Null: every .xnb is checked.</summary>
		public List<string> EffectDirs;

		public static Game Load(string path)
		{
			using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
			var r = doc.RootElement;
			string S(string k) => r.TryGetProperty(k, out var v) ? v.GetString() : null;
			uint H(string k) => uint.Parse(S(k) ?? throw new InvalidDataException("game.json: no " + k), NumberStyles.HexNumber);
			var g = new Game
			{
				Id = S("id") ?? throw new InvalidDataException("game.json: no id"),
				Name = S("name") ?? S("id"),
				TitleId = H("titleId"),
				ContentType = H("contentType"),
				Xex = S("xex") ?? "game.exe.xex",
				Assembly = S("assembly") ?? throw new InvalidDataException("game.json: no assembly"),
			};
			if (r.TryGetProperty("audioGainDb", out var gain) && gain.ValueKind == JsonValueKind.Number)
				g.AudioGainDb = gain.GetDouble();
			if (r.TryGetProperty("effectDirs", out var fx) && fx.ValueKind == JsonValueKind.Array)
			{
				g.EffectDirs = new List<string>();
				foreach (var e in fx.EnumerateArray()) g.EffectDirs.Add(e.GetString().ToLowerInvariant());
			}
			return g;
		}

		public string Package => $"{TitleId:X8}/{ContentType:X8}";
	}
}
