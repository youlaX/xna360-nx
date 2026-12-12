// Unpacks an LZX-compressed XNB the way FNA's ContentManager does (FNA src/Content/ContentManager.cs), with FNA's
// LzxDecoder (MS-PL/LGPL, see lzxdecoder.LICENSE). The result is the same file with the flag cleared: what
// tools/xna360/xnb_unpack.c writes.
using System;
using System.IO;

namespace DishwasherNx.Content
{
	static class Xnb
	{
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
