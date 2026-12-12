// C# port of tools/xna360/xenos_to_ps3.py: a Xenos pixel shader (xenos_disasm text) -> Direct3D 9 ps_3_0 bytecode.
// Kept line for line with the Python, which is checked against the original by xenos_ps3_check.py; the two must
// produce the same bytes (tools/dishwasher/DishwasherNx/README.md says how to compare them).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace DishwasherNx.Effects
{
	static class XenosToPs3
	{
		static readonly Dictionary<string, uint> OP = new()
		{
			["nop"] = 0, ["mov"] = 1, ["add"] = 2, ["sub"] = 3, ["mad"] = 4, ["mul"] = 5, ["rcp"] = 6, ["rsq"] = 7,
			["dp3"] = 8, ["dp4"] = 9, ["min"] = 10, ["max"] = 11, ["slt"] = 12, ["sge"] = 13, ["frc"] = 19,
			["rep"] = 38, ["endrep"] = 39, ["dcl"] = 31, ["defi"] = 48, ["tex"] = 66, ["defn"] = 81, ["cmp"] = 88,
			["dp2add"] = 90,
		};
		const int RT_TEMP = 0, RT_INPUT = 1, RT_CONST = 2, RT_CONSTINT = 7, RT_COLOROUT = 8, RT_SAMPLER = 10;
		const int MOD_NONE = 0, MOD_NEG = 1, MOD_ABS = 0xB, MOD_ABSNEG = 0xC;
		const string COMP = "xyzw";
		const int LIT_BASE = 220, HELP = 219;
		const int VEC = 20, SCA = 21, PS = 22, PRED = 23, T1 = 24, T2 = 25, T3 = 26, FETCH = 27, OUT = 28, ACT = 29,
			GATE_A = 30, GATE_B = 31;

		static uint RegtypeBits(int t) => (uint)(((t & 7) << 28) | ((t & 0x18) << 8));

		sealed class Src
		{
			public int RType, Num, Mod;
			public string Swz;
			public string ScalarComps;
			public Src(int rtype, int num, string swz = "xyzw", int mod = MOD_NONE)
			{
				if (swz.Length != 4) throw new ArgumentException(swz);
				RType = rtype; Num = num; Swz = swz; Mod = mod;
			}
			public uint Token()
			{
				uint s = 0;
				for (int i = 0; i < 4; i++) s |= (uint)COMP.IndexOf(Swz[i]) << (2 * i);
				return 0x80000000u | RegtypeBits(RType) | (uint)Num | (s << 16) | ((uint)Mod << 24);
			}
			public Src Neg()
			{
				int m = Mod switch { MOD_NONE => MOD_NEG, MOD_NEG => MOD_NONE, MOD_ABS => MOD_ABSNEG, _ => MOD_ABS };
				return new Src(RType, Num, Swz, m) { ScalarComps = ScalarComps };
			}
			public Src Rep(int i) => new Src(RType, Num, new string(Swz[i], 4), Mod);
		}

		static uint Dst(int rtype, int num, string mask = "xyzw")
		{
			uint m = 0;
			foreach (char c in mask) m |= 1u << COMP.IndexOf(c);
			return 0x80000000u | RegtypeBits(rtype) | (uint)num | (m << 16);
		}

		static Src T(int num, string swz = "xyzw", int mod = MOD_NONE) => new Src(RT_TEMP, num, swz, mod);
		static Src H(int i) => new Src(RT_CONST, HELP, new string("xyzw"[i], 4));

		sealed class Asm
		{
			public readonly List<uint> Tokens = new();
			public void Ins(string op, uint? d, params Src[] srcs)
			{
				var toks = new List<uint>();
				if (d.HasValue) toks.Add(d.Value);
				foreach (var s in srcs) toks.Add(s.Token());
				Tokens.Add(OP[op] | ((uint)toks.Count << 24));
				Tokens.AddRange(toks);
			}
			public void Raw(string op, IList<uint> toks)
			{
				Tokens.Add(OP[op] | ((uint)toks.Count << 24));
				Tokens.AddRange(toks);
			}
		}

		// ------------------------------------------------------------ parsing
		static readonly Regex SRC_RE = new(@"^(-)?(r_abs\[(\d+)\]|r(\d+)|c(\d+))(?:\.([xyzw]{1,4}))?$");
		static readonly Regex DST_RE = new(@"^(r(\d+)|oC(\d+))(?:\.([xyzw01_]*))?$");
		static readonly Regex LINE_RE = new(@"^\s*(?:/\*[^*]*\*/)?\s*(\+)?\s*(\((!?)p0\))?\s*([a-z_0-9A-Z]+)\s*(.*?)\s*(//.*)?$");

		static Src ParseSrc(string text, Func<int, int> consts)
		{
			var m = SRC_RE.Match(text.Trim());
			if (!m.Success) throw new FormatException("source: " + text);
			string swz = m.Groups[6].Success ? m.Groups[6].Value : "xyzw";
			string pad = (swz + new string(swz[^1], 4)).Substring(0, 4);
			Src s;
			if (m.Groups[3].Success) s = new Src(RT_TEMP, int.Parse(m.Groups[3].Value), pad, MOD_ABS);
			else if (m.Groups[4].Success) s = new Src(RT_TEMP, int.Parse(m.Groups[4].Value), pad);
			else s = new Src(RT_CONST, consts(int.Parse(m.Groups[5].Value)), pad);
			s.ScalarComps = swz;
			return m.Groups[1].Success ? s.Neg() : s;
		}

		// -> (kind 'r'|'o', num, spec[4] of null/"v"/"0"/"1", mask)
		static (char Kind, int Num, string[] Spec, string Mask) ParseDst(string text)
		{
			var m = DST_RE.Match(text.Trim());
			if (!m.Success) throw new FormatException("dest: " + text);
			char kind = m.Groups[2].Success ? 'r' : 'o';
			int num = int.Parse(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
			string[] spec;
			string mask = m.Groups[4].Success ? m.Groups[4].Value : null;
			if (mask == null) spec = new[] { "v", "v", "v", "v" };
			else
			{
				mask = (mask + "____").Substring(0, 4);
				spec = mask.Select(ch => ch == '_' ? null : (ch == '0' || ch == '1') ? ch.ToString() : "v").ToArray();
				if (kind == 'r' && mask.All(ch => ch == '_')) spec = new string[4];
			}
			return (kind, num, spec, mask ?? "xyzw");
		}

		public sealed class Ins { public string Op; public bool? Pred; public string Dst; public string[] Srcs; }

		public abstract record Item;
		public sealed record Alu(Ins Vector, Ins Scalar) : Item;
		public sealed record Fetch(bool? Pred, string Dst, string Coord, int Tf) : Item;
		public sealed record Loop(int Const) : Item;
		public sealed record EndLoop : Item;
		public sealed record Jmp(bool Pred, string Label) : Item;
		public sealed record Label(string Name) : Item;

		static readonly HashSet<string> SCALAR_OPS = new()
		{
			"adds", "adds_prev", "muls", "muls_prev", "maxs", "mins", "subs", "subs_prev", "addsc", "mulsc", "subsc",
			"sqrt", "rcp", "rsq", "sgts", "sges", "seqs", "snes", "truncs", "frcs", "floors", "setp_gt", "setp_ne",
			"setp_eq", "setp_ge", "setp_inv", "movs",
		};

		public static List<Item> Parse(string text)
		{
			var items = new List<Item>();
			foreach (var line in text.Split('\n'))
			{
				if (line.Trim().Length == 0 || line.TrimStart().StartsWith("//")) continue;
				var m = LINE_RE.Match(line.TrimEnd('\r'));
				if (!m.Success) throw new FormatException("line: " + line);
				bool plus = m.Groups[1].Success;
				bool? pred = !m.Groups[2].Success ? null : (m.Groups[3].Value == "!" ? false : true);
				string op = m.Groups[4].Value;
				string argText = m.Groups[5].Value;
				var args = argText.Length > 0 ? argText.Split(',').Select(a => a.Trim()).ToArray() : Array.Empty<string>();
				if (op is "exec" or "exece" or "alloc" or "cnop" or "serialize" or "nop") continue;
				if (op == "label") { items.Add(new Label(args[0])); continue; }
				if (op == "jmp")
				{
					if (pred == null) throw new FormatException("unconditional jmp not supported: " + line);
					items.Add(new Jmp(pred.Value, args[0]));
					continue;
				}
				if (op == "loop") { items.Add(new Loop(int.Parse(args[0].Substring(1)))); continue; }
				if (op == "endloop") { items.Add(new EndLoop()); continue; }
				if (op.StartsWith("tfetch"))
				{
					if (op != "tfetch2D") throw new FormatException("fetch: " + line);
					if (args.Skip(3).Any(a => a != "FetchValidOnly=false"))
						throw new FormatException("fetch modifiers not supported: " + line);
					items.Add(new Fetch(pred, args[0], args[1], int.Parse(args[2].Substring(2))));
					continue;
				}
				var ins = new Ins { Op = op, Pred = pred, Dst = args[0], Srcs = args.Skip(1).ToArray() };
				if (plus)
				{
					if (items[^1] is not Alu last || last.Scalar != null) throw new FormatException(line);
					items[^1] = new Alu(last.Vector, ins);
				}
				else if (SCALAR_OPS.Contains(op)) items.Add(new Alu(null, ins));
				else items.Add(new Alu(ins, null));
			}
			return items;
		}

		// ------------------------------------------------------------ translation
		public static byte[] Translate(string text, float[] literals, IDictionary<int, int> loopCounts, byte[] ctab,
			IList<int> samplers)
		{
			var items = Parse(text);
			var usedTemps = new HashSet<int>();
			var litRegs = new SortedDictionary<int, int>();
			int ConstReg(int n)
			{
				if (n >= 252) { litRegs[n] = LIT_BASE + n - 252; return LIT_BASE + n - 252; }
				if (n >= LIT_BASE - 1) throw new InvalidOperationException($"parameter register c{n} collides with the literal/helper area");
				return n;
			}
			var tempRe = new Regex(@"r(?:_abs\[)?(\d+)");
			foreach (var it in items)
			{
				if (it is Alu a)
					foreach (var ins in new[] { a.Vector, a.Scalar })
					{
						if (ins == null) continue;
						foreach (var s in ins.Srcs)
						{
							var mm = tempRe.Match(s);
							if (mm.Success && !s.TrimStart('-').StartsWith("c")) usedTemps.Add(int.Parse(mm.Groups[1].Value));
						}
						if (ins.Dst.StartsWith("r")) usedTemps.Add(int.Parse(Regex.Match(ins.Dst, @"r(\d+)").Groups[1].Value));
					}
				else if (it is Fetch f) usedTemps.Add(int.Parse(Regex.Match(f.Dst, @"r(\d+)").Groups[1].Value));
			}
			if ((usedTemps.Count == 0 ? 0 : usedTemps.Max()) >= VEC) throw new InvalidOperationException("too many temps");

			var body = new Asm();
			string region = null;

			void Eq0(int dnum, Src x)
			{
				body.Ins("cmp", Dst(RT_TEMP, dnum), x, H(1), H(0));
				body.Ins("cmp", Dst(RT_TEMP, dnum), x.Neg(), T(dnum), H(0));
			}
			void Gt0(int dnum, Src x) => body.Ins("cmp", Dst(RT_TEMP, dnum), x.Neg(), H(0), H(1));

			Src Gate(bool? predicate, int reg)
			{
				if (predicate == null && region == null) return null;
				if (predicate == null) return T(ACT, "xxxx");
				if (predicate.Value) body.Ins("mov", Dst(RT_TEMP, reg), T(PRED, "xxxx"));
				else body.Ins("add", Dst(RT_TEMP, reg), H(1), T(PRED, "xxxx").Neg());
				if (region != null) body.Ins("mul", Dst(RT_TEMP, reg), T(reg), T(ACT, "xxxx"));
				return T(reg, "xxxx");
			}

			void Write(char kind, int num, string[] spec, Src value, Src g)
			{
				int reg = kind == 'o' ? OUT : num;
				var vals = Enumerable.Range(0, 4).Where(i => spec[i] == "v").ToList();
				var groups = new List<(string Mask, Src Src)>();
				if (vals.Count > 0) groups.Add((string.Concat(vals.Select(i => COMP[i])), value));
				for (int i = 0; i < 4; i++)
					if (spec[i] == "0" || spec[i] == "1") groups.Add((COMP[i].ToString(), H(spec[i] == "0" ? 0 : 1)));
				foreach (var (mask, src) in groups)
				{
					if (g == null) body.Ins("mov", Dst(RT_TEMP, reg, mask), src);
					else body.Ins("cmp", Dst(RT_TEMP, reg, mask), g.Neg(), T(reg), src);
				}
			}

			void SetState(int reg, Src value, Src g)
			{
				if (g == null) body.Ins("mov", Dst(RT_TEMP, reg), value);
				else
				{
					body.Ins("cmp", Dst(RT_TEMP, T3), g.Neg(), T(reg), value);
					body.Ins("mov", Dst(RT_TEMP, reg), T(T3));
				}
			}

			(Src, Src) Vector(Ins ins)
			{
				string op = ins.Op;
				var s = ins.Srcs.Select(x => ParseSrc(x, ConstReg)).ToArray();
				uint d = Dst(RT_TEMP, VEC);
				Src newpred = null;
				switch (op)
				{
					case "add": case "mul": case "max": case "min": case "dp3": case "dp4":
						body.Ins(op, d, s[0], s[1]); break;
					case "mad": body.Ins("mad", d, s[0], s[1], s[2]); break;
					case "dp2add":
						body.Ins("dp2add", Dst(RT_TEMP, VEC, "x"), s[0], s[1], s[2].Rep(0));
						body.Ins("mov", d, T(VEC, "xxxx"));
						break;
					case "cndge": body.Ins("cmp", d, s[0], s[1], s[2]); break;
					case "cndgt": body.Ins("cmp", d, s[0].Neg(), s[2], s[1]); break;
					case "cndeq":
						body.Ins("cmp", Dst(RT_TEMP, T1), s[0], s[1], s[2]);
						body.Ins("cmp", d, s[0].Neg(), T(T1), s[2]);
						break;
					case "sgt": case "sge": case "seq": case "sne":
						body.Ins("add", Dst(RT_TEMP, T1), s[0], s[1].Neg());
						if (op == "sgt") Gt0(VEC, T(T1));
						else if (op == "sge") body.Ins("cmp", d, T(T1), H(1), H(0));
						else
						{
							Eq0(VEC, T(T1));
							if (op == "sne") body.Ins("add", d, H(1), T(VEC).Neg());
						}
						break;
					case "frc": body.Ins("frc", d, s[0]); break;
					case "floor": case "trunc":
						body.Ins("frc", Dst(RT_TEMP, T1), s[0]);
						body.Ins("add", Dst(RT_TEMP, T1), s[0], T(T1).Neg());
						if (op == "floor") body.Ins("mov", d, T(T1));
						else
						{
							body.Ins("frc", Dst(RT_TEMP, T2), s[0].Neg());
							body.Ins("add", Dst(RT_TEMP, T2), s[0], T(T2));
							body.Ins("cmp", d, s[0], T(T1), T(T2));
						}
						break;
					default:
						if (op.StartsWith("setp_") && op.EndsWith("_push"))
						{
							string kind = op.Substring(5, 2);
							Eq0(T1, s[0]);
							if (kind == "eq") Eq0(T2, s[1]);
							else if (kind == "ne")
							{
								Eq0(T2, s[1]);
								body.Ins("add", Dst(RT_TEMP, T2), H(1), T(T2).Neg());
							}
							else if (kind == "gt") Gt0(T2, s[1]);
							else body.Ins("cmp", Dst(RT_TEMP, T2), s[1], H(1), H(0));
							body.Ins("mul", Dst(RT_TEMP, T1), T(T1), T(T2));
							body.Ins("add", Dst(RT_TEMP, T2), s[0].Rep(0), H(1));
							body.Ins("mad", d, T(T1, "xxxx").Neg(), T(T2), T(T2));
							newpred = T(T1, "wwww");
							break;
						}
						throw new InvalidOperationException("vector op " + op);
				}
				return (T(VEC), newpred);
			}

			(Src, Src) Scalar(Ins ins, Src psSrc)
			{
				string op = ins.Op;
				var s = ins.Srcs.Select(x => ParseSrc(x, ConstReg)).ToArray();
				uint d = Dst(RT_TEMP, SCA);
				Src newpred = null;
				(Src, Src) AB(Src src)
				{
					string c = src.ScalarComps;
					return (src.Rep(0), new Src(src.RType, src.Num, new string(c.Length > 1 ? c[1] : c[0], 4), src.Mod));
				}
				switch (op)
				{
					case "adds": case "muls": case "maxs": case "mins": case "subs":
					{
						var (x, y) = AB(s[0]);
						if (op == "subs") body.Ins("add", d, x, y.Neg());
						else body.Ins(op switch { "adds" => "add", "muls" => "mul", "maxs" => "max", _ => "min" }, d, x, y);
						break;
					}
					case "adds_prev": case "muls_prev": case "subs_prev":
					{
						var x = s[0].Rep(0);
						if (op == "subs_prev") body.Ins("add", d, x, psSrc.Neg());
						else body.Ins(op == "adds_prev" ? "add" : "mul", d, x, psSrc);
						break;
					}
					case "addsc": case "mulsc": case "subsc":
					{
						Src x = s[0].Rep(0), y = s[1].Rep(0);
						if (op == "subsc") body.Ins("add", d, x, y.Neg());
						else body.Ins(op == "addsc" ? "add" : "mul", d, x, y);
						break;
					}
					case "movs": body.Ins("mov", d, s[0].Rep(0)); break;
					case "rcp": body.Ins("rcp", d, s[0].Rep(0)); break;
					case "rsq": body.Ins("rsq", d, s[0].Rep(0)); break;
					case "sqrt":
						body.Ins("rsq", Dst(RT_TEMP, T1), s[0].Rep(0));
						body.Ins("rcp", d, T(T1, "xxxx"));
						break;
					case "sgts": case "sges": case "seqs": case "snes":
					{
						var x = s[0].Rep(0);
						if (op == "sgts") Gt0(SCA, x);
						else if (op == "sges") body.Ins("cmp", d, x, H(1), H(0));
						else
						{
							Eq0(SCA, x);
							if (op == "snes") body.Ins("add", d, H(1), T(SCA).Neg());
						}
						break;
					}
					case "frcs": case "truncs": case "floors":
					{
						var x = s[0].Rep(0);
						if (op == "frcs") body.Ins("frc", d, x);
						else
						{
							body.Ins("frc", Dst(RT_TEMP, T1), x);
							body.Ins("add", Dst(RT_TEMP, T1), x, T(T1).Neg());
							if (op == "floors") body.Ins("mov", d, T(T1));
							else
							{
								body.Ins("frc", Dst(RT_TEMP, T2), x.Neg());
								body.Ins("add", Dst(RT_TEMP, T2), x, T(T2));
								body.Ins("cmp", d, x, T(T1), T(T2));
							}
						}
						break;
					}
					case "setp_gt": case "setp_ne": case "setp_eq": case "setp_ge": case "setp_inv":
					{
						var x = s[0].Rep(0);
						if (op == "setp_gt") Gt0(T1, x);
						else if (op == "setp_ge") body.Ins("cmp", Dst(RT_TEMP, T1), x, H(1), H(0));
						else if (op == "setp_eq") Eq0(T1, x);
						else if (op == "setp_ne")
						{
							Eq0(T1, x);
							body.Ins("add", Dst(RT_TEMP, T1), H(1), T(T1).Neg());
						}
						if (op != "setp_inv") body.Ins("add", d, H(1), T(T1).Neg());
						else
						{
							body.Ins("add", Dst(RT_TEMP, T2), x, H(3));
							Eq0(T1, T(T2));
							Eq0(T2, x);
							body.Ins("cmp", Dst(RT_TEMP, T2), T(T2).Neg(), x, H(1));
							body.Ins("cmp", d, T(T1).Neg(), T(T2), H(0));
						}
						newpred = T(T1, "xxxx");
						break;
					}
					default: throw new InvalidOperationException("scalar op " + op);
				}
				return (T(SCA, "xxxx"), newpred);
			}

			void AluItem(Ins vins, Ins sins)
			{
				Src vval = null, vpred = null, sval = null, spred = null;
				if (vins != null) (vval, vpred) = Vector(vins);
				if (sins != null) (sval, spred) = Scalar(sins, T(PS, "xxxx"));
				Src vg = vins != null ? Gate(vins.Pred, GATE_A) : null;
				Src sg = sins != null ? Gate(sins.Pred, GATE_B) : null;
				if (vins != null)
				{
					var (kind, num, spec, _) = ParseDst(vins.Dst);
					Write(kind, num, spec, vval, vg);
					if (vpred != null) SetState(PRED, vpred, vg);
				}
				if (sins != null)
				{
					var (kind, num, spec, _) = ParseDst(sins.Dst);
					Write(kind, num, spec, sval, sg);
					SetState(PS, sval, sg);
					if (spred != null) SetState(PRED, spred, sg);
				}
			}

			var loops = new List<int>();
			foreach (var it in items)
			{
				switch (it)
				{
					case Alu a: AluItem(a.Vector, a.Scalar); break;
					case Fetch f:
					{
						var coord = ParseSrc(f.Coord, ConstReg);
						body.Ins("tex", Dst(RT_TEMP, FETCH), coord, new Src(RT_SAMPLER, f.Tf));
						var g = Gate(f.Pred, GATE_A);
						var (kind, num, _, mask) = ParseDst(f.Dst);
						for (int i = 0; i < mask.Length; i++)
						{
							char ch = mask[i];
							if (ch == '_') continue;
							var spec1 = new string[4];
							spec1[i] = COMP.IndexOf(ch) >= 0 ? "v" : ch.ToString();
							Write(kind, num, spec1, COMP.IndexOf(ch) >= 0 ? T(FETCH, new string(ch, 4)) : H(0), g);
						}
						break;
					}
					case Loop l:
					{
						int i = loops.Count;
						loops.Add(loopCounts[l.Const]);
						body.Ins("rep", null, new Src(RT_CONSTINT, i, "xyzw"));
						break;
					}
					case EndLoop: body.Raw("endrep", Array.Empty<uint>()); break;
					case Jmp j:
						if (region != null) throw new InvalidOperationException("nested jmp not supported");
						if (j.Pred) body.Ins("add", Dst(RT_TEMP, ACT), H(1), T(PRED, "xxxx").Neg());
						else body.Ins("mov", Dst(RT_TEMP, ACT), T(PRED, "xxxx"));
						region = j.Label;
						break;
					case Label lb:
						if (region == lb.Name) region = null;
						break;
				}
			}
			body.Ins("mov", Dst(RT_COLOROUT, 0), T(OUT));

			var outToks = new List<uint> { 0xFFFF0300 };
			var ct = new List<byte>(System.Text.Encoding.ASCII.GetBytes("CTAB"));
			ct.AddRange(ctab);
			while (ct.Count % 4 != 0) ct.Add(0);
			outToks.Add(0xFFFE | ((uint)(ct.Count / 4) << 16));
			for (int i = 0; i < ct.Count; i += 4) outToks.Add(BitConverter.ToUInt32(ct.ToArray(), i));
			var head = new Asm();
			head.Raw("dcl", new[] { 0x80000000u | 5, Dst(RT_INPUT, 0) });
			foreach (int sm in samplers) head.Raw("dcl", new[] { 0x80000000u | (2u << 27), Dst(RT_SAMPLER, sm) });
			uint F(float v) => BitConverter.SingleToUInt32Bits(v);
			head.Raw("defn", new[] { Dst(RT_CONST, HELP), F(0f), F(1f), F(0.5f), F(-1f) });
			foreach (var kv in litRegs)
			{
				int k = kv.Key - 252;
				head.Raw("defn", new[] { Dst(RT_CONST, kv.Value), F(literals[4 * k]), F(literals[4 * k + 1]),
					F(literals[4 * k + 2]), F(literals[4 * k + 3]) });
			}
			for (int i = 0; i < loops.Count; i++) head.Raw("defi", new[] { Dst(RT_CONSTINT, i), (uint)loops[i], 0u, 0u, 0u });
			foreach (int r in usedTemps.Union(new[] { PS, PRED, OUT, ACT }).OrderBy(x => x))
				head.Ins("mov", Dst(RT_TEMP, r), H(0));
			head.Ins("mov", Dst(RT_TEMP, 0), new Src(RT_INPUT, 0));
			outToks.AddRange(head.Tokens);
			outToks.AddRange(body.Tokens);
			outToks.Add(0x0000FFFF);
			var bytes = new byte[outToks.Count * 4];
			for (int i = 0; i < outToks.Count; i++) BitConverter.TryWriteBytes(bytes.AsSpan(4 * i), outToks[i]);
			return bytes;
		}
	}
}
