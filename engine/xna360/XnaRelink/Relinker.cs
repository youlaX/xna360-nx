// XnaRelink: makes an XNA 3.1 Xbox 360 game assembly run on FNA and modern .NET, offline, on a copy.
//
//   XnaRelink <game.dll> <FNA.dll> <Xna31Compat.dll> <out.dll> [expected-counts.txt]
//
// 1. Assembly references: Microsoft.Xna.Framework and .Game (3.1) -> FNA; mscorlib, System, System.Core and
//    System.Xml (Compact Framework 3.5, retargetable) -> the .NET Framework 4 identities that modern .NET forwards.
// 2. Type references: GamerServices, Net and Storage, and the 3.1-only enums SpriteBlendMode and SaveStateMode ->
//    Xna31Compat; Graphics.Color -> Microsoft.Xna.Framework.Color (moved in 4.0); the rest of XNA -> FNA.
// 3. Calls: each 3.1-only call (Rules below) -> a static method of Xna31Compat.Bridge, instance first.
// 3b. Signatures: XNA 3.1's Color(byte, byte, byte, byte) -> FNA's Color(int, int, int, int). Bytes are int32 on the IL
//    stack and already in 0-255, so both newobj and in-place ctor calls keep their stack and their result.
// 4. Checks: every member reference must resolve against FNA, Xna31Compat or the framework, and each rule's count must
//    match the expected count (from engine/xna360/cil_refs.py); otherwise nothing is written and the exit code is 1.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

public static class Relinker
{
	const string Xna = "Microsoft.Xna.Framework";

	// declaring type, name, parameter types (full names, as in the 3.1 reference) -> Bridge method
	static readonly (string Type, string Name, string[] Params, string Bridge)[] Rules =
	{
		(Xna + ".Graphics.SpriteBatch", "Begin", new[] { Xna + ".Graphics.SpriteBlendMode" }, "SpriteBatchBegin"),
		(Xna + ".Graphics.SpriteBatch", "Begin", new[] { Xna + ".Graphics.SpriteBlendMode", Xna + ".Graphics.SpriteSortMode", Xna + ".Graphics.SaveStateMode" }, "SpriteBatchBegin"),
		(Xna + ".Graphics.Effect", "Begin", new string[0], "EffectBegin"),
		(Xna + ".Graphics.Effect", "End", new string[0], "EffectEnd"),
		(Xna + ".Graphics.EffectPass", "Begin", new string[0], "EffectPassBegin"),
		(Xna + ".Graphics.EffectPass", "End", new string[0], "EffectPassEnd"),
		(Xna + ".Graphics.GraphicsDevice", "SetRenderTarget", new[] { "System.Int32", Xna + ".Graphics.RenderTarget2D" }, "SetRenderTarget"),
		(Xna + ".Graphics.RenderTarget2D", ".ctor", new[] { Xna + ".Graphics.GraphicsDevice", "System.Int32", "System.Int32", "System.Int32", Xna + ".Graphics.SurfaceFormat" }, "NewRenderTarget2D"),
		(Xna + ".Graphics.RenderTarget2D", "GetTexture", new string[0], "GetTexture"),
		("System.Threading.Thread", "SetProcessorAffinity", new[] { "System.Int32[]" }, "SetProcessorAffinity"),
	};

	static readonly string[] CompatNamespaces = { Xna + ".GamerServices", Xna + ".Net", Xna + ".Storage" };
	static readonly string[] CompatTypes = { Xna + ".Graphics.SpriteBlendMode", Xna + ".Graphics.SaveStateMode" };
	static readonly byte[] EcmaToken = { 0xb7, 0x7a, 0x5c, 0x56, 0x19, 0x34, 0xe0, 0x89 };

