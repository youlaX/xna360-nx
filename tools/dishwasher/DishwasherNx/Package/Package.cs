// The player's Xbox 360 package: STFS extraction (port of tools/xna360/stfs_extract.py) and the game assembly out of
// its XEX stub (port of xex_stub_decrypt.py and the PE cut in scripts/prepare.sh). AES is done here in C#: the Switch
// runtime has no native crypto library for System.Security.Cryptography.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DishwasherNx.Package
{
	sealed class Stfs : IDisposable
	{
		const int BLOCK = 0x1000, PER_TABLE = 0xAA;
		static readonly int[] LevelBase = { PER_TABLE, PER_TABLE * PER_TABLE, PER_TABLE * PER_TABLE * PER_TABLE };
		readonly FileStream f;
		readonly int tablesPerLevel, ftBlocks, ftStart;
		readonly long dataBase;
		public readonly uint TitleId, ContentType;
		public readonly string DisplayName;

		public sealed class Entry
		{
			public int Index, Blocks, Start, Parent;
			public string Name;
			public bool Dir, Consecutive;
			public uint Size;
		}

		static int U24Le(byte[] b, int o) => b[o] | (b[o + 1] << 8) | (b[o + 2] << 16);
		static int U24Be(byte[] b, int o) => (b[o] << 16) | (b[o + 1] << 8) | b[o + 2];

		/// <summary>Magic, title id and content type of a file, or null if it is not an STFS package.</summary>
		public static (uint Title, uint Content)? Probe(string path)
		{
			try
			{
				using var s = File.OpenRead(path);
				if (s.Length < 0xA000) return null;
				var hdr = new byte[0x400];
				s.ReadExactly(hdr);
				string magic = Encoding.ASCII.GetString(hdr, 0, 4);
				if (magic != "LIVE" && magic != "PIRS" && magic != "CON ") return null;
				return (BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0x360)), BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0x344)));
			}
			catch (IOException) { return null; }
		}

		public Stfs(string path)
		{
			f = File.OpenRead(path);
			var hdr = new byte[0xA000];
			f.ReadExactly(hdr);
			string magic = Encoding.ASCII.GetString(hdr, 0, 4);
			if (magic != "LIVE" && magic != "PIRS" && magic != "CON ") throw new InvalidDataException("not an STFS package");
			uint headerSize = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0x340));
			ContentType = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0x344));
			TitleId = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0x360));
			if (hdr[0x3A9] != 0) throw new InvalidDataException("volume is SVOD, not STFS");
			int vd = 0x379;
			bool readOnly = (hdr[vd + 2] & 1) != 0;
			tablesPerLevel = readOnly ? 1 : 2;
			ftBlocks = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(vd + 3));
			ftStart = U24Le(hdr, vd + 5);
			dataBase = (headerSize + BLOCK - 1) & ~(BLOCK - 1);
			DisplayName = Encoding.BigEndianUnicode.GetString(hdr, 0x411, 0x80).Split('\0')[0];
		}

		long Physical(int block)
		{
			long o = block;
			foreach (int b in LevelBase)
			{
				o += (long)((block + b) / b) * tablesPerLevel;
				if (block < b) break;
			}
			return o;
		}

		byte[] ReadBlock(int block)
		{
			var buf = new byte[BLOCK];
			f.Position = dataBase + Physical(block) * BLOCK;
			int n = 0;
			while (n < BLOCK) { int r = f.Read(buf, n, BLOCK - n); if (r <= 0) break; n += r; }
			return buf;
		}

		int NextBlock(int block)
		{
			int groupFirst = block / PER_TABLE * PER_TABLE;
			long tablePhys = Physical(groupFirst) - tablesPerLevel;
			f.Position = dataBase + tablePhys * BLOCK + (block % PER_TABLE) * 0x18;
			var e = new byte[0x18];
			f.ReadExactly(e);
			return U24Be(e, 0x15);
		}

		IEnumerable<int> Chain(int start, int count, bool consecutive)
		{
			int b = start;
			for (int i = 0; i < count; i++)
			{
				yield return b;
				b = consecutive ? b + 1 : NextBlock(b);
			}
		}

		public List<Entry> Entries()
		{
			var raw = new MemoryStream();
			foreach (int b in Chain(ftStart, ftBlocks, false)) raw.Write(ReadBlock(b));
			var r = raw.ToArray();
			var outp = new List<Entry>();
			for (int i = 0; i < r.Length; i += 0x40)
			{
				int nlen = r[i + 0x28] & 0x3F;
				if (nlen == 0) continue;
				outp.Add(new Entry
				{
					Index = i / 0x40, Name = Encoding.ASCII.GetString(r, i, nlen), Dir = (r[i + 0x28] & 0x80) != 0,
					Consecutive = (r[i + 0x28] & 0x40) != 0, Blocks = U24Le(r, i + 0x29), Start = U24Le(r, i + 0x2F),
					Parent = BinaryPrimitives.ReadInt16BigEndian(r.AsSpan(i + 0x32)),
					Size = BinaryPrimitives.ReadUInt32BigEndian(r.AsSpan(i + 0x34)),
				});
			}
			return outp;
		}

		public string PathOf(Entry e, Dictionary<int, Entry> byIndex)
		{
			var parts = new List<string> { e.Name };
			while (e.Parent != -1) { e = byIndex[e.Parent]; parts.Add(e.Name); }
			parts.Reverse();
			return string.Join("/", parts);
		}

		public void Extract(Entry e, Stream outp)
		{
			long left = e.Size;
			foreach (int b in Chain(e.Start, e.Blocks, e.Consecutive))
			{
				if (left <= 0) break;
				var data = ReadBlock(b);
				int n = (int)Math.Min(BLOCK, left);
				outp.Write(data, 0, n);
				left -= n;
			}
			if (left != 0) throw new InvalidDataException($"short read on {e.Name}: {left} bytes missing");
		}

		public void Dispose() => f.Dispose();
	}

	static class Xex
	{
		static readonly byte[] RetailKey = Convert.FromHexString("20B185A59D28FDC340583FBB0896BF91");

		/// <summary>The PE image of a retail XEX2 with basic compression (the XNA game stub).</summary>
		public static byte[] Image(byte[] d)
		{
			uint U(int o) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(o));
			if (Encoding.ASCII.GetString(d, 0, 4) != "XEX2") throw new InvalidDataException("not a XEX2");
			int peOff = (int)U(8), secOff = (int)U(16), nhdr = (int)U(20);
			int ffi = -1;
			for (int i = 0; i < nhdr; i++) if (U(24 + i * 8) == 0x000003FF) ffi = (int)U(28 + i * 8);
			if (ffi < 0) throw new InvalidDataException("no file format info");
			int infoSize = (int)U(ffi);
			int enc = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(ffi + 4));
			int comp = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(ffi + 6));
			if (comp != 1) throw new InvalidDataException($"compression {comp} is not basic");
			var payload = d.AsSpan(peOff, (d.Length - peOff) / 16 * 16).ToArray();
			if (enc == 1)
			{
				var session = Aes128.DecryptCbc(RetailKey, d.AsSpan(secOff + 0x150, 16).ToArray());
				payload = Aes128.DecryptCbc(session, payload);
			}
			var outp = new MemoryStream();
			int pos = 0;
			for (int b = 0; b < (infoSize - 8) / 8; b++)
			{
				int dataSize = (int)U(ffi + 8 + b * 8), zeroSize = (int)U(ffi + 12 + b * 8);
				outp.Write(payload, pos, dataSize);
				outp.Write(new byte[zeroSize]);
				pos += dataSize;
			}
			return outp.ToArray();
		}

		/// <summary>The managed assembly inside the stub's PE: its "ASSEMBLY" resource (scripts/prepare.sh).</summary>
		public static byte[] Assembly(byte[] pe)
		{
			int b = IndexOf(pe, (byte)'M', (byte)'Z', 0x200);
			int peh = b + BitConverter.ToInt32(pe, b + 0x3C);
			int nsec = BitConverter.ToUInt16(pe, peh + 6), opt = BitConverter.ToUInt16(pe, peh + 20);
			int end = 0;
			for (int i = 0; i < nsec; i++)
			{
				int s = peh + 24 + opt + i * 40;
				end = Math.Max(end, BitConverter.ToInt32(pe, s + 16) + BitConverter.ToInt32(pe, s + 20));
			}
			return pe.AsSpan(b, end).ToArray();
		}

		static int IndexOf(byte[] d, byte a, byte c, int start)
		{
			for (int i = start; i + 1 < d.Length; i++) if (d[i] == a && d[i + 1] == c) return i;
			throw new InvalidDataException("no managed assembly in the stub");
		}
	}

	/// <summary>AES-128 decryption (FIPS-197), CBC with a zero IV, no padding: what the XEX format uses.</summary>
	static class Aes128
	{
		static readonly byte[] Sbox = new byte[256], Inv = new byte[256];

		static Aes128()
		{
			byte p = 1, q = 1;
			do
			{
				p = (byte)(p ^ (p << 1) ^ ((p & 0x80) != 0 ? 0x1B : 0));
				q ^= (byte)(q << 1); q ^= (byte)(q << 2); q ^= (byte)(q << 4);
				if ((q & 0x80) != 0) q ^= 0x09;
				byte x = (byte)(q ^ Rotl(q, 1) ^ Rotl(q, 2) ^ Rotl(q, 3) ^ Rotl(q, 4) ^ 0x63);
				Sbox[p] = x;
			} while (p != 1);
			Sbox[0] = 0x63;
			for (int i = 0; i < 256; i++) Inv[Sbox[i]] = (byte)i;
		}

		static byte Rotl(byte x, int s) => (byte)((x << s) | (x >> (8 - s)));
		static byte Mul(byte a, byte b)
		{
			byte r = 0;
			while (b != 0) { if ((b & 1) != 0) r ^= a; a = (byte)((a << 1) ^ ((a & 0x80) != 0 ? 0x1B : 0)); b >>= 1; }
			return r;
		}

		static byte[] Expand(byte[] key)
		{
			var w = new byte[176];
			Array.Copy(key, w, 16);
			byte rcon = 1;
			for (int i = 16; i < 176; i += 4)
			{
				byte t0 = w[i - 4], t1 = w[i - 3], t2 = w[i - 2], t3 = w[i - 1];
				if (i % 16 == 0)
				{
					byte tmp = t0;
					t0 = (byte)(Sbox[t1] ^ rcon); t1 = Sbox[t2]; t2 = Sbox[t3]; t3 = Sbox[tmp];
					rcon = Mul(rcon, 2);
				}
				w[i] = (byte)(w[i - 16] ^ t0); w[i + 1] = (byte)(w[i - 15] ^ t1);
				w[i + 2] = (byte)(w[i - 14] ^ t2); w[i + 3] = (byte)(w[i - 13] ^ t3);
			}
			return w;
		}

		static void DecryptBlock(byte[] w, Span<byte> s)
		{
			for (int i = 0; i < 16; i++) s[i] ^= w[160 + i];
			Span<byte> t = stackalloc byte[16];
			for (int round = 9; round >= 0; round--)
			{
				// inverse shift rows + inverse sub bytes
				for (int c = 0; c < 4; c++)
					for (int r = 0; r < 4; r++)
						t[((c + r) % 4) * 4 + r] = Inv[s[c * 4 + r]];
				for (int i = 0; i < 16; i++) s[i] = (byte)(t[i] ^ w[round * 16 + i]);
				if (round == 0) break;
				for (int c = 0; c < 4; c++)
				{
					byte a0 = s[c * 4], a1 = s[c * 4 + 1], a2 = s[c * 4 + 2], a3 = s[c * 4 + 3];
					s[c * 4] = (byte)(Mul(a0, 14) ^ Mul(a1, 11) ^ Mul(a2, 13) ^ Mul(a3, 9));
					s[c * 4 + 1] = (byte)(Mul(a0, 9) ^ Mul(a1, 14) ^ Mul(a2, 11) ^ Mul(a3, 13));
					s[c * 4 + 2] = (byte)(Mul(a0, 13) ^ Mul(a1, 9) ^ Mul(a2, 14) ^ Mul(a3, 11));
					s[c * 4 + 3] = (byte)(Mul(a0, 11) ^ Mul(a1, 13) ^ Mul(a2, 9) ^ Mul(a3, 14));
				}
			}
		}

		public static byte[] DecryptCbc(byte[] key, byte[] data)
		{
			var w = Expand(key);
			var outp = new byte[data.Length];
			Span<byte> prev = stackalloc byte[16];
			prev.Clear();
			Span<byte> block = stackalloc byte[16];
			for (int o = 0; o < data.Length; o += 16)
			{
				data.AsSpan(o, 16).CopyTo(block);
				DecryptBlock(w, block);
				for (int i = 0; i < 16; i++) outp[o + i] = (byte)(block[i] ^ prev[i]);
				data.AsSpan(o, 16).CopyTo(prev);
			}
			return outp;
		}
	}
}
