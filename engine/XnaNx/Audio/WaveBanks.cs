// C# port of engine/xna360/xwb_to_adpcm.py: rebuilds the Xbox 360 XACT wave banks (XMA) as little-endian banks of
// MS-ADPCM (or 16-bit PCM where ADPCM would fall under 25 dB SNR), which FAudio plays on the Switch.
// XMA is decoded by FFmpeg (Native.XmaDecode); the MS-ADPCM encoder is FFmpeg's adpcm_ms encoder (no trellis),
// ported, so the blocks match what xwb_to_adpcm.py wrote with ffmpeg.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XnaNx.Audio
{
	static class WaveBanks
	{
		const int TAG_PCM = 0, TAG_XMA = 1, TAG_ADPCM = 2;
		const uint FLAG_SEEKTABLES = 0x80000;
		const int ADPCM_PER_CHANNEL = 256, ADPCM_ALIGN_FIELD = ADPCM_PER_CHANNEL - 22;
		const int SAMPLES_PER_BLOCK = (ADPCM_PER_CHANNEL - 6) * 2;

		/// <summary>Automatic gain, as xwb_to_adpcm.py --gain-db auto: the peak over every bank, lowered to fit 16 bits.
		/// One gain for all of a game's banks keeps their balance. (The Dishwasher's XMA decodes to a peak of 1.7109,
		/// so its game.json fixes -4.673305358012142 dB.)</summary>
		public static double AutoGainDb(IEnumerable<string> banks, Action<string> progress = null)
		{
			double peak = 0;
			foreach (var src in banks)
			{
				progress?.Invoke(System.IO.Path.GetFileName(src));
				var bank = new Bank(File.ReadAllBytes(src));
				foreach (var e in bank.Entries)
				{
					var data = bank.Wave(e);
					var pcm = e.Tag == TAG_XMA ? XmaToFloat(data, e) : RawToFloat(data, e, bank.Be);
					foreach (var v in pcm) peak = Math.Max(peak, Math.Abs((double)v));
				}
			}
			return peak > 0 ? Math.Min(0.0, -20 * Math.Log10(peak / 0.999)) : 0.0;
		}

		sealed class Entry { public int Index, Flags, Duration, Tag, Channels, Rate, Bits; public uint Offset, Length, LoopStart, LoopTotal; }

		sealed class Bank
		{
			public byte[] Raw;
			public bool Be;
			public uint Version, HeaderVersion, Flags, Count, EntrySize, NameSize, Alignment;
			public ulong BuildTime;
			public string Name;
			public (uint Off, uint Len)[] Segs = new (uint, uint)[5];
			public List<Entry> Entries = new();

			uint U(int o) => Be ? BinaryPrimitives.ReadUInt32BigEndian(Raw.AsSpan(o)) : BinaryPrimitives.ReadUInt32LittleEndian(Raw.AsSpan(o));

			public Bank(byte[] raw)
			{
				Raw = raw;
				string magic = Encoding.ASCII.GetString(raw, 0, 4);
				Be = magic == "DNBW";
				if (!Be && magic != "WBND") throw new InvalidDataException("not a wave bank");
				Version = U(4); HeaderVersion = U(8);
				if (Version < 42) throw new InvalidDataException($"XACT version {Version} is not handled");
				for (int i = 0; i < 5; i++) Segs[i] = (U(12 + i * 8), U(16 + i * 8));
				int bd = (int)Segs[0].Off;
				Flags = U(bd); Count = U(bd + 4);
				int z = Array.IndexOf(raw, (byte)0, bd + 8, 64);
				Name = Encoding.ASCII.GetString(raw, bd + 8, (z < 0 ? bd + 72 : z) - (bd + 8));
				EntrySize = U(bd + 72); NameSize = U(bd + 76); Alignment = U(bd + 80);
				BuildTime = Segs[0].Len >= 96
					? (Be ? BinaryPrimitives.ReadUInt64BigEndian(raw.AsSpan(bd + 88)) : BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(bd + 88)))
					: 0;
				if (EntrySize != 24) throw new InvalidDataException($"compact or short entries ({EntrySize} bytes) are not handled");
				int md = (int)Segs[1].Off;
				for (int i = 0; i < Count; i++)
				{
					int o = md + i * 24;
					uint fad = U(o), fmt = U(o + 4);
					Entries.Add(new Entry
					{
						Index = i, Flags = (int)(fad & 0xF), Duration = (int)(fad >> 4), Tag = (int)(fmt & 3),
						Channels = (int)((fmt >> 2) & 7), Rate = (int)((fmt >> 5) & 0x3FFFF), Bits = (int)(fmt >> 31),
						Offset = U(o + 8), Length = U(o + 12), LoopStart = U(o + 16), LoopTotal = U(o + 20),
					});
				}
			}

			public byte[] Wave(Entry e) => Raw.AsSpan((int)(Segs[4].Off + e.Offset), (int)e.Length).ToArray();
		}

		static float[] XmaToFloat(byte[] data, Entry e)
		{
			int ch = e.Channels, rate = e.Rate, dur = e.Duration;
			var ext = new MemoryStream();
			var x = new BinaryWriter(ext);
			x.Write((ushort)((ch + 1) / 2)); x.Write(ch == 1 ? 0u : (uint)((1 << ch) - 1)); x.Write((uint)dur); x.Write(2048u);
			x.Write(0u); x.Write((uint)dur); x.Write(0u); x.Write(0u); x.Write((byte)0); x.Write((byte)4);
			x.Write((ushort)Math.Max(1, data.Length / 2048));
			var ms = new MemoryStream();
			var w = new BinaryWriter(ms);
			w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(0u); w.Write(Encoding.ASCII.GetBytes("WAVE"));
			w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write((uint)(18 + ext.Length));
			w.Write((ushort)0x166); w.Write((ushort)ch); w.Write((uint)rate); w.Write((uint)(rate * ch * 2));
			w.Write((ushort)2048); w.Write((ushort)16); w.Write((ushort)ext.Length); w.Write(ext.ToArray());
			w.Write(Encoding.ASCII.GetBytes("data")); w.Write((uint)data.Length); w.Write(data);
			var wav = ms.ToArray();
			BitConverter.TryWriteBytes(wav.AsSpan(4), wav.Length - 8);
			var pcm = new float[(long)dur * ch];
			int n = Native.XmaDecode(wav, pcm, dur, ch);
			if (n < 0) throw new InvalidDataException($"XMA decode failed ({n}) on entry {e.Index}");
			return pcm;                          // frames past n stay zero: the decoder drops the last partial frame
		}

		static float[] RawToFloat(byte[] data, Entry e, bool be)
		{
			if (e.Tag != TAG_PCM) throw new InvalidDataException($"entry {e.Index}: format tag {e.Tag} is not handled");
			if (e.Bits != 0)
			{
				var f = new float[data.Length / 2];
				for (int i = 0; i < f.Length; i++)
				{
					short s = be ? BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(2 * i)) : BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(2 * i));
					f[i] = (float)(s / 32768.0);
				}
				return f;
			}
			var g = new float[data.Length];
			for (int i = 0; i < g.Length; i++) g[i] = (data[i] - 128f) / 128f;
			return g;
		}

		static short ToS16(float v)
		{
			double r = Math.Round((double)(v * 32767.0f), MidpointRounding.ToEven);
			return (short)Math.Clamp(r, -32768, 32767);
		}

		// ---------------------------------------------------------------- MS-ADPCM (FFmpeg adpcmenc.c / adpcm.c)
		static readonly int[] AdaptationTable = { 230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230 };
		static readonly int[] AdaptCoeff1 = { 64, 128, 0, 48, 60, 115, 98 };
		static readonly int[] AdaptCoeff2 = { 0, -64, 0, 16, 0, -52, -58 };

		struct ChannelState { public int Sample1, Sample2, Coeff1, Coeff2, IDelta; }

		static int CompressSample(ref ChannelState c, int sample)
		{
			int predictor = (c.Sample1 * c.Coeff1 + c.Sample2 * c.Coeff2) / 64;
			int nibble = sample - predictor;
			int bias = nibble >= 0 ? c.IDelta / 2 : -c.IDelta / 2;
			nibble = (nibble + bias) / c.IDelta;
			nibble = Math.Clamp(nibble, -8, 7) & 0x0F;
			predictor += ((nibble & 0x08) != 0 ? nibble - 0x10 : nibble) * c.IDelta;
			c.Sample2 = c.Sample1;
			c.Sample1 = Math.Clamp(predictor, -32768, 32767);
			c.IDelta = (AdaptationTable[nibble] * c.IDelta) >> 8;
			if (c.IDelta < 16) c.IDelta = 16;
			return nibble;
		}

		/// <summary>16-bit interleaved samples -> MS-ADPCM blocks of 256 bytes per channel, as ffmpeg -c:a adpcm_ms
		/// -block_size 256*ch writes them (the last block padded with silence).</summary>
		static byte[] EncodeAdpcm(short[] s16, int ch)
		{
			int frames = s16.Length / ch;
			int blocks = (frames + SAMPLES_PER_BLOCK - 1) / SAMPLES_PER_BLOCK;
			int blockAlign = ADPCM_PER_CHANNEL * ch;
			var outp = new byte[(long)blocks * blockAlign];
			var st = new ChannelState[ch];
			var frame = new short[SAMPLES_PER_BLOCK * ch];
			int o = 0;
			for (int b = 0; b < blocks; b++)
			{
				Array.Clear(frame);
				int start = b * SAMPLES_PER_BLOCK * ch;
				Array.Copy(s16, start, frame, 0, Math.Min(frame.Length, s16.Length - start));
				int si = 0;
				for (int i = 0; i < ch; i++)
				{
					outp[o++] = 0;
					st[i].Coeff1 = AdaptCoeff1[0]; st[i].Coeff2 = AdaptCoeff2[0];
				}
				for (int i = 0; i < ch; i++)
				{
					if (st[i].IDelta < 16) st[i].IDelta = 16;
					BinaryPrimitives.WriteInt16LittleEndian(outp.AsSpan(o), (short)st[i].IDelta); o += 2;
				}
				for (int i = 0; i < ch; i++) st[i].Sample2 = frame[si++];
				for (int i = 0; i < ch; i++)
				{
					st[i].Sample1 = frame[si++];
					BinaryPrimitives.WriteInt16LittleEndian(outp.AsSpan(o), (short)st[i].Sample1); o += 2;
				}
				for (int i = 0; i < ch; i++) { BinaryPrimitives.WriteInt16LittleEndian(outp.AsSpan(o), (short)st[i].Sample2); o += 2; }
				int stIdx = ch == 2 ? 1 : 0;
				for (int i = 7 * ch; i < blockAlign; i++)
				{
					int nib = CompressSample(ref st[0], frame[si++]) << 4;
					nib |= CompressSample(ref st[stIdx], frame[si++]);
					outp[o++] = (byte)nib;
				}
			}
			return outp;
		}

		/// <summary>MS-ADPCM decode (FFmpeg adpcm.c, as FAudio does it): for the SNR check.</summary>
		static short[] DecodeAdpcm(byte[] blocks, int ch, int frames)
		{
			int blockAlign = ADPCM_PER_CHANNEL * ch;
			var outp = new short[(long)frames * ch];
			int w = 0;
			var c1 = new int[ch]; var c2 = new int[ch]; var delta = new int[ch]; var s1 = new int[ch]; var s2 = new int[ch];
			for (int b = 0; b * blockAlign < blocks.Length && w < outp.Length; b++)
			{
				int p = b * blockAlign;
				for (int i = 0; i < ch; i++) { int pr = blocks[p++]; c1[i] = AdaptCoeff1[pr]; c2[i] = AdaptCoeff2[pr]; }
				for (int i = 0; i < ch; i++) { delta[i] = BinaryPrimitives.ReadInt16LittleEndian(blocks.AsSpan(p)); p += 2; }
				for (int i = 0; i < ch; i++) { s1[i] = BinaryPrimitives.ReadInt16LittleEndian(blocks.AsSpan(p)); p += 2; }
				for (int i = 0; i < ch; i++) { s2[i] = BinaryPrimitives.ReadInt16LittleEndian(blocks.AsSpan(p)); p += 2; }
				for (int i = 0; i < ch && w < outp.Length; i++) outp[w++] = (short)s2[i];
				for (int i = 0; i < ch && w < outp.Length; i++) outp[w++] = (short)s1[i];
				int end = (b + 1) * blockAlign;
				int c = 0;
				for (; p < end; p++)
					for (int half = 0; half < 2; half++)
					{
						int nib = half == 0 ? blocks[p] >> 4 : blocks[p] & 0x0F;
						int k = ch == 2 ? (half == 0 ? 0 : 1) : 0;
						int pred = (s1[k] * c1[k] + s2[k] * c2[k]) / 64;
						pred += ((nib & 8) != 0 ? nib - 16 : nib) * delta[k];
						pred = Math.Clamp(pred, -32768, 32767);
						s2[k] = s1[k]; s1[k] = pred;
						delta[k] = (AdaptationTable[nib] * delta[k]) >> 8;
						if (delta[k] < 16) delta[k] = 16;
						if (w < outp.Length) outp[w++] = (short)pred;
						c++;
					}
			}
			return outp;
		}

		static double Snr(short[] decoded, float[] pcm)
		{
			double sig = 0, err = 0;
			int n = Math.Min(decoded.Length, pcm.Length);
			for (int i = 0; i < n; i++)
			{
				double r = Math.Clamp(pcm[i], -1f, 1f);
				double d = decoded[i] / 32768.0;
				sig += r * r; err += (r - d) * (r - d);
			}
			if (n == 0) return 99;
			sig /= n; err /= n;
			if (sig < 1e-8) return 99;
			return 10 * Math.Log10(sig / (err + 1e-12));
		}

		/// <summary>Converts one bank. Returns (entries, of which PCM).</summary>
		public static (int Entries, int Pcm) Convert(string src, string dst, double gainDb, double pcmUnderDb = 25.0, Action<string> progress = null)
		{
			var bank = new Bank(File.ReadAllBytes(src));
			float gain = (float)Math.Pow(10, gainDb / 20);
			var waves = new List<(int Tag, byte[] Data)>();
			int pcmCount = 0;
			foreach (var e in bank.Entries)
			{
				var data = bank.Wave(e);
				var pcm = e.Tag == TAG_XMA ? XmaToFloat(data, e) : RawToFloat(data, e, bank.Be);
				for (int i = 0; i < pcm.Length; i++) pcm[i] *= gain;
				var s16 = new short[pcm.Length];
				for (int i = 0; i < pcm.Length; i++) s16[i] = ToS16(pcm[i]);
				var blocks = EncodeAdpcm(s16, e.Channels);
				double snr = pcmUnderDb > 0 ? Snr(DecodeAdpcm(blocks, e.Channels, pcm.Length / e.Channels), pcm) : 99;
				if (snr < pcmUnderDb)
				{
					var raw = new byte[s16.Length * 2];
					Buffer.BlockCopy(s16, 0, raw, 0, raw.Length);
					waves.Add((TAG_PCM, raw));
					pcmCount++;
				}
				else waves.Add((TAG_ADPCM, blocks));
				progress?.Invoke($"{bank.Name} {e.Index + 1}/{bank.Count}");
			}
			Write(bank, waves, dst);
			return ((int)bank.Count, pcmCount);
		}

		static void Write(Bank bank, List<(int Tag, byte[] Data)> waves, string path)
		{
			int align = (int)(bank.Alignment == 0 ? 4 : bank.Alignment);
			uint flags = bank.Flags & ~FLAG_SEEKTABLES;
			var bankdata = new MemoryStream();
			var bw = new BinaryWriter(bankdata);
			bw.Write(flags); bw.Write(bank.Count);
			var name = new byte[64];
			Encoding.ASCII.GetBytes(bank.Name).CopyTo(name, 0);
			bw.Write(name);
			bw.Write(24u); bw.Write(bank.NameSize); bw.Write(bank.Alignment); bw.Write(0u); bw.Write(bank.BuildTime);
			var data = new MemoryStream();
			var meta = new MemoryStream();
			var mw = new BinaryWriter(meta);
			for (int i = 0; i < bank.Entries.Count; i++)
			{
				var e = bank.Entries[i];
				var (tag, blocks) = waves[i];
				while (data.Length % align != 0) data.WriteByte(0);
				uint fmt = tag == TAG_ADPCM
					? (uint)(TAG_ADPCM | (e.Channels << 2) | (e.Rate << 5) | (ADPCM_ALIGN_FIELD << 23))
					: (uint)(TAG_PCM | (e.Channels << 2) | (e.Rate << 5) | ((e.Channels * 2) << 23)) | (1u << 31);
				mw.Write((uint)((e.Duration << 4) | e.Flags)); mw.Write(fmt); mw.Write((uint)data.Length); mw.Write((uint)blocks.Length);
				mw.Write(e.LoopStart); mw.Write(e.LoopTotal);
				data.Write(blocks);
			}
			int headerLen = 12 + 5 * 8;
			int offBank = headerLen;
			int offMeta = offBank + (int)bankdata.Length;
			int offSeek = offMeta + (int)meta.Length;
			int offNames = offSeek;
			int offData = offNames;
			if (align > 1) offData = (offData + align - 1) / align * align;
			using var f = File.Create(path);
			var ow = new BinaryWriter(f);
			ow.Write(Encoding.ASCII.GetBytes("WBND")); ow.Write(bank.Version); ow.Write(bank.HeaderVersion);
			foreach (var v in new uint[] { (uint)offBank, (uint)bankdata.Length, (uint)offMeta, (uint)meta.Length, (uint)offSeek, 0,
				(uint)offNames, 0, (uint)offData, (uint)data.Length }) ow.Write(v);
			ow.Write(bankdata.ToArray()); ow.Write(meta.ToArray());
			while (f.Position < offData) f.WriteByte(0);
			data.Position = 0;
			data.CopyTo(f);
		}
	}
}
