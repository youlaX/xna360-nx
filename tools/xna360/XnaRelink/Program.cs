// XnaRelink: makes an XNA 3.1 Xbox 360 game assembly run on FNA and modern .NET, offline, on a copy (Relinker.cs).
//
//   XnaRelink <game.dll> <FNA.dll> <Xna31Compat.dll> <out.dll> [expected-counts.txt]
using System;

static class Program
{
	static int Main(string[] args)
	{
		if (args.Length < 4)
		{
			Console.Error.WriteLine("usage: XnaRelink <game.dll> <FNA.dll> <Xna31Compat.dll> <out.dll> [expected-counts.txt]");
			return 2;
		}
		var expected = args.Length > 4 ? Relinker.ReadExpected(args[4]) : null;
		return Relinker.Relink(args[0], args[1], args[2], args[3], expected, Console.Out) ? 0 : 1;
	}
}
