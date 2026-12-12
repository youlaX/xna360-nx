// Unpacks an LZX-compressed XNB the way FNA's ContentManager does (FNA src/Content/ContentManager.cs), with FNA's
// LzxDecoder (MS-PL/LGPL, see lzxdecoder.LICENSE). The result is the same file with the flag cleared: what
// engine/xna360/xnb_unpack.c writes.
using System;
using System.IO;

namespace XnaNx.Content
{
	static class Xnb
	{
		/// <summary>True if an unpacked XNB holds an Effect (its first type reader is XNA's EffectReader).</summary>
		public static bool IsEffect(byte[] unpacked)
		{
			int p = 10;
			int Read7()
			{
				int v = 0, shift = 0;
				for (;;)
				{
					byte b = unpacked[p++];
					v |= (b & 0x7F) << shift;
					if ((b & 0x80) == 0) return v;
					shift += 7;
				}
			}
			try
			{
				if (Read7() < 1) return false;
				int len = Read7();
				string reader = System.Text.Encoding.UTF8.GetString(unpacked, p, len);
				return reader.StartsWith("Microsoft.Xna.Framework.Content.EffectReader", StringComparison.Ordinal);
			}
			catch (IndexOutOfRangeException) { return false; }
			catch (ArgumentException) { return false; }
		}


		public static byte[] Unpack(byte[] xnb)
		{
			if (xnb.Length < 14 || xnb[0] != 'X' || xnb[1] != 'N' || xnb[2] != 'B') throw new InvalidDataException("not an XNB");
			if ((xnb[5] & 0x80) == 0) return xnb;
			int xnbLength = BitConverter.ToInt32(xnb, 6);
			int compressedSize = xnbLength - 14;
			int decompressedSize = BitConverter.ToInt32(xnb, 10);
			var output = new MemoryStream(new byte[decompressedSize], 0, decompressedSize, true, true);
			var input = new MemoryStream(xnb, 14, compressedSize, false, true);
			var dec = new LzxDecoder(16);
			long pos = 0;
			while (pos < compressedSize)
			{
				int hi = input.ReadByte(), lo = input.ReadByte();
				int blockSize = (hi << 8) | lo, frameSize = 0x8000;
				if (hi == 0xFF)
				{
					hi = lo; lo = input.ReadByte();
					frameSize = (hi << 8) | lo;
					hi = input.ReadByte(); lo = input.ReadByte();
					blockSize = (hi << 8) | lo;
					pos += 5;
				}
				else pos += 2;
				if (blockSize == 0 || frameSize == 0) break;
				dec.Decompress(input, blockSize, output, frameSize);
				pos += blockSize;
				input.Seek(pos, SeekOrigin.Begin);
			}
			if (output.Position != decompressedSize) throw new InvalidDataException("LZX: short output");
			var result = new byte[10 + decompressedSize];
			Array.Copy(xnb, result, 10);
			result[5] = (byte)(xnb[5] & 0x7F);
			BitConverter.TryWriteBytes(result.AsSpan(6), result.Length);
			output.GetBuffer().AsSpan(0, decompressedSize).CopyTo(result.AsSpan(10));
			return result;
		}
	}
}
