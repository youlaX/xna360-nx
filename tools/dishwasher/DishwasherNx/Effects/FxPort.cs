// C# port of tools/xna360/fx360.py and fx_port.py: reads a big-endian Xbox 360 D3DX effect (fx_2_0) from an XNA 3.1
// effect XNB, translates its pixel shader with XenosToPs3, and writes the little-endian effect FNA loads, in a new
// XNB with the same header. The same bytes as the Python tools.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DishwasherNx.Effects
{
	static class FxPort
	{
		const int SCALAR = 0, VECTOR = 1, MROWS = 2, MCOLS = 3, OBJECT = 4, STRUCT = 5;
		const int T_SAMPLER = 10, T_SAMPLERCUBE = 14, SAMP_TEXTURE = 4;
		const int XBOX_PIXELSHADER_STATE = 93, PC_PIXELSHADER_STATE = 147;

		sealed class Value
		{
			public uint Type, Cls, Elements, Cols, Rows;
			public byte[] Name, Semantic;
			public uint[] Raw, Objects;
			public List<State> States;
		}
		sealed class State { public uint Type, Unk; public Value Value; }
		sealed class Param { public Value Value; public uint Flags; public List<Value> Annotations; }
		sealed class Pass { public byte[] Name; public List<Value> Annotations; public List<State> States; }
		sealed class Technique { public byte[] Name; public List<Value> Annotations; public List<Pass> Passes; }
		sealed class Obj { public uint Technique, Index, Unk, State, Type; public byte[] Data; }
		sealed class Effect
		{
			public List<Param> Params = new();
			public List<Technique> Techniques = new();
			public uint Unk, ObjectCount;
			public List<(uint Index, byte[] Data)> Small = new();
			public List<Obj> Large = new();
		}

		// ------------------------------------------------------------ read (big-endian)
		static Effect Parse(byte[] data)
		{
			uint U(int o) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(o));
			int p = 4;
			uint magic = U(0);
			if (magic == 0xBCF00BCF) { p = (int)U(4); magic = U(p); p += 4; }
			if (magic != 0xFEFF0901) throw new InvalidDataException("not an effect: " + magic.ToString("X8"));
			int off = (int)U(p); p += 4;
			int b = p;
			p = b + off;
			byte[] Str(uint o)
			{
				uint n = U(b + (int)o);
				return n == 0 ? null : data.AsSpan(b + (int)o + 4, (int)n).ToArray();
			}
			Value Val(uint toff, uint voff)
			{
				int t = b + (int)toff;
				var v = new Value { Type = U(t), Cls = U(t + 4), Name = Str(U(t + 8)), Semantic = Str(U(t + 12)), Elements = U(t + 16) };
				if (v.Cls <= MCOLS)
				{
					v.Cols = U(t + 20); v.Rows = U(t + 24);
					int n = (int)(v.Cols * v.Rows * Math.Max(v.Elements, 1));
					v.Raw = new uint[n];
					for (int i = 0; i < n; i++) v.Raw[i] = U(b + (int)voff + 4 * i);
				}
				else if (v.Cls == OBJECT)
				{
					if (v.Type >= T_SAMPLER && v.Type <= T_SAMPLERCUBE)
					{
						int q = b + (int)voff;
						uint ns = U(q); q += 4;
						v.States = new List<State>();
						for (int i = 0; i < ns; i++, q += 16)
							v.States.Add(new State { Type = U(q), Unk = U(q + 4), Value = Val(U(q + 8), U(q + 12)) });
					}
					else
					{
						int n = (int)Math.Max(v.Elements, 1);
						v.Objects = new uint[n];
						for (int i = 0; i < n; i++) v.Objects[i] = U(b + (int)voff + 4 * i);
					}
				}
				else throw new NotSupportedException("struct parameters");
				return v;
			}
			List<Value> Annos(uint n)
			{
				var l = new List<Value>();
				for (int i = 0; i < n; i++) { l.Add(Val(U(p), U(p + 4))); p += 8; }
				return l;
			}
			var e = new Effect();
			uint nparams = U(p), ntech = U(p + 4);
			e.Unk = U(p + 8); e.ObjectCount = U(p + 12); p += 16;
			for (int i = 0; i < nparams; i++)
			{
				uint to = U(p), vo = U(p + 4), flags = U(p + 8), na = U(p + 12); p += 16;
				var a = Annos(na);
				e.Params.Add(new Param { Value = Val(to, vo), Flags = flags, Annotations = a });
			}
			for (int i = 0; i < ntech; i++)
			{
				uint name = U(p), na = U(p + 4), npass = U(p + 8); p += 12;
				var t = new Technique { Name = Str(name), Annotations = Annos(na), Passes = new List<Pass>() };
				for (int j = 0; j < npass; j++)
				{
					uint pname = U(p), pna = U(p + 4), nst = U(p + 8); p += 12;
					var ps = new Pass { Name = Str(pname), Annotations = Annos(pna), States = new List<State>() };
					for (int k = 0; k < nst; k++, p += 16)
						ps.States.Add(new State { Type = U(p), Unk = U(p + 4), Value = Val(U(p + 8), U(p + 12)) });
					t.Passes.Add(ps);
				}
				e.Techniques.Add(t);
			}
			uint nsmall = U(p), nlarge = U(p + 4); p += 8;
			for (int i = 0; i < nsmall; i++)
			{
				uint idx = U(p), ln = U(p + 4); p += 8;
				e.Small.Add((idx, data.AsSpan(p, (int)ln).ToArray()));
				p += (int)((ln + 3) & ~3u);
			}
			for (int i = 0; i < nlarge; i++)
			{
				var o = new Obj { Technique = U(p), Index = U(p + 4), Unk = U(p + 8), State = U(p + 12), Type = U(p + 16) };
				uint ln = U(p + 20); p += 24;
				o.Data = data.AsSpan(p, (int)ln).ToArray();
				p += (int)((ln + 3) & ~3u);
				e.Large.Add(o);
			}
			return e;
		}

		// ------------------------------------------------------------ write (little-endian)
		static byte[] Write(Effect e)
		{
			var b = new MemoryStream();
			var strings = new Dictionary<string, int>();
			void U32(Stream s, uint x) { Span<byte> t = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(t, x); s.Write(t); }
			int Put(byte[] bytes)
			{
				int off = (int)b.Length;
				b.Write(bytes);
				while (b.Length % 4 != 0) b.WriteByte(0);
				return off;
			}
			byte[] Le(params uint[] xs) { var m = new MemoryStream(); foreach (var x in xs) U32(m, x); return m.ToArray(); }
			int Str(byte[] s)
			{
				if (s == null) return Put(Le(0));
				string k = Convert.ToBase64String(s);
				if (!strings.TryGetValue(k, out int o)) { o = Put(Le((uint)s.Length).Concat(s).ToArray()); strings[k] = o; }
				return o;
			}
			(int, int) Val(Value v)
			{
				int name = Str(v.Name), sem = Str(v.Semantic);
				var t = Le(v.Type, v.Cls, (uint)name, (uint)sem, v.Elements);
				if (v.Cls <= MCOLS)
				{
					int to = Put(t.Concat(Le(v.Cols, v.Rows)).ToArray());
					int vo = Put(v.Raw.Length > 0 ? Le(v.Raw) : Le(0));
					return (to, vo);
				}
				if (v.States != null)
				{
					int to = Put(t);
					var subs = v.States.Select(s => (s, Val(s.Value))).ToList();
					var m = new MemoryStream();
					U32(m, (uint)subs.Count);
					foreach (var (s, (a, c)) in subs) { U32(m, s.Type); U32(m, s.Unk); U32(m, (uint)a); U32(m, (uint)c); }
					return (to, Put(m.ToArray()));
				}
				{
					int to = Put(t);
					return (to, Put(Le(v.Objects)));
				}
			}
			var body = new MemoryStream();
			U32(body, (uint)e.Params.Count); U32(body, (uint)e.Techniques.Count); U32(body, e.Unk); U32(body, e.ObjectCount);
			byte[] Annos(List<Value> a)
			{
				var m = new MemoryStream();
				foreach (var v in a) { var (to, vo) = Val(v); U32(m, (uint)to); U32(m, (uint)vo); }
				return m.ToArray();
			}
			foreach (var prm in e.Params)
			{
				var a = Annos(prm.Annotations);
				var (to, vo) = Val(prm.Value);
				U32(body, (uint)to); U32(body, (uint)vo); U32(body, prm.Flags); U32(body, (uint)prm.Annotations.Count);
				body.Write(a);
			}
			foreach (var t in e.Techniques)
			{
				U32(body, (uint)Str(t.Name)); U32(body, (uint)t.Annotations.Count); U32(body, (uint)t.Passes.Count);
				body.Write(Annos(t.Annotations));
				foreach (var ps in t.Passes)
				{
					U32(body, (uint)Str(ps.Name)); U32(body, (uint)ps.Annotations.Count); U32(body, (uint)ps.States.Count);
					body.Write(Annos(ps.Annotations));
					foreach (var s in ps.States)
					{
						var (to, vo) = Val(s.Value);
						U32(body, s.Type); U32(body, s.Unk); U32(body, (uint)to); U32(body, (uint)vo);
					}
				}
			}
			U32(body, (uint)e.Small.Count); U32(body, (uint)e.Large.Count);
			void Blob(byte[] x) { body.Write(x); for (int i = 0; i < (-x.Length & 3); i++) body.WriteByte(0); }
			foreach (var (idx, d) in e.Small) { U32(body, idx); U32(body, (uint)d.Length); Blob(d); }
			foreach (var o in e.Large)
			{
				U32(body, o.Technique); U32(body, o.Index); U32(body, o.Unk); U32(body, o.State); U32(body, o.Type);
				U32(body, (uint)o.Data.Length); Blob(o.Data);
			}
			var outS = new MemoryStream();
			U32(outS, 0xFEFF0901); U32(outS, (uint)b.Length);
			outS.Write(b.ToArray()); outS.Write(body.ToArray());
			return outS.ToArray();
		}

		// ------------------------------------------------------------ the shader blob (fx_port.py shader_info)
		static (byte[] Table, List<int> Samplers, float[] Lits, Dictionary<int, int> Loops, byte[] Ucode) ShaderInfo(byte[] blob)
		{
			uint Be(int o) => BinaryPrimitives.ReadUInt32BigEndian(blob.AsSpan(o));
			int dataOff = (int)Be(4), ph = (int)Be(24);
			int litSize = (int)Be(ph);
			var lits = new float[Math.Max(16, litSize / 4)];
			for (int i = 0; i < litSize / 4; i++) lits[i] = BitConverter.Int32BitsToSingle((int)Be(dataOff + 4 * i));
			int ucodeSize = (int)Be(ph + 4);
			var ucode = blob.AsSpan(dataOff + litSize, ucodeSize).ToArray();
			int off = (int)Be(16);
			int c = off + 4;
			uint U32(int o) => Be(c + o);
			ushort U16(int o) => BinaryPrimitives.ReadUInt16BigEndian(blob.AsSpan(c + o));
			uint count = U32(12), info = U32(16);
			byte[] S(uint o)
			{
				int start = c + (int)o, end = Array.IndexOf(blob, (byte)0, start);
				return blob.AsSpan(start, end - start + 1).ToArray();
			}
			var consts = new List<(byte[] Name, ushort Set, ushort Index, ushort Count, ushort[] Type)>();
			for (int i = 0; i < count; i++)
			{
				int o = (int)info + 20 * i;
				uint name = U32(o), tinfo = U32(o + 12);
				var t = Enumerable.Range(0, 6).Select(k => U16((int)tinfo + 2 * k)).ToArray();
				if (t[5] != 0) throw new NotSupportedException("struct constants are not supported");
				consts.Add((S(name), U16(o + 4), U16(o + 6), U16(o + 8), t));
			}
			int hdr = 28, nfo = 20 * consts.Count, tbase = hdr + nfo, sbase = tbase + 16 * consts.Count;
			var strings = new MemoryStream();
			int Str(byte[] x) { int o = sbase + (int)strings.Length; strings.Write(x); return o; }
			int creator = Str(Encoding.ASCII.GetBytes("dishwasher-nx fx_port\0"));
			int target = Str(Encoding.ASCII.GetBytes("ps_3_0\0"));
			var infos = new MemoryStream();
			var types = new MemoryStream();
			var bw = new BinaryWriter(infos);
			var tw = new BinaryWriter(types);
			for (int i = 0; i < consts.Count; i++)
			{
				var k = consts[i];
				bw.Write((uint)Str(k.Name)); bw.Write(k.Set); bw.Write(k.Index); bw.Write(k.Count); bw.Write((ushort)0);
				bw.Write((uint)(tbase + 16 * i)); bw.Write(0u);
				foreach (var x in k.Type) tw.Write(x);
				tw.Write(0u);
			}
			var table = new MemoryStream();
			var hw = new BinaryWriter(table);
			foreach (var x in new uint[] { 28, (uint)creator, 0xFFFF0300, (uint)consts.Count, (uint)hdr, 0, (uint)target }) hw.Write(x);
			hw.Write(infos.ToArray()); hw.Write(types.ToArray()); hw.Write(strings.ToArray());
			var samplers = consts.Where(k => k.Set == 3).Select(k => (int)k.Index).OrderBy(x => x).ToList();
			var loops = new Dictionary<int, int>();
			var found = new List<uint>();
			var words = new List<uint>();
			for (int o = off; o < ph; o += 4) words.Add(Be(o));
			for (int i = 0; i + 1 < words.Count; i++)
				if ((words[i] & 0x00FFFFFF) == 0x009C0001) found.Add(words[i + 1]);
			for (int n = 0; n < found.Count; n++) loops[31 - n] = (int)(found[n] & 0xFF);
			return (table.ToArray(), samplers, lits, loops, ucode);
		}

		/// <summary>The effect bytes of an uncompressed XNA 3.1 effect XNB, and the bytes before their length.</summary>
		static (byte[] Head, byte[] Fx) FromXnb(byte[] d)
		{
			int i = IndexOf(d, new byte[] { 0xFE, 0xFF, 0x09, 0x01 });
			if (i < 0) throw new InvalidDataException("no effect in the XNB");
			int n = BitConverter.ToInt32(d, i - 4);
			if (i + n != d.Length) throw new InvalidDataException("effect length does not reach the end of the XNB");
			return (d.AsSpan(0, i - 4).ToArray(), d.AsSpan(i).ToArray());
		}

		static int IndexOf(byte[] d, byte[] pat)
		{
			for (int i = 0; i + pat.Length <= d.Length; i++)
				if (d.AsSpan(i, pat.Length).SequenceEqual(pat)) return i;
			return -1;
		}

		/// <summary>Ports one uncompressed effect XNB. disasm: microcode (big-endian bytes) -> xenos_disasm text.</summary>
		public static byte[] PortXnb(byte[] xnb, Func<byte[], string> disasm)
		{
			var (head, fx) = FromXnb(xnb);
			var e = Parse(fx);
			if (e.Large.Count != 1 || e.Small.Count != 0) throw new NotSupportedException("one large object (the pixel shader) expected");
			var large = e.Large[0];
			var (table, samplers, lits, loops, ucode) = ShaderInfo(large.Data);
			string text = disasm(ucode);
			if (text.Contains("loop") && loops.Count == 0) throw new InvalidDataException("loop without a loop constant");
			var ps3 = XenosToPs3.Translate(text, lits, loops, table, samplers);
			foreach (var t in e.Techniques)
				foreach (var p in t.Passes)
					foreach (var st in p.States)
					{
						if (st.Type == XBOX_PIXELSHADER_STATE) st.Type = PC_PIXELSHADER_STATE;
						else throw new NotSupportedException($"pass state {st.Type} has no mapping");
					}
			large.Data = ps3;
			var outFx = Write(e);
			if (head[0] != (byte)'X' || head[1] != (byte)'N' || head[2] != (byte)'B') throw new InvalidDataException("not an XNB");
			var x = new byte[head.Length + 4 + outFx.Length];
			head.CopyTo(x, 0);
			BitConverter.TryWriteBytes(x.AsSpan(head.Length), outFx.Length);
			outFx.CopyTo(x, head.Length + 4);
			BitConverter.TryWriteBytes(x.AsSpan(6), x.Length);
			return x;
		}
	}
}
