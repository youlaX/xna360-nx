// The native half (engine/nx/native: xnanx.c and xnanx_xenos.cpp), library "xnanx".
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace XnaNx
{
	static unsafe class Native
	{
		const string Lib = "xnanx";
		[DllImport(Lib)] public static extern void xnanx_console_init();
		[DllImport(Lib)] static extern void xnanx_console_print(byte* text);
		[DllImport(Lib)] public static extern int xnanx_console_wait_plus();
		[DllImport(Lib)] public static extern void xnanx_console_exit();
		[DllImport(Lib)] static extern int xnanx_relaunch(byte* path);
		[DllImport(Lib)] static extern int xnanx_xma_decode(byte* wav, int len, float* outp, int maxFrames, int channels);
		[DllImport(Lib)] static extern int xnanx_wmv_to_ogv(byte* src, byte* dst);
		[DllImport(Lib)] static extern int xnanx_xenos_disasm(byte* ucode, int bytes, byte* outp, int outlen);
		[DllImport(Lib)] static extern int xnanx_list_dir(byte* path, byte* outp, int outlen);
		[DllImport(Lib)] static extern int xnanx_exists(byte* path);
		[DllImport(Lib)] static extern int xnanx_remove(byte* path);

		/// <summary>(name, is folder) of each entry; empty if the folder cannot be read.</summary>
		public static List<(string Name, bool Dir)> ListDir(string path)
		{
			var buf = new byte[1 << 16];
			for (;;)
			{
				int n;
				fixed (byte* p = Z(path)) fixed (byte* o = buf) n = xnanx_list_dir(p, o, buf.Length);
				if (n < 0) return new List<(string, bool)>();
				if (n >= buf.Length) { buf = new byte[n + 1]; continue; }
				return Encoding.UTF8.GetString(buf, 0, n).Split('\n', StringSplitOptions.RemoveEmptyEntries)
					.Select(l => l.Split('\t')).Select(a => (a[0], a[1] == "1")).ToList();
			}
		}

		public static bool IsFile(string path) { fixed (byte* p = Z(path)) return xnanx_exists(p) == 1; }
		public static bool IsDir(string path) { fixed (byte* p = Z(path)) return xnanx_exists(p) == 2; }
		public static bool Remove(string path) { fixed (byte* p = Z(path)) return xnanx_remove(p) == 0; }

		static byte[] Z(string s) => Encoding.UTF8.GetBytes(s + "\0");

		public static void Print(string text) { fixed (byte* p = Z(text)) xnanx_console_print(p); }
		public static bool Relaunch(string nro) { fixed (byte* p = Z(nro)) return xnanx_relaunch(p) == 1; }

		public static int XmaDecode(byte[] wav, float[] output, int frames, int channels)
		{
			fixed (byte* w = wav) fixed (float* o = output) return xnanx_xma_decode(w, wav.Length, o, frames, channels);
		}

		public static int WmvToOgv(string src, string dst)
		{
			fixed (byte* s = Z(src)) fixed (byte* d = Z(dst)) return xnanx_wmv_to_ogv(s, d);
		}

		public static string XenosDisasm(byte[] ucode)
		{
			var buf = new byte[1 << 20];
			fixed (byte* u = ucode) fixed (byte* o = buf)
			{
				int n = xnanx_xenos_disasm(u, ucode.Length, o, buf.Length);
				if (n < 0 || n >= buf.Length) throw new InvalidOperationException("xenos disassembly failed: " + n);
				return Encoding.UTF8.GetString(buf, 0, n);
			}
		}
	}
}
