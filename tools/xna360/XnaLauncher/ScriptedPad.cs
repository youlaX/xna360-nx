// ScriptedPad: a virtual SDL game controller driven by a script, for testing on a machine without a pad (a headless
// Linux box with Xvfb). Desktop only; off unless XNALAUNCHER_PAD is set:
//
//   XNALAUNCHER_PAD="8:start 12:a 14:a 16:lx=1~3 20:down"
//
// Each step is <seconds after start>:<control>[=<value>][~<hold seconds>]. Buttons: a b x y back guide start ls rs lb
// rb up down left right (a press is 0.15 s). Axes: lx ly rx ry lt rt, value -1..1 (held for ~seconds, then 0).
// Steps run in order of time. A second pad: prefix the script with "2|" in XNALAUNCHER_PAD2.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

static class ScriptedPad
{
	[StructLayout(LayoutKind.Sequential)]
	struct VirtualJoystickDesc
	{
		public ushort version, type, naxes, nbuttons, nhats, vendor_id, product_id, padding;
		public uint button_mask, axis_mask;
		public IntPtr name, userdata, Update, SetPlayerIndex, Rumble, RumbleTriggers, SetLED, SendEffect;
	}

	const string Sdl = "SDL2";
	[DllImport(Sdl)] static extern uint SDL_WasInit(uint flags);
	[DllImport(Sdl)] static extern int SDL_JoystickAttachVirtualEx(ref VirtualJoystickDesc desc);
	[DllImport(Sdl)] static extern IntPtr SDL_JoystickOpen(int index);
	[DllImport(Sdl)] static extern int SDL_JoystickSetVirtualButton(IntPtr joystick, int button, byte value);
	[DllImport(Sdl)] static extern int SDL_JoystickSetVirtualAxis(IntPtr joystick, int axis, short value);

	static readonly string[] Buttons = { "a", "b", "x", "y", "back", "guide", "start", "ls", "rs", "lb", "rb", "up", "down", "left", "right" };
	static readonly string[] Axes = { "lx", "ly", "rx", "ry", "lt", "rt" };

	public static void StartFromEnvironment()
	{
		foreach (var var in new[] { "XNALAUNCHER_PAD", "XNALAUNCHER_PAD2" })
		{
			string script = Environment.GetEnvironmentVariable(var);
			if (string.IsNullOrWhiteSpace(script)) continue;
			var t = new Thread(() => Run(script, var)) { IsBackground = true };
			t.Start();
			Thread.Sleep(50);
		}
	}

	static void Run(string script, string label)
	{
		const uint SDL_INIT_GAMECONTROLLER = 0x2000;
		var steps = new List<(double At, int Button, int Axis, float Value, double Hold)>();
		foreach (var raw in script.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
		{
			string s = raw;
			double hold = -1;
			int tilde = s.IndexOf('~');
			if (tilde >= 0) { hold = double.Parse(s.Substring(tilde + 1), CultureInfo.InvariantCulture); s = s.Substring(0, tilde); }
			int colon = s.IndexOf(':');
			double at = double.Parse(s.Substring(0, colon), CultureInfo.InvariantCulture);
			string ctl = s.Substring(colon + 1);
			float val = 1;
			int eq = ctl.IndexOf('=');
			if (eq >= 0) { val = float.Parse(ctl.Substring(eq + 1), CultureInfo.InvariantCulture); ctl = ctl.Substring(0, eq); }
			int b = Array.IndexOf(Buttons, ctl), a = Array.IndexOf(Axes, ctl);
			if (b < 0 && a < 0) throw new ArgumentException("ScriptedPad: unknown control " + ctl);
			steps.Add((at, b, a, val, hold < 0 ? 0.15 : hold));
		}
		steps.Sort((x, y) => x.At.CompareTo(y.At));
		var start = DateTime.UtcNow;
		while ((SDL_WasInit(SDL_INIT_GAMECONTROLLER) & SDL_INIT_GAMECONTROLLER) == 0) Thread.Sleep(20);
		Thread.Sleep(200);
		var desc = new VirtualJoystickDesc
		{
			version = 1, type = 1 /* SDL_JOYSTICK_TYPE_GAMECONTROLLER */, naxes = 6, nbuttons = 15,
			name = Marshal.StringToHGlobalAnsi("ScriptedPad " + label),
		};
		int index = SDL_JoystickAttachVirtualEx(ref desc);
		IntPtr joy = SDL_JoystickOpen(index);
		Console.WriteLine($"[ScriptedPad] {label} attached as joystick {index}: {steps.Count} steps");
		foreach (var st in steps)
		{
			double wait = st.At - (DateTime.UtcNow - start).TotalSeconds;
			if (wait > 0) Thread.Sleep(TimeSpan.FromSeconds(wait));
			Console.WriteLine($"[ScriptedPad] {label} t={st.At} {(st.Button >= 0 ? Buttons[st.Button] : Axes[st.Axis] + "=" + st.Value)}");
			if (st.Button >= 0)
			{
				SDL_JoystickSetVirtualButton(joy, st.Button, 1);
				Thread.Sleep(TimeSpan.FromSeconds(st.Hold));
				SDL_JoystickSetVirtualButton(joy, st.Button, 0);
			}
			else
			{
				SDL_JoystickSetVirtualAxis(joy, st.Axis, (short)Math.Clamp(st.Value * 32767, -32768, 32767));
				Thread.Sleep(TimeSpan.FromSeconds(st.Hold));
				SDL_JoystickSetVirtualAxis(joy, st.Axis, 0);
			}
		}
	}
}
