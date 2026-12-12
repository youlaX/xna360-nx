// XnaLauncher: runs a relinked XNA game assembly on desktop .NET with FNA. Put it in the game folder made by
// scripts/prepare.sh (title/), with the relinked game, FNA.dll, Xna31Compat.dll and FNA's native libraries.
//
//   XnaLauncher <game.dll>        (or XNALAUNCHER_GAME; relative to the launcher's folder)
//
// The game opens its own files with relative paths (maps/data/..., chars/...), so the working folder is set to the
// launcher's folder first. XNA31COMPAT_LOG=1 prints what the compatibility layer does.
using System;
using System.IO;
using System.Reflection;

static class Program
{
	[STAThread]
	static int Main(string[] args)
	{
		string dir = AppContext.BaseDirectory;
		Directory.SetCurrentDirectory(dir);
		string name = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("XNALAUNCHER_GAME");
		if (string.IsNullOrEmpty(name)) { Console.Error.WriteLine("usage: XnaLauncher <game.dll>"); return 2; }
		string path = Path.Combine(dir, name);
		AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
		{
			string candidate = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
			return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
		};
		ScriptedPad.StartFromEnvironment();   // desktop testing only (XNALAUNCHER_PAD)
		var game = Assembly.LoadFrom(path);
		var entry = game.EntryPoint ?? throw new InvalidOperationException(path + " has no entry point");
		try
		{
			object result = entry.Invoke(null, entry.GetParameters().Length == 0 ? null : new object[] { new string[0] });
			return result is int code ? code : 0;
		}
		catch (TargetInvocationException e)
		{
			Console.Error.WriteLine(e.InnerException);
			File.WriteAllText(Path.Combine(dir, "crash.txt"), e.InnerException?.ToString());
			return 1;
		}
	}
}