	/// <summary>Relinks gamePath into outPath. Writes nothing (and returns false) unless every expected count
	/// matches and every reference resolves. log gets the report.</summary>
	public static bool Relink(string gamePath, string fnaPath, string compatPath, string outPath,
		Dictionary<string, int> expected, System.IO.TextWriter log)
	{
		var resolver = new DefaultAssemblyResolver();
		resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(fnaPath)));
		resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(compatPath)));
		resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));

		var game = AssemblyDefinition.ReadAssembly(gamePath, new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate });
		var fna = AssemblyDefinition.ReadAssembly(fnaPath, new ReaderParameters { AssemblyResolver = resolver });
		var compat = AssemblyDefinition.ReadAssembly(compatPath, new ReaderParameters { AssemblyResolver = resolver });
		var module = game.MainModule;

		// 3 first, while the references still read as 3.1: find the calls to rewrite.
		var bridge = compat.MainModule.GetType("Xna31Compat.Bridge");
		var counts = Rules.Select(r => r.Type + "::" + r.Name + "(" + string.Join(",", r.Params) + ")").ToDictionary(k => k, k => 0);
		var sites = new List<(Instruction Ins, MethodDefinition Target, string Key)>();
		foreach (var type in module.GetTypes())
			foreach (var method in type.Methods.Where(m => m.HasBody))
				foreach (var ins in method.Body.Instructions)
				{
					if (!(ins.Operand is MethodReference mr)) continue;
					if (ins.OpCode != OpCodes.Call && ins.OpCode != OpCodes.Callvirt && ins.OpCode != OpCodes.Newobj) continue;
					foreach (var rule in Rules)
					{
						if (mr.DeclaringType.FullName != rule.Type || mr.Name != rule.Name) continue;
						if (!mr.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(rule.Params)) continue;
						var target = FindBridge(bridge, rule.Bridge, mr);
						string key = rule.Type + "::" + rule.Name + "(" + string.Join(",", rule.Params) + ")";
						sites.Add((ins, target, key));
						counts[key]++;
					}
				}

		// 1. assembly references
		var fnaName = fna.Name;
		var compatName = compat.Name;
		AssemblyNameReference fnaRef = null, compatRef = null;
		foreach (var r in module.AssemblyReferences.ToList())
		{
			if (r.Name == Xna || r.Name == Xna + ".Game")
			{
				if (fnaRef == null)
				{
					r.Name = fnaName.Name; r.Version = fnaName.Version; r.PublicKeyToken = fnaName.PublicKeyToken; r.Culture = "";
					r.IsRetargetable = false;
					fnaRef = r;
				}
			}
			else if (r.Name == "mscorlib" || r.Name.StartsWith("System"))
			{
				r.Version = new Version(4, 0, 0, 0);
				r.PublicKeyToken = EcmaToken;
				r.IsRetargetable = false;
			}
		}
		compatRef = new AssemblyNameReference(compatName.Name, compatName.Version) { PublicKeyToken = compatName.PublicKeyToken };
		module.AssemblyReferences.Add(compatRef);
		module.RuntimeVersion = "v4.0.30319";
		module.Runtime = TargetRuntime.Net_4_0;

		// 2. type references (nested types follow their declaring type)
		foreach (var tr in module.GetTypeReferences().ToList())
		{
			if (tr.IsNested || !(tr.Scope is AssemblyNameReference scope)) continue;
			if (scope.Name != fnaName.Name && !scope.Name.StartsWith(Xna)) continue;
			string full = tr.FullName;
			if (CompatNamespaces.Contains(tr.Namespace) || CompatTypes.Contains(full)) tr.Scope = compatRef;
			else
			{
				if (full == Xna + ".Graphics.Color") tr.Namespace = Xna;
				tr.Scope = fnaRef;
			}
		}
		foreach (var r in module.AssemblyReferences.Where(r => r.Name == Xna || r.Name == Xna + ".Game").ToList())
			module.AssemblyReferences.Remove(r);

		// 3. rewrite the calls
		foreach (var site in sites)
		{
			site.Ins.OpCode = OpCodes.Call;
			site.Ins.Operand = module.ImportReference(site.Target);
		}

		// 3b. Color(byte x4) -> Color(int x4)
		int colorCtors = 0;
		var int32 = module.TypeSystem.Int32;
		foreach (var type in module.GetTypes())
			foreach (var method in type.Methods.Where(m => m.HasBody))
				foreach (var ins in method.Body.Instructions)
				{
					if (!(ins.Operand is MethodReference mr) || mr.Name != ".ctor" || mr.DeclaringType.FullName != Xna + ".Color") continue;
					if (mr.Parameters.Count != 4 || mr.Parameters.Any(p => p.ParameterType.FullName != "System.Byte")) continue;
					var ctor = new MethodReference(".ctor", module.TypeSystem.Void, mr.DeclaringType) { HasThis = true };
					for (int i = 0; i < 4; i++) ctor.Parameters.Add(new ParameterDefinition(int32));
					ins.Operand = ctor;
					colorCtors++;
				}
		log.WriteLine($"{colorCtors} Color(byte,byte,byte,byte) calls -> Color(int,int,int,int)");

		// 4. checks
		bool ok = true;
		foreach (var kv in counts)
		{
			string exp = expected != null && expected.TryGetValue(kv.Key, out int e) ? e.ToString() : "?";
			bool match = exp == "?" || exp == kv.Value.ToString();
			ok &= match;
			log.WriteLine($"{(match ? "ok  " : "BAD ")} {kv.Value,4} (expected {exp}) {kv.Key}");
		}
		// only what the rewritten IL and the signatures still use (Cecil keeps the old references in its tables
		// until it writes, and drops the unused ones then)
		int unresolved = 0;
		var seen = new HashSet<string>();
		void Check(MemberReference r)
		{
			if (r == null || r is IMemberDefinition || r is GenericParameter || !seen.Add(r.FullName)) return;
			// Get/Set/Address/.ctor of a multi-dimensional array are provided by the runtime: check the element type
			if (r is MethodReference am && am.DeclaringType is ArrayType at) { Check(at.GetElementType()); return; }
			try
			{
				object res = r is MethodReference m ? m.Resolve() : r is FieldReference f ? f.Resolve() :
					r is TypeReference t2 ? (object)t2.Resolve() : null;
				if (res == null) { log.WriteLine("unresolved: " + r.FullName); unresolved++; }
			}
			catch (Exception ex)
			{
				log.WriteLine("unresolved: " + r.FullName + " (" + ex.GetType().Name + ")");
				unresolved++;
			}
		}
		foreach (var type in module.GetTypes())
		{
			Check(type.BaseType);
			foreach (var f in type.Fields) Check(f.FieldType);
			foreach (var method in type.Methods)
			{
				Check(method.ReturnType);
				foreach (var p in method.Parameters) Check(p.ParameterType);
				if (!method.HasBody) continue;
				foreach (var v in method.Body.Variables) Check(v.VariableType);
				foreach (var ins in method.Body.Instructions)
					if (ins.Operand is MemberReference mr) Check(mr);
			}
		}
		log.WriteLine($"{sites.Count} calls rewritten, {unresolved} unresolved references");
		if (!ok || unresolved > 0)
		{
			log.WriteLine("not written: fix the counts or the unresolved references first");
			return false;
		}
		game.Write(outPath);
		log.WriteLine("written " + outPath);
		return true;
	}

	// The Bridge overload whose parameters are (instance type, then the call's parameters), or the call's own
	// parameters for a constructor rule; matched by count and simple type name, since the 3.1 names differ from FNA's.
	static MethodDefinition FindBridge(TypeDefinition bridge, string name, MethodReference call)
	{
		int want = call.Parameters.Count + (call.Name == ".ctor" ? 0 : 1);
		var found = bridge.Methods.Where(m => m.Name == name && m.Parameters.Count == want).ToList();
		if (found.Count != 1)
			throw new InvalidOperationException($"Bridge.{name} with {want} parameters: {found.Count} found");
		return found[0];
	}

	public static Dictionary<string, int> ReadExpected(string path) => ParseExpected(File.ReadAllLines(path));

	public static Dictionary<string, int> ParseExpected(IEnumerable<string> lines)
	{
		var d = new Dictionary<string, int>();
		foreach (var line in lines)
		{
			var t = line.Trim();
			if (t.Length == 0 || t.StartsWith("#")) continue;
			int sp = t.IndexOf(' ');
			d[t.Substring(sp + 1).Trim()] = int.Parse(t.Substring(0, sp));
		}
		return d;
	}
}
