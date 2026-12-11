// Xna31Compat: what an XNA 3.1 game for the Xbox 360 calls that FNA (XNA 4.0) does not have in the same shape.
// XnaRelink rewrites each such call in the game's IL into a call to a static method here, with the instance as the
// first argument; the stack is the same, so only the instruction's token (and callvirt/newobj -> call) changes.
// Not compiled yet in the workspace that wrote it: build it first (docs/CONTINUE.md).
using System;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Microsoft.Xna.Framework.Graphics
{
	// XNA 3.1 enums the game's IL passes as integer constants. Values are XNA 3.1's.
	public enum SpriteBlendMode { None = 0, AlphaBlend = 1, Additive = 2 }
	public enum SaveStateMode { None = 0, SaveState = 1 }
}

namespace Xna31Compat
{
	public static class Bridge
	{
		/// <summary>Set by Effect.Begin and cleared by Effect.End. The game always calls Effect.Begin before
		/// SpriteBatch.Begin and SpriteBatch.End before Effect.End (checked in its IL), and draws in Deferred mode, so
		/// the draws flush at End with the effect active: in FNA that is SpriteBatch.Begin's effect argument.</summary>
		static Effect activeEffect;

		public static bool Log = Environment.GetEnvironmentVariable("XNA31COMPAT_LOG") == "1";

		static void Trace(string s)
		{
			if (Log) Console.WriteLine("[Xna31Compat] " + s);
		}

		// XNA 3.1 AlphaBlend is SourceAlpha / InverseSourceAlpha (straight alpha); FNA's BlendState.AlphaBlend is
		// premultiplied (One / InverseSourceAlpha). Additive is SourceAlpha / One in both.
		static BlendState Blend(SpriteBlendMode mode)
		{
			switch (mode)
			{
				case SpriteBlendMode.None: return BlendState.Opaque;
				case SpriteBlendMode.Additive: return BlendState.Additive;
				default: return BlendState.NonPremultiplied;
			}
		}

		// SpriteBatch.Begin(SpriteBlendMode): 90 calls
		public static void SpriteBatchBegin(SpriteBatch batch, SpriteBlendMode blendMode)
		{
			SpriteBatchBegin(batch, blendMode, SpriteSortMode.Deferred, SaveStateMode.None);
		}

		// SpriteBatch.Begin(SpriteBlendMode, SpriteSortMode, SaveStateMode): 27 calls. SpriteSortMode has the same
		// values in 3.1 and 4.0. SaveStateMode has no meaning in 4.0 (Begin sets every state).
		public static void SpriteBatchBegin(SpriteBatch batch, SpriteBlendMode blendMode, SpriteSortMode sortMode,
			SaveStateMode stateMode)
		{
			batch.Begin(sortMode, Blend(blendMode), SamplerState.LinearClamp, DepthStencilState.None,
				RasterizerState.CullCounterClockwise, activeEffect);
		}

		// Effect.Begin() / End(): 19 calls each
		public static void EffectBegin(Effect effect)
		{
			if (activeEffect != null && activeEffect != effect) Trace("Effect.Begin while another effect is active");
			activeEffect = effect;
		}

		public static void EffectEnd(Effect effect)
		{
			activeEffect = null;
		}

		// EffectPass.Begin() / End(): 19 calls each. Every effect has one pass; FNA's SpriteBatch applies the
		// technique's passes itself when it flushes.
		public static void EffectPassBegin(EffectPass pass) { }
		public static void EffectPassEnd(EffectPass pass) { }

		// GraphicsDevice.SetRenderTarget(int, RenderTarget2D): 45 calls
		public static void SetRenderTarget(GraphicsDevice device, int renderTargetIndex, RenderTarget2D renderTarget)
		{
			if (renderTargetIndex != 0)
			{
				Trace("SetRenderTarget index " + renderTargetIndex + " ignored");
				return;
			}
			device.SetRenderTarget(renderTarget);
		}

		// new RenderTarget2D(GraphicsDevice, int, int, int numberLevels, SurfaceFormat): 18 calls, all with 3.1's
		// SurfaceFormat.Color (1). The format comes in as XNA 3.1's integer value.
		public static RenderTarget2D NewRenderTarget2D(GraphicsDevice device, int width, int height,
			int numberLevels, int format31)
		{
			return new RenderTarget2D(device, width, height, numberLevels != 1, SurfaceFormat31(format31),
				DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
		}

		// RenderTarget2D.GetTexture(): 48 calls. In 4.0 the render target is the texture.
		public static Texture2D GetTexture(RenderTarget2D renderTarget)
		{
			return renderTarget;
		}

		// Thread.SetProcessorAffinity(int[]) (Xbox .NET Compact Framework only): 6 calls
		public static void SetProcessorAffinity(Thread thread, int[] processorAffinity) { }

		/// <summary>XNA 3.1 SurfaceFormat values to FNA's. Only the formats a render target can use.</summary>
		public static SurfaceFormat SurfaceFormat31(int value)
		{
			switch (value)
			{
				case 1: return SurfaceFormat.Color;          // Color
				case 9: return SurfaceFormat.Bgr565;         // Bgr565
				case 10: return SurfaceFormat.Bgra5551;      // Bgra5551
				case 12: return SurfaceFormat.Bgra4444;      // Bgra4444
				case 6: return SurfaceFormat.Rgba1010102;    // Rgba1010102
				case 7: return SurfaceFormat.Rg32;           // Rg32
				case 8: return SurfaceFormat.Rgba64;         // Rgba64
				case 22: return SurfaceFormat.Single;        // Single
				case 23: return SurfaceFormat.Vector2;       // Vector2
				case 24: return SurfaceFormat.Vector4;       // Vector4
				case 25: return SurfaceFormat.HalfSingle;    // HalfSingle
				case 26: return SurfaceFormat.HalfVector2;   // HalfVector2
				case 27: return SurfaceFormat.HalfVector4;   // HalfVector4
				default:
					Trace("SurfaceFormat " + value + " mapped to Color");
					return SurfaceFormat.Color;
			}
		}
	}
}
